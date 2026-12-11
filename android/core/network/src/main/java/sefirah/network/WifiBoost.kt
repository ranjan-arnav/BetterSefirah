package sefirah.network

import android.content.Context
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.util.Log
import androidx.core.content.getSystemService

/**
 * Between messages, a phone lets its Wi-Fi sleep for up to a few hundred milliseconds at a time, which is felt with
 * every tap. This keeps it awake while something is going on, and for a moment after. Android only allows it while the
 * screen is on.
 */
internal class WifiBoost(context: Context) {
    private val handler = Handler(Looper.getMainLooper())
    private val lock = context.applicationContext.getSystemService<WifiManager>()?.createWifiLock(
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) WifiManager.WIFI_MODE_FULL_LOW_LATENCY
        else @Suppress("DEPRECATION") WifiManager.WIFI_MODE_FULL_HIGH_PERF,
        "sefirah:active"
    )?.apply { setReferenceCounted(false) }

    private val releaseLater = Runnable { release() }

    fun keepAwake() {
        try {
            if (lock?.isHeld == false) lock.acquire()
        } catch (e: Exception) {
            Log.w("WifiBoost", "Could not keep Wi-Fi awake", e)
        }
        handler.removeCallbacks(releaseLater)
        handler.postDelayed(releaseLater, ACTIVE_MS)
    }

    fun release() {
        handler.removeCallbacks(releaseLater)
        runCatching { if (lock?.isHeld == true) lock.release() }
    }

    private companion object {
        const val ACTIVE_MS = 6_000L
    }
}
