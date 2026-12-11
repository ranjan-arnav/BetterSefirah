using Sefirah.Helpers;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Sefirah.Platforms.Windows.Helpers;

/// <summary>Makes images small enough for Bluetooth or mobile data.</summary>
public static class ImageShrinker
{
    /// <summary>About three seconds over Bluetooth, which manages 60 to 100 KB per second next to Wi-Fi and headphones.</summary>
    public const int BluetoothBytes = 220 * 1024;

    public static async Task<byte[]> ShrinkForBluetoothAsync(byte[] image)
    {
        // Text stays readable in the first. Only pictures full of detail need the others.
        foreach (var (pixels, quality) in new[] { (2_000_000, 0.75), (2_000_000, 0.55), (1_200_000, 0.55) })
        {
            var small = await ShrinkAsync(image, pixels, quality);
            if (small.Length <= BluetoothBytes || pixels == 1_200_000) return small;
        }
        throw new InvalidOperationException();
    }

    /// <returns>A JPEG of at most <paramref name="maxPixels"/> in total, so that tall screenshots stay as sharp as wide ones.</returns>
    public static async Task<byte[]> ShrinkAsync(byte[] image, int maxPixels, double quality)
    {
        using var source = new MemoryStream(image).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(source);
        return await EncodeJpegAsync(decoder, Math.Sqrt(maxPixels / ((double)decoder.PixelWidth * decoder.PixelHeight)), quality);
    }

    /// <returns>A JPEG that is at most <paramref name="maxSize"/> pixels wide and high.</returns>
    public static async Task<byte[]> ShrinkAsync(IRandomAccessStream source, uint maxSize, double quality)
    {
        var decoder = await BitmapDecoder.CreateAsync(source);
        return await EncodeJpegAsync(decoder, (double)maxSize / Math.Max(decoder.PixelWidth, decoder.PixelHeight), quality);
    }

    public static async Task<byte[]> ToPngAsync(byte[] image)
    {
        using var source = new MemoryStream(image).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(source);
        using var bitmap = await decoder.GetSoftwareBitmapAsync();
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        output.Seek(0);
        return await ImageHelper.ReadStreamBytesAsync(output);
    }

    private static async Task<byte[]> EncodeJpegAsync(BitmapDecoder decoder, double scale, double quality)
    {
        scale = Math.Min(1.0, scale);
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1, (uint)(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);

        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue((float)quality, PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        output.Seek(0);
        return await ImageHelper.ReadStreamBytesAsync(output);
    }
}
