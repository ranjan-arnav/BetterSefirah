package sefirah.network

import android.annotation.SuppressLint
import android.app.Service
import android.app.WallpaperManager
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.net.ConnectivityManager
import android.net.Network
import android.net.wifi.WifiManager
import android.os.Binder
import android.os.Build
import android.os.IBinder
import android.os.SystemClock
import android.util.Log
import androidx.core.app.NotificationCompat
import dagger.hilt.android.AndroidEntryPoint
import io.ktor.utils.io.ByteReadChannel
import io.ktor.utils.io.ByteWriteChannel
import io.ktor.utils.io.cancel
import io.ktor.utils.io.jvm.javaio.toByteReadChannel
import io.ktor.utils.io.readUTF8Line
import io.ktor.utils.io.streams.asByteWriteChannel
import io.ktor.utils.io.writeStringUtf8
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.withTimeoutOrNull
import java.net.NetworkInterface
import java.util.concurrent.ConcurrentHashMap
import sefirah.FeatureManager
import sefirah.actions.ActionFeature
import sefirah.apps.AppListHandler
import sefirah.clipboard.ClipboardFeature
import sefirah.common.notifications.AppNotifications
import sefirah.common.notifications.NotificationCenter
import sefirah.common.util.drawableToBase64Compressed
import sefirah.common.util.isContactsPermissionGranted
import sefirah.communication.bluetooth.BluetoothPairingHandler
import sefirah.communication.call.AppCallFeature
import sefirah.communication.call.CallStateFeature
import sefirah.communication.sms.SmsFeature
import sefirah.communication.utils.ContactsHelper
import sefirah.communication.utils.TelephonyHelper
import sefirah.database.AppRepository
import sefirah.domain.interfaces.DeviceManager
import sefirah.domain.interfaces.PreferencesRepository
import sefirah.domain.interfaces.SocketFactory
import sefirah.domain.model.AddressEntry
import sefirah.domain.model.Authentication
import sefirah.domain.model.BaseRemoteDevice
import sefirah.domain.model.ClipboardInfo
import sefirah.domain.model.BatteryState
import sefirah.domain.model.ConnectionDetails
import sefirah.domain.model.ConnectionState
import sefirah.domain.model.DeviceConnection
import sefirah.domain.model.DeviceInfo
import sefirah.domain.model.Disconnect
import sefirah.domain.model.DiscoveredDevice
import sefirah.domain.model.PairMessage
import sefirah.domain.model.PairedDevice
import sefirah.domain.model.PendingDeviceApproval
import sefirah.domain.model.SocketMessage
import sefirah.domain.util.MessageSerializer
import sefirah.media.PlaybackFeature
import sefirah.media.RemotePlaybackFeature
import sefirah.network.extensions.cancelPairingVerificationNotification
import sefirah.network.extensions.handleMessage
import sefirah.network.extensions.startForegroundNotification
import sefirah.network.extensions.updateNotification
import sefirah.network.extensions.showPairingVerificationNotification
import sefirah.network.util.SslHelper
import sefirah.notification.NotificationFeature
import sefirah.photos.PhotosFeature
import sefirah.playsound.PlaySoundFeature
import sefirah.status.DeviceControlHandler
import sefirah.status.RemoteDeviceStatusFeature
import sefirah.transfer.FileTransferService
import java.security.cert.X509Certificate
import javax.inject.Inject
import javax.net.ssl.SSLSocket
import kotlin.properties.Delegates
import kotlin.time.Duration.Companion.milliseconds

@AndroidEntryPoint
class NetworkService : Service() {
    @Inject lateinit var socketFactory: SocketFactory

    @Inject lateinit var appRepository: AppRepository

    @Inject lateinit var notificationFeature: NotificationFeature

    @Inject lateinit var notificationCenter: NotificationCenter

    @Inject lateinit var clipboardFeature: ClipboardFeature

    @Inject lateinit var networkDiscovery: NetworkDiscovery

    @Inject lateinit var remotePlaybackFeature: RemotePlaybackFeature

    @Inject lateinit var playbackFeature: PlaybackFeature

    @Inject lateinit var preferencesRepository: PreferencesRepository

    @Inject lateinit var smsFeature: SmsFeature

    @Inject lateinit var callStateFeature: CallStateFeature

    @Inject lateinit var appCallFeature: AppCallFeature

    @Inject lateinit var photosFeature: PhotosFeature

    @Inject lateinit var actionFeature: ActionFeature

    @Inject lateinit var remoteDeviceStatusFeature: RemoteDeviceStatusFeature

    @Inject lateinit var deviceManager: DeviceManager

    @Inject lateinit var fileTransferService: FileTransferService

    @Inject lateinit var featureManager: FeatureManager

    @Inject lateinit var deviceControlHandler: DeviceControlHandler

    @Inject lateinit var appListHandler: AppListHandler

    @Inject lateinit var bluetoothPairingHandler: BluetoothPairingHandler

    @Inject lateinit var playSoundFeature: PlaySoundFeature

    val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val binder = LocalBinder()

