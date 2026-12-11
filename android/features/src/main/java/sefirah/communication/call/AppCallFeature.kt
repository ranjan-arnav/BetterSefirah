package sefirah.communication.call

import android.app.ActivityOptions
import android.app.Notification
import android.app.PendingIntent
import android.app.Person
import android.content.Context
import android.content.pm.PackageManager
import android.media.AudioManager
import android.os.Build
import android.os.Bundle
import android.os.Parcelable
import android.service.notification.StatusBarNotification
import android.util.Log
import androidx.core.content.getSystemService
import androidx.core.os.BundleCompat
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.asExecutor
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import sefirah.Feature
import sefirah.common.util.drawableToBase64
import sefirah.common.util.isNotificationListenerEnabled
import sefirah.common.util.shrinkBase64Image
import sefirah.domain.interfaces.DeviceManager
import sefirah.domain.interfaces.NetworkManager
import sefirah.domain.model.CallAction
import sefirah.domain.model.CallActionType
import sefirah.domain.model.CallInfo
import sefirah.domain.model.CallState
import sefirah.domain.model.DevicePreferences
import java.util.concurrent.ConcurrentHashMap
import javax.inject.Inject
import javax.inject.Singleton

/**
 * Calls in apps like WhatsApp. Android doesn't report these to other apps, so this follows the call notification,
 * and its buttons are what answers, declines and ends the call.
 */
