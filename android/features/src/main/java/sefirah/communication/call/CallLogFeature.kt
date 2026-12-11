package sefirah.communication.call

import android.content.Context
import android.database.ContentObserver
import android.provider.CallLog
import android.util.Log
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import sefirah.BoundFeature
import sefirah.common.util.isCallLogsPermissionGranted
import sefirah.domain.interfaces.DeviceManager
import sefirah.domain.interfaces.NetworkManager
import sefirah.domain.model.DevicePreferences
import java.util.concurrent.ConcurrentHashMap
import javax.inject.Inject
import javax.inject.Singleton

@Singleton
class CallLogFeature @Inject constructor(
    private val context: Context,
    deviceManager: DeviceManager,
    private val networkManager: NetworkManager,
) : BoundFeature(deviceManager) {
    // One at a time, so that an older state of a call can't arrive last.
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO.limitedParallelism(1))
    private val syncJobs = ConcurrentHashMap<String, Job>()

    /** What each desktop was sent, by call. */
    private val sent = ConcurrentHashMap<String, MutableMap<Long, Int>>()

    private var changeJob: Job? = null
    private val observer = object : ContentObserver(null) {
        override fun onChange(selfChange: Boolean) {
            changeJob?.cancel()
            changeJob = scope.launch {
                // A call is written in several steps.
                delay(SETTLE_MS)
                activeDeviceIds.forEach { sync(it, isNewConnection = false) }
            }
        }
    }

    override fun isPrefEnabled(prefs: DevicePreferences) = prefs.callLogSync

    override fun hasPermissions(): Boolean = isCallLogsPermissionGranted(context)

    override suspend fun onStart() {
        runCatching { context.contentResolver.registerContentObserver(CallLog.Calls.CONTENT_URI, true, observer) }
            .onFailure { Log.e(TAG, "Could not watch the call log", it) }
    }

    override suspend fun onStop() {
        context.contentResolver.unregisterContentObserver(observer)
    }

    override suspend fun onStart(deviceId: String) = sync(deviceId, isNewConnection = true)

    override suspend fun onStop(deviceId: String) {
        syncJobs.remove(deviceId)?.cancel()
    }

    private fun sync(deviceId: String, isNewConnection: Boolean) {
        if (isNewConnection) syncJobs[deviceId]?.cancel()
        syncJobs[deviceId] = scope.launch {
            val known = sent.getOrPut(deviceId) { ConcurrentHashMap() }
            val calls = runCatching { CallLogHelper.getCallLogs(context) }
                .onFailure { Log.e(TAG, "Could not read the call log", it) }.getOrNull() ?: return@launch
            // The last ones may have been lost with the previous connection.
            val uncertain = if (isNewConnection) calls.takeLast(RESEND_COUNT).mapTo(mutableSetOf()) { it.callLogId } else emptySet()
            val describedNumbers = mutableSetOf<String>()

            for (call in calls) {
                ensureActive()
                val state = call.hashCode()
                if (known[call.callLogId] == state && call.callLogId !in uncertain) continue

                // The desktop finds the contact by number, so once is enough for its name and picture.
                val contact = if (describedNumbers.add(call.phoneNumber)) CallLogHelper.getContact(context, call.phoneNumber) else null
                if (!networkManager.sendMessage(deviceId, call.copy(contactInfo = contact))) {
                    Log.d(TAG, "Stopping call log sync for $deviceId; connection gone")
                    return@launch
                }
                known[call.callLogId] = state
            }
        }
    }

    private companion object {
        const val TAG = "CallLogFeature"
        const val SETTLE_MS = 700L
        const val RESEND_COUNT = 30
    }
}
