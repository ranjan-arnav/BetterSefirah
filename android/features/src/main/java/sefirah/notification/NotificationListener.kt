package sefirah.notification

import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.util.Log
import dagger.hilt.android.AndroidEntryPoint
import sefirah.communication.call.AppCallFeature
import sefirah.communication.call.NotificationKeys
import sefirah.domain.interfaces.NotificationCallback
import javax.inject.Inject

@AndroidEntryPoint
class NotificationListener : NotificationListenerService() {
    @Inject lateinit var notificationCallback: NotificationCallback
    @Inject lateinit var appCallFeature: AppCallFeature

    override fun onNotificationPosted(sbn: StatusBarNotification?) {
        sbn?.let { notification ->
            notificationCallback.onNotificationPosted(notification)
            appCallFeature.onNotificationPosted(notification)
        }
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification?) {
        sbn?.let { notification ->
            notificationCallback.onNotificationRemoved(notification)
            appCallFeature.onNotificationRemoved(notification)
        }
    }

    override fun onListenerConnected() {
        super.onListenerConnected()
        Log.d("NotificationFeature", "Listener connected")
        NotificationKeys.active = { runCatching { activeNotifications.orEmpty().map { it.key } }.getOrDefault(emptyList()) }
        notificationCallback.onListenerConnected(this)
        // A call that was already ringing.
        runCatching { activeNotifications.orEmpty().forEach(appCallFeature::onNotificationPosted) }
    }

    override fun onListenerDisconnected() {
        super.onListenerDisconnected()
        NotificationKeys.active = null
        notificationCallback.onListenerDisconnected()
    }
}

