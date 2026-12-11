package sefirah.network

import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import sefirah.network.util.SslHelper
import java.net.InetAddress
import java.net.Socket
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket

/**
 * Carries the app's own encrypted connection over something other than a local network socket.
 * Each side sees a loopback connection, so encryption and authentication work as usual.
 *
 * @param receive the next piece from the PC, or null at the end
 * @param stopReceiving makes [receive] return null
 */
internal suspend fun runTunnel(
    certificate: ByteArray,
    receive: suspend () -> ByteArray?,
    stopReceiving: () -> Unit,
    send: suspend (ByteArray) -> Unit,
    authenticate: suspend (SSLSocket) -> Unit
) {
    val loopback = InetAddress.getByName("127.0.0.1")
    val listener = SslHelper.sslContext(certificate).serverSocketFactory
        .createServerSocket(0, 1, loopback) as SSLServerSocket
    listener.needClientAuth = true
    listener.soTimeout = 5_000
    listener.use {
        Socket(loopback, listener.localPort).use { bridge ->
            val peer = listener.accept() as SSLSocket
            listener.close()
            bridge.tcpNoDelay = true
            peer.tcpNoDelay = true
            peer.use {
                coroutineScope {
                    val closeOnCancel = launch(start = CoroutineStart.UNDISPATCHED) {
                        try {
                            awaitCancellation()
                        } finally {
                            runCatching { bridge.close() }
                            runCatching { peer.close() }
                        }
                    }
                    val tls = launch { authenticate(peer) }
                    val upload = launch {
                        try {
                            val input = bridge.getInputStream()
                            val buffer = ByteArray(16 * 1024)
                            while (true) {
                                val count = input.read(buffer)
                                if (count < 0) break
                                send(buffer.copyOf(count))
                            }
                        } finally {
                            stopReceiving()
                        }
                    }
                    try {
                        val output = bridge.getOutputStream()
                        while (true) output.write(receive() ?: break)
                    } finally {
                        closeOnCancel.cancel()
                        upload.cancel()
                        tls.cancel()
                    }
                }
            }
        }
    }
}
