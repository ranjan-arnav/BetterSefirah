package sefirah.communication.call

import android.service.notification.StatusBarNotification

/** The notifications that are showing, while the notification listener is connected. */
internal object ActiveNotifications {
    @Volatile
    var get: (() -> List<StatusBarNotification>)? = null

    fun contains(key: String): Boolean = get?.invoke()?.any { it.key == key } == true
}
