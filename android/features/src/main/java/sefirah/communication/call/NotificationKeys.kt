package sefirah.communication.call

/** The keys of the notifications that are showing, while the notification listener is connected. */
internal object NotificationKeys {
    @Volatile
    var active: (() -> List<String>)? = null
}
