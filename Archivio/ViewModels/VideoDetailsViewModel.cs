using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices.WindowsRuntime;
using Archivio.Helpers;
using Archivio.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace Archivio.ViewModels
{
    /// <summary>
    /// <summary>
    /// 動画詳細ペイン（メタデータ編集・保存、カバーアート操作）の状態と操作を管理する ViewModel。
    /// </summary>
    public sealed class VideoDetailsViewModel : ViewModelBase
    {
        private readonly IVideoMetadataService _metadataService;
        private readonly SemaphoreSlim _metadataReadSemaphore;
        private readonly SemaphoreSlim _metadataSaveSemaphore;
        private readonly Action<bool> _setBusy;
        private readonly Action<string, Exception?, string?> _setError;
        private readonly Action<string> _setSuccess;
        private readonly Action<VideoFileItem, string> _setSavingStatus;
        private readonly Func<string> _getRootFolderPath;
        private readonly Action<string, ulong, DateTimeOffset, VideoMetadataSnapshot>? _onMetadataUpdated;
        private readonly Action<string>? _onCoverArtSaved;
        private readonly CoverArtExportService _coverArtExportService;
        private readonly OperationCoordinator _busyOperations;

        private VideoFileItem? _selectedVideo;
        private readonly OperationCoordinator _selectionOperations = new();

        public VideoDetailsViewModel(
            IVideoMetadataService metadataService,
            SemaphoreSlim metadataReadSemaphore,
            SemaphoreSlim metadataSaveSemaphore,
            Action<bool> setBusy,
            Action<string, Exception?, string?> setError,
            Action<string> setSuccess,
            Func<string> getRootFolderPath,
            Action<string, ulong, DateTimeOffset, VideoMetadataSnapshot>? onMetadataUpdated = null,
            Action<string>? onCoverArtSaved = null,
            Action<VideoFileItem, string>? setSavingStatus = null,
            CoverArtExportService? coverArtExportService = null,
            OperationCoordinator? busyOperations = null)
        {
            _metadataService = metadataService ?? throw new ArgumentNullException(nameof(metadataService));
            _metadataReadSemaphore = metadataReadSemaphore ?? throw new ArgumentNullException(nameof(metadataReadSemaphore));
            _metadataSaveSemaphore = metadataSaveSemaphore ?? throw new ArgumentNullException(nameof(metadataSaveSemaphore));
            _setBusy = setBusy ?? throw new ArgumentNullException(nameof(setBusy));
            _setError = setError ?? throw new ArgumentNullException(nameof(setError));
            _setSuccess = setSuccess ?? throw new ArgumentNullException(nameof(setSuccess));
            _getRootFolderPath = getRootFolderPath ?? throw new ArgumentNullException(nameof(getRootFolderPath));
            _onMetadataUpdated = onMetadataUpdated;
            _onCoverArtSaved = onCoverArtSaved;
            _setSavingStatus = setSavingStatus ?? ((_, _) => { });
            _coverArtExportService = coverArtExportService ?? new CoverArtExportService();
            _busyOperations = busyOperations ?? new OperationCoordinator();
        }

        public VideoFileItem? SelectedVideo
        {
            get => _selectedVideo;
            set
            {
                if (_selectedVideo is not null)
                {
                    _selectedVideo.PropertyChanged -= SelectedVideo_PropertyChanged;
                }

                if (SetProperty(ref _selectedVideo, value))
                {
                    var selectionOperation = _selectionOperations.Start();
                    if (_selectedVideo is not null)
                    {
                        _selectedVideo.PropertyChanged += SelectedVideo_PropertyChanged;
                    }

                    OnPropertyChanged(nameof(IsVideoSelected));
                    OnPropertyChanged(nameof(DetailedPanelVisibility));
                    OnPropertyChanged(nameof(HasPendingChanges));

                    _ = ObserveSelectionTaskAsync(SetActiveItemAsync(value, selectionOperation));
                }
            }
        }

        public void Dispose() => _selectionOperations.Dispose();

        public bool IsVideoSelected => SelectedVideo is not null;

        public Visibility DetailedPanelVisibility => IsVideoSelected ? Visibility.Visible : Visibility.Collapsed;

        public bool HasPendingChanges => SelectedVideo?.HasPendingChanges ?? false;

        public async Task SetActiveItemAsync(VideoFileItem? item)
            => await SetActiveItemAsync(item, _selectionOperations.Start());

        private async Task SetActiveItemAsync(VideoFileItem? item, OperationCoordinator.OperationHandle operation)
        {
            if (item is null || !operation.IsCurrent)
            {
                return;
            }

            if (item.IsCoverArtLoaded && (item.CoverArtImages.Count > 0 || item.HasCoverArt))
            {
                OnPropertyChanged(nameof(HasPendingChanges));
                return;
            }

            using var busy = _selectionOperations.EnterBusy();
            try
            {
                operation.Token.ThrowIfCancellationRequested();

                // カバー画像のロード
                await LoadCoverArtAsync(item);

                if (!operation.Token.IsCancellationRequested
                    && operation.IsCurrent
                    && SelectedVideo == item)
                {
                    await DispatcherHelper.RunOnUIThreadAsync(() =>
                    {
                        item.IsCoverArtLoaded = true;
                        OnPropertyChanged(nameof(HasPendingChanges));
                    });
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                AppLogger.Error("選択中の動画カバー画像の読み込みに失敗しました", ex, item.FullPath);
                if (operation.IsCurrent && SelectedVideo == item)
                {
                    SetOperationError(item, LanguageManager.GetString("Msg_SelectedCoverArtLoadFailed"), ex, item.FullPath);
                }
            }
        }

        private async Task ObserveSelectionTaskAsync(Task task)
        {
            try { await task; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { AppLogger.Error("選択動画の非同期処理に失敗しました", ex, SelectedVideo?.FullPath); }
        }

        public async Task LoadCoverArtAsync(VideoFileItem item, bool force = false)
        {
            await _metadataReadSemaphore.WaitAsync();
            try
            {
                if (!force && item.HasCoverArt)
                {
                    return;
                }

                var file = await VideoFileStorageService.GetFileAsync(item);
                var imagesData = (await _metadataService.LoadCoverArtImagesAsync(file)).ToList();

                if (imagesData.Count > 0)
                {
                    await DispatcherHelper.RunOnUIThreadAsync(async () =>
                    {
                        try
                        {
                            var list = new ObservableCollection<BitmapImage>();
                            foreach (var coverArt in imagesData)
                            {
                                var bitmap = await VideoThumbnailImageProcessor.CreateBitmapImageAsync(coverArt.Data);
                                list.Add(bitmap);
                            }

                            item.CoverArtImages = imagesData;
                            item.CoverArts = list;
                            item.CoverArt = list[0];
                            item.SelectedCoverArtIndex = 0;
                            item.HasCoverArt = true;
                            item.ResetCoverArtChangeTracking();
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Error("カバー画像の表示用変換に失敗しました", ex, item.FullPath);
                            ClearCoverArtState(item);
                            if (SelectedVideo == item)
                            {
                                SetOperationError(item, LanguageManager.GetString("Msg_CoverArtDisplayFailed"), ex, item.FullPath);
                            }
                        }
                    });
                }
                else
                {
                    await DispatcherHelper.RunOnUIThreadAsync(() => ClearCoverArtState(item));
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("カバー画像の読み込みに失敗しました", ex, item.FullPath);
                await DispatcherHelper.RunOnUIThreadAsync(() =>
                {
                    ClearCoverArtState(item);
                    if (SelectedVideo == item)
                    {
                        SetOperationError(item, LanguageManager.GetString("Msg_CoverArtLoadFailed"), ex, item.FullPath);
                    }
                });
            }
            finally
            {
                _metadataReadSemaphore.Release();
            }
        }

        private static void ClearCoverArtState(VideoFileItem item)
        {
            item.CoverArts = new ObservableCollection<BitmapImage>();
            item.CoverArt = null;
            item.HasCoverArt = false;
            item.ResetCoverArtChangeTracking();
        }

        public Task SaveMetadataAsync() => SaveMetadataCoreAsync(SelectedVideo, publishStatus: true);

        public Task<VideoMetadataOperationResult?> SaveMetadataForBatchAsync(VideoFileItem targetVideo)
            => SaveMetadataCoreAsync(targetVideo, publishStatus: false);

        private async Task<VideoMetadataOperationResult?> SaveMetadataCoreAsync(
            VideoFileItem? targetVideo,
            bool publishStatus)
        {
            if (targetVideo is null)
            {
                return null;
            }

            await DispatcherHelper.RunOnUIThreadAsync(targetVideo.BeginFileSaveOperation);
            try
            {
                using var busy = _busyOperations.EnterBusy();
                if (publishStatus && SelectedVideo == targetVideo)
                {
                    _setError(string.Empty, null, null);
                    _setSavingStatus(targetVideo, $"{targetVideo.FileName} {LanguageManager.GetString("Status_TagSaving")}");
                }

                // キャッシュに頼らず、再度ファイルから直接メタデータを読み込む
                var targetFile = await VideoFileStorageService.GetFileAsync(targetVideo);
                var loadResult = await _metadataService.LoadMetadataAsync(targetFile);
                if (loadResult != null && loadResult.Metadata != null)
                {
                    var freshMeta = loadResult.Metadata;

                    // 登録しようとしている情報（現在のUI値）と再度読み込んだ情報を比較する
                    bool hasActualChanges = targetVideo.HasMetadataChangesComparedTo(freshMeta)
                        || targetVideo.DirtyCustomMetadataFieldIds.Count > 0
                        || targetVideo.HasMetadataChanges();

                    if (!hasActualChanges)
                    {
                        await DispatcherHelper.RunOnUIThreadAsync(() =>
                        {
                            // _originalValuesをファイルから読み込んだ最新値に更新することで変更トラッキングをリセットする
                            targetVideo.UpdateOriginalValuesFromSnapshot(freshMeta);
                            
                            if (SelectedVideo == targetVideo)
                            {
                                if (publishStatus)
                                {
                                    SetOperationSuccess(targetVideo, LanguageManager.GetString("Msg_NoChanges"));
                                }
                                OnPropertyChanged(nameof(HasPendingChanges));
                            }
                        });
                        return new VideoMetadataOperationResult
                        {
                            Succeeded = true,
                            Message = LanguageManager.GetString("Msg_NoChanges"),
                            TargetPath = targetVideo.FullPath
                        };
                    }

                    // 変更がある場合、最新のファイル内メタデータを元の値として設定してから保存処理を実行する。
                    // これにより、保存処理が最新のディスク情報に基づいて差分を正確に書き込める。
                    await DispatcherHelper.RunOnUIThreadAsync(() =>
                    {
                        targetVideo.UpdateOriginalValuesFromSnapshot(freshMeta);
                    });
                }

                var result = await SaveWindowsPropertiesAsync(targetVideo);

                await DispatcherHelper.RunOnUIThreadAsync(() =>
                {
                    if (result.Succeeded)
                    {
                        targetVideo.ResetMetadataChangeTracking();
                        targetVideo.AdvanceMetadataRevision();
                        targetVideo.IsLoaded = true;
                    }

                    if (SelectedVideo != targetVideo)
                    {
                        return;
                    }

                    if (!publishStatus)
                    {
                        OnPropertyChanged(nameof(HasPendingChanges));
                        return;
                    }

                    if (result.Succeeded)
                    {
                        SetOperationSuccess(targetVideo, DisplayFormatHelper.FormatOperationMessage(result));
                    }
                    else
                    {
                        SetOperationError(targetVideo, DisplayFormatHelper.FormatOperationMessage(result));
                    }

                    OnPropertyChanged(nameof(HasPendingChanges));
                });
                return result;
            }
            catch (Exception ex)
            {
                AppLogger.Error("メタデータの保存に失敗しました", ex, targetVideo.FullPath);
                await DispatcherHelper.RunOnUIThreadAsync(() =>
                {
                    if (publishStatus && SelectedVideo == targetVideo)
                    {
                        SetOperationError(targetVideo, LanguageManager.GetString("Msg_SaveError", ex.Message), ex, targetVideo.FullPath);
                    }
                });
                return new VideoMetadataOperationResult
                {
                    Succeeded = false,
                    Message = LanguageManager.GetString("Msg_SaveError", ex.Message),
                    Details = ex.Message,
                    TargetPath = targetVideo.FullPath
                };
            }
            finally
            {
                try
                {
                    await DispatcherHelper.RunOnUIThreadAsync(targetVideo.EndFileSaveOperation);
                }
                finally { }
            }
        }

        public async Task SaveCoverArtAsync()
        {
            if (SelectedVideo is null)
            {
                return;
            }

            var targetVideo = SelectedVideo;
            await DispatcherHelper.RunOnUIThreadAsync(targetVideo.BeginFileSaveOperation);
            try
            {
                using var busy = _busyOperations.EnterBusy();
                _setError(string.Empty, null, null); // Clear message
                _setSavingStatus(targetVideo, $"{targetVideo.FileName} {LanguageManager.GetString("Status_ImageSaving")}");

                var result = await SaveCoverArtAsync(targetVideo);

                if (result.Succeeded)
                {
                    await DispatcherHelper.RunOnUIThreadAsync(targetVideo.ResetCoverArtChangeTracking);
                    _onCoverArtSaved?.Invoke(targetVideo.FullPath);
                }

                await DispatcherHelper.RunOnUIThreadAsync(() =>
                {
                    if (SelectedVideo != targetVideo)
                    {
                        return;
                    }

                    if (result.Succeeded)
                    {
                        SetOperationSuccess(targetVideo, DisplayFormatHelper.FormatOperationMessage(result));
                    }
                    else
                    {
                        SetOperationError(targetVideo, DisplayFormatHelper.FormatOperationMessage(result));
                    }

                    OnPropertyChanged(nameof(HasPendingChanges));
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("カバー画像の保存に失敗しました", ex, targetVideo.FullPath);
                await DispatcherHelper.RunOnUIThreadAsync(() =>
                {
                    if (SelectedVideo != targetVideo)
                    {
                        return;
                    }

                    SetOperationError(targetVideo, LanguageManager.GetString("Msg_ImageSaveError", ex.Message), ex, targetVideo.FullPath);
                });
            }
            finally
            {
                try
                {
                    await DispatcherHelper.RunOnUIThreadAsync(targetVideo.EndFileSaveOperation);
                }
                finally { }
            }
        }

        public async Task ExportCoverArtAsync()
        {
            var targetVideo = SelectedVideo;
            if (targetVideo is null || !targetVideo.IsImageControlsEnabled)
            {
                return;
            }

            var index = targetVideo.SelectedCoverArtIndex;
            if (index < 0 || index >= targetVideo.CoverArtImages.Count)
            {
                return;
            }

            var image = targetVideo.CoverArtImages[index];
            if (image.Data.Length == 0)
            {
                return;
            }

            try
            {
                var extension = GetImageExtension(image.MimeType);
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                    SuggestedFileName = BuildExportFileName(targetVideo.FileName, index, extension)
                };
                picker.FileTypeChoices.Add(extension[1..].ToUpperInvariant() + " image", new List<string> { extension });

                if (App.MainWindow is not null)
                {
                    var hwnd = WindowNative.GetWindowHandle(App.MainWindow);
                    InitializeWithWindow.Initialize(picker, hwnd);
                }

                var file = await picker.PickSaveFileAsync();
                if (file is null)
                {
                    return;
                }

                await _coverArtExportService.ExportAsync(file, image.Data);
                SetOperationSuccess(targetVideo, LanguageManager.GetString("Msg_CoverImageExported", file.Name));
            }
            catch (Exception ex)
            {
                AppLogger.Error("埋め込み画像の書き出しに失敗しました", ex, targetVideo.FullPath);
                SetOperationError(targetVideo, LanguageManager.GetString("Msg_CoverImageExportFailed", ex.Message), ex, targetVideo.FullPath);
            }
        }

        private static string BuildExportFileName(string videoFileName, int index, string extension)
        {
            var baseName = Path.GetFileNameWithoutExtension(videoFileName);
            return $"{baseName}-cover-{index + 1}{extension}";
        }

        private static string GetImageExtension(string? mimeType)
        {
            return mimeType?.ToLowerInvariant() switch
            {
                "image/png" => ".png",
                "image/webp" => ".webp",
                "image/gif" => ".gif",
                "image/bmp" => ".bmp",
                "image/tiff" => ".tif",
                _ => ".jpg"
            };
        }

        private async Task<VideoMetadataOperationResult> SaveWindowsPropertiesAsync(VideoFileItem item)
        {
            var changedProperties = new List<string>();
            if (item.HasChanges(nameof(VideoFileItem.Title))) changedProperties.Add(MetadataFieldIds.WorkTitle);
            if (item.HasChanges(nameof(VideoFileItem.Participants))) changedProperties.Add(MetadataFieldIds.Participants);
            if (item.HasChanges(nameof(VideoFileItem.Comment))) changedProperties.Add(MetadataFieldIds.Comment);
            if (item.HasChanges(nameof(VideoFileItem.Category))) changedProperties.Add(MetadataFieldIds.Category);
            if (item.HasChanges(nameof(VideoFileItem.CatalogNumber))) changedProperties.Add(MetadataFieldIds.CatalogNumber);
            if (item.HasChanges(nameof(VideoFileItem.Rating))) changedProperties.Add(MetadataFieldIds.Rating);
            if (item.HasChanges(nameof(VideoFileItem.ContentDistributor))) changedProperties.Add(MetadataFieldIds.Label);
            if (item.HasChanges(nameof(VideoFileItem.Publisher))) changedProperties.Add(MetadataFieldIds.Publisher);
            if (item.HasChanges(nameof(VideoFileItem.ReleaseDate))) changedProperties.Add(MetadataFieldIds.ReleaseDate);
            changedProperties.AddRange(item.DirtyCustomMetadataFieldIds);

            if (changedProperties.Count == 0)
            {
                return new VideoMetadataOperationResult { Succeeded = true, Message = LanguageManager.GetString("Msg_NoChanges") };
            }

            await _metadataSaveSemaphore.WaitAsync();
            try
            {
                var metadata = item.CreateCurrentMetadataSnapshot();
                var originalMetadata = item.CreateOriginalMetadataSnapshot();

                var file = await VideoFileStorageService.GetFileAsync(item);
                var result = await _metadataService.SaveMetadataAsync(file, metadata, originalMetadata, changedProperties);
                if (result.Succeeded && result.ReloadedMetadata is not null)
                {
                    MetadataDocumentMapper.ApplyToVideoFileItem(item, MetadataDocumentMapper.FromSnapshot(result.ReloadedMetadata));
                    item.UpdateOriginalValuesFromSnapshot(result.ReloadedMetadata);
                }
                if (result.Succeeded)
                {
                    try
                    {
                        var rootFolder = _getRootFolderPath();
                        if (!string.IsNullOrWhiteSpace(rootFolder))
                        {
                            var fileInfo = new System.IO.FileInfo(item.FullPath);
                            var fileSize = (ulong)fileInfo.Length;
                            var lastWriteTime = fileInfo.LastWriteTimeUtc;
                            var savedMetadata = result.ReloadedMetadata ?? metadata;
                            await MetadataCacheManager.UpdateEntryAsync(rootFolder, item.FullPath, lastWriteTime, fileSize, savedMetadata);
                            _onMetadataUpdated?.Invoke(item.FullPath, fileSize, lastWriteTime, savedMetadata);
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Error("メタデータ保存後のキャッシュ更新に失敗しました", ex, item.FullPath);
                    }
                }
                return result;
            }
            catch (Exception ex)
            {
                AppLogger.Error("メタデータの保存に失敗しました", ex, item.FullPath);
                return new VideoMetadataOperationResult
                {
                    Succeeded = false,
                    Message = LanguageManager.GetString("Msg_SaveError", ex.Message),
                    Details = "保存処理中に予期しないエラーが発生しました。",
                    Errors = new[]
                    {
                        new MetadataSaveError
                        {
                            Kind = MetadataSaveErrorKind.Unknown,
                            Message = "保存処理中に予期しないエラーが発生しました。",
                            TargetPath = item.FullPath,
                            OriginalFilePreserved = false
                        }
                    },
                    ErrorKind = MetadataSaveErrorKind.Unknown,
                    TargetPath = item.FullPath,
                    OriginalFilePreserved = false
                };
            }
            finally
            {
                _metadataSaveSemaphore.Release();
            }
        }

        private async Task<VideoMetadataOperationResult> SaveCoverArtAsync(VideoFileItem item)
        {
            await _metadataSaveSemaphore.WaitAsync();
            try
            {
                var file = await VideoFileStorageService.GetFileAsync(item);
                var result = await _metadataService.SaveCoverArtAsync(file, item.CoverArtImages);

                return result;
            }
            catch (Exception ex)
            {
                AppLogger.Error("カバー画像の保存に失敗しました", ex, item.FullPath);
                return new VideoMetadataOperationResult
                {
                    Succeeded = false,
                    Message = LanguageManager.GetString("Msg_CoverImageSaveFailed"),
                    Details = ex.Message
                };
            }
            finally
            {
                _metadataSaveSemaphore.Release();
            }
        }

        private void SetOperationError(VideoFileItem targetVideo, string message, Exception? ex = null, string? targetPath = null)
            => _setError(DisplayFormatHelper.IncludeFileName(targetVideo.FileName, message), ex, targetPath);

        private void SetOperationSuccess(VideoFileItem targetVideo, string message)
            => _setSuccess(DisplayFormatHelper.IncludeFileName(targetVideo.FileName, message));

        public async Task AddCoverArtImageAsync()
        {
            if (SelectedVideo is not { } targetVideo)
            {
                return;
            }

            var picker = new FileOpenPicker();
            picker.ViewMode = PickerViewMode.Thumbnail;
            picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png");

            if (App.MainWindow is not null)
            {
                var hwnd = WindowNative.GetWindowHandle(App.MainWindow);
                InitializeWithWindow.Initialize(picker, hwnd);
            }

            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            try
            {
                var bytes = await File.ReadAllBytesAsync(file.Path);
                var bitmap = await VideoThumbnailImageProcessor.CreateBitmapImageAsync(bytes);

                targetVideo.CoverArtImages.Add(new CoverArtImageData
                {
                    Data = bytes,
                    MimeType = file.ContentType ?? "image/jpeg",
                    Description = file.Name
                });
                targetVideo.CoverArts.Add(bitmap);
                targetVideo.HasCoverArt = true;
                targetVideo.SelectedCoverArtIndex = targetVideo.CoverArts.Count - 1;
                targetVideo.IsCoverArtDirty = true;

                targetVideo.NotifyCoverArtPropertiesChanged();
                OnPropertyChanged(nameof(HasPendingChanges));
            }
            catch (Exception ex)
            {
                SetOperationError(targetVideo, LanguageManager.GetString("Msg_AddImageFailed", ex.Message), ex, file.Path);
            }
        }

        public async Task ImportCoverArtImageAsync(StorageFile file, bool replaceSelected)
        {
            if (SelectedVideo is not { } targetVideo || file is null)
            {
                return;
            }

            try
            {
                var bytes = await File.ReadAllBytesAsync(file.Path);
                var bitmap = await VideoThumbnailImageProcessor.CreateBitmapImageAsync(bytes);

                var image = new CoverArtImageData
                {
                    Data = bytes,
                    MimeType = file.ContentType ?? "image/jpeg",
                    Description = file.Name
                };
                var selectedIndex = targetVideo.SelectedCoverArtIndex;
                if (replaceSelected
                    && selectedIndex >= 0
                    && selectedIndex < targetVideo.CoverArtImages.Count)
                {
                    targetVideo.CoverArtImages[selectedIndex] = image;
                    targetVideo.CoverArts[selectedIndex] = bitmap;
                }
                else
                {
                    targetVideo.CoverArtImages.Add(image);
                    targetVideo.CoverArts.Add(bitmap);
                    targetVideo.SelectedCoverArtIndex = targetVideo.CoverArts.Count - 1;
                }

                targetVideo.HasCoverArt = true;
                targetVideo.IsCoverArtDirty = true;
                targetVideo.NotifyCoverArtPropertiesChanged();
                OnPropertyChanged(nameof(HasPendingChanges));
            }
            catch (Exception ex)
            {
                SetOperationError(
                    targetVideo,
                    LanguageManager.GetString(replaceSelected
                        ? "Msg_ReplaceImageFailed"
                        : "Msg_AddImageFailed", ex.Message),
                    ex,
                    file.Path);
            }
        }

        public async Task AddGeneratedCoverArtImageAsync(byte[] data, string mimeType, string description)
        {
            if (SelectedVideo is not { } targetVideo || data is null || data.Length == 0)
            {
                return;
            }

            try
            {
                var bitmap = await VideoThumbnailImageProcessor.CreateBitmapImageAsync(data);

                targetVideo.CoverArtImages.Add(new CoverArtImageData
                {
                    Data = data,
                    MimeType = string.IsNullOrWhiteSpace(mimeType) ? "image/png" : mimeType,
                    Description = description
                });
                targetVideo.CoverArts.Add(bitmap);
                targetVideo.HasCoverArt = true;
                targetVideo.SelectedCoverArtIndex = targetVideo.CoverArts.Count - 1;
                targetVideo.IsCoverArtDirty = true;
                targetVideo.NotifyCoverArtPropertiesChanged();
                OnPropertyChanged(nameof(HasPendingChanges));
            }
            catch (Exception ex)
            {
                SetOperationError(targetVideo, LanguageManager.GetString("Msg_AddImageFailed", ex.Message), ex, targetVideo.FullPath);
            }
        }

        public async Task ReplaceCoverArtImageAsync()
        {
            if (SelectedVideo is not { } targetVideo)
            {
                return;
            }

            int index = targetVideo.SelectedCoverArtIndex;
            if (index < 0 || index >= targetVideo.CoverArts.Count)
            {
                return;
            }

            var picker = new FileOpenPicker();
            picker.ViewMode = PickerViewMode.Thumbnail;
            picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png");

            if (App.MainWindow is not null)
            {
                var hwnd = WindowNative.GetWindowHandle(App.MainWindow);
                InitializeWithWindow.Initialize(picker, hwnd);
            }

            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            try
            {
                var bytes = await File.ReadAllBytesAsync(file.Path);
                var bitmap = await VideoThumbnailImageProcessor.CreateBitmapImageAsync(bytes);

                targetVideo.CoverArtImages[index] = new CoverArtImageData
                {
                    Data = bytes,
                    MimeType = file.ContentType ?? "image/jpeg",
                    Description = file.Name
                };
                targetVideo.CoverArts[index] = bitmap;
                targetVideo.IsCoverArtDirty = true;

                targetVideo.NotifyCoverArtPropertiesChanged();
                OnPropertyChanged(nameof(HasPendingChanges));
            }
            catch (Exception ex)
            {
                SetOperationError(targetVideo, LanguageManager.GetString("Msg_ReplaceImageFailed", ex.Message), ex, file.Path);
            }
        }

        public void DeleteCoverArtImage()
        {
            if (SelectedVideo is null)
            {
                return;
            }

            int index = SelectedVideo.SelectedCoverArtIndex;
            if (index < 0 || index >= SelectedVideo.CoverArts.Count)
            {
                return;
            }

            SelectedVideo.CoverArtImages.RemoveAt(index);
            SelectedVideo.CoverArts.RemoveAt(index);
            SelectedVideo.IsCoverArtDirty = true;

            if (SelectedVideo.CoverArts.Count == 0)
            {
                SelectedVideo.HasCoverArt = false;
                SelectedVideo.SelectedCoverArtIndex = -1;
            }
            else
            {
                SelectedVideo.SelectedCoverArtIndex = Math.Min(index, SelectedVideo.CoverArts.Count - 1);
            }

            SelectedVideo.NotifyCoverArtPropertiesChanged();
            OnPropertyChanged(nameof(HasPendingChanges));
        }

        private void SelectedVideo_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(VideoFileItem.HasPendingChanges)
                or nameof(VideoFileItem.HasMetadataChangesNotify)
                or nameof(VideoFileItem.HasCoverArtChangesNotify)
                or nameof(VideoFileItem.IsCoverArtDirty))
            {
                OnPropertyChanged(nameof(HasPendingChanges));
            }
        }
    }
}
