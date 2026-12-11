package sefirah.notification

import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.util.Log
import dagger.hilt.android.AndroidEntryPoint
import sefirah.communication.call.AppCallFeature
import sefirah.communication.call.CallStateFeature
import sefirah.communication.call.NotificationKeys
import sefirah.domain.interfaces.NotificationCallback
import javax.inject.Inject

@AndroidEntryPoint
class NotificationListener : NotificationListenerService() {
    @Inject lateinit var notificationCallback: NotificationCallback
    @Inject lateinit var appCallFeature: AppCallFeature
    @Inject lateinit var callStateFeature: CallStateFeature

    override fun onNotificationPosted(sbn: StatusBarNotification?) {
        sbn?.let { notification ->
            notificationCallback.onNotificationPosted(notification)
            onCallNotificationPosted(notification)
        }
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification?) {
        sbn?.let { notification ->
            notificationCallback.onNotificationRemoved(notification)
            appCallFeature.onNotificationRemoved(notification)
            callStateFeature.onNotificationRemoved(notification)
        }
    }

    private fun onCallNotificationPosted(notification: StatusBarNotification) {
        appCallFeature.onNotificationPosted(notification)
        callStateFeature.onNotificationPosted(notification)
    }

    override fun onListenerConnected() {
        super.onListenerConnected()
        Log.d("NotificationFeature", "Listener connected")
        NotificationKeys.active = { runCatching { activeNotifications.orEmpty().map { it.key } }.getOrDefault(emptyList()) }
        notificationCallback.onListenerConnected(this)
        // A call that was already going on.
        runCatching { activeNotifications.orEmpty().forEach(::onCallNotificationPosted) }
    }

    override fun onListenerDisconnected() {
        super.onListenerDisconnected()
        NotificationKeys.active = null
        notificationCallback.onListenerDisconnected()
    }
}

