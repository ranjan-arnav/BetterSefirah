using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using CommunityToolkit.WinUI;
using Sefirah.Data.Models;
using Sefirah.Helpers;
using Sefirah.Utils;
#if WINDOWS
using Sefirah.Platforms.Windows.Helpers;
#endif
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.System;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;

namespace Sefirah.Features;

public class ClipboardFeature(
    ILogger logger,
    ISessionManager sessionManager,
    IPlatformNotificationHandler platformNotificationHandler,
    IDeviceManager deviceManager,
    IFileTransferService fileTransferService) : IClipboardFeature
{
    private readonly DispatcherQueue dispatcher = App.MainWindow.DispatcherQueue;
    private bool isMonitoring = false;
    private const int DirectTransferThreshold = 2 * 1024 * 1024; // 2MB threshold

    // A screenshot tool may announce the same picture several times while it adds formats.
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RepeatTime = TimeSpan.FromSeconds(4);
    private const int MaxReadAttempts = 8;
    private int changeCount;
    private (string Hash, long SentAt) lastImage;

    /// <summary>Images a device hasn't confirmed yet. They are sent again when its connection changes on the way.</summary>
    private readonly ConcurrentDictionary<string, (byte[] Image, string MimeType, long SentAt)> unconfirmedImages = new();
    private static readonly TimeSpan ResendTime = TimeSpan.FromMinutes(1);

    private static readonly Dictionary<string, string> SupportedImageFileTypes = new()
    {
        ["jpeg"] = "image/jpeg",
        ["jpg"] = "image/jpeg",
        ["png"] = "image/png",
        ["gif"] = "image/gif",
        ["bmp"] = "image/bmp",
        ["webp"] = "image/webp",
        ["tiff"] = "image/tiff",
        ["tif"] = "image/tiff",
        ["heic"] = "image/heic",
        ["heif"] = "image/heic",
        [".apng"] = "image/apng"
    };
    
    private bool isInternalUpdate; // To track if the clipboard change came from the remote device

    public Task InitializeAsync()
    {
        sessionManager.ConnectionStatusChanged += OnConnectionStatusChanged;
        return Task.CompletedTask;
    }

    private void OnConnectionStatusChanged(object? sender, PairedDevice device)
    {
        if (device.IsConnected && unconfirmedImages.TryRemove(device.Id, out var image) &&
            Environment.TickCount64 - image.SentAt < ResendTime.TotalMilliseconds)
            _ = ResendAsync(device, image.Image, image.MimeType);

        var devicesWithClipboardSync = deviceManager.PairedDevices
            .Where(device => device.IsConnected && device.DeviceSettings.ClipboardSend);

        dispatcher.EnqueueAsync(() =>
        {
            try
            {
                if (!devicesWithClipboardSync.Any() && isMonitoring)
                {
                    Clipboard.ContentChanged -= OnClipboardContentChanged;
                    logger.Info("Clipboard monitoring stopped");
                    isMonitoring = false;
                }
                else if (devicesWithClipboardSync.Any() && !isMonitoring)
                {
                    Clipboard.ContentChanged += OnClipboardContentChanged;
                    logger.Info("Clipboard monitoring started");
                    isMonitoring = true;
                }
            }
            catch (Exception ex)
            {
                logger.Error("Failed to start clipboard monitoring", ex);
            }
        });
    }

    private async void OnClipboardContentChanged(object? sender, object? e)
    {
        if (isInternalUpdate) return;

        var change = Interlocked.Increment(ref changeCount);
        await Task.Delay(SettleTime);
        if (change != changeCount) return;

        await dispatcher.EnqueueAsync(async () =>
        {
            try
            {
                // Check if any connected devices have clipboard send enabled
                var devicesWithClipboardSync = deviceManager.PairedDevices
                    .Where(device => device.IsConnected && device.DeviceSettings.ClipboardSend)
                    .ToList();

                if (devicesWithClipboardSync.Count == 0) return;

                logger.Debug("Sending clipboard content");
                await SendClipboardContentAsync(devicesWithClipboardSync, change);
            }
            catch (Exception ex)
            {
                logger.Error("Error handling clipboard content", ex);
            }
        });
    }

    public async void SendToDevice(PairedDevice device)
    {
        if (!device.IsConnected) return;

        await dispatcher.EnqueueAsync(async () =>
        {
            try
            {
                await SendClipboardContentAsync([device], null);
            }
            catch (Exception ex)
            {
                logger.Error("Error sending clipboard content", ex);
            }
        });
    }

    /// <param name="change">The change of the clipboard this is for, or null if the user asked for it.</param>
    private async Task SendClipboardContentAsync(List<PairedDevice> devices, int? change)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await ReadAndSendAsync(devices, change is null);
                return;
            }
            catch (COMException ex) when (attempt < MaxReadAttempts)
            {
                // The app that copied is still writing, or another one has the clipboard open.
                logger.Debug($"The clipboard can't be read yet ({ex.HResult:X8})");
                await Task.Delay(100 * attempt);
                if (change is not null && change != changeCount) return;
            }
        }
    }

    private async Task ReadAndSendAsync(List<PairedDevice> devices, bool isRequested)
    {
        var dataPackageView = Clipboard.GetContent();
        if (dataPackageView.Contains(StandardDataFormats.Text))
        {
            await TryHandleTextContent(dataPackageView, devices);
            return;
        }

        var devicesWithImageSync = devices
            .Where(d => d.DeviceSettings.ClipboardIncludeImages)
            .ToList();

        if (devicesWithImageSync.Count == 0) return;

        if (dataPackageView.Contains(StandardDataFormats.StorageItems))
        {
            var storageItems = await dataPackageView.GetStorageItemsAsync();
            var file = storageItems.OfType<StorageFile>().FirstOrDefault();
            if (file is IStorageFile)
            {
                var mimeType = file.ContentType;
                var fileExtension = file.FileType[1..];

                // Validate that this is a supported image type and get MIME type
                if (!SupportedImageFileTypes.TryGetValue(fileExtension, out var detectedMimeType))
                    return;

                // Content type from StorageFile can be unreliable
                if (string.IsNullOrEmpty(mimeType))
                    mimeType = detectedMimeType;

                logger.Info($"fileName: {file.Name}, fileExtension: {fileExtension}, Mime type: {mimeType}");

                // A file transfer needs its own connection, which only works on the local network.
                var isLarge = (long)(await file.GetBasicPropertiesAsync()).Size > DirectTransferThreshold;
                var inMessage = devicesWithImageSync.Where(d => !isLarge || d.IsOnRelay).ToList();
                if (inMessage.Count > 0)
                    await SendImageAsync(await ReadFileAsync(file), mimeType, inMessage, isRequested);
                foreach (var device in devicesWithImageSync.Except(inMessage))
                    _ = fileTransferService.Send([file], device, silent: true);
            }
            return;
        }

        if (dataPackageView.Contains(StandardDataFormats.Bitmap))
        {
            var bitmapRef = await dataPackageView.GetBitmapAsync();
            using var bitmap = await bitmapRef.OpenReadAsync();
            // All at once, as the clipboard can change again at any time. Working on the picture comes after that.
            await SendImageAsync(await ImageHelper.ReadStreamBytesAsync(bitmap), UnencodedImage, devicesWithImageSync, isRequested);
        }
    }

    private static async Task<byte[]> ReadFileAsync(StorageFile file)
    {
        using var stream = await file.OpenReadAsync();
        return await ImageHelper.ReadStreamBytesAsync(stream);
    }

    private async Task TryHandleTextContent(DataPackageView dataPackageView, List<PairedDevice> devices)
    {
        if (!dataPackageView.Contains(StandardDataFormats.Text)) return;

        string? text = await dataPackageView.GetTextAsync();
        if (string.IsNullOrEmpty(text)) return;

        // Convert Windows CRLF to Unix LF 
        text = text.Replace("\r\n", "\n");
        
        var message = new ClipboardInfo { Content = text, ClipboardType = "text/plain" };

        foreach (var device in devices)
        {
            // The text is newer.
            unconfirmedImages.TryRemove(device.Id, out _);
            device.SendMessage(message);
        }
    }

    /// <summary>A picture as the clipboard has it, usually an uncompressed bitmap.</summary>
    private const string UnencodedImage = "image/x-clipboard";

    internal async Task SendImageAsync(byte[] image, string mimeType, List<PairedDevice> devices, bool isRequested)
    {
        var hash = Convert.ToHexString(SHA256.HashData(image));
        if (!isRequested && lastImage.Hash == hash && Environment.TickCount64 - lastImage.SentAt < RepeatTime.TotalMilliseconds) return;

        // Encoded for everyone before anything is sent, so that a failure can be tried again as a whole.
        var messages = new List<(PairedDevice Device, ClipboardInfo Message)>();
        foreach (var group in devices.GroupBy(GetImageLimit))
        {
            var message = await Task.Run(() => EncodeAsync(image, mimeType, group.Key));
            messages.AddRange(group.Select(device => (device, message)));
        }

        lastImage = (hash, Environment.TickCount64);
        foreach (var (device, message) in messages)
        {
            unconfirmedImages[device.Id] = (image, mimeType, Environment.TickCount64);
            device.SendMessage(message);
        }
    }

    private async Task ResendAsync(PairedDevice device, byte[] image, string mimeType)
    {
        try
        {
            logger.Info("Sending a clipboard image again, as the connection changed before it was confirmed");
            device.SendMessage(await Task.Run(() => EncodeAsync(image, mimeType, GetImageLimit(device))));
        }
        catch (Exception ex)
        {
            logger.Warn("Could not send a clipboard image again", ex);
        }
    }

    public void ConfirmImage(PairedDevice device) => unconfirmedImages.TryRemove(device.Id, out _);

    /// <summary>What a connection can carry in a few seconds.</summary>
    private enum ImageLimit { None, Relay, Bluetooth }

    private static ImageLimit GetImageLimit(PairedDevice device) =>
        device.IsOnBluetooth ? ImageLimit.Bluetooth : device.IsOnRelay ? ImageLimit.Relay : ImageLimit.None;

    private static async Task<ClipboardInfo> EncodeAsync(byte[] image, string mimeType, ImageLimit limit)
    {
#if WINDOWS
        var isEncoded = mimeType != UnencodedImage;
        if (limit is ImageLimit.None)
        {
            if (!isEncoded) (image, mimeType) = (await ImageShrinker.ToPngAsync(image), "image/png");
        }
        else if (limit is ImageLimit.Bluetooth)
        {
            if (!isEncoded || image.Length > ImageShrinker.BluetoothBytes / 2)
                (image, mimeType) = (await ImageShrinker.ShrinkForBluetoothAsync(image), "image/jpeg");
        }
        else if (!isEncoded || image.Length > 500 * 1024)
        {
            (image, mimeType) = (await ImageShrinker.ShrinkAsync(image, 3_200_000, 0.85), "image/jpeg");
        }
#else
        await Task.CompletedTask;
        if (mimeType == UnencodedImage) mimeType = "image/png";
#endif
        return new ClipboardInfo { Content = Convert.ToBase64String(image), ClipboardType = mimeType };
    }

    public async Task SetContentAsync(ClipboardInfo clipboard, PairedDevice sourceDevice)
    {
        if (clipboard.ClipboardType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            var file = await CreateClipboardImageFileAsync(clipboard.Content, clipboard.ClipboardType);
            if (file is null)
            {
                logger.Error("Failed to decode remote clipboard image");
                return;
            }

            await SetContentAsync(file, sourceDevice);
            sourceDevice.SendMessage(new ClipboardReceived());
            return;
        }

        await SetContentAsync(clipboard.Content, sourceDevice);
    }

    public Task CopyImageAsync(StorageFile file) => SetAsync(file, null);

    public async Task SetContentAsync(object content, PairedDevice sourceDevice)
    {
        if (sourceDevice.DeviceSettings.ClipboardReceive)
            await SetAsync(content, sourceDevice.DeviceSettings);
    }

    private async Task SetAsync(object content, IDeviceSettingsService? settings)
    {
        await dispatcher.EnqueueAsync(async () =>
        {
            try
            {
                isInternalUpdate = true;
                var dataPackage = new DataPackage();

                switch (content)
                {
                    case StorageFile file:
                        // Set package family name for proper file handling
                        dataPackage.Properties.PackageFamilyName = Package.Current.Id.FamilyName;
                        // Pass false as second parameter to indicate the app isn't taking ownership of the files
                        dataPackage.SetStorageItems([file], false);
                        // Chats and documents take the picture, Explorer the file.
                        if (SupportedImageFileTypes.ContainsKey(file.FileType.TrimStart('.').ToLowerInvariant()))
                            dataPackage.SetBitmap(RandomAccessStreamReference.CreateFromFile(file));
                        break;
                    case string textContent:
                        dataPackage.SetText(textContent);
                        Uri.TryCreate(textContent, UriKind.Absolute, out Uri? uri);
                        bool isValidUri = IsValidWebUrl(uri);

                        if (settings is { OpenLinksInBrowser: true } && isValidUri)
                        {
                            await Launcher.LaunchUriAsync(uri);
                        }
                        else if (settings is { ShowClipboardToast: true })
                        {
                            var preview = textContent.Trim();
                            if (preview.Length > 50)
                                preview = $"{preview[..(char.IsHighSurrogate(preview[49]) ? 49 : 50)]}…"; // Not half an emoji

                            platformNotificationHandler.ShowClipboardNotification(
                                "ClipboardNotification.Title".GetLocalizedResource(),
                                preview,
                                isValidUri ? "OpenInBrowser".GetLocalizedResource() : null,
                                isValidUri ? textContent : null);
                        }
                        break;
                    default:
                        throw new ArgumentException($"Unsupported content type: {content.GetType()}");
                }

                Clipboard.SetContent(dataPackage);
                logger.Info($"Clipboard content set. Type: {content.GetType().Name}");
            }
            catch (Exception ex)
            {
                logger.Error("Error setting clipboard content", ex);
            }
            finally
            {
                // Let any ContentChanged run first
                // avoids echoing remote clipboard back out
                dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => isInternalUpdate = false);
            }
        });
    }

    private static async Task<StorageFile?> CreateClipboardImageFileAsync(string base64Content, string mimeType)
    {
        try
        {
            var bytes = Convert.FromBase64String(base64Content);
            if (bytes.Length == 0) return null;

            var extension = mimeType.Contains('/')
                ? mimeType[(mimeType.IndexOf('/') + 1)..].Split(';')[0].Trim().ToLowerInvariant()
                : "png";
            if (string.IsNullOrWhiteSpace(extension))
                extension = "png";

            var path = LocalAppPaths.CreateClipboardFilePath(extension);
            await File.WriteAllBytesAsync(path, bytes);
            return await StorageFile.GetFileFromPathAsync(path);
        }
        catch
        {
            return null;
        }
    }

    public static bool IsValidWebUrl(Uri? uri)
    {
        return uri is not null && 
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && 
               !string.IsNullOrWhiteSpace(uri.Host) &&
               uri.Host.Contains('.');
    }
}
