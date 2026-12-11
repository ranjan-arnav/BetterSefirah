package sefirah.network

import android.Manifest
import android.annotation.SuppressLint
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothSocket
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.util.Log
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancelChildren
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.selects.select
import kotlinx.coroutines.supervisorScope
import java.io.InputStream
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import javax.net.ssl.SSLSocket

/**
 * Lets a PC that is paired with this phone in Bluetooth settings connect directly. This is an ordinary data channel,
 * separate from Bluetooth calling. The PC connects ahead of time and waits until the phone wants to use the link.
 */
class BluetoothLink internal constructor(private val context: Context, private val localDeviceId: () -> String) {

    private val links = ConcurrentHashMap<String, BluetoothSocket>()

    /**
     * Accepts PCs until cancelled.
     *
     * @param certificateOf the pinned certificate of a paired PC, or null to turn it away
     * @param awaitTurn returns once the link to that PC should be used
     */
    @SuppressLint("MissingPermission")
    internal suspend fun listen(
        certificateOf: suspend (String) -> ByteArray?,
        awaitTurn: suspend (String) -> Unit,
        authenticate: suspend (String, SSLSocket) -> Unit
    ): Unit = supervisorScope {
        val manager = context.getSystemService(Context.BLUETOOTH_SERVICE) as? BluetoothManager
        while (isActive) {
            val adapter = manager?.adapter
            if (adapter != null && isPermitted(context) && adapter.isEnabled) {
                try {
                    adapter.listenUsingRfcommWithServiceRecord("Sefirah", SERVICE_ID).use { server ->
                        val closeOnCancel = launch(start = CoroutineStart.UNDISPATCHED) {
                            try {
                                awaitCancellation()
                            } finally {
                                runCatching { server.close() }
                            }
                        }
                        try {
                            while (true) {
                                val socket = server.accept()
                                launch { serve(socket, certificateOf, awaitTurn, authenticate) }
                            }
                        } finally {
                            closeOnCancel.cancel()
                        }
                    }
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    // Such as Bluetooth being switched off.
                    Log.d(TAG, "Stopped listening (${e.javaClass.simpleName})")
                }
            }
            delay(RETRY_MS)
        }
    }

    private suspend fun serve(
        socket: BluetoothSocket,
        certificateOf: suspend (String) -> ByteArray?,
        awaitTurn: suspend (String) -> Unit,
        authenticate: suspend (String, SSLSocket) -> Unit
    ) {
        var deviceId: String? = null
        try {
            coroutineScope {
                // Blocking Bluetooth reads only end when the socket is closed.
                launch(start = CoroutineStart.UNDISPATCHED) {
                    try {
                        awaitCancellation()
                    } finally {
                        runCatching { socket.close() }
                    }
                }

                val input = socket.inputStream
                val output = socket.outputStream
                val helloTimeout = launch {
                    delay(HELLO_TIMEOUT_MS)
                    runCatching { socket.close() }
                }
                val hello = readLine(input).split(' ')
                helloTimeout.cancel()

                val certificate = if (hello.size == 3 && hello[0] == "SEFIRAH1" && hello[2] == localDeviceId()) {
                    certificateOf(hello[1])?.takeIf { it.isNotEmpty() }
                } else {
                    null
                }
                if (certificate != null) {
                    val id = hello[1]
                    deviceId = id
                    // A PC that connects again has given up on its earlier link.
                    links.put(id, socket)?.let { runCatching { it.close() } }
                    output.write("wait\n".toByteArray())
                    output.flush()

                    // Reading while waiting is what notices a PC that leaves. It sends nothing before "ready".
                    val received = Channel<ByteArray>(8)
                    val reader = launch {
                        try {
                            val buffer = ByteArray(16 * 1024)
                            while (true) {
                                val count = input.read(buffer)
                                if (count < 0) break
                                received.send(buffer.copyOf(count))
                            }
                        } catch (e: CancellationException) {
                            throw e
                        } catch (_: Exception) {
                        } finally {
                            received.close()
                        }
                    }

                    val turn = async { awaitTurn(id) }
                    val isWanted = select {
                        turn.onAwait { true }
                        reader.onJoin { false }
                    }
                    if (isWanted) {
                        output.write("ready\n".toByteArray())
                        output.flush()
                        runTunnel(
                            certificate,
                            receive = { received.receiveCatching().getOrNull() },
                            stopReceiving = { received.cancel() },
                            send = {
                                output.write(it)
                                output.flush()
                            },
                            authenticate = { authenticate(id, it) }
                        )
                    }
                }
                coroutineContext.cancelChildren()
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Log.d(TAG, "Bluetooth link ended (${e.javaClass.simpleName})")
        } finally {
            deviceId?.let { links.remove(it, socket) }
            runCatching { socket.close() }
        }
    }

    private fun readLine(input: InputStream): String {
        val line = StringBuilder()
        while (line.length < 256) {
            val next = input.read()
            if (next < 0 || next == '\n'.code) break
            line.append(next.toChar())
        }
        return line.toString()
    }

    companion object {
        private const val TAG = "BluetoothLink"
        private const val RETRY_MS = 5_000L
        private const val HELLO_TIMEOUT_MS = 10_000L

        /** Also in the Windows app's BluetoothLink.cs. */
        private val SERVICE_ID = UUID.fromString("5ef12a4b-7c1d-4e0a-9b52-3d8f6a1c7e90")

        fun isPermitted(context: Context): Boolean = Build.VERSION.SDK_INT < Build.VERSION_CODES.S ||
            context.checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED
    }
}
