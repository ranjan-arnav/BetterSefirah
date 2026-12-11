package sefirah.communication.call

import android.annotation.SuppressLint
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.telecom.TelecomManager
import android.telephony.TelephonyManager
import android.util.Log
import androidx.core.content.ContextCompat
import androidx.core.content.getSystemService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import sefirah.common.util.canControlCalls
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
            TelephonyManager.CALL_STATE_OFFHOOK -> ringing.forEach { number ->
                lastStateByNumber[number] = state
                microphone.callStarted(number) {
                    if (lastStateByNumber[number] == TelephonyManager.CALL_STATE_OFFHOOK) describe(number)?.let(::sendToDevices)
                }
                describe(number)?.let(::sendToDevices)
            }
            TelephonyManager.CALL_STATE_IDLE -> {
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

    private fun contactInfo(number: String) = if (number.isEmpty()) null else contactHelper.getContactInfo(context, number)

    private fun describe(number: String): CallInfo? = when (lastStateByNumber[number]) {
        TelephonyManager.CALL_STATE_RINGING -> CallInfo(CallState.Ringing, number, contactInfo(number), canControlCalls(context))
        TelephonyManager.CALL_STATE_OFFHOOK ->
            CallInfo(CallState.InProgress, number, canControl = canControlCalls(context), isMuted = microphone.isMuted)
        else -> null
    }

    /** Controls the call a desktop was told about, as long as it is still in the state that the action is for. */
    @SuppressLint("MissingPermission", "NewApi")
    @Suppress("DEPRECATION") // The replacement is only for the default phone app.
    fun handleAction(deviceId: String, action: CallAction) {
        val expectedState = when (action.actionType) {
            CallActionType.Answer, CallActionType.Decline -> TelephonyManager.CALL_STATE_RINGING
            CallActionType.End, CallActionType.Mute, CallActionType.Unmute -> TelephonyManager.CALL_STATE_OFFHOOK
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
    }
}
