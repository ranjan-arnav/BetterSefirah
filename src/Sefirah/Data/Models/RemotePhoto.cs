namespace Sefirah.Data.Models;

/// <summary>A photo on the phone. Its picture is loaded when it is needed.</summary>
public sealed partial class RemotePhoto(PhotoInfo info) : ObservableObject
{
    public PhotoInfo Info { get; } = info;

    /// <summary>Changes when the photo is edited, so that an old picture is never shown for it.</summary>
    public string Key => $"{Info.Id}_{Info.Modified}";

    public DateTimeOffset Taken => DateTimeOffset.FromUnixTimeSeconds(Info.Added).ToLocalTime();

    public string TakenText => Taken.ToString("g");

    [ObservableProperty]
    public partial ImageSource? Thumbnail { get; set; }
}
