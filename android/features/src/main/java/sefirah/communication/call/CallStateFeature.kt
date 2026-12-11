package sefirah.communication.call

import android.annotation.SuppressLint
import android.app.Notification
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.net.Uri
import android.os.Build
import android.service.notification.StatusBarNotification
import android.telecom.PhoneAccount
import android.telecom.TelecomManager
import android.telephony.TelephonyManager
import android.util.Log
import androidx.core.content.ContextCompat
import androidx.core.content.getSystemService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import sefirah.common.util.canControlCalls
import sefirah.common.util.canMakeCalls
import sefirah.common.util.isCallLogsPermissionGranted
import sefirah.common.util.phoneStatePermissionGranted
import sefirah.communication.utils.ContactsHelper
import sefirah.BoundFeature
import sefirah.domain.interfaces.DeviceManager
import sefirah.domain.interfaces.NetworkManager
import sefirah.domain.model.CallAction
import sefirah.domain.model.CallActionType
import sefirah.domain.model.CallInfo
import sefirah.domain.model.CallState
import sefirah.domain.model.DevicePreferences
import sefirah.domain.model.DialResult
import sefirah.domain.model.DialStatus
import java.util.concurrent.ConcurrentHashMap
import javax.inject.Inject
import javax.inject.Singleton

@Singleton
class CallStateFeature @Inject constructor(
    private val context: Context,
    deviceManager: DeviceManager,
    private val networkManager: NetworkManager,
    private val microphone: CallMicrophone,
) : BoundFeature(deviceManager) {

    // One at a time, so that "answered" can't arrive before "ringing".
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO.limitedParallelism(1))
    private var isRegistered = false
    private val contactHelper = ContactsHelper()

    /** Last state we sent per phone number, to avoid duplicate events. */
    private val lastStateByNumber = ConcurrentHashMap<String, Int>()

    private class OutgoingCall(val number: String, @Volatile var isConnecting: Boolean)

    /** The call the user made from the phone. This and the two below are only changed on the main thread. */
    @Volatile
    private var outgoingCall: OutgoingCall? = null
    private var outgoingJob: Job? = null

    /** The phone app's notification of the current call. It knows more about the call than Android reports. */
    @Volatile
    private var dialerNotification: StatusBarNotification? = null
    private val mainScope = CoroutineScope(SupervisorJob() + Dispatchers.Main)

    private val phoneReceiver = object : BroadcastReceiver() {
        @SuppressLint("MissingPermission")
        override fun onReceive(receiverContext: Context, intent: Intent?) {
            if (intent?.action != TelephonyManager.ACTION_PHONE_STATE_CHANGED) return

            val stateStr = intent.getStringExtra(TelephonyManager.EXTRA_STATE) ?: return
            val state = when (stateStr) {
                TelephonyManager.EXTRA_STATE_RINGING -> TelephonyManager.CALL_STATE_RINGING
                TelephonyManager.EXTRA_STATE_OFFHOOK -> TelephonyManager.CALL_STATE_OFFHOOK
                else -> TelephonyManager.CALL_STATE_IDLE
            }

            // Second broadcast carries the number: https://developer.android.com/reference/android/telephony/TelephonyManager#ACTION_PHONE_STATE_CHANGED
            // Without call log access no broadcast has it, so use the first one and leave the caller unknown.
            if (!intent.hasExtra(TelephonyManager.EXTRA_INCOMING_NUMBER) && isCallLogsPermissionGranted(context)) return

            // Empty when the caller withheld it.
            val phoneNumber = intent.getStringExtra(TelephonyManager.EXTRA_INCOMING_NUMBER).orEmpty()
            onPhoneStateChanged(receiverContext.applicationContext, state, phoneNumber)
        }
    }

    override fun isPrefEnabled(prefs: DevicePreferences) = prefs.callStateSync

    override fun hasPermissions(): Boolean = phoneStatePermissionGranted(context)

    override suspend fun onStart() {
        registerReceiver()
    }

    /** A desktop that comes back, such as after a route change, doesn't know what happened in between. */
    @SuppressLint("MissingPermission")
    @Suppress("DEPRECATION")
    override suspend fun onStart(deviceId: String) = withContext(Dispatchers.Main) {
        val state = context.getSystemService<TelephonyManager>()?.callState ?: return@withContext
        val known = lastStateByNumber.toMap()
        onPhoneStateChanged(context, state, "")
        lastStateByNumber.filter { known[it.key] == it.value }.forEach { (number, _) -> describe(number)?.let { networkManager.sendMessage(deviceId, it) } }
    }

    override suspend fun onStop() {
        unregisterReceiver()
    }

    private fun registerReceiver() {
        if (isRegistered) return
        ContextCompat.registerReceiver(
            context,
            phoneReceiver,
            IntentFilter(TelephonyManager.ACTION_PHONE_STATE_CHANGED),
            ContextCompat.RECEIVER_NOT_EXPORTED
        )
        isRegistered = true
    }

    private fun unregisterReceiver() {
        if (!isRegistered) return
        try {
            context.unregisterReceiver(phoneReceiver)
        } catch (e: Exception) {
            Log.w(TAG, "Error unregistering call state receiver", e)
        }
        isRegistered = false
    }

    private fun onPhoneStateChanged(context: Context, state: Int, phoneNumber: String) {
        val ringing = lastStateByNumber.filterValues { it == TelephonyManager.CALL_STATE_RINGING }.keys

        when (state) {
            TelephonyManager.CALL_STATE_RINGING -> {
                // A repeat for the same call, which may leave out a number it gave before.
                if (phoneNumber in ringing || (phoneNumber.isEmpty() && ringing.isNotEmpty())) return

                // The other way around: the number is known now, so replace the unknown caller.
                if ("" in ringing) {
                    lastStateByNumber.remove("")
                    sendToDevices(CallInfo(CallState.InProgress, ""))
                }
                lastStateByNumber[phoneNumber] = state
                describe(phoneNumber)?.let(::sendToDevices)
            }
            // The state covers the whole phone, and ringing outranks off-hook. So nothing rings any more,
            // whichever call this broadcast names.
            TelephonyManager.CALL_STATE_OFFHOOK -> if (ringing.isEmpty()) onOutgoingCall(phoneNumber) else ringing.forEach(::pickUp)
            TelephonyManager.CALL_STATE_IDLE -> {
                outgoingJob?.cancel()
                outgoingCall = null
                dialerNotification = null
                val answered = lastStateByNumber.keys - ringing
                lastStateByNumber.clear()
                ringing.forEach { sendToDevices(CallInfo(CallState.MissedCall, it, contactInfo(it))) }
                answered.forEach {
                    microphone.callEnded(it)
                    sendToDevices(CallInfo(CallState.Ended, it))
                }
            }
        }
    }

    private fun pickUp(number: String) {
        lastStateByNumber[number] = TelephonyManager.CALL_STATE_OFFHOOK
        microphone.callStarted(number) {
            if (lastStateByNumber[number] == TelephonyManager.CALL_STATE_OFFHOOK) describe(number)?.let(::sendToDevices)
        }
        describe(number)?.let(::sendToDevices)
    }

    /** Off the hook without ringing: the user is calling someone. */
    private fun onOutgoingCall(number: String) {
        val current = outgoingCall
        if (lastStateByNumber.isNotEmpty()) {
            // Only of interest when it names the number of a call that has been announced without one.
            if (current == null || current.number.isNotEmpty() || number.isEmpty()) return
            lastStateByNumber.remove("")
            microphone.callEnded("")
            sendToDevices(CallInfo(CallState.Ended, ""))
        } else if (outgoingJob?.isActive == true && number.isEmpty()) {
            return
        }

        outgoingJob?.cancel()
        outgoingJob = mainScope.launch {
            // The number can follow in a later broadcast.
            if (number.isEmpty()) delay(NUMBER_WAIT_MS)
            if (!isInPhoneCall()) return@launch

            val call = OutgoingCall(number, current?.isConnecting ?: (dialerNotification?.notification?.isDialing != false))
            outgoingCall = call
            pickUp(number)

            // Not every phone app tells when the other end answers.
            delay(ANSWER_WAIT_MS)
            onAnswered(call)
        }
    }

    private fun onAnswered(call: OutgoingCall) {
        if (outgoingCall !== call || !call.isConnecting) return
        call.isConnecting = false
        describe(call.number)?.let(::sendToDevices)
    }

    /** Calls in apps can take the phone off the hook too. Those are up to [AppCallFeature]. */
    @SuppressLint("MissingPermission")
    private fun isInPhoneCall(): Boolean =
        Build.VERSION.SDK_INT < Build.VERSION_CODES.O || context.getSystemService<TelecomManager>()?.isInManagedCall != false

    fun onNotificationPosted(notification: StatusBarNotification) {
        if (notification.notification.category != Notification.CATEGORY_CALL || !isDialer(context, notification.packageName)) return
        mainScope.launch {
            val wasDialing = dialerNotification?.notification?.isDialing == true
            dialerNotification = notification
            val isDialing = notification.notification.isDialing
            if (isDialing == false || (wasDialing && isDialing == null)) outgoingCall?.let(::onAnswered)
        }
    }

    fun onNotificationRemoved(notification: StatusBarNotification) {
        mainScope.launch { if (dialerNotification?.key == notification.key) dialerNotification = null }
    }

    private fun contactInfo(number: String) = if (number.isEmpty()) null else contactHelper.getContactInfo(context, number)

    private fun describe(number: String): CallInfo? = when (lastStateByNumber[number]) {
        TelephonyManager.CALL_STATE_RINGING -> CallInfo(CallState.Ringing, number, contactInfo(number), canControlCalls(context))
        TelephonyManager.CALL_STATE_OFFHOOK -> {
            val outgoing = outgoingCall?.takeIf { it.number == number }
            CallInfo(
                CallState.InProgress, number,
                contactInfo = outgoing?.let { contactInfo(number) },
                canControl = canControlCalls(context),
                isMuted = microphone.isMuted,
                isOutgoing = outgoing != null,
                isConnecting = outgoing?.isConnecting == true,
                // Without access to the call log the number stays unknown, but the phone app shows who it is.
                callerName = outgoing?.takeIf { number.isEmpty() }
                    ?.let { dialerNotification?.notification?.extras?.getCharSequence(Notification.EXTRA_TITLE)?.toString() }
            )
        }
        else -> null
    }

    /** Controls the call a desktop was told about, as long as it is still in the state that the action is for. */
    @SuppressLint("MissingPermission", "NewApi")
    @Suppress("DEPRECATION") // The replacement is only for the default phone app.
    fun handleAction(deviceId: String, action: CallAction) {
        if (action.actionType == CallActionType.Dial) {
            networkManager.sendMessage(deviceId, DialResult(dial(deviceId, action.phoneNumber)))
            return
        }

        val expectedState = when (action.actionType) {
            CallActionType.Answer, CallActionType.Decline -> TelephonyManager.CALL_STATE_RINGING
            else -> TelephonyManager.CALL_STATE_OFFHOOK
        }
        if (deviceId !in activeDeviceIds || !canControlCalls(context) || lastStateByNumber[action.phoneNumber] != expectedState) {
            Log.w(TAG, "Ignored ${action.actionType}: the call has changed or can't be controlled")
            return
        }

        val telecomManager = context.getSystemService<TelecomManager>() ?: return
        when (action.actionType) {
            CallActionType.Answer -> telecomManager.acceptRingingCall()
            CallActionType.Decline, CallActionType.End ->
                if (!telecomManager.endCall()) Log.w(TAG, "The call could not be ended")
            CallActionType.Mute -> microphone.setMuted(true)
            CallActionType.Unmute -> microphone.setMuted(false)
            CallActionType.Dial -> Unit
        }
    }

    /** Unlike opening the phone app, this also works from the background and with the screen locked. */
    @SuppressLint("MissingPermission")
    private fun dial(deviceId: String, number: String): DialStatus {
        if (deviceId !in activeDeviceIds || !canMakeCalls(context)) return DialStatus.NotAllowed
        if (number.isBlank()) return DialStatus.Failed

        return try {
            val telecomManager = context.getSystemService<TelecomManager>() ?: return DialStatus.Failed
            telecomManager.placeCall(Uri.fromParts(PhoneAccount.SCHEME_TEL, number, null), null)
            DialStatus.Started
        } catch (e: Exception) {
            Log.e(TAG, "The call could not be made", e)
            DialStatus.Failed
        }
    }

    private fun sendToDevices(callInfo: CallInfo) {
        scope.launch {
            activeDeviceIds.forEach { deviceId ->
                networkManager.sendMessage(deviceId, callInfo)
            }
            Log.d(TAG, "Call event: ${callInfo.callState} number=${callInfo.phoneNumber}, contact=${callInfo.contactInfo?.displayName}")
        }
    }

    companion object {
        private const val TAG = "CallStateFeature"
        private const val NUMBER_WAIT_MS = 800L
        private const val ANSWER_WAIT_MS = 45_000L
    }
}
