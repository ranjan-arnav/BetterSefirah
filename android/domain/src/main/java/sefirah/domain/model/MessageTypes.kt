package sefirah.domain.model

enum class NotificationInfoType {
    Active,
    New,
    Removed,
    Invoke
}

enum class MessageListKind {
    Open,
    History,
    New,
}

enum class PlaybackInfoType {
    PlaybackInfo,
    PlaybackUpdate,
    TimelineUpdate,
    RemovedSession
}

enum class MediaActionType {
    Play,
    Pause,
    Next,
    Previous,
    Seek,
    Shuffle,
    Repeat,
    PlaybackRate,
    VolumeUpdate
}

enum class AudioActionType {
    DefaultDevice,
    VolumeUpdate,
    ToggleMute
}

enum class AudioInfoType {
    New,
    Removed,
    Active
}

enum class CallState {
    Ringing,
    InProgress,
    MissedCall,
    /** The call is over, and the user took or declined it. */
    Ended
}

enum class CallActionType {
    Answer,
    Decline,
    End,
    Mute,
    Unmute
}

enum class PhotoListStatus {
    Available,
    /** Switched off for this desktop. */
    Off,
    NoPermission
}

enum class PhotoVersion {
    Thumbnail,
    /** Large enough to fill a screen. */
    Preview,
    Original
}

enum class CallLogType {
    Incoming,
    Outgoing,
    Missed,
    Voicemail,
    Rejected,
    Blocked,
    AnsweredExternally,
    Unknown,
}