package sefirah.notification

import android.content.ComponentName
import android.os.Build
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.util.Log
import dagger.hilt.android.AndroidEntryPoint
import sefirah.communication.call.ActiveNotifications
import sefirah.communication.call.AppCallFeature
import sefirah.communication.call.CallStateFeature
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
        ActiveNotifications.get = { runCatching { activeNotifications.orEmpty().toList() }.getOrDefault(emptyList()) }
        notificationCallback.onListenerConnected(this)
        // A call that was already going on.
        runCatching { activeNotifications.orEmpty().forEach(::onCallNotificationPosted) }
    }

    override fun onListenerDisconnected() {
        super.onListenerDisconnected()
        ActiveNotifications.get = null
        notificationCallback.onListenerDisconnected()
        // Android drops the listener at times, such as after an update of the app, and doesn't always bring it back.
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.N) {
            runCatching { requestRebind(ComponentName(this, NotificationListener::class.java)) }
        }
    }
}

