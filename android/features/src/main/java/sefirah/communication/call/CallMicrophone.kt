package sefirah.communication.call

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.media.AudioManager
import android.os.Build
import androidx.core.content.ContextCompat
import androidx.core.content.getSystemService
import javax.inject.Inject
import javax.inject.Singleton

/** Mutes the phone's microphone during a call, and makes sure that it doesn't stay muted afterwards. */
@Singleton
class CallMicrophone @Inject constructor(private val context: Context) {
    private val audioManager = context.getSystemService<AudioManager>()
    private val users = mutableMapOf<Any, () -> Unit>()
    private var mutedHere = false

    private val receiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent?) = notifyUsers()
    }

    val isMuted: Boolean get() = audioManager?.isMicrophoneMute == true

    /** @param onChanged called when the microphone is muted or unmuted, also from the phone itself */
    @Synchronized
    fun callStarted(call: Any, onChanged: () -> Unit) {
        if (users.isEmpty() && Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            ContextCompat.registerReceiver(
                context, receiver, IntentFilter(AudioManager.ACTION_MICROPHONE_MUTE_CHANGED), ContextCompat.RECEIVER_NOT_EXPORTED
            )
        }
        users[call] = onChanged
    }

    @Synchronized
    fun callEnded(call: Any) {
        if (users.remove(call) == null || users.isNotEmpty()) return

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) runCatching { context.unregisterReceiver(receiver) }
        if (mutedHere) {
            mutedHere = false
            audioManager?.isMicrophoneMute = false
        }
    }

    fun setMuted(muted: Boolean) {
        synchronized(this) {
            if (users.isEmpty()) return
            mutedHere = muted
            audioManager?.isMicrophoneMute = muted
        }
        // Also reports that it didn't work, as the desktop shows what is really set.
        notifyUsers()
    }

    private fun notifyUsers() = synchronized(this) { users.values.toList() }.forEach { it() }
}
