using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Archivio.Models;
using Archivio.Helpers;

namespace Archivio.ViewModels;

/// <summary>一覧画面のタグ・画像コピー＆ペースト処理。</summary>
public sealed partial class MainPageViewModel
{
    public async Task CopyMetadataAndCoverArtAsync()
    {
        var source = SelectedVideos.Count == 1 ? SelectedVideos[0] : SelectedVideo;
        if (source is null || source.IsDeleted)
        {
            return;
        }

        try
        {
            var file = await VideoFileStorageService.GetFileAsync(source);
            var metadata = await _metadataService.LoadEmbeddedMetadataAsync(file);
            var images = await _metadataService.LoadCoverArtImagesAsync(file);
            if (images.Count == 0 && source.CoverArtImages.Count > 0)
            {
                images = source.CoverArtImages.Select(CloneCoverArt).ToList();
            }

            _metadataClipboard = new MetadataClipboardContent(
                metadata.Metadata.StructuredMetadata.Clone(),
                images.Select(CloneCoverArt).ToList(),
                source.FullPath);
            SetStatusSuccess(LanguageManager.GetString("Msg_MetadataCopied"));
            OnPropertyChanged(nameof(CanPasteMetadata));
        }
        catch (Exception ex)
        {
            AppLogger.Error("タグと画像のコピーに失敗しました", ex, source.FullPath);
            SetStatusError(LanguageManager.GetString("Msg_MetadataCopyFailed", ex.Message), ex, source.FullPath);
        }
    }

    public async Task PasteMetadataAndCoverArtAsync()
    {
        var clipboard = _metadataClipboard;
        var targets = SelectedVideos.Where(video => !video.IsDeleted).ToList();
        if (clipboard is null || targets.Count == 0)
        {
            return;
        }

        var fieldIds = MetadataFieldCatalog.All
            .Where(field => field.Category is not MetadataFieldCategory.Technical
                and not MetadataFieldCategory.Artwork)
            .Select(field => field.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var succeeded = 0;
        var failed = 0;

        _selectionOperations.Start();
        using var busy = _busyOperations.EnterBusy();
        foreach (var target in targets)
        {
            await DispatcherHelper.RunOnUIThreadAsync(target.BeginFileSaveOperation);
            await _metadataSaveSemaphore.WaitAsync();
            try
            {
                var targetFile = await VideoFileStorageService.GetFileAsync(target);
                var current = await _metadataService.LoadEmbeddedMetadataAsync(targetFile);
                var sourceSnapshot = MetadataDocumentMapper.ToSnapshot(clipboard.Document);
                var metadataResult = await _metadataService.SaveMetadataAndCoverArtAsync(
                    targetFile,
                    sourceSnapshot,
                    current.Metadata,
                    fieldIds,
                    clipboard.Images.Select(CloneCoverArt).ToList());
                if (!metadataResult.Succeeded)
                {
                    failed++;
                    continue;
                }

                targetFile = await VideoFileStorageService.GetFileAsync(target);
                var writtenImages = await _metadataService.LoadCoverArtImagesAsync(targetFile);
                if (writtenImages.Count != clipboard.Images.Count)
                {
                    failed++;
                    AppLogger.Error(
                        "ペーストした画像を保存後に読み戻せませんでした",
                        new InvalidDataException($"期待画像数: {clipboard.Images.Count}, 実画像数: {writtenImages.Count}"),
                        target.FullPath);
                    continue;
                }

                var reloaded = await _metadataService.LoadEmbeddedMetadataAsync(targetFile);
                ApplyMetadataToItem(target, reloaded.Metadata);
                target.IsLoaded = true;
                await _details.LoadCoverArtAsync(target, force: true);
                target.IsCoverArtLoaded = true;
                UpdateMetadataCacheAfterWrite(target, reloaded.Metadata);
                _thumbnailCache.Remove(target.FullPath);
                await LoadThumbnailAsync(target, Videos, CancellationToken.None);
                succeeded++;
            }
            catch (Exception ex)
            {
                failed++;
                AppLogger.Error("タグと画像のペーストに失敗しました", ex, target.FullPath);
            }
            finally
            {
                _metadataSaveSemaphore.Release();
                await DispatcherHelper.RunOnUIThreadAsync(target.EndFileSaveOperation);
            }
        }

        await SaveCurrentFolderCacheAsync();
        SetStatusSuccess(LanguageManager.GetString("Msg_MetadataPasted", succeeded, failed));
        OnPropertyChanged(nameof(CanPasteMetadata));
    }

    private void UpdateMetadataCacheAfterWrite(VideoFileItem item, VideoMetadataSnapshot metadata)
    {
        var fileInfo = new FileInfo(item.FullPath);
        if (fileInfo.Exists)
        {
            UpdateMetadataCacheAfterWrite(
                item.FullPath,
                (ulong)fileInfo.Length,
                new DateTimeOffset(fileInfo.LastWriteTimeUtc),
                metadata);
        }
    }

    private void UpdateMetadataCacheAfterWrite(
        string path,
        ulong fileSize,
        DateTimeOffset lastWriteTime,
        VideoMetadataSnapshot metadata)
    {
        _metadataCache[path] = metadata;
        _fileSizeCache[path] = fileSize;
        _lastWriteTimeCache[path] = lastWriteTime;
    }

    private static CoverArtImageData CloneCoverArt(CoverArtImageData image)
        => new()
        {
            Data = image.Data?.ToArray() ?? Array.Empty<byte>(),
            MimeType = image.MimeType,
            Description = image.Description,
            Type = image.Type
        };
}

internal sealed class MetadataClipboardContent
{
    public MetadataClipboardContent(MetadataDocument document, IReadOnlyList<CoverArtImageData> images, string sourcePath)
    {
        Document = document;
        Images = images;
        SourcePath = sourcePath;
    }

    public MetadataDocument Document { get; }
    public IReadOnlyList<CoverArtImageData> Images { get; }
    public string SourcePath { get; }
}