    fun emitPendingApproval(device: PendingDeviceApproval) {
        deviceManager.setPendingApproval(device)
    }

    fun clearPendingApproval(deviceId: String) {
        deviceManager.clearPendingApproval(deviceId)
    }

    inner class LocalBinder : Binder() {
        fun getService(): NetworkService = this@NetworkService
    }

    override fun onBind(intent: Intent): IBinder {
        return binder
    }

    lateinit var notificationBuilder: NotificationCompat.Builder

    private var tcpServerSocket: javax.net.ssl.SSLServerSocket? = null
    private var serverAcceptJob: Job? = null

    private val connections = ConcurrentHashMap<String, DeviceConnection>()
    private val mobileRelay = MobileRelay()
    private val wifiBoost by lazy { WifiBoost(this) }

    /** The wallpaper each desktop has. It takes long to prepare, and rarely changes. */
    private val sentWallpapers = ConcurrentHashMap<String, Int>()

    /** Runs [watchRelays] right away instead of at its next check. */
    private val relayWake = Channel<Unit>(Channel.CONFLATED)
    @Volatile private var networkChanged = false

    private val networkCallback = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) = wake()
        override fun onLost(network: Network) = wake()

        private fun wake() {
            networkChanged = true
            relayWake.trySend(Unit)
        }
    }

    private val lanUpgrades = ConcurrentHashMap.newKeySet<String>()

    private data class RelayAttempt(val code: String, val job: Job, val startedAt: Long)

    private class RelayRetry {
        var notBefore = 0L
            private set
        private var delayMs = MIN_RELAY_RETRY_MS

        /** Backs off while attempts keep failing quickly, and starts over after one that lasted. */
        fun ended(startedAt: Long) {
            val now = SystemClock.elapsedRealtime()
            if (now - startedAt >= 30_000) delayMs = MIN_RELAY_RETRY_MS
            notBefore = now + delayMs
            delayMs = (delayMs * 2).coerceAtMost(MAX_RELAY_RETRY_MS)
        }
    }

    private var tcpServerPort by Delegates.notNull<Int>()

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            Actions.CONNECT.name -> {
                val connectionDetails = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                    intent.getParcelableExtra(EXTRA_CONNECTION_DETAILS, ConnectionDetails::class.java)
                } else {
                    @Suppress("DEPRECATION")
                    intent.getParcelableExtra(EXTRA_CONNECTION_DETAILS)
                }

                scope.launch {
                    if (connectionDetails != null) {
                        // Check if device is already paired - if so, use connectPaired, otherwise connectTo
                        val pairedDevice = deviceManager.getPairedDevice(connectionDetails.deviceId)
                        if (pairedDevice != null) {
                            connectPaired(pairedDevice)
                        } else {
                            connectTo(connectionDetails)
                        }
                    } else {
                        val lastConnectedDevice = deviceManager.pairedDevices.value
                            .maxByOrNull { it.lastConnected ?: 0L }
                        
                        lastConnectedDevice?.let { device ->
                            connectPaired(device)
                        }
                    }
                }
            }

            Actions.APPROVE_DEVICE.name -> {
                scope.launch {
                    intent.getStringExtra(DEVICE_ID_EXTRA)?.let {
                        approveDeviceConnection(it)
                    }
                }
            }

            Actions.REJECT_DEVICE.name -> {
                scope.launch {
                    intent.getStringExtra(DEVICE_ID_EXTRA)?.let {
                        rejectDeviceConnection(it)
                    }
                }
            }

            Actions.DISCONNECT.name -> {
                scope.launch {
                    val deviceId = intent.getStringExtra(DEVICE_ID_EXTRA)
                    if (deviceId != null) {
                        disconnect(deviceId)
                    } else {
                        val lastConnectedDevice = deviceManager.pairedDevices.value
                            .maxByOrNull { it.lastConnected ?: 0L }

                        lastConnectedDevice?.let { device ->
                            disconnect(device.deviceId)
                        }
                    }
                }
            }

            Actions.CANCEL_TRANSFER.name -> {
                val transferId = intent.getStringExtra(FileTransferService.EXTRA_TRANSFER_ID)
                    ?: return START_STICKY
                fileTransferService.cancelTransfer(transferId)
            }

            Actions.SEND_FILES.name -> {
                val deviceId = intent.getStringExtra(DEVICE_ID_EXTRA) ?: return START_STICKY
                val clipData = intent.clipData ?: return START_STICKY
                val uris = (0 until clipData.itemCount).mapNotNull { clipData.getItemAt(it).uri }
                if (uris.isNotEmpty()) {
                    fileTransferService.sendFiles(deviceId, uris)
                }
            }
            Actions.SEND_CLIPBOARD.name -> {
                val text = intent.getStringExtra(Intent.EXTRA_TEXT)
                if (!text.isNullOrEmpty()) {
                    clipboardFeature.sendClipboard(ClipboardInfo("text/plain", text))
                }
            }
        }
        return START_STICKY
    }

    override fun onCreate() {
        super.onCreate()

        deviceControlHandler.start()
        registerReceiver(screenOnReceiver, IntentFilter(Intent.ACTION_SCREEN_ON))
        registerReceiver(wifiStateReceiver, IntentFilter(WifiManager.WIFI_STATE_CHANGED_ACTION))

        startForegroundNotification(AppNotifications.DEVICE_CONNECTION_ID)

        scope.launch {
            tcpServerPort = startTcpServer()
            networkDiscovery.initialize(tcpServerPort)
        }

        scope.launch { watchRelays() }
        scope.launch {
            BluetoothLink(this@NetworkService) { deviceManager.localDevice.deviceId }.listen(
                certificateOf = { deviceManager.getPairedDevice(it)?.certificate },
                awaitTurn = ::awaitBluetoothTurn,
                authenticate = { id, socket -> handleIncomingConnection(socket, id, isBluetooth = true) }
            )
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.N) {
            getSystemService(ConnectivityManager::class.java).registerDefaultNetworkCallback(networkCallback)
        }

        scope.launch {
            deviceManager.pairedDevices.collect { pairedDevices ->
                // Get connected devices
                val connectedDevices = pairedDevices.filter { it.connectionState.isConnected }

                if (connectedDevices.isNotEmpty()) {
                    val deviceNames = connectedDevices.joinToString(", ") { it.deviceName }
                    // Only pass deviceId for disconnect action when single device connected
                    val deviceId = if (connectedDevices.size == 1) connectedDevices.first().deviceId else null
                    updateNotification(deviceNames, deviceId, AppNotifications.DEVICE_CONNECTION_ID)
                } else {
                    updateNotification(null, null, AppNotifications.DEVICE_CONNECTION_ID)
                }
            }
        }
    }

    suspend fun startTcpServer(): Int {
        try {
            tcpServerSocket = socketFactory.tcpServerSocket(PORT_RANGE)
                ?: throw IllegalStateException("Failed to create TCP server socket")
            val port = tcpServerSocket!!.localPort
            Log.d(TAG, "TCP server started successfully on port $port")

            // Start accepting connections
            serverAcceptJob = scope.launch {
                while (tcpServerSocket?.isClosed == false) {
                    try {
                        val sslSocket = withContext(Dispatchers.IO) {
                            tcpServerSocket?.accept() as? SSLSocket
                        } ?: break

                        sslSocket.keepAlive = true
                        sslSocket.tcpNoDelay = true
                        Log.d(TAG, "Accepted incoming connection from ${sslSocket.remoteSocketAddress}")
                        launch { handleIncomingConnection(sslSocket) }
                    } catch (e: Exception) {
                        if (tcpServerSocket?.isClosed == true) {
                            Log.d(TAG, "Server socket closed, stopping acceptance loop")
                            break
                        }
                        Log.e(TAG, "Error accepting connection", e)
                    }
                }
                Log.d(TAG, "TCP server stopped")
            }
            return port
        } catch (e: Exception) {
            Log.e(TAG, "Error starting TCP server", e)
            throw e
        }
    }

    private suspend fun watchRelays() {
        val attempts = mutableMapOf<String, RelayAttempt>()
        val retries = mutableMapOf<String, RelayRetry>()
        while (scope.isActive) {
            if (networkChanged) {
                networkChanged = false
                retries.clear()
                closeUnreachableConnections()
            }

            val devices = deviceManager.pairedDevices.value.associateBy { it.deviceId }
            val codes = devices.keys.associateWith { RelaySettings.load(this, it) }

            for ((id, attempt) in attempts.toMap()) {
                val device = devices[id]
                if (codes[id] != attempt.code || device?.connectionState?.isForcedDisconnect == true || hasBetterThanRelay(id)) attempt.job.cancel()
                if (attempt.job.isCompleted) {
                    attempts.remove(id)
                    if (codes[id] == attempt.code) retries.getOrPut(id, ::RelayRetry).ended(attempt.startedAt)
                    else retries.remove(id)
                }
            }

            for ((id, device) in devices) {
                // Start at once when the better connection ends.
                if (hasBetterThanRelay(id)) retries.remove(id)

                // Alongside a local attempt too. Away from home that one can only time out.
                if ((device.connectionState.isConnected && !improves(id, isBluetooth = false)) || device.connectionState.isForcedDisconnect ||
                    id in attempts || device.certificate.isEmpty()
                ) continue

                val code = codes.getValue(id)
                val endpoint = RelaySettings.parse(code) ?: continue
                val now = SystemClock.elapsedRealtime()
                if (now < (retries[id]?.notBefore ?: 0L)) continue
                val job = scope.launch {
                    try {
                        mobileRelay.open(endpoint, device.certificate) { socket ->
                            handleIncomingConnection(socket, id)
                        }
                    } catch (e: CancellationException) {
                        throw e
                    } catch (e: Exception) {
                        Log.d(TAG, "Mobile relay connection ended (${e.javaClass.simpleName})")
                    }
                }
                attempts[id] = RelayAttempt(code, job, now)
            }
            withTimeoutOrNull(MIN_RELAY_RETRY_MS) { relayWake.receive() }
        }
    }

    /** Waits until Bluetooth is the best way to the PC there is. Its place after the relay or before it is the desktop's choice. */
    private suspend fun awaitBluetoothTurn(deviceId: String) {
        fun isWanted(device: PairedDevice?) = device != null && !device.connectionState.isForcedDisconnect &&
            (!device.connectionState.isConnected || improves(deviceId, isBluetooth = true))

        while (true) {
            // Also checked every few seconds, as the desktop can change the order at any time.
            withTimeoutOrNull(PRIORITY_CHECK_MS) {
                deviceManager.pairedDevices.first { devices -> isWanted(devices.firstOrNull { it.deviceId == deviceId }) }
            } ?: continue
            // Let a local connection that is just being made win.
            delay(BLUETOOTH_DELAY_MS)
            if (isWanted(deviceManager.getPairedDevice(deviceId))) return
        }
    }

    /** Lower is better. The local network always comes first, then Bluetooth and the relay in the desktop's order. */
    private fun rankOf(deviceId: String, isRelay: Boolean, isBluetooth: Boolean): Int = when {
        !isRelay -> 0
        isBluetooth != RelaySettings.prefersRelay(this, deviceId) -> 1
        else -> 2
    }

    private fun rankOf(connection: DeviceConnection) = rankOf(connection.deviceId, connection.isRelay, connection.isBluetooth)

    /** Whether Bluetooth, or else the relay, would be better than the connection to [deviceId] there is. */
    private fun improves(deviceId: String, isBluetooth: Boolean): Boolean {
        val current = connections[deviceId] ?: return true
        return rankOf(deviceId, isRelay = true, isBluetooth = isBluetooth) < rankOf(current)
    }

    /** Not the relay itself, which must not end its own connection. */
    private fun hasBetterThanRelay(deviceId: String): Boolean =
        connections[deviceId]?.let { rankOf(it) < rankOf(deviceId, isRelay = true, isBluetooth = false) } == true

    /** The desktop changed the order of Bluetooth and the relay. */
    fun setConnectionPriority(deviceId: String, preferRelay: Boolean) {
        if (RelaySettings.prefersRelay(this, deviceId) == preferRelay) return
        RelaySettings.savePrefersRelay(this, deviceId, preferRelay)
        relayWake.trySend(Unit)
    }

    /** Ends local connections whose network is gone, without waiting for them to time out. */
    private suspend fun closeUnreachableConnections() {
        for (connection in connections.values.filterNot { it.isRelay }) {
            val address = connection.sslSocket?.localAddress ?: continue
            if (runCatching { NetworkInterface.getByInetAddress(address) == null }.getOrDefault(false)) {
                deviceManager.getPairedDevice(connection.deviceId)?.let { disconnectDevice(it) }
            }
        }
    }

    private suspend fun handleIncomingConnection(sslSocket: SSLSocket, relayDeviceId: String? = null, isBluetooth: Boolean = false) {
        try {
            withContext(Dispatchers.IO) {
                if (relayDeviceId != null) sslSocket.soTimeout = 10_000
                sslSocket.startHandshake()
                if (relayDeviceId != null) sslSocket.soTimeout = 0
            }

            val readChannel = sslSocket.inputStream.toByteReadChannel()
            val writeChannel = sslSocket.outputStream.asByteWriteChannel()

            val authMessage = withTimeoutOrNull(10_000.milliseconds) {
                readChannel.readUTF8Line()?.let {
                    val message = MessageSerializer.deserialize(it)
                    message as? Authentication
                }
            } ?: run {
                Log.e(TAG, "Timeout waiting for Authentication message from incoming connection")
                sslSocket.close()
                return
            }
            val address = (sslSocket.remoteSocketAddress as? java.net.InetSocketAddress)?.address?.hostAddress ?: ""

            if (relayDeviceId != null && relayDeviceId != authMessage.deviceId) {
                sslSocket.close()
                return
            }

            Log.d(TAG, "Received Authentication from ${authMessage.deviceId}: ${authMessage.deviceName}")

            val certificate = SslHelper.verifySessionCertificate(sslSocket.session, authMessage.publicKey)
            if (certificate == null) {
                Log.w(TAG, "No client certificate or public key mismatch with TLS peer; rejecting connection")
                sslSocket.close()
                return
            }

            when (val device = deviceManager.getDevice(authMessage.deviceId)) {
                is PairedDevice -> authenticatePairedDevice(
                    sslSocket,
                    readChannel,
                    writeChannel,
                    authMessage,
                    device,
                    address,
                    certificate,
                    isRelay = relayDeviceId != null,
                    isBluetooth = isBluetooth
                )
                else -> {
                    if (relayDeviceId != null) sslSocket.close()
                    else authenticateNewDevice(sslSocket, readChannel, writeChannel, authMessage, address, certificate, device)
                }
            }
        } catch (e: CancellationException) {
            sslSocket.close()
            throw e
        } catch (e: Exception) {
            Log.e(TAG, "Error handling incoming connection", e)
            sslSocket.close()
        }
    }

    private suspend fun authenticatePairedDevice(
        sslSocket: SSLSocket,
        readChannel: ByteReadChannel,
        writeChannel: ByteWriteChannel,
        authMessage: Authentication,
        device: PairedDevice,
        address: String,
        certificate: X509Certificate,
        isRelay: Boolean,
        isBluetooth: Boolean
    ) {

        if (!certificate.encoded.contentEquals(device.certificate)) {
            Log.w(TAG, "Certificate does not match pinned cert for paired device ${authMessage.deviceId}")
            sslSocket.close()
            return
        }

        // A better link takes over from a worse one, in the desktop's order. Otherwise the connection there is stays.
        val relayed = connections[device.deviceId]?.takeIf {
            isRelay && it.isRelay && rankOf(device.deviceId, isRelay = true, isBluetooth = isBluetooth) < rankOf(it)
        }
        if (isRelay && ((device.connectionState.isConnected && relayed == null) || device.connectionState.isForcedDisconnect)) {
            sslSocket.close()
            return
        }

        val connection = DeviceConnection(device.deviceId, sslSocket, readChannel, writeChannel, isRelay, isBluetooth)
        if (isRelay) {
            val isAdded = if (relayed != null) connections.replace(device.deviceId, relayed, connection)
            else connections.putIfAbsent(device.deviceId, connection) == null
            if (!isAdded) {
                connection.close()
                return
            }
            try {
                withTimeout(10_000) { sendAuthMessage(writeChannel) }
            } catch (e: Exception) {
                withContext(NonCancellable) {
                    if (connections.remove(device.deviceId, connection) && relayed != null) disconnectDevice(device)
                    connection.close()
                }
                throw e
            } finally {
                withContext(NonCancellable) { relayed?.close() }
            }
        } else {
            setConnection(device.deviceId, connection)
            sendAuthMessage(writeChannel)
        }

        val updatedDevice = device.copy(
            deviceName = authMessage.deviceName,
            lastConnected = System.currentTimeMillis(),
            addresses = if (!isRelay && device.addresses.none { it.address == address }) {
                device.addresses + AddressEntry(address)
            } else {
                device.addresses
            },
            address = if (isRelay) device.address else address,
            connectionState = ConnectionState.Connected,
        )

        if (connections[device.deviceId] !== connection) return
        deviceManager.addOrUpdatePairedDevice(updatedDevice)
        // Only now. A message that is handled before the PC counts as connected would put the old state back.
        if (connections[device.deviceId] === connection) startListeningForDevice(connection)
        finalizeConnection(updatedDevice, false)
    }

    private suspend fun authenticateNewDevice(
        sslSocket: SSLSocket,
        readChannel: ByteReadChannel,
        writeChannel: ByteWriteChannel,
        authMessage: Authentication,
        address: String,
        certificate: X509Certificate,
        device: BaseRemoteDevice?
    ) {
        if (device != null) {
            deviceManager.removeDiscoveredDevice(device.deviceId)
        }

        sendAuthMessage(writeChannel)

        val verificationCode = SslHelper.getVerificationCode(certificate, SslHelper.certificate)

        val newDevice = DiscoveredDevice(
            authMessage.deviceId,
            authMessage.deviceName,
            address,
            listOfNotNull(address),
            certificate,
            verificationCode
        )

        val connection = DeviceConnection(newDevice.deviceId, sslSocket, readChannel, writeChannel)
        setConnection(newDevice.deviceId, connection)
        deviceManager.addOrUpdateDiscoveredDevice(newDevice)
        startListeningForDevice(connection)
    }

    fun isOnRelay(deviceId: String): Boolean = connections[deviceId]?.isRelay == true

    fun isOnBluetooth(deviceId: String): Boolean = connections[deviceId]?.isBluetooth == true

    suspend fun connectPaired(device: PairedDevice) {
        if (!isOnRelay(device.deviceId)) {
            connectLocally(device, onRelay = false)
        } else if (lanUpgrades.add(device.deviceId)) {
            // The relay keeps carrying messages until the local connection is ready to replace it.
            try {
                connectLocally(device, onRelay = true)
            } finally {
                lanUpgrades.remove(device.deviceId)
            }
        }
    }

    private suspend fun connectLocally(device: PairedDevice, onRelay: Boolean) {
        if (!onRelay) deviceManager.addOrUpdatePairedDevice(device.copy(connectionState = ConnectionState.Connecting(device.deviceId)))

        val port = device.port ?: PORT_RANGE.first

        try {
            val sslSocket = run {
                for (ip in device.getAddressesToTry()) {
                    socketFactory.tcpClientSocket(ip, port, device.certificate)?.let { return@run it }
                }
                null
            } ?: run {
                Log.e(TAG, "All connection attempts failed")
                // The relay may have connected in the meantime.
                if (!isOnRelay(device.deviceId)) deviceManager.addOrUpdatePairedDevice(device.copy(connectionState = ConnectionState.Disconnected()))
                return
            }

            val readChannel = sslSocket.inputStream.toByteReadChannel()
            val writeChannel = sslSocket.outputStream.asByteWriteChannel()

            sendAuthMessage(writeChannel)

            val connection = DeviceConnection(device.deviceId, sslSocket, readChannel, writeChannel)
            setConnection(device.deviceId, connection)

            val remoteAddress = (sslSocket.remoteSocketAddress as? java.net.InetSocketAddress)?.address?.hostAddress ?: ""
            val updatedDevice = device.copy(
                lastConnected = System.currentTimeMillis(),
                connectionState = ConnectionState.Connected,
                port = port,
                address = remoteAddress
            )
            deviceManager.addOrUpdatePairedDevice(updatedDevice)
            startListeningForDevice(connection)

            Log.d(TAG, "Device ${updatedDevice.deviceId} connected")
            finalizeConnection(updatedDevice, false)
        } catch (e: Exception) {
            Log.e(TAG, "Error during connection", e)
            if (!isOnRelay(device.deviceId)) deviceManager.addOrUpdatePairedDevice(device.copy(connectionState = ConnectionState.Disconnected()))
        }
    }


    suspend fun connectTo(connectionDetails: ConnectionDetails) {
        removeConnection(connectionDetails.deviceId)
        deviceManager.removeDiscoveredDevice(connectionDetails.deviceId)

        try {
            val sslSocket = run {
                connectionDetails.prefAddress?.let { prefAddress ->
                    socketFactory.tcpClientSocket(prefAddress, connectionDetails.port)?.let { return@run it }
                }
                for (ip in connectionDetails.addresses) {
                    socketFactory.tcpClientSocket(ip, connectionDetails.port)?.let { return@run it }
                }
                null
            } ?: run {
                Log.e(TAG, "All connection attempts failed")
                return
            }

            val readChannel = sslSocket.inputStream.toByteReadChannel()
            val writeChannel = sslSocket.outputStream.asByteWriteChannel()

            sendAuthMessage(writeChannel)

            val authResponse = try {
                withTimeoutOrNull(3000.milliseconds) {
                    readChannel.readUTF8Line()?.let {
                        MessageSerializer.deserialize(it) as? Authentication
                    }
                }
            } catch (e: Exception) {
                Log.e(TAG, "Exception while reading Authentication message: ${e.message}", e)
                null
            } ?: run {
                Log.e(TAG, "Timeout or null response waiting for Authentication message")
                readChannel.cancel()
                sslSocket.close()
                return
            }

            val certificate = SslHelper.verifySessionCertificate(sslSocket.session, authResponse.publicKey)
            if (certificate == null) {
                Log.e(TAG, "No server certificate or public key mismatch with TLS peer; rejecting")
                readChannel.cancel()
                sslSocket.close()
                return
            }

            val address = (sslSocket.remoteSocketAddress as? java.net.InetSocketAddress)?.address?.hostAddress ?: ""

            val verificationCode = SslHelper.getVerificationCode(certificate, SslHelper.certificate)

            val connectedDevice = DiscoveredDevice(
                authResponse.deviceId,
                authResponse.deviceName,
                address,
                connectionDetails.addresses,
                certificate,
                verificationCode,
                connectionDetails.port
            )

            val connection = DeviceConnection(connectedDevice.deviceId, sslSocket, readChannel, writeChannel)
            setConnection(connectedDevice.deviceId, connection)

            deviceManager.addOrUpdateDiscoveredDevice(connectedDevice)
            startListeningForDevice(connection)
        } catch (e: Exception) {
            Log.e(TAG, "Error in connectTo", e)
        }
    }

    @SuppressLint("MissingPermission")
    fun sendDeviceInfo(device: PairedDevice) {
        try {
            // The desktop keeps the one it got on the local network.
            val wallpaperId = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.N) {
                WallpaperManager.getInstance(applicationContext).getWallpaperId(WallpaperManager.FLAG_SYSTEM)
            } else {
                0
            }
            val wallpaper = if (isOnRelay(device.deviceId) || sentWallpapers[device.deviceId] == wallpaperId) null else try {
                val wallpaperManager = WallpaperManager.getInstance(applicationContext)
                wallpaperManager.drawable?.let { drawable ->
                    drawableToBase64Compressed(drawable)
                }
            } catch (e: SecurityException) {
                Log.w(TAG, "Unable to access wallpaper", e)
                null
            }

            val localPhoneNumbers = try {
                TelephonyHelper.getAllPhoneNumbers(this).map { it.toDto() }
            } catch (e: Exception) {
                Log.e(TAG, "Failed to get local phone numbers", e)
                emptyList()
            }

            val deviceInfo = DeviceInfo(deviceManager.localDevice.deviceName, wallpaper, localPhoneNumbers)
            if (sendMessage(device.deviceId, deviceInfo) && wallpaper != null) sentWallpapers[device.deviceId] = wallpaperId
            Log.d(TAG, "DeviceInfo sent to ${device.deviceId}")
        } catch (e: Exception) {
            Log.e(TAG, "Failed to send DeviceInfo to ${device.deviceId}", e)
        }
    }

    suspend fun disconnect(deviceId: String) {
        deviceManager.getPairedDevice(deviceId)?.let {
            if (it.connectionState.isConnected) {
                sendMessage(it.deviceId, Disconnect)
            }
            disconnectDevice(it, true)
        }
    }

    suspend fun disconnectDevice(device: PairedDevice, forcedDisconnect: Boolean = false) {
        Log.i(TAG, "Disconnected ${device.deviceName}")

        deviceManager.addOrUpdatePairedDevice(device.copy(connectionState = ConnectionState.Disconnected(forcedDisconnect)))
        removeConnection(device.deviceId)
        featureManager.onDisconnect(device.deviceId)
        relayWake.trySend(Unit)
    }

    private suspend fun disconnectDevice(device: DiscoveredDevice) {
        Log.i(TAG, "Disconnected ${device.deviceName}")
        deviceManager.removeDiscoveredDevice(device.deviceId)
        removeConnection(device.deviceId)
    }

    suspend fun handlePairMessage(device: DiscoveredDevice, message: PairMessage) {
        if (message.pair) {
            // Check if this is a response to our pairing request
            if (device.isPairing) {
                val pairedDevice = PairedDevice(
                    deviceId = device.deviceId,
                    deviceName = device.deviceName,
                    avatar = null,
                    lastConnected = System.currentTimeMillis(),
                    addresses = device.addresses.map { AddressEntry(it) },
                    address = device.address,
                    connectionState = ConnectionState.Connected,
                    certificate = device.certificate.encoded,
                    port = device.port,
                )

                deviceManager.removeDiscoveredDevice(device.deviceId)
                deviceManager.addOrUpdatePairedDevice(pairedDevice)
                Log.d(TAG, "Created PairedDevice ${device.deviceId} after pairing approval")

                finalizeConnection(pairedDevice, true)
            } else {
                // Remote device is requesting to pair with us
                val pendingApproval = PendingDeviceApproval(
                    device.deviceId,
                    device.deviceName,
                    device.verificationCode
                )
                emitPendingApproval(pendingApproval)
                showPairingVerificationNotification(pendingApproval)
            }
        } else {
            // Pairing rejected
            if (device.isPairing) {
                // They rejected our pairing request - update isPairing to false
                val updatedDevice = device.copy(isPairing = false)
                deviceManager.addOrUpdateDiscoveredDevice(updatedDevice)
                Log.d(TAG, "Pairing rejected by ${device.deviceId}")
            }
        }
    }

    suspend fun handleDeviceInfo(deviceInfo: DeviceInfo, device: PairedDevice) {
        val current = deviceManager.getPairedDevice(device.deviceId) ?: return
        val updatedDevice = current.copy(
            deviceName = deviceInfo.deviceName,
            avatar = deviceInfo.avatar
        )
        deviceManager.addOrUpdatePairedDevice(updatedDevice)
        Log.d(TAG, "DeviceInfo updated for ${device.deviceId}")
    }

    fun broadcastMessage(message: SocketMessage) {
        deviceManager.pairedDevices.value.forEach { device ->
            if (device.connectionState.isConnected) {
                sendMessage(device.deviceId, message)
            }
        }
    }

    /**
     * Starts listening for messages from a device connection.
     */
    private fun startListeningForDevice(connection: DeviceConnection) {
        // On a fast network many messages arrive together, and the last volume or song must also be the last one handled.
        val inOrder = Dispatchers.IO.limitedParallelism(1)
        connection.startListening(
            getDevice = { deviceManager.getDevice(it) },
            onMessage = { device, message ->
                if (!connection.isRelay && message !is BatteryState) wifiBoost.keepAwake()
                scope.launch(inOrder) { handleMessage(device, message) }
            },
            onClose = { closed ->
                scope.launch {
                    val id = closed.deviceId
                    if (connections[id] === closed) {
                        when (val device = deviceManager.getDevice(id)) {
                            is PairedDevice -> disconnectDevice(device)
                            is DiscoveredDevice -> disconnectDevice(device)
                        }
                    }
                }
            }
        )
    }

    suspend fun finalizeConnection(
        device: PairedDevice,
        isNewDevice: Boolean,
    ) {
        // Notifications and controls don't wait for the wallpaper.
        scope.launch { sendDeviceInfo(device) }
        deviceControlHandler.sendDeviceStatus(device.deviceId)

        if (isNewDevice) {
            appListHandler.sendInstalledApps(device.deviceId)
            sendContacts(device)
        }

        if (connections[device.deviceId]?.isRelay != true)
            networkDiscovery.saveCurrentNetworkAsTrusted()

        featureManager.onConnect(device.deviceId)
        clipboardFeature.resendImage(device.deviceId)
    }

    private suspend fun sendAuthMessage(writeChannel: ByteWriteChannel) {
        val localDevice = deviceManager.localDevice
        val authenticationMessage = Authentication(
            localDevice.deviceId,
            localDevice.deviceName,
            SslHelper.publicKeyString,
            localDevice.model
        )
        val jsonMessage = MessageSerializer.serialize(authenticationMessage)
        writeChannel.writeStringUtf8("$jsonMessage\n")
        writeChannel.flush()
    }

    private fun sendContacts(device: PairedDevice) {
        try {
            if (!isContactsPermissionGranted(this)) return

            for (contact in ContactsHelper().getAllContacts(this)) {
                if (!sendMessage(device.deviceId, contact)) {
                    Log.d(TAG, "Stopping contact sync for ${device.deviceId}; connection gone")
                    return
                }
            }
        } catch (e: Exception) {
            Log.e(TAG, "Error sending contacts", e)
        }
    }

    private val screenOnReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            networkDiscovery.broadcastDevice()
        }
    }

    private val wifiStateReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            networkDiscovery.broadcastDevice()
        }
    }

    suspend fun approveDeviceConnection(deviceId: String) {
        clearPendingApproval(deviceId)
        cancelPairingVerificationNotification(deviceId)

        val discoveredDevice = deviceManager.getDiscoveredDevice(deviceId) ?: return

        val pairedDevice = PairedDevice(
            deviceId = discoveredDevice.deviceId,
            deviceName = discoveredDevice.deviceName,
            avatar = null,
            lastConnected = System.currentTimeMillis(),
            addresses = discoveredDevice.addresses.map { AddressEntry(it) },
            connectionState = ConnectionState.Connected,
            port = discoveredDevice.port,
            address = discoveredDevice.address,
            certificate = discoveredDevice.certificate.encoded
        )

        // Send pairing message before removing DiscoveredDevice
        sendMessage(deviceId, PairMessage(true))

        deviceManager.removeDiscoveredDevice(deviceId)
        deviceManager.addOrUpdatePairedDevice(pairedDevice)
        Log.d(TAG, "Approved $deviceId")

        finalizeConnection(pairedDevice, true)
    }

    suspend fun rejectDeviceConnection(deviceId: String) {
        val remoteDevice = deviceManager.getDiscoveredDevice(deviceId)

        if (remoteDevice != null) {
            // Send rejection message
            sendMessage(deviceId, PairMessage(pair = false))
        }

        // Clear pending approval and cancel notification
        clearPendingApproval(deviceId)
        cancelPairingVerificationNotification(deviceId)

        Log.d(TAG, "Rejected pairing request from device $deviceId")
    }

    // Connection management methods
    private suspend fun setConnection(deviceId: String, connection: DeviceConnection) {
        val previous = connections.put(deviceId, connection)
        previous?.close()
        if (previous?.isRelay == true && !connection.isRelay) featureManager.onLocalNetwork(deviceId)
    }

    private suspend fun removeConnection(deviceId: String) {
        connections.remove(deviceId)?.close()
    }

    fun sendMessage(deviceId: String, message: SocketMessage): Boolean {
        val connection = connections[deviceId] ?: return false
        if (!connection.isRelay && message !is BatteryState) wifiBoost.keepAwake()
        return connection.sendMessage(message)
    }

    override fun onDestroy() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.N) {
            getSystemService(ConnectivityManager::class.java).unregisterNetworkCallback(networkCallback)
        }
        scope.cancel()
        wifiBoost.release()
        mobileRelay.close()
        serverAcceptJob?.cancel()
        try {
            tcpServerSocket?.close()
        } catch (e: Exception) {
            Log.e(TAG, "Error closing TCP server", e)
        }

        // Clean disconnect all peers
        runBlocking {
            deviceManager.pairedDevices.value.forEach { device ->
                if (device.connectionState.isConnected) {
                    sendMessage(device.deviceId, Disconnect)
                    disconnectDevice(device, true)
                }
            }
        }

        unregisterReceiver(screenOnReceiver)
        unregisterReceiver(wifiStateReceiver)
        deviceControlHandler.stop()
        playSoundFeature.stop()
        networkDiscovery.unregister()

        remotePlaybackFeature.release()
        smsFeature.stop()

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.N) {
            stopForeground(STOP_FOREGROUND_REMOVE)
        } else {
            @Suppress("DEPRECATION")
            stopForeground(true)
        }
        super.onDestroy()
    }

    companion object {
        enum class Actions {
            CONNECT,
            APPROVE_DEVICE,
            REJECT_DEVICE,
            DISCONNECT,
            CANCEL_TRANSFER,
            SEND_CLIPBOARD,
            SEND_FILES
        }

        private const val MIN_RELAY_RETRY_MS = 3_000L
        private const val MAX_RELAY_RETRY_MS = 60_000L
        private const val BLUETOOTH_DELAY_MS = 1_500L
        private const val PRIORITY_CHECK_MS = 5_000L
        val PORT_RANGE = 5150..5169
        const val TAG = "NetworkService"
        const val DEVICE_ID_EXTRA = "device_id"
        const val EXTRA_CONNECTION_DETAILS = "extra_connection_details"
    }
}