@Singleton
class AppCallFeature @Inject constructor(
    private val context: Context,
    deviceManager: DeviceManager,
    private val networkManager: NetworkManager,
    private val microphone: CallMicrophone,
) : Feature(deviceManager) {

    private class Call(val id: String, val appName: String, var notification: StatusBarNotification) {
        var isOngoing = false
        var isOutgoing = false
        var isConnecting = false
    }

    // Notification callbacks and desktop actions come from different threads. One at a time keeps their order.
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO.limitedParallelism(1))

    /** The call of each app, by package. Apps have one at a time. */
    private val calls: MutableMap<String, Call> = ConcurrentHashMap()

    /** Calls that started without ringing, until it is clear that they don't ring after all. */
    private val outgoing = mutableMapOf<String, OutgoingCall>()

    private class OutgoingCall(val notification: StatusBarNotification, val job: Job)

    private val audioManager = context.getSystemService<AudioManager>()

    init {
        // The notification may come before the app takes the audio, which is what tells that it is for a call.
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            audioManager?.addOnModeChangedListener(Dispatchers.IO.asExecutor()) {
                if (isInAppCall()) lookForCall() else endUnmarkedCalls()
            }
        }
    }

    override fun isPrefEnabled(prefs: DevicePreferences) = prefs.callStateSync

    override fun hasPermissions(): Boolean = isNotificationListenerEnabled(context)

    /** A desktop that comes back, such as after a route change, doesn't know what happened in between. */
    override suspend fun onStart(deviceId: String) {
        scope.launch { calls.values.forEach { networkManager.sendMessage(deviceId, describe(it)) } }
    }

    fun onNotificationPosted(notification: StatusBarNotification) {
        scope.launch {
            val call = calls[notification.packageName]
            val kind = kindOf(notification.notification)
                // Not marked as a call, but it can end the one we know of.
                ?: Kind.Ongoing.takeIf {
                    call != null && (notification.notification.hangUpIntent != null ||
                        (call.isOngoing && call.notification.key == notification.key))
                }
                ?: Kind.Ongoing.takeIf { call == null && isUnmarkedCall(notification) }
                ?: return@launch
            if (!isAppCall(notification.packageName)) return@launch

            when {
                call == null && kind == Kind.Incoming -> {
                    outgoing.remove(notification.packageName)?.job?.cancel()
                    send(describe(newCall(notification)))
                }
                call == null -> startOutgoingCall(notification)
                kind == Kind.Ongoing -> {
                    // An app may show several. Keep the one that says the most about the call.
                    if (notification.relevance >= call.notification.relevance || !isStillShown(call.notification)) {
                        call.notification = notification
                    }
                    if (!call.isOngoing) {
                        pickUp(call)
                    } else if (call.isConnecting && call.notification === notification && notification.notification.isDialing != true) {
                        call.isConnecting = false
                        send(describe(call))
                    }
                }
                // The same call still ringing. A second one during a call is left to the phone.
                !call.isOngoing -> call.notification = notification
            }
        }
    }

    fun onNotificationRemoved(notification: StatusBarNotification) {
        scope.launch {
            if (outgoing[notification.packageName]?.notification?.key == notification.key) {
                outgoing.remove(notification.packageName)?.job?.cancel()
            }
            val call = calls[notification.packageName]?.takeIf { it.notification.key == notification.key } ?: return@launch
            // Apps replace the ringing notification by another one when the call is answered.
            launch {
                delay(REPLACE_MS)
                if (calls[notification.packageName] === call && call.notification.key == notification.key && !isStillShown(notification)) {
                    endCall(notification.packageName, call)
                }
            }
        }
    }

    fun handleAction(deviceId: String, action: CallAction) {
        scope.launch {
            val call = calls.values.firstOrNull { it.id == action.callId }
            if (deviceId !in activeDeviceIds || call == null) {
                Log.w(TAG, "Ignored ${action.actionType}: there is no such call")
                return@launch
            }

            val notification = call.notification.notification
            when (action.actionType) {
                CallActionType.Answer -> if (!call.isOngoing) press(notification.answerIntent)
                CallActionType.Decline -> if (!call.isOngoing) press(notification.declineIntent)
                CallActionType.End -> press(notification.hangUpIntent)
                CallActionType.Mute -> microphone.setMuted(true)
                CallActionType.Unmute -> microphone.setMuted(false)
                CallActionType.Dial -> Unit // Only phone numbers can be called.
            }
        }
    }

    /** Without ringing first, it is a call the user is making on the phone. */
    private fun startOutgoingCall(notification: StatusBarNotification) {
        // Some services call themselves a call without being one, but only a call can be hung up or takes the audio for one.
        if (notification.notification.hangUpIntent == null && !isInAppCall()) return

        val pending = outgoing[notification.packageName]
        if (pending != null && pending.notification.key != notification.key && pending.notification.relevance > notification.relevance) return

        pending?.job?.cancel()
        outgoing[notification.packageName] = OutgoingCall(notification, scope.launch {
            delay(OUTGOING_MS)
            outgoing.remove(notification.packageName)
            if (notification.packageName in calls || !isStillShown(notification)) return@launch

            val call = newCall(notification)
            call.isOutgoing = true
            call.isConnecting = notification.notification.isDialing == true
            pickUp(call)
        })
    }

    /**
     * Not every app marks the notification of a call that the user makes as one. While an app holds the audio for a call,
     * the notification that keeps it running is the one of the call.
     */
    private fun isUnmarkedCall(notification: StatusBarNotification): Boolean =
        notification.notification.flags and (Notification.FLAG_ONGOING_EVENT or Notification.FLAG_FOREGROUND_SERVICE) != 0 &&
            isInAppCall() && isCallingApp(notification.packageName) &&
            (notification.relevance > 0 || notification.notification.flags and Notification.FLAG_FOREGROUND_SERVICE != 0)

    private val StatusBarNotification.relevance: Int
        get() = when {
            notification.hangUpIntent != null -> 2
            notification.mentionsCall -> 1
            else -> 0
        }

    /** Voice messages don't count, as those play without taking the audio this way. */
    private fun isInAppCall(): Boolean = audioManager?.mode == AudioManager.MODE_IN_COMMUNICATION

    private fun isCallingApp(packageName: String): Boolean = runCatching {
        context.packageManager.getPackageInfo(packageName, PackageManager.GET_PERMISSIONS).requestedPermissions.orEmpty()
            .any { it == "android.permission.MANAGE_OWN_CALLS" || it == "android.permission.FOREGROUND_SERVICE_PHONE_CALL" }
    }.getOrDefault(false)

    private fun lookForCall() {
        ActiveNotifications.get?.invoke()?.filter { it.packageName !in calls }?.forEach(::onNotificationPosted)
    }

    /** The notification of these may stay for something else. */
    private fun endUnmarkedCalls() {
        scope.launch {
            delay(AUDIO_MS)
            if (isInAppCall()) return@launch
            calls.filterValues { it.isOngoing && kindOf(it.notification.notification) == null }.forEach { (app, call) -> endCall(app, call) }
        }
    }

    private fun pickUp(call: Call) {
        call.isOngoing = true
        microphone.callStarted(call) { scope.launch { if (calls.containsValue(call)) send(describe(call)) } }
        send(describe(call))
    }

    private fun newCall(notification: StatusBarNotification): Call {
        val packageManager = context.packageManager
        val appName = runCatching {
            packageManager.getApplicationLabel(packageManager.getApplicationInfo(notification.packageName, 0)).toString()
        }.getOrDefault("")
        val call = Call("$ID_PREFIX${System.currentTimeMillis().toString(36)}", appName, notification)
        calls[notification.packageName] = call
        return call
    }

    private fun endCall(packageName: String, call: Call) {
        calls.remove(packageName)
        microphone.callEnded(call)
        // The app has its own notification for a call that was missed.
        send(CallInfo(CallState.Ended, "", callId = call.id))
    }

    private fun describe(call: Call): CallInfo {
        val notification = call.notification.notification
        val extras = notification.extras
        val person = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) extras.parcelable<Person>(Notification.EXTRA_CALL_PERSON) else null
        val title = extras.getCharSequence(Notification.EXTRA_TITLE)
        val name = person?.name ?: title?.takeUnless(DIALING_TITLE::matches) ?: extras.getCharSequence(Notification.EXTRA_TEXT)
        val photo = runCatching {
            val icon = (if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) person?.icon else null) ?: notification.getLargeIcon()
            icon?.loadDrawable(context)?.let { drawableToBase64(it) }?.let { shrinkBase64Image(it, PHOTO_SIZE) }
        }.getOrNull()

        return CallInfo(
            callState = if (call.isOngoing) CallState.InProgress else CallState.Ringing,
            phoneNumber = "",
            canControl = if (call.isOngoing) notification.hangUpIntent != null else notification.answerIntent != null,
            isMuted = call.isOngoing && microphone.isMuted,
            isOutgoing = call.isOutgoing,
            isConnecting = call.isConnecting,
            callId = call.id,
            appName = call.appName,
            callerName = name?.toString(),
            callerPhoto = photo,
            isVideo = extras.getBoolean(EXTRA_IS_VIDEO) ||
                extras.getCharSequence(Notification.EXTRA_TEXT)?.contains("video", ignoreCase = true) == true
        )
    }

    private fun send(callInfo: CallInfo) {
        Log.d(TAG, "App call: ${callInfo.appName} ${callInfo.callState}")
        activeDeviceIds.toList().forEach { networkManager.sendMessage(it, callInfo) }
    }

    private fun press(intent: PendingIntent?) {
        if (intent == null) {
            Log.w(TAG, "The app offers no such button")
            return
        }
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                // Answering usually opens the app's call screen, which Android otherwise blocks from the background.
                @Suppress("DEPRECATION")
                val options = ActivityOptions.makeBasic()
                    .setPendingIntentBackgroundActivityStartMode(ActivityOptions.MODE_BACKGROUND_ACTIVITY_START_ALLOWED)
                intent.send(context, 0, null, null, null, null, options.toBundle())
            } else {
                intent.send()
            }
        } catch (e: PendingIntent.CanceledException) {
            Log.w(TAG, "The call has changed in the meantime", e)
        }
    }

    /** The phone's own calls are up to [CallStateFeature]. */
    private fun isAppCall(packageName: String): Boolean = packageName != context.packageName && !isDialer(context, packageName)

    private fun isStillShown(notification: StatusBarNotification): Boolean = ActiveNotifications.contains(notification.key)

    private enum class Kind { Incoming, Ongoing }

    companion object {
        private const val TAG = "AppCallFeature"
        private const val ID_PREFIX = "app_"
        private const val REPLACE_MS = 1_500L
        private const val OUTGOING_MS = 700L
        private const val AUDIO_MS = 2_000L
        private const val PHOTO_SIZE = 160

        // Notification.CallStyle, by value as older versions of Android don't have the constants.
        private const val EXTRA_CALL_TYPE = "android.callType"
        private const val EXTRA_IS_VIDEO = "android.callIsVideo"
        private const val EXTRA_ANSWER_INTENT = "android.answerIntent"
        private const val EXTRA_DECLINE_INTENT = "android.declineIntent"
        private const val EXTRA_HANG_UP_INTENT = "android.hangUpIntent"

        // Apps that don't use CallStyle only have labels to go by.
        private val ANSWER = Regex("answer|accept|जवाब|उत्तर|स्वीकार", RegexOption.IGNORE_CASE)
        private val DECLINE = Regex("decline|reject|ignore|dismiss|अस्वीकार", RegexOption.IGNORE_CASE)
        private val HANG_UP = Regex("hang ?up|\\bend\\b|\\bleave\\b|disconnect|समाप्त|काट", RegexOption.IGNORE_CASE)

        private val CALL = Regex("\\bcall|ringing|dialing|connecting|कॉल|घंटी", RegexOption.IGNORE_CASE)
        private val DIALING_TITLE = Regex("(calling|ringing|dialing|connecting)\\W*", RegexOption.IGNORE_CASE)

        private val Notification.mentionsCall: Boolean
            get() = listOf(Notification.EXTRA_TITLE, Notification.EXTRA_TEXT, Notification.EXTRA_SUB_TEXT)
                .any { key -> extras.getCharSequence(key)?.let(CALL::containsMatchIn) == true }

        private inline fun <reified T : Parcelable> Bundle.parcelable(key: String): T? =
            runCatching { BundleCompat.getParcelable(this, key, T::class.java) }.getOrNull()

        private fun Notification.button(label: Regex, except: Regex? = null): PendingIntent? = actions?.firstOrNull {
            val title = it.title?.toString().orEmpty()
            label.containsMatchIn(title) && except?.containsMatchIn(title) != true
        }?.actionIntent

        private val Notification.answerIntent: PendingIntent?
            get() = extras.parcelable(EXTRA_ANSWER_INTENT) ?: button(ANSWER, except = DECLINE)
        private val Notification.declineIntent: PendingIntent?
            get() = extras.parcelable(EXTRA_DECLINE_INTENT) ?: button(DECLINE)
        private val Notification.hangUpIntent: PendingIntent?
            get() = extras.parcelable(EXTRA_HANG_UP_INTENT) ?: button(HANG_UP)

        private fun kindOf(notification: Notification): Kind? {
            when (notification.extras.getInt(EXTRA_CALL_TYPE)) {
                1, 3 -> return Kind.Incoming
                2 -> return Kind.Ongoing
            }
            if (notification.category != Notification.CATEGORY_CALL) return null
            return when {
                notification.answerIntent != null -> Kind.Incoming
                notification.hangUpIntent != null || notification.flags and Notification.FLAG_ONGOING_EVENT != 0 -> Kind.Ongoing
                else -> null
            }
        }
    }
}
