package sefirah

import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import sefirah.domain.interfaces.DeviceManager
import sefirah.domain.model.DevicePreferences
import java.util.concurrent.ConcurrentHashMap

/**
 * Base type for a singleton feature that can be active for zero or more connected devices.
 */
abstract class Feature(
    protected val deviceManager: DeviceManager,
) {
    protected val lifecycleMutex = Mutex()

    /** Device IDs for which this feature is currently active. */
    protected val enabledDevices: MutableSet<String> = ConcurrentHashMap.newKeySet()

    /** Whether this feature opens connections of its own, which neither Bluetooth nor the relay can carry. */
    open val needsLocalNetwork: Boolean = false

    /** Read-only view of [enabledDevices] for subclasses and callers that send to actives. */
    val activeDeviceIds: Set<String>
        get() = enabledDevices

    /** Whether this feature is turned on in [prefs] for the device. */
    abstract fun isPrefEnabled(prefs: DevicePreferences): Boolean

    /** Runtime permission / capability check (e.g. notification listener). */
    open fun hasPermissions(): Boolean = true

    /**
     * Called when [deviceId] becomes active for this feature
     * (connected + eligible, or pref flipped on while connected).
     */
    protected open suspend fun onStart(deviceId: String) {}

    /**
     * Called when [deviceId] becomes inactive
     * (disconnect, or pref flipped off while connected).
     */
    protected open suspend fun onStop(deviceId: String) {}

    /**
     * Called when [deviceId] has a new connection without having been inactive, such as after a change from Bluetooth to
     * Wi-Fi. Whatever was sent in between may be lost.
     */
    protected open suspend fun onReconnect(deviceId: String) = onStart(deviceId)

    /** Mark [deviceId] active and run start hooks. Idempotent if already enabled, unless the connection is new. */
    open suspend fun enable(deviceId: String, isNewConnection: Boolean = false) = lifecycleMutex.withLock {
        if (deviceId in enabledDevices) {
            if (isNewConnection) onReconnect(deviceId)
            return@withLock
        }
        enabledDevices.add(deviceId)
        onStart(deviceId)
    }

    /** Mark [deviceId] inactive and run stop hooks. Idempotent if already disabled. */
    open suspend fun disable(deviceId: String) = lifecycleMutex.withLock {
        if (deviceId !in enabledDevices) return@withLock
        enabledDevices.remove(deviceId)
        onStop(deviceId)
    }
}
