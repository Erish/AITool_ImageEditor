using AITool.ImageEditor.Core;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace AITool.ImageEditor;

/// <summary>Image file decode/encode through Windows.Graphics.Imaging (WIC).</summary>
internal static class ImageFileIo
{
    public static async Task<Document> OpenImageAsync(StorageFile file)
    {
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var pixelData = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Straight,
            new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        var pixels = pixelData.DetachPixelData();
        var width = (int)decoder.OrientedPixelWidth;
        var height = (int)decoder.OrientedPixelHeight;
        return Document.FromPixels(width, height, pixels,
            Path.GetFileNameWithoutExtension(file.Name));
    }

    /// <summary>Exports the flattened document; the format follows the extension.</summary>
    public static async Task ExportAsync(Document doc, StorageFile file)
    {
        var extension = Path.GetExtension(file.Name).ToLowerInvariant();
        var encoderId = extension switch
        {
            ".jpg" or ".jpeg" => BitmapEncoder.JpegEncoderId,
            ".bmp" => BitmapEncoder.BmpEncoderId,
            ".gif" => BitmapEncoder.GifEncoderId,
            ".tif" or ".tiff" => BitmapEncoder.TiffEncoderId,
            _ => BitmapEncoder.PngEncoderId,
        };

        var pixels = doc.Composite();
        if (extension is ".jpg" or ".jpeg" or ".bmp")
        {
            // No alpha in these formats: flatten onto white.
            pixels = doc.Composite(checkerboard: false);
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var a = pixels[i + 3] / 255.0;
                for (var c = 0; c < 3; c++)
                    pixels[i + c] = (byte)Math.Round(pixels[i + c] * a + 255 * (1 - a));
                pixels[i + 3] = 255;
            }
        }

        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        stream.Size = 0;
        var encoder = await BitmapEncoder.CreateAsync(encoderId, stream);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Straight,
            (uint)doc.Width, (uint)doc.Height,
            96, 96, pixels);
        await encoder.FlushAsync();
    }

    public static async Task SaveProjectAsync(Document doc, StorageFile file)
    {
        using var stream = await file.OpenStreamForWriteAsync();
        stream.SetLength(0);
        ProjectFile.Save(doc, stream);
        await stream.FlushAsync();
    }

    public static async Task<Document> OpenProjectAsync(StorageFile file)
    {
        using var stream = await file.OpenStreamForReadAsync();
        return ProjectFile.Load(stream);
    }

    public static async Task<Document> OpenPsdAsync(StorageFile file)
    {
        using var stream = await file.OpenStreamForReadAsync();
        return PsdFile.Load(stream);
    }

    public static async Task SavePsdAsync(Document doc, StorageFile file)
    {
        using var stream = await file.OpenStreamForWriteAsync();
        stream.SetLength(0);
        PsdFile.Save(doc, stream);
        await stream.FlushAsync();
    }
}
