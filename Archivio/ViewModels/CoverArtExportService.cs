using Windows.Storage;

namespace Archivio.ViewModels;

/// <summary>カバー画像の保存先への書き出しだけを担当する。</summary>
public sealed class CoverArtExportService
{
    public async Task ExportAsync(StorageFile destination, byte[] imageData)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(imageData);
        if (imageData.Length == 0)
        {
            throw new ArgumentException("Image data must not be empty.", nameof(imageData));
        }

        await using var stream = await destination.OpenStreamForWriteAsync();
        stream.SetLength(0);
        await stream.WriteAsync(imageData.AsMemory());
        await stream.FlushAsync();
    }
}
