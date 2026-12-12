package sefirah.domain.model

internal fun SocketMessage.allowedOnRelay(): Boolean = when (this) {
    is Authentication, Disconnect, is DeviceInfo, is BatteryState, is DndState,
    is NotificationInfo, is NotificationAction, is NotificationReply, ClearNotifications,
    is TextMessage, is ConversationInfo, is ConversationsRequest, is MessagesRequest,
    is MessageIndex, is MessageList, is RemoveConversation, is ContactInfo,
    is CallInfo, is CallAction, is DialResult, is CallLogInfo, is ConnectionPriority,
    is ActionList, is ActionInfo,
    is PlaybackInfo, is MediaAction, is AudioDeviceInfo, is AudioAction, is AudioStreamState,
    is RingerModeState, is BluetoothState, is PlaySound,
    is ClipboardInfo, ClipboardReceived,
    PhotoListRequest, is PhotoList, PhotosChanged, is PhotoRequest, is PhotoData,
    is ApplicationInfo, is ApplicationList, RequestApplicationList -> true
    else -> false
}
