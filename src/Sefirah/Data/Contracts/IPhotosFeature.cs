using Sefirah.Data.Models;

namespace Sefirah.Data.Contracts;

/// <summary>
/// Gets the latest photos from a phone. Small versions are kept on this PC, so that each is only sent once.
/// </summary>
public interface IPhotosFeature : IFeature
{
    event EventHandler<(PairedDevice Device, PhotoList List)>? ListReceived;

    /// <summary>The list on the phone is different now.</summary>
    event EventHandler<PairedDevice>? PhotosChanged;

    void HandleList(PairedDevice device, PhotoList list);

    void HandleData(PairedDevice device, PhotoData data);

    void HandleChanged(PairedDevice device);

    void RequestList(PairedDevice device);

    /// <param name="version"><see cref="PhotoVersion.Thumbnail"/> or <see cref="PhotoVersion.Preview"/>.</param>
    /// <returns>The path of the picture on this PC.</returns>
    Task<string> GetSmallAsync(PairedDevice device, RemotePhoto photo, PhotoVersion version, CancellationToken cancellationToken);

    /// <summary>Saves the original to the folder for received files.</summary>
    /// <returns>The path of the new file.</returns>
    Task<string> SaveOriginalAsync(PairedDevice device, RemotePhoto photo, IProgress<double>? progress, CancellationToken cancellationToken);
}
