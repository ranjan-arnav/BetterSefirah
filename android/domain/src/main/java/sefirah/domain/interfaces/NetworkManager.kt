package sefirah.domain.interfaces

import sefirah.domain.model.ConnectionDetails
import sefirah.domain.model.PairedDevice
import sefirah.domain.model.SocketMessage

interface NetworkManager {
    fun startService()
    fun stopService()
    suspend fun connectPaired(device: PairedDevice)
    /** Whether [deviceId] is connected through the relay, so a local connection would be an improvement. */
    fun isOnRelay(deviceId: String): Boolean
    /** Whether that is over Bluetooth, which is slower than the relay. */
    fun isOnBluetooth(deviceId: String): Boolean
    suspend fun connectTo(connectionDetails: ConnectionDetails)
    suspend fun disconnect(deviceId: String)
    fun broadcastMessage(message: SocketMessage)
    /** @return false if there is no live connection */
    fun sendMessage(deviceId: String, message: SocketMessage): Boolean
    suspend fun approveDeviceConnection(deviceId: String)
    suspend fun rejectDeviceConnection(deviceId: String)
}