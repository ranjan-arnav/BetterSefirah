package sefirah

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withContext
import sefirah.domain.interfaces.DeviceManager
import sefirah.domain.interfaces.PreferencesRepository
import sefirah.domain.model.DevicePreferences
import javax.inject.Inject
import javax.inject.Singleton

/**
 * Owns feature lifecycle for the app.
 */
@Singleton
class FeatureManager @Inject constructor(
    private val features: Set<@JvmSuppressWildcards Feature>,
    private val deviceManager: DeviceManager,
    private val preferencesRepository: PreferencesRepository,
) {

    /** Connected: enable features whose prefs + permissions allow. */
    suspend fun onConnect(deviceId: String) {
        val prefs = preferencesRepository.preferenceSettings(deviceId).first()
        apply(deviceId, prefs, isNewConnection = true)
    }

    /** Back on the local network without disconnecting: let the features that need it start over in [onConnect]. */
    suspend fun onLocalNetwork(deviceId: String) {
        withContext(Dispatchers.IO) {
            features.filter { it.needsLocalNetwork }.forEach { it.disable(deviceId) }
        }
    }

    /** Disconnected: disable every feature for [deviceId]. */
    suspend fun onDisconnect(deviceId: String) {
        withContext(Dispatchers.IO) {
            features.forEach { it.disable(deviceId) }
        }
    }

    /** Prefs changed; if connected, re-apply enable/disable for [deviceId]. */
    suspend fun onPreferencesChanged(deviceId: String) {
        val connected = deviceManager.pairedDevices.value
            .any { it.deviceId == deviceId && it.connectionState.isConnected }
        if (!connected) return

        apply(deviceId, preferencesRepository.preferenceSettings(deviceId).first())
    }

    private suspend fun apply(deviceId: String, prefs: DevicePreferences, isNewConnection: Boolean = false) {
        withContext(Dispatchers.IO) {
            features.forEach { feature ->
                if (feature.isPrefEnabled(prefs) && feature.hasPermissions()) {
                    feature.enable(deviceId, isNewConnection)
                } else {
                    feature.disable(deviceId)
                }
            }
        }
    }
}
