package sefirah.communication.call

import android.app.Notification
import android.content.Context
import android.telecom.TelecomManager
import androidx.core.content.getSystemService

private val SYSTEM_CALL_PACKAGES = setOf("com.android.server.telecom", "com.android.phone", "com.android.incallui")

/** Whether the notifications of [packageName] are about the phone's own calls, as opposed to the ones of apps. */
internal fun isDialer(context: Context, packageName: String): Boolean =
    packageName in SYSTEM_CALL_PACKAGES || packageName == context.getSystemService<TelecomManager>()?.defaultDialerPackage

private val DIALING = Regex("dialing|dialling|calling|ringing|connecting|contacting|डायल|घंटी|कनेक्ट", RegexOption.IGNORE_CASE)

/**
 * Whether the other end has yet to answer a call that the user makes. Android doesn't tell, but the notification of the
 * call does. Null when this one leaves it open.
 */
internal val Notification.isDialing: Boolean?
    get() = when {
        // Counts the duration, which starts with the answer.
        extras.getBoolean(Notification.EXTRA_SHOW_CHRONOMETER) -> false
        listOf(Notification.EXTRA_TEXT, Notification.EXTRA_SUB_TEXT, Notification.EXTRA_BIG_TEXT)
            .any { key -> extras.getCharSequence(key)?.let(DIALING::containsMatchIn) == true } -> true
        else -> null
    }
