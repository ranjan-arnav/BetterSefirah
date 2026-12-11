using CommunityToolkit.WinUI;
using Sefirah.Data.Models;
using Sefirah.Helpers;
using Windows.System;

namespace Sefirah.ViewModels;

public sealed partial class PhotosViewModel : BaseViewModel
{
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(12);

    private readonly IPhotosFeature photosFeature = Ioc.Default.GetRequiredService<IPhotosFeature>();
    private readonly IClipboardFeature clipboardFeature = Ioc.Default.GetRequiredService<IClipboardFeature>();
    private readonly IDeviceManager deviceManager = Ioc.Default.GetRequiredService<IDeviceManager>();
    private readonly ISessionManager sessionManager = Ioc.Default.GetRequiredService<ISessionManager>();
    private readonly SemaphoreSlim thumbnailSlots = new(4);

    private bool isPageOpen;
    private bool isListCurrent;
    private int listRequest;
    private CancellationTokenSource? viewerCancellation;
    private CancellationTokenSource? saveCancellation;
    private string? savedPath;

    /// <summary>The device the photos are from.</summary>
    private PairedDevice? device;

    public ObservableCollection<RemotePhoto> Photos { get; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    /// <summary>Why there are no photos to show.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; set; }

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewerOpen), nameof(SaveText), nameof(SelectedName), nameof(SelectedDate))]
    [NotifyCanExecuteChangedFor(nameof(ShowPreviousCommand), nameof(ShowNextCommand))]
    public partial RemotePhoto? Selected { get; set; }

    public bool IsViewerOpen => Selected is not null;

    public string SelectedName => Selected?.Info.Name ?? string.Empty;

    public string SelectedDate => Selected?.TakenText ?? string.Empty;

    [ObservableProperty]
    public partial ImageSource? ViewerImage { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    public partial bool IsViewerLoading { get; set; }

    /// <summary>What happened to the last thing the user asked for in the viewer.</summary>
    [ObservableProperty]
    public partial string ViewerStatus { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanShowInFolder { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveText))]
    public partial bool IsSaving { get; set; }

    [ObservableProperty]
    public partial double SaveProgress { get; set; }

    /// <summary>Says how much will be sent, as that may be over mobile data.</summary>
    public string SaveText => IsSaving
        ? "Cancel".GetLocalizedResource()
        : string.Format("PhotoSave".GetLocalizedResource(), FormatSize(Selected?.Info.Size ?? 0));

    public PhotosViewModel()
    {
        photosFeature.ListReceived += (_, args) => dispatcher.TryEnqueue(() => OnListReceived(args.Device, args.List));
        photosFeature.PhotosChanged += (_, changed) => dispatcher.TryEnqueue(() => Invalidate(changed));
        sessionManager.ConnectionStatusChanged += (_, changed) => dispatcher.TryEnqueue(() => Invalidate(changed));
        deviceManager.ActiveDeviceChanged += (_, _) => dispatcher.TryEnqueue(() => Invalidate(deviceManager.ActiveDevice));
    }

    public void OnPageOpened()
    {
        isPageOpen = true;
        if (!isListCurrent || device != deviceManager.ActiveDevice) Refresh();
    }

    public void OnPageClosed()
    {
        isPageOpen = false;
        CloseViewer();
    }

    /// <summary>Photos are only looked up while somebody looks at them.</summary>
    private void Invalidate(PairedDevice? changed)
    {
        if (changed != deviceManager.ActiveDevice) return;

        isListCurrent = false;
        if (isPageOpen) Refresh();
    }

    [RelayCommand]
    private async Task RefreshAsync() => await LoadListAsync();

    private async void Refresh() => await LoadListAsync();

    private async Task LoadListAsync()
    {
        if (device != deviceManager.ActiveDevice)
        {
            CloseViewer();
            Photos.Clear();
            device = deviceManager.ActiveDevice;
        }

        var request = ++listRequest;
        if (device is not { IsConnected: true })
        {
            IsLoading = false;
            // Those that are already here can still be looked at.
            Message = Photos.Count == 0 ? "PhotosNotConnected".GetLocalizedResource() : null;
            return;
        }

        IsLoading = true;
        Message = null;
        photosFeature.RequestList(device);

        await Task.Delay(ListTimeout);
        if (request != listRequest || !IsLoading) return;

        IsLoading = false;
        if (Photos.Count == 0) Message = "PhotosNoAnswer".GetLocalizedResource();
    }

    private void OnListReceived(PairedDevice from, PhotoList list)
    {
        if (from != device) return;

        IsLoading = false;
        isListCurrent = true;
        Message = list.Status switch
        {
            PhotoListStatus.Off => "PhotosOff".GetLocalizedResource(),
            PhotoListStatus.NoPermission => "PhotosNoPermission".GetLocalizedResource(),
            _ => list.Photos.Count == 0 ? "PhotosEmpty".GetLocalizedResource() : null,
        };

        // Keep those that are still there, so that the page doesn't flicker and the viewer stays open.
        var known = Photos.ToDictionary(photo => photo.Key);
        var photos = list.Photos.Select(info => new RemotePhoto(info)).DistinctBy(photo => photo.Key)
            .Select(photo => known.GetValueOrDefault(photo.Key, photo)).ToList();
        foreach (var gone in Photos.Except(photos).ToList())
            Photos.Remove(gone);
        for (var i = 0; i < photos.Count; i++)
        {
            var current = Photos.IndexOf(photos[i]);
            if (current < 0) Photos.Insert(i, photos[i]);
            else if (current != i) Photos.Move(current, i);
        }

        if (Selected is not null && !Photos.Contains(Selected)) CloseViewer();
        ShowPreviousCommand.NotifyCanExecuteChanged();
        ShowNextCommand.NotifyCanExecuteChanged();

        foreach (var photo in photos.Where(photo => photo.Thumbnail is null))
            LoadThumbnail(from, photo);
    }

    private async void LoadThumbnail(PairedDevice from, RemotePhoto photo)
    {
        await thumbnailSlots.WaitAsync();
        try
        {
            if (photo.Thumbnail is not null || !Photos.Contains(photo)) return;

            var path = await photosFeature.GetSmallAsync(from, photo, PhotoVersion.Thumbnail, CancellationToken.None);
            photo.Thumbnail = await ImageHelper.ToBitmapAsync(await File.ReadAllBytesAsync(path));
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not load the thumbnail of photo {photo.Info.Id}: {ex.Message}");
        }
        finally
        {
            thumbnailSlots.Release();
        }
    }

    public async void Open(RemotePhoto photo)
    {
        CancelSave();
        viewerCancellation?.Cancel();
        viewerCancellation = new CancellationTokenSource();
        var cancellationToken = viewerCancellation.Token;

        Selected = photo;
        ViewerStatus = string.Empty;
        CanShowInFolder = false;
        // Something to look at until the larger one is here.
        ViewerImage = photo.Thumbnail;
        IsViewerLoading = true;
        try
        {
            var path = await photosFeature.GetSmallAsync(device!, photo, PhotoVersion.Preview, cancellationToken);
            var image = await ImageHelper.ToBitmapAsync(await File.ReadAllBytesAsync(path, cancellationToken));
            if (cancellationToken.IsCancellationRequested) return;

            ViewerImage = image;
            IsViewerLoading = false;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn($"Could not load photo {photo.Info.Id}: {ex.Message}");
            if (cancellationToken.IsCancellationRequested) return;

            IsViewerLoading = false;
            ViewerStatus = "PhotoLoadFailed".GetLocalizedResource();
        }
    }

    [RelayCommand]
    private void CloseViewer()
    {
        viewerCancellation?.Cancel();
        CancelSave();
        Selected = null;
        ViewerImage = null;
        IsViewerLoading = false;
    }

    private bool HasPrevious => Selected is not null && Photos.IndexOf(Selected) > 0;
    private bool HasNext => Selected is not null && Photos.IndexOf(Selected) is >= 0 and var index && index < Photos.Count - 1;

    [RelayCommand(CanExecute = nameof(HasPrevious))]
    private void ShowPrevious() => Open(Photos[Photos.IndexOf(Selected!) - 1]);

    [RelayCommand(CanExecute = nameof(HasNext))]
    private void ShowNext() => Open(Photos[Photos.IndexOf(Selected!) + 1]);

    private bool CanCopy => !IsViewerLoading;

    [RelayCommand(CanExecute = nameof(CanCopy))]
    private async Task CopyAsync()
    {
        if (Selected is not { } photo || device is null) return;

        try
        {
            var path = await photosFeature.GetSmallAsync(device, photo, PhotoVersion.Preview, CancellationToken.None);
            await clipboardFeature.CopyImageAsync(await StorageFile.GetFileFromPathAsync(path));
            SetStatus(photo, "PhotoCopied".GetLocalizedResource());
        }
        catch (Exception ex)
        {
            Logger.Warn("Could not copy a photo", ex);
            SetStatus(photo, "PhotoLoadFailed".GetLocalizedResource());
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SaveAsync()
    {
        if (IsSaving)
        {
            CancelSave();
            return;
        }
        if (Selected is not { } photo || device is null) return;

        var cancellation = saveCancellation = new CancellationTokenSource();
        IsSaving = true;
        SaveProgress = 0;
        CanShowInFolder = false;
        ViewerStatus = string.Empty;
        try
        {
            var progress = new Progress<double>(value => SaveProgress = value * 100);
            savedPath = await photosFeature.SaveOriginalAsync(device, photo, progress, cancellation.Token);
            SetStatus(photo, string.Format("PhotoSaved".GetLocalizedResource(), Path.GetFileName(savedPath)));
            CanShowInFolder = Selected == photo;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn("Could not save a photo", ex);
            SetStatus(photo, "PhotoSaveFailed".GetLocalizedResource());
        }
        finally
        {
            if (saveCancellation == cancellation) IsSaving = false;
        }
    }

    private void CancelSave()
    {
        saveCancellation?.Cancel();
        saveCancellation = null;
        IsSaving = false;
    }

    private void SetStatus(RemotePhoto photo, string status)
    {
        if (Selected == photo) ViewerStatus = status;
    }

    [RelayCommand]
    private async Task ShowInFolderAsync()
    {
        if (savedPath is null) return;

        try
        {
            var options = new FolderLauncherOptions();
#if WINDOWS
            options.ItemsToSelect.Add(await StorageFile.GetFileFromPathAsync(savedPath));
#endif
            await Launcher.LaunchFolderPathAsync(Path.GetDirectoryName(savedPath)!, options);
        }
        catch (Exception ex)
        {
            Logger.Warn("Could not show a saved photo", ex);
        }
    }

    private static string FormatSize(long bytes) => bytes < 1024 * 1024
        ? $"{Math.Max(1, bytes / 1024)} KB"
        : $"{bytes / (1024.0 * 1024):0.0} MB";
}
