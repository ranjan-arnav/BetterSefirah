namespace Sefirah.Data.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PlaybackInfoType
{
    PlaybackInfo,
    PlaybackUpdate,
    TimelineUpdate,
    RemovedSession
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MediaActionType
{
    Play,
    Pause,
    Stop,
    Next,
    Previous,
    Seek,
    Shuffle,
    Repeat,
    PlaybackRate,
    VolumeUpdate
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AudioActionType
{
    DefaultDevice,
    VolumeUpdate,
    ToggleMute
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AudioInfoType
{
    New,
    Removed,
    Active
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PowerKind
{
    Lock,
    LogOff,
    Sleep,
    Hibernate,
    Restart,
    Shutdown,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NotificationInfoType
{
    Active,
    Removed,
    New,
    Invoke
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MessageListKind
{
    Open,
    History,
    New,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CallState
{
    Ringing,
    InProgress,
    MissedCall,
    /// <summary>The call is over, and the user took or declined it.</summary>
    Ended
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CallActionType
{
    Answer,
    Decline,
    End,
    Mute,
    Unmute,
    /// <summary>Calls a number. The phone replies with a <see cref="DialResult"/>.</summary>
    Dial
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DialStatus
{
    Started,
    /// <summary>Calls are turned off for this PC, or the phone app may not make them.</summary>
    NotAllowed,
    Failed
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PhotoListStatus
{
    Available,
    /// <summary>Switched off on the phone.</summary>
    Off,
    NoPermission
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PhotoVersion
{
    Thumbnail,
    /// <summary>Large enough to fill a screen.</summary>
    Preview,
    Original
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CallLogType
{
    Incoming,
    Outgoing,
    Missed,
    Voicemail,
    Rejected,
    Blocked,
    AnsweredExternally,
    Unknown,
}

/// <summary>
/// Android AudioManager stream type constants.
/// </summary>
public enum AudioStreamType
{
    VoiceCall = 0,
    Ring = 2,
    Media = 3,
    Alarm = 4,
    Notification = 5
}
