using System.Collections.Concurrent;
using System.Threading.Channels;
using Sefirah.Data.Models;
using Sefirah.Utils;

namespace Sefirah.Features;

public class PhotosFeature(IGeneralSettingsService generalSettingsService, ILogger logger) : IPhotosFeature
{
    // Small parts let calls and notifications through in between on a slow connection.
    private const int LocalPartLength = 512 * 1024;
    private const int DistantPartLength = 96 * 1024;
    private const int BluetoothPartLength = 32 * 1024;
    private const int PartsAtOnce = 3;

    // Long enough together for the connection to change between Wi-Fi, Bluetooth and the relay.
    private static readonly TimeSpan PartTimeout = TimeSpan.FromSeconds(10);
    private const int MaxRetries = 6;

    private readonly ConcurrentDictionary<(string DeviceId, long Id, PhotoVersion Version), Channel<PhotoData>> downloads = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> smallDownloads = new();

    public event EventHandler<(PairedDevice Device, PhotoList List)>? ListReceived;
    public event EventHandler<PairedDevice>? PhotosChanged;

    public Task InitializeAsync() => Task.CompletedTask;

    public void RequestList(PairedDevice device) => device.SendMessage(new PhotoListRequest());

    public void HandleList(PairedDevice device, PhotoList list)
    {
        if (list.Status is PhotoListStatus.Available)
            RemoveOldThumbnails(device, list);
        ListReceived?.Invoke(this, (device, list));
    }

    public void HandleChanged(PairedDevice device) => PhotosChanged?.Invoke(this, device);

    public void HandleData(PairedDevice device, PhotoData data)
    {
        if (downloads.TryGetValue((device.Id, data.Id, data.Version), out var parts))
            parts.Writer.TryWrite(data);
    }

    public async Task<string> GetSmallAsync(PairedDevice device, RemotePhoto photo, PhotoVersion version, CancellationToken cancellationToken)
    {
        // Thumbnails stay for as long as the photo is in the list. Temporary files go after a day.
        var path = version is PhotoVersion.Thumbnail
            ? Path.Combine(LocalAppPaths.GetDevicePhotosFolder(device.Id), $"{photo.Key}.jpg")
            : Path.Combine(LocalAppPaths.GetPhotosFolder(), $"{device.Id}_{photo.Key}.jpg");
        if (File.Exists(path)) return path;

        // Shared, so it isn't cancelled along with the first one who asks.
        var download = smallDownloads.GetOrAdd(path, _ => new Lazy<Task<string>>(() => DownloadSmallAsync(device, photo, version, path)));
        return await download.Value.WaitAsync(cancellationToken);
    }

    private async Task<string> DownloadSmallAsync(PairedDevice device, RemotePhoto photo, PhotoVersion version, string path)
    {
        try
        {
            await DownloadAsync(device, photo, version, path, null, CancellationToken.None);
            return path;
        }
        finally
        {
            smallDownloads.TryRemove(path, out _);
        }
    }

    public async Task<string> SaveOriginalAsync(PairedDevice device, RemotePhoto photo, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var folder = generalSettingsService.ReceivedFilesPath;
        Directory.CreateDirectory(folder);
        var path = GetUnusedPath(folder, photo.Info.Name);
        await DownloadAsync(device, photo, PhotoVersion.Original, path, progress, cancellationToken);

        try
        {
            File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeSeconds(photo.Info.Modified).UtcDateTime);
        }
        catch (Exception ex)
        {
            logger.Debug("Could not set the date of a saved photo", ex);
        }
        return path;
    }

    /// <summary>The phone chooses the name, so it must not lead outside the folder.</summary>
    internal static string GetUnusedPath(string folder, string name)
    {
        name = string.Join("_", Path.GetFileName(name.Replace('\\', '/')).Split(Path.GetInvalidFileNameChars())).Trim(' ', '.');
        if (name.Length == 0) name = "photo.jpg";

        var path = Path.Combine(folder, name);
        for (var i = 1; File.Exists(path); i++)
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        return path;
    }

    private async Task DownloadAsync(PairedDevice device, RemotePhoto photo, PhotoVersion version, string path, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var key = (device.Id, photo.Info.Id, version);
        var parts = Channel.CreateUnbounded<PhotoData>();
        if (!downloads.TryAdd(key, parts))
            throw new InvalidOperationException("This photo is already being downloaded.");

        var unfinished = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var file = new FileStream(unfinished, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await ReceiveAsync(device, photo.Info.Id, version, parts.Reader, file, progress, cancellationToken);
            File.Move(unfinished, path, overwrite: version is not PhotoVersion.Original);
        }
        finally
        {
            downloads.TryRemove(key, out _);
            File.Delete(unfinished);
        }
    }

    private static async Task ReceiveAsync(PairedDevice device, long id, PhotoVersion version, ChannelReader<PhotoData> parts, FileStream file, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        long? total = null;
        long next = 0, received = 0;
        var retries = 0;
        var pending = new Dictionary<long, int>();

        while (total is null || received < total)
        {
            // The first part tells how many there are.
            while (pending.Count < (total is null ? 1 : PartsAtOnce) && next < (total ?? 1))
            {
                var length = device.IsOnBluetooth ? BluetoothPartLength : device.IsOnRelay ? DistantPartLength : LocalPartLength;
                pending[next] = length;
                Request(next, length);
                next += length;
            }

            try
            {
                // Waiting takes nothing out, so a wait that was given up can't swallow the answer to the next request.
                await parts.WaitToReadAsync(cancellationToken).AsTask().WaitAsync(PartTimeout, cancellationToken);
            }
            catch (TimeoutException) when (++retries <= MaxRetries)
            {
                // Lost, such as when the connection changed.
                foreach (var (offset, length) in pending) Request(offset, length);
                continue;
            }

            if (!parts.TryRead(out var part)) continue;

            if (part.Total <= 0)
                throw new FileNotFoundException("The phone can't read this photo any more.");
            if (!pending.Remove(part.Offset, out var requested)) continue;

            var data = Convert.FromBase64String(part.Data);
            if ((total is not null && part.Total != total) || data.Length != Math.Min(requested, part.Total - part.Offset))
                throw new InvalidDataException("The photo changed while it was being sent.");

            total = part.Total;
            retries = 0;
            file.Position = part.Offset;
            await file.WriteAsync(data, cancellationToken);
            received += data.Length;
            progress?.Report((double)received / part.Total);
        }

        void Request(long offset, int length) =>
            device.SendMessage(new PhotoRequest { Id = id, Version = version, Offset = offset, Length = length });
    }

    private void RemoveOldThumbnails(PairedDevice device, PhotoList list)
    {
        try
        {
            var current = list.Photos.Select(photo => $"{new RemotePhoto(photo).Key}.jpg").ToHashSet();
            foreach (var file in Directory.EnumerateFiles(LocalAppPaths.GetDevicePhotosFolder(device.Id)))
            {
                // Unfinished ones belong to a download, unless they are left over from a crash.
                if (file.EndsWith(".tmp") ? File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1) : !current.Contains(Path.GetFileName(file)))
                    File.Delete(file);
            }
        }
        catch (Exception ex)
        {
            logger.Warn("Could not remove old photo thumbnails", ex);
        }
    }
}
