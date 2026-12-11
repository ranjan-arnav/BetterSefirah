package sefirah.network

import io.ktor.client.HttpClient
import io.ktor.client.engine.okhttp.OkHttp
import io.ktor.client.plugins.websocket.WebSockets
import io.ktor.client.plugins.websocket.webSocket
import io.ktor.client.request.header
import io.ktor.http.HttpHeaders
import io.ktor.websocket.Frame
import io.ktor.websocket.readText
import java.io.IOException
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLSocket

internal class MobileRelay : AutoCloseable {
    private val client = HttpClient(OkHttp) {
        followRedirects = false
        engine {
            config {
                followRedirects(false)
                followSslRedirects(false)
                // Often enough to notice a dead mobile connection, rarely enough to let the radio sleep.
                pingInterval(45, TimeUnit.SECONDS)
            }
        }
        install(WebSockets)
    }

    suspend fun open(
        endpoint: RelaySettings.Endpoint,
        certificate: ByteArray,
        authenticate: suspend (SSLSocket) -> Unit
    ) {
        require(certificate.isNotEmpty())
        client.webSocket(urlString = endpoint.url, request = {
            header(HttpHeaders.Authorization, "Bearer ${endpoint.token}")
        }) {
            // The PC may be off for hours, so stay connected until it arrives.
            val ready = incoming.receive()
            if (ready !is Frame.Text || ready.readText() != "ready")
                throw IOException("Relay peer is unavailable")

            runTunnel(
                certificate,
                receive = { (incoming.receiveCatching().getOrNull() as? Frame.Binary)?.data },
                stopReceiving = { incoming.cancel() },
                send = { send(Frame.Binary(true, it)) },
                authenticate = authenticate
            )
        }
    }

    override fun close() = client.close()
}
