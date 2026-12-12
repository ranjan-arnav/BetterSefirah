package sefirah.network

import android.content.Context
import java.net.URI

object RelaySettings {
    private val tokenPattern = Regex("[A-Za-z0-9_-]{43}")

    internal data class Endpoint(val url: String, val token: String)

    internal fun parse(code: String): Endpoint? {
        val uri = runCatching { URI(code.trim()) }.getOrNull() ?: return null
        val token = uri.rawFragment ?: return null
        if (!"wss".equals(uri.scheme, ignoreCase = true) || uri.host == null ||
            uri.rawUserInfo != null || uri.rawQuery != null ||
            uri.rawPath !in listOf("/sefirah", "/sefirah/") || !tokenPattern.matches(token) ||
            uri.port !in -1..65535 || uri.port == 0
        ) return null

        return Endpoint(URI("wss", null, uri.host, uri.port, "/sefirah/phone", null, null).toASCIIString(), token)
    }

    fun isValid(code: String): Boolean = parse(code) != null

    internal fun load(context: Context, deviceId: String): String =
        context.getSharedPreferences("mobile_data_relay", Context.MODE_PRIVATE)
            .getString(deviceId, "").orEmpty()

    fun isEnabled(context: Context, deviceId: String): Boolean = load(context, deviceId).isNotEmpty()

    /** As the desktop wants it: the relay before Bluetooth. */
    fun prefersRelay(context: Context, deviceId: String): Boolean =
        context.getSharedPreferences("mobile_data_relay", Context.MODE_PRIVATE).getBoolean("$PREFER_RELAY$deviceId", false)

    fun savePrefersRelay(context: Context, deviceId: String, preferRelay: Boolean) {
        context.getSharedPreferences("mobile_data_relay", Context.MODE_PRIVATE).edit()
            .putBoolean("$PREFER_RELAY$deviceId", preferRelay).apply()
    }

    private const val PREFER_RELAY = "prefer_relay:"

    fun save(context: Context, deviceId: String, code: String) {
        require(code.isEmpty() || isValid(code))
        val editor = context.getSharedPreferences("mobile_data_relay", Context.MODE_PRIVATE).edit()
        if (code.isEmpty()) editor.remove(deviceId) else editor.putString(deviceId, code.trim())
        editor.apply()
    }
}
