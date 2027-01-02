using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    /// 動画ファイル一覧と詳細情報の状態を管理する ViewModel。
    /// </summary>
    public sealed partial class MainPageViewModel : ViewModelBase
    {
        private ObservableCollection<VideoFileItem> _videos = new();
        private readonly ObservableCollection<VideoFileItem> _selectedVideos = new();
        private VideoFileItem? _selectedVideo;
        private string _folderPath = string.Empty;
        private bool _isBusy;
        private readonly OperationCoordinator _selectionOperations = new();
        private readonly OperationCoordinator _refreshOperations = new();
        private readonly OperationCoordinator _thumbnailOperations = new();
        private readonly OperationCoordinator _busyOperations = new();
        private readonly SemaphoreSlim _metadataReadSemaphore = new(8, 8);
        private readonly SemaphoreSlim _metadataSaveSemaphore = new(1, 1);
        private readonly MetadataLoadCoordinator _metadataLoadCoordinator;
        private readonly IVideoMetadataService _metadataService;
        private readonly IVideoFileService _fileService;
        private readonly IVideoFileOperationsService _fileOperationsService;
        private readonly IVideoCsvExportService _csvExportService;
        private readonly ISettingsService _settingsService;
        private string _statusMessage = string.Empty;
        private bool _hasOperationError;
        private bool _includeSubfolders = true;
        private bool _isThumbnailView;
        private int _thumbnailTileSizeIndex = 1;
        private readonly VideoDetailsViewModel _details;

        private readonly VideoListFilterManager _filterManager = new();
        private readonly List<VideoFileItem> _allVideosList = new();
        private readonly ConcurrentDictionary<string, VideoMetadataSnapshot> _metadataCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, ulong> _fileSizeCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DateTimeOffset> _lastWriteTimeCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim _thumbnailReadSemaphore = new(4, 4);
        private readonly ThumbnailImageCache _thumbnailCache = new();
        private MetadataClipboardContent? _metadataClipboard;

        public MainPageViewModel() : this(ArchivioServiceFactory.Default)
        {
        }

        internal MainPageViewModel(ArchivioServiceFactory services)
            : this(services.MetadataService, services.FileService, services.FileOperationsService,
                services.CsvExportService, services.SettingsService, services.CoverArtExportService)
        {
        }

        internal MainPageViewModel(IVideoMetadataService metadataService, IVideoFileService fileService)
            : this(metadataService, fileService, new VideoFileOperationsService(), new VideoCsvExportService(),
                new MainPageSettingsService(), new CoverArtExportService())
        {
        }

        internal MainPageViewModel(
            IVideoMetadataService metadataService,
            IVideoFileService fileService,
            IVideoFileOperationsService fileOperationsService,
            IVideoCsvExportService csvExportService,
            ISettingsService? settingsService = null,
            CoverArtExportService? coverArtExportService = null)
        {
            _metadataService = metadataService;
            _fileService = fileService;
            _fileOperationsService = fileOperationsService;
            _csvExportService = csvExportService;
            _settingsService = settingsService ?? new MainPageSettingsService();
            _metadataLoadCoordinator = new MetadataLoadCoordinator(_metadataReadSemaphore);
            _busyOperations.BusyChanged += busy => IsBusy = busy;
            var settings = _settingsService.LoadSettings();
            _includeSubfolders = settings.IncludeSubfolders;
            _isThumbnailView = settings.IsThumbnailView;
            _thumbnailTileSizeIndex = Math.Clamp(settings.ThumbnailTileSizeIndex, 0, 3);

            // 前回のフォルダがまだ存在する場合だけ起動時に復元する。
            // 存在しないフォルダは FolderPath に設定しないことで、未選択状態にする。
            if (!string.IsNullOrWhiteSpace(settings.LastFolderPath) && Directory.Exists(settings.LastFolderPath))
            {
                FolderPath = settings.LastFolderPath;
            }

            _details = new VideoDetailsViewModel(
                _metadataService,
                _metadataReadSemaphore,
                _metadataSaveSemaphore,
                busy => IsBusy = busy,
                (msg, ex, path) => SetStatusError(msg, ex, path),
                msg => SetStatusSuccess(msg),
                () => FolderPath,
                (path, size, mtime, meta) =>
                {
                    UpdateMetadataCacheAfterWrite(path, size, mtime, meta);

                    // 詳細画面から保存した後も、一覧が保持している同一作品カードへ
                    // 保存後に再読み込みした値を直ちに反映する。特にReleaseDateTextは
                    // ReleaseDateから表示文字列へ変換されるため、キャッシュ更新だけでは
                    // 既存行の表示が更新されない場合がある。
                    var listItem = _allVideosList.FirstOrDefault(item =>
                        string.Equals(item.FullPath, path, StringComparison.OrdinalIgnoreCase));
                    if (listItem is not null)
                    {
                        ApplyMetadataToItem(listItem, meta);
                    }
                },
                onCoverArtSaved: OnCoverArtSaved,
                coverArtExportService: coverArtExportService,
                setSavingStatus: SetStatusProgress,
                busyOperations: _busyOperations
            );

            // 起動時に非同期でキャッシュのガベージコレクションを実行
            _ = ObserveOperationAsync(Task.Run(async () =>
            {
                try
                {
                    await MetadataCacheManager.GarbageCollectCacheAsync();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("起動時のキャッシュGCに失敗しました", ex);
                }
            }));
        }

        public VideoDetailsViewModel Details => _details;

        public void Dispose()
        {
            _selectionOperations.Dispose();
            _refreshOperations.Dispose();
            _thumbnailOperations.Dispose();
            _busyOperations.Dispose();
            _details.Dispose();
        }

        public ObservableCollection<VideoFileItem> Videos
        {
            get => _videos;
            set
            {
                if (SetProperty(ref _videos, value))
                {
                    OnPropertyChanged(nameof(CanExportCsv));
                }
            }
        }

        public IReadOnlyList<VideoFileItem> SelectedVideos => _selectedVideos;

        public void SetSelectedVideos(IEnumerable<VideoFileItem> videos, VideoFileItem? activeVideo)
        {
            ArgumentNullException.ThrowIfNull(videos);

            var selection = videos.Distinct().ToList();
            if (activeVideo is not null && !selection.Contains(activeVideo))
            {
                selection.Add(activeVideo);
            }

            if (!_selectedVideos.SequenceEqual(selection))
            {
                _selectedVideos.Clear();
                foreach (var video in selection)
                {
                    _selectedVideos.Add(video);
                }
            }

            SelectedVideo = activeVideo ?? selection.LastOrDefault();
            OnPropertyChanged(nameof(SelectedVideos));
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
                    if (value is null)
                    {
                        _selectedVideos.Clear();
                        OnPropertyChanged(nameof(SelectedVideos));
                    }
                    else if (!_selectedVideos.Contains(value))
                    {
                        _selectedVideos.Clear();
                        _selectedVideos.Add(value);
                        OnPropertyChanged(nameof(SelectedVideos));
                    }

                    var selectionOperation = _selectionOperations.Start();
                    if (_selectedVideo is not null)
                    {
                        _selectedVideo.PropertyChanged += SelectedVideo_PropertyChanged;
                    }

                    // ファイル処理中に別の項目を選択しても、処理状況を上書きしない。
                    // 通常の選択変更時は従来どおり前のメッセージを消す。
                    if (!IsBusy)
                    {
                        StatusMessage = string.Empty;
                        HasOperationError = false;
                    }

                    _details.SelectedVideo = value;

                    OnPropertyChanged(nameof(HasPendingChanges));
                    OnPropertyChanged(nameof(IsVideoSelected));
                    NotifySelectedVideoActionProperties();
                    OnPropertyChanged(nameof(DetailedPanelVisibility));
                    _ = ObserveOperationAsync(LoadSelectedVideoAsync(selectionOperation));
                }
            }
        }

        public string FolderPath
        {
            get => _folderPath;
            set
            {
                if (SetProperty(ref _folderPath, value))
                {
                    // フォルダが変わったときだけキャッシュをクリア
                    MediaProbeService.ClearCache();
                    _fileService.ClearEnumerationCache();
                    UpdateWindowTitle();
                }
            }
        }

        private void UpdateWindowTitle()
        {
            if (App.MainWindow is not null)
            {
                App.MainWindow.DispatcherQueue.TryEnqueue(() =>
                {
                    App.MainWindow.Title = string.IsNullOrWhiteSpace(FolderPath)
                        ? "Archivio"
                        : $"Archivio - {FolderPath}";
                });
            }
        }

        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(CanPasteMetadata));
                }
            }
        }

        public bool IncludeSubfolders
        {
            get => _includeSubfolders;
            set => SetProperty(ref _includeSubfolders, value);
        }

        public string StatusMessage
        {
            get => _statusMessage;
            private set
            {
                if (SetProperty(ref _statusMessage, value))
                {
                    OnPropertyChanged(nameof(StatusMessageVisibility));
                }
            }
        }

        public bool HasOperationError
        {
            get => _hasOperationError;
            private set
            {
                if (SetProperty(ref _hasOperationError, value))
                {
                    OnPropertyChanged(nameof(StatusMessageVisibility));
                }
            }
        }

        public Visibility StatusMessageVisibility => string.IsNullOrWhiteSpace(StatusMessage) ? Visibility.Collapsed : Visibility.Visible;

        public bool HasPendingChanges => SelectedVideo?.HasPendingChanges ?? false;

        public bool IsVideoSelected => SelectedVideo is not null && !SelectedVideo.IsDeleted;

        public bool CanStartVideoFileActions => IsVideoSelected && SelectedVideo?.IsFileSaveInProgress != true;

        public bool CanAddCoverArt => CanStartVideoFileActions;

        public bool CanModifyCoverArt => CanStartVideoFileActions && SelectedVideo?.IsImageControlsEnabled == true;

        public bool CanSaveCoverArt => CanStartVideoFileActions && SelectedVideo?.HasCoverArtChangesNotify == true;

        public bool CanExportCoverArt => CanStartVideoFileActions && SelectedVideo?.IsImageControlsEnabled == true;

        public bool CanSaveMetadata => CanStartVideoFileActions && SelectedVideo?.HasMetadataChangesNotify == true;

        public bool CanPasteMetadata => _metadataClipboard is not null
            && SelectedVideos.Count > 0
            && SelectedVideos.All(video => !video.IsFileSaveInProgress && !video.IsDeleted);

        public Visibility DetailedPanelVisibility => IsVideoSelected ? Visibility.Visible : Visibility.Collapsed;

        public void SetPlaybackError(string message)
        {
            SetStatusError(message);
        }

        public void SetOperationProgress(string message)
        {
            HasOperationError = false;
            StatusMessage = message;
        }

        public void SetOperationSuccess(string message)
        {
            SetStatusSuccess(message);
        }

        public void SetOperationError(string message)
        {
            SetStatusError(message);
        }

        public void RefreshLocalizedText()
        {
            foreach (var item in _allVideosList)
            {
                item.RefreshLocalizedText();
            }
        }

        public string FilterText
        {
            get => _filterManager.FilterText;
            set
            {
                if (_filterManager.FilterText != value)
                {
                    _filterManager.FilterText = value;
                    OnPropertyChanged();
                    ApplyFilterAndSort();
                }
            }
        }

        public List<string> GetUniqueValuesForProperty(string propertyName)
        {
            return _filterManager.GetUniqueValuesForProperty(_allVideosList, propertyName);
        }

        public HashSet<string>? GetColumnFilterValues(string propertyName)
        {
            return _filterManager.GetColumnFilterValues(propertyName);
        }

        public void SetColumnFilterValues(string propertyName, List<string> allowedValues)
        {
            _filterManager.SetColumnFilterValues(propertyName, allowedValues);
            ApplyFilterAndSort();
        }

        public void ClearColumnFilter(string propertyName)
        {
            _filterManager.ClearColumnFilter(propertyName);
            ApplyFilterAndSort();
        }

        public void Sort(string column, bool ascending)
        {
            _filterManager.Sort(column, ascending);
            ApplyFilterAndSort();
        }

        private void ApplyFilterAndSort()
        {
            var resultList = _filterManager.Apply(_allVideosList).ToList();
            var previouslySelected = SelectedVideo;
            var visibleSelection = SelectedVideos.Where(resultList.Contains).ToList();

            Videos = new ObservableCollection<VideoFileItem>(resultList);
            var activeSelection = previouslySelected is not null && visibleSelection.Contains(previouslySelected)
                ? previouslySelected
                : visibleSelection.LastOrDefault();
            SetSelectedVideos(visibleSelection, activeSelection);
        }

        public bool CanExportCsv => Videos is not null && Videos.Count > 0;

        public async Task ChooseFolderAsync()
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");

            if (App.MainWindow is not null)
            {
                var hwnd = WindowNative.GetWindowHandle(App.MainWindow);
                InitializeWithWindow.Initialize(picker, hwnd);
            }

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null)
            {
                return;
            }

            FolderPath = folder.Path;
            var settings = _settingsService.LoadSettings();
            settings.LastFolderPath = FolderPath;
            _settingsService.SaveSettings(settings);

            Videos = new ObservableCollection<VideoFileItem>();
            SelectedVideo = null;
            await RefreshFilesAsync();
        }

        public async Task OpenFolderFromLaunchArgumentAsync(string folderArgument)
        {
            ArgumentNullException.ThrowIfNull(folderArgument);
            var folderPath = folderArgument.Trim();
            if (folderPath.Length >= 2 && folderPath[0] == '"' && folderPath[^1] == '"')
            {
                folderPath = folderPath[1..^1];
            }

            try
            {
                var folder = await StorageFolder.GetFolderFromPathAsync(folderPath);
                FolderPath = folder.Path;

                var settings = _settingsService.LoadSettings();
                settings.LastFolderPath = FolderPath;
                _settingsService.SaveSettings(settings);

                Videos = new ObservableCollection<VideoFileItem>();
                SelectedVideo = null;
                await RefreshFilesAsync();
            }
            catch (Exception ex)
            {
                SetStatusError(
                    LanguageManager.GetString("Msg_LaunchFolderOpenFailed", folderPath),
                    ex,
                    folderPath);
            }
        }

        public async Task RefreshFilesAsync()
        {
            if (string.IsNullOrWhiteSpace(FolderPath))
            {
                return;
            }

            // 一覧を作り直すと、更新中の項目を別インスタンスへ置き換えて
            // ファイル単位の更新ロックを回避できてしまうため、完了まで待つ。
            if (_allVideosList.Any(item => item.IsFileSaveInProgress))
            {
                return;
            }

            // 再読み込み時は外部での変更（ファイルの追加・削除・移動など）を反映するため、ファイルスキャンキャッシュをクリア
            _fileService.ClearEnumerationCache();

            var refreshOperation = _refreshOperations.Start();
            var cancellationToken = refreshOperation.Token;
            using var busy = _busyOperations.EnterBusy();
            HasOperationError = false;
            StatusMessage = LanguageManager.GetString("Msg_SearchingVideos");
            var refreshTimer = Stopwatch.StartNew();
            try
            {
                _metadataCache.Clear();
                _fileSizeCache.Clear();
                _lastWriteTimeCache.Clear();

                // 永続化キャッシュの読み込み
                var cache = await MetadataCacheManager.LoadCacheAsync(FolderPath);
                if (!MetadataCachePolicy.IsFolderCacheFresh(cache, DateTime.UtcNow))
                {
                    if (cache is not null)
                    {
                        AppLogger.Info("期限切れのメタデータキャッシュを再検証します", FolderPath);
                    }

                    cache = null;
                }
                AppLogger.Info($"動画一覧: キャッシュ読み込み完了 ({refreshTimer.ElapsedMilliseconds} ms)", FolderPath);

                var folder = await StorageFolder.GetFolderFromPathAsync(FolderPath);
                var filePaths = await _fileService.EnumerateVideoFilePathsAsync(folder, IncludeSubfolders, cancellationToken);
                PruneThumbnailCache(filePaths);
                AppLogger.Info($"動画一覧: ファイル列挙完了 ({filePaths.Count} 件, {refreshTimer.ElapsedMilliseconds} ms)", FolderPath);

                var processedItems = new VideoFileItem[filePaths.Count];
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount * 2),
                    CancellationToken = cancellationToken
                };

                await Parallel.ForAsync(0, filePaths.Count, parallelOptions, async (i, ct) =>
                {
                    var filePath = filePaths[i];
                    try
                    {
                        var item = new VideoFileItem(filePath);

                        // キャッシュヒットの判定
                        if (cache != null && cache.Entries.TryGetValue(filePath, out var cachedEntry))
                        {
                            try
                            {
                                var fileInfo = new System.IO.FileInfo(filePath);
                                if (fileInfo.Exists)
                                {
                                    var currentSize = (ulong)fileInfo.Length;
                                    var currentModified = fileInfo.LastWriteTimeUtc;

                                    // サイズと最終更新日時が完全に一致した場合だけ再利用する。
                                    // 時刻の丸めを許容すると、短時間の保存を見落として古いタグを表示する。
                                    if (MetadataCachePolicy.IsCurrent(cachedEntry, fileInfo))
                                    {
                                        _fileSizeCache[filePath] = cachedEntry.FileSize;
                                        _metadataCache[filePath] = cachedEntry.Metadata;
                                        _lastWriteTimeCache[filePath] = cachedEntry.LastWriteTime;

                                        // キャッシュされたメタデータも、ファイルから再取得した場合と
                                        // 同じ表示用の適用処理を通す。ここで直接設定すると、例えば
                                        // AAC(Advanced Audio Codec) が AAC のように正規化されず、
                                        // ファイル選択時に一覧の表示が変わってしまう。
                                        var metadata = cachedEntry.Metadata;
                                        ApplyMetadataToItem(item, metadata);
                                        item.IsLoaded = true;
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                            AppLogger.Error("キャッシュ整合性検証中にエラーが発生しました", ex, filePath);
                            }
                        }

                        processedItems[i] = item;
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Error("動画の基本情報の読み込みに失敗しました", ex, filePath);
                    }
                });

                var items = new ObservableCollection<VideoFileItem>();
                foreach (var item in processedItems)
                {
                    if (item != null)
                    {
                        items.Add(item);
                    }
                }

                Videos = items;
                _allVideosList.Clear();
                _allVideosList.AddRange(items);
                _filterManager.ClearAllFilters();
                OnPropertyChanged(nameof(FilterText));
                OnPropertyChanged(nameof(CanExportCsv));
                SelectedVideo = null;

                StatusMessage = LanguageManager.GetString("Msg_LoadedVideos", items.Count);
                AppLogger.Info($"動画一覧: 一覧表示準備完了 ({items.Count} 件, {refreshTimer.ElapsedMilliseconds} ms)", FolderPath);
                _ = ObserveOperationAsync(LoadThumbnailsAsync(items, cancellationToken));
                _ = ObserveOperationAsync(LoadRemainingDataAsync(items, cancellationToken));
            }
            catch (OperationCanceledException)
            {
                StatusMessage = LanguageManager.GetString("Msg_LoadingCancelled");
            }
            catch (Exception ex)
            {
                AppLogger.Error("動画一覧の読み込みに失敗しました", ex, FolderPath);
                Videos = new ObservableCollection<VideoFileItem>();
                _allVideosList.Clear();
                _filterManager.ClearAllFilters();
                SelectedVideo = null;
                OnPropertyChanged(nameof(CanExportCsv));
                SetStatusError(LanguageManager.GetString("Msg_LoadFailed"), ex);
            }
        }

        public void CancelRefresh()
        {
            _refreshOperations.Cancel();
        }

        public async Task ClearCurrentFolderCacheAsync()
        {
            if (string.IsNullOrWhiteSpace(FolderPath))
            {
                return;
            }

            // キャッシュ削除前に、実行中のバックグラウンド処理（上書き保存を伴う）を確実にキャンセル
            CancelRefresh();

            using var busy = _busyOperations.EnterBusy();
            try
            {
                await MetadataCacheManager.ClearCacheForFolderAsync(FolderPath);
                _metadataCache.Clear();
                _fileSizeCache.Clear();
                _lastWriteTimeCache.Clear();
                _thumbnailCache.Clear();
                MediaProbeService.ClearCache();
                SetStatusSuccess(LanguageManager.GetString("Msg_CacheCleared"));
                await RefreshFilesAsync();
            }
            catch (Exception ex)
            {
                SetStatusError(LanguageManager.GetString("Msg_CacheClearFailed", ex.Message), ex, FolderPath);
            }
        }

        public Task RenameVideoAsync(VideoFileItem item, string newName)
            => RenameVideoCoreAsync(item, newName, publishStatus: true);

        public Task<(bool Succeeded, string? ErrorMessage)> RenameVideoForBatchAsync(VideoFileItem item, string newName)
            => RenameVideoCoreAsync(item, newName, publishStatus: false);

        private async Task<(bool Succeeded, string? ErrorMessage)> RenameVideoCoreAsync(VideoFileItem item, string newName, bool publishStatus)
        {
            if (string.IsNullOrWhiteSpace(newName))
            {
                return (false, "A new file name is required.");
            }

            if (item.IsFileSaveInProgress || item.IsDeleted)
            {
                return (false, "The file is currently being updated.");
            }

            var oldPath = item.FullPath;
            StorageFile? file = null;
            item.BeginFileSaveOperation();
            using var busy = _busyOperations.EnterBusy();
            try
            {
                file = await VideoFileStorageService.GetFileAsync(item);
                if (string.Equals(newName, file.Name, StringComparison.Ordinal))
                {
                    return (true, null);
                }

                if (publishStatus)
                {
                    HasOperationError = false;
                }

                await _fileOperationsService.RenameAsync(file, newName);
                item.UpdatePath(file.Path);

                // キャッシュの更新
                try
                {
                    if (!string.IsNullOrWhiteSpace(FolderPath))
                    {
                        var newPath = file.Path;
                        var fileInfo = new System.IO.FileInfo(newPath);
                        var fileSize = (ulong)fileInfo.Length;
                        var lastWriteTime = fileInfo.LastWriteTimeUtc;
                        var currentMetadata = item.CreateCurrentMetadataSnapshot();

                        // メモリキャッシュのキーも更新
                        if (_metadataCache.TryRemove(oldPath, out var cachedMeta))
                        {
                            _metadataCache[newPath] = cachedMeta;
                        }

                        _thumbnailCache.Remove(oldPath);
                        _thumbnailCache.Remove(newPath);
                        if (_fileSizeCache.TryRemove(oldPath, out _))
                        {
                            _fileSizeCache[newPath] = fileSize;
                        }

                        await MetadataCacheManager.RenameEntryAsync(FolderPath, oldPath, newPath, lastWriteTime, fileSize, currentMetadata);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("ファイル名変更後のキャッシュ更新に失敗しました", ex, item.FullPath);
                }

                if (publishStatus)
                {
                    SetStatusSuccess(LanguageManager.GetString("Msg_RenameSuccess"));
                }

                return (true, null);
            }
            catch (Exception ex)
            {
                if (file is not null)
                {
                    item.UpdatePath(file.Path);
                }

                if (publishStatus)
                {
                    SetStatusError(LanguageManager.GetString("Msg_RenameFailed", ex.Message), ex, item.FullPath);
                }
                else
                {
                    AppLogger.Error("ファイル名の変更に失敗しました", ex, item.FullPath);
                }

                return (false, ex.Message);
            }
            finally
            {
                item.EndFileSaveOperation();
            }
        }

        public async Task DeleteVideoAsync(VideoFileItem item)
        {
            if (item == null || item.IsFileSaveInProgress)
            {
                return;
            }

            var pathToRemove = item.FullPath;
            item.BeginFileSaveOperation();
            using var busy = _busyOperations.EnterBusy();

            HasOperationError = false;
            try
            {
                if (item.IsDeleted || !File.Exists(pathToRemove))
                {
                    throw new FileNotFoundException("削除対象のファイルが見つかりません。", pathToRemove);
                }

                var file = await VideoFileStorageService.GetFileAsync(item);
                await _fileOperationsService.DeleteAsync(file);
                item.IsDeleted = true;
                if (SelectedVideo == item)
                {
                    SelectedVideo = null;
                }
                _allVideosList.Remove(item);
                Videos.Remove(item);

                // キャッシュの削除
                try
                {
                    _metadataCache.TryRemove(pathToRemove, out _);
                    _fileSizeCache.TryRemove(pathToRemove, out _);
                    _lastWriteTimeCache.TryRemove(pathToRemove, out _);
                    _thumbnailCache.Remove(pathToRemove);

                    if (!string.IsNullOrWhiteSpace(FolderPath))
                    {
                        await MetadataCacheManager.RemoveEntryAsync(FolderPath, pathToRemove);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("ファイル削除後のキャッシュ更新に失敗しました", ex, pathToRemove);
                }

                SetStatusSuccess(LanguageManager.GetString("Msg_DeleteSuccess"));
            }
            catch (Exception ex)
            {
                SetStatusError(LanguageManager.GetString("Msg_DeleteFailed", ex.Message), ex, item.FullPath);
            }
            finally
            {
                item.EndFileSaveOperation();
            }
        }

        public async Task ReMuxVideoAsync(VideoFileItem item)
        {
            if (item == null)
            {
                return;
            }

            if (item.IsFileSaveInProgress || item.IsDeleted)
            {
                return;
            }

            item.BeginFileSaveOperation();
            using var busy = _busyOperations.EnterBusy();
            HasOperationError = false;
            StatusMessage = LanguageManager.GetString("Msg_ReMuxing", item.FileName);
            string? failureMessage = null;
            Exception? failureException = null;

            try
            {
                // 新しく作成されたファイルを直接ロードして挿入する
                var sourceFile = await VideoFileStorageService.GetFileAsync(item);
                var newFile = await _fileOperationsService.ReMuxAsync(sourceFile);
                await CopyEmbeddedMetadataAfterRemuxAsync(sourceFile, newFile);
                var newItem = new VideoFileItem(newFile.Path);

                // 基本情報のロード
                await LoadBasicInfoAsync(newItem);

                // 一覧へ追加して選択状態を変更する前に、出力ファイル自身から
                // タグと技術情報を読み込んでおく。選択変更時の読み込みと競合すると、
                // 古い空スナップショットが後から適用される場合がある。
                var loaded = await LoadWindowsPropertiesAsync(newItem, force: true);

                // UIスレッド上で既存のコレクションへ直接挿入（フォルダ再検索を完全にスキップ）
                await DispatcherHelper.RunOnUIThreadAsync(() =>
                {
                    var indexInAll = _allVideosList.IndexOf(item);
                    if (indexInAll >= 0)
                    {
                        _allVideosList.Insert(indexInAll + 1, newItem);
                    }
                    else
                    {
                        _allVideosList.Add(newItem);
                    }

                    var indexInVideos = Videos.IndexOf(item);
                    if (indexInVideos >= 0)
                    {
                        Videos.Insert(indexInVideos + 1, newItem);
                    }
                    else
                    {
                        Videos.Add(newItem);
                    }

                    // 新しく作成された動画を選択状態にする
                    SelectedVideo = newItem;
                    newItem.IsLoaded = loaded;
                });

                // 再MUXで追加した項目は通常のフォルダ読み込みを経ていないため、
                // 一覧用サムネイルもここで明示的に開始する。
                _ = ObserveOperationAsync(LoadThumbnailAsync(newItem, Videos, CancellationToken.None));

                // 読み込み済みのメタデータをフォルダキャッシュへ保存する。
                if (loaded)
                {
                    await SaveCurrentFolderCacheAsync();
                }

                SetStatusSuccess(LanguageManager.GetString("Msg_ReMuxSuccess"));
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 2)
            {
                failureMessage = LanguageManager.GetString("Msg_FFmpegMissing");
                failureException = ex;
            }
            catch (FfmpegProcessStartException ex)
            {
                var message = LanguageManager.GetString("Msg_FFmpegProcessError");
                failureMessage = LanguageManager.GetString("Msg_ReMuxFailed", message);
                failureException = ex;
            }
            catch (FfmpegExecutionException ex)
            {
                var message = LanguageManager.GetString("Msg_FFmpegExitError", ex.ExitCode, ex.ErrorText);
                failureMessage = LanguageManager.GetString("Msg_ReMuxFailed", message);
                failureException = ex;
            }
            catch (FfmpegProcessTimeoutException ex)
            {
                failureMessage = LanguageManager.GetString("Msg_ReMuxFailed", LanguageManager.GetString("Msg_FFmpegTimeout"));
                failureException = ex;
            }
            catch (Exception ex)
            {
                failureMessage = LanguageManager.GetString("Msg_ReMuxFailed", ex.Message);
                failureException = ex;
            }
            finally
            {
                item.EndFileSaveOperation();
                if (failureMessage is not null)
                {
                    // FFmpegは失敗時にも出力先を作成することがあるため、
                    // ロック解除後に再スキャンして不完全な出力も一覧へ反映する。
                    await RefreshFilesAsync();
                    var refreshedTarget = _allVideosList.FirstOrDefault(candidate =>
                        string.Equals(candidate.FullPath, item.FullPath, StringComparison.OrdinalIgnoreCase));
                    if (refreshedTarget is not null)
                    {
                        SelectedVideo = refreshedTarget;
                    }

                    SetStatusError(failureMessage, failureException, item.FullPath);
                }
            }
        }

        /// <summary>
        /// FFmpegのメタデータマッピングに依存せず、元ファイルのArchivioメタデータと
        /// カバー画像をTagLib経由で再保存する。特にMP4のcom.archivio独自Boxや、
        /// MKVのARCHIVIO_METADATA_JSONはFFmpegが保持しない場合があるため、出力後に
        /// アプリ側で移送する。
        /// </summary>
        private async Task CopyEmbeddedMetadataAfterRemuxAsync(StorageFile sourceFile, StorageFile destinationFile)
        {
            var sourceResult = await _metadataService.LoadEmbeddedMetadataAsync(sourceFile);
            var writableFieldIds = MetadataFieldCatalog.All.Select(field => field.Id).ToArray();

            var metadataResult = await _metadataService.SaveMetadataAsync(
                destinationFile,
                sourceResult.Metadata,
                originalMetadata: null,
                writableFieldIds);
            if (!metadataResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"再MUX後の埋め込みタグの再保存に失敗しました。{Environment.NewLine}{metadataResult.Details}");
            }

            var coverArtImages = await _metadataService.LoadCoverArtImagesAsync(sourceFile);
            if (coverArtImages.Count == 0)
            {
                return;
            }

            // メタデータ保存は作業ファイルの置換を行うため、画像保存時は最新の
            // StorageFileを取り直す。
            var currentDestination = await StorageFile.GetFileFromPathAsync(destinationFile.Path);
            var coverResult = await _metadataService.SaveCoverArtAsync(currentDestination, coverArtImages);
            if (!coverResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"再MUX後のカバー画像の再保存に失敗しました。{Environment.NewLine}{coverResult.Details}");
            }
        }

        private async Task LoadAllPropertiesSequentiallyAsync(ObservableCollection<VideoFileItem> items, CancellationToken cancellationToken)
        {
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Min(8, Math.Max(1, items.Count)),
                CancellationToken = cancellationToken
            };

            try
            {
                await Parallel.ForEachAsync(items, options, async (item, ct) =>
                {
                    if (Videos != items || !NeedsTechnicalMetadataRefresh(item))
                    {
                        return;
                    }

                    try
                    {
                        var loaded = await LoadWindowsPropertiesAsync(
                            item,
                            force: true,
                            cancellationToken: ct);

                        if (!loaded || Videos != items)
                        {
                            return;
                        }

                        await DispatcherHelper.RunOnUIThreadAsync(() =>
                        {
                            item.IsLoaded = true;
                        });
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Error("バックグラウンドでのメタデータ読み込みに失敗しました", ex, item.FullPath);
                    }
                });

                if (Videos == items && !cancellationToken.IsCancellationRequested)
                {
                    await SaveCurrentFolderCacheAsync();
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        internal static bool NeedsTechnicalMetadataRefresh(VideoFileItem item)
        {
            return string.IsNullOrWhiteSpace(item.FrameRate)
                || string.IsNullOrWhiteSpace(item.VideoBitrate)
                || string.IsNullOrWhiteSpace(item.VideoCompression)
                || (item.TechnicalInfo.AudioStreams.Count > 0 && string.IsNullOrWhiteSpace(item.AudioFormat));
        }

        public bool IsThumbnailView
        {
            get => _isThumbnailView;
            set
            {
                if (SetProperty(ref _isThumbnailView, value))
                {
                    OnPropertyChanged(nameof(IsDetailView));
                    OnPropertyChanged(nameof(DetailViewVisibility));
                    OnPropertyChanged(nameof(ThumbnailViewVisibility));
                }
            }
        }

        public bool IsDetailView => !IsThumbnailView;

        public int ThumbnailTileSizeIndex
        {
            get => _thumbnailTileSizeIndex;
            set
            {
                var normalizedValue = Math.Clamp(value, 0, 3);
                if (SetProperty(ref _thumbnailTileSizeIndex, normalizedValue))
                {
                    OnPropertyChanged(nameof(ThumbnailTileWidth));
                    OnPropertyChanged(nameof(ThumbnailImageHeight));
                    OnPropertyChanged(nameof(ThumbnailImageRowHeight));
                }
            }
        }

        public double ThumbnailTileWidth => ThumbnailTileSizeIndex switch
        {
            0 => 140,
            2 => 240,
            3 => 300,
            _ => 180
        };

        public double ThumbnailImageHeight => ThumbnailTileSizeIndex switch
        {
            0 => 120,
            2 => 210,
            3 => 260,
            _ => 160
        };

        public GridLength ThumbnailImageRowHeight => new(ThumbnailImageHeight);

        public Visibility DetailViewVisibility => IsDetailView ? Visibility.Visible : Visibility.Collapsed;

        public Visibility ThumbnailViewVisibility => IsThumbnailView ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>
        /// 一覧表示後に基本情報とメタデータを補完する。
        /// 外付けドライブでも、詳細情報の取得を一覧表示から切り離す。
        /// </summary>
        private async Task LoadRemainingDataAsync(ObservableCollection<VideoFileItem> items, CancellationToken cancellationToken)
        {
            try
            {
                await LoadBasicInfoInBackgroundAsync(items, cancellationToken);
                await LoadAllPropertiesSequentiallyAsync(items, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task LoadThumbnailsAsync(ObservableCollection<VideoFileItem> items, CancellationToken cancellationToken)
        {
            try
            {
                var tasks = items.Select(item => LoadThumbnailAsync(item, items, cancellationToken));
                await Task.WhenAll(tasks);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void PruneThumbnailCache(IReadOnlyCollection<string> currentPaths)
        {
            _thumbnailCache.Retain(currentPaths);
        }

        private void OnCoverArtSaved(string path)
        {
            _thumbnailCache.Remove(path);
            _metadataCache.TryRemove(path, out _);
            _fileSizeCache.TryRemove(path, out _);
            _lastWriteTimeCache.TryRemove(path, out _);

            if (!string.IsNullOrWhiteSpace(FolderPath))
            {
                _ = ObserveOperationAsync(MetadataCacheManager.RemoveEntryAsync(FolderPath, path));
            }

            var item = Videos.FirstOrDefault(video =>
                string.Equals(video.FullPath, path, StringComparison.OrdinalIgnoreCase));
            if (item is not null)
            {
                _ = ObserveOperationAsync(LoadBasicInfoAsync(item));
                var operation = _thumbnailOperations.Start();
                _ = ObserveOperationAsync(LoadThumbnailAsync(item, Videos, operation.Token));

                // 画像保存後は、保存ボタン・追加ボタンを即時に再評価する。
                // 特に全画像削除後の保存では、HasCoverArt=false への遷移通知だけに
                // 依存すると、画面側のボタン状態が古いまま残ることがある。
                if (SelectedVideo == item)
                {
                    OnPropertyChanged(nameof(HasPendingChanges));
                    NotifySelectedVideoActionProperties();
                }
            }
        }

        private static (bool Exists, ulong FileSize, DateTimeOffset LastWriteTime) GetThumbnailFileState(string path)
        {
            var fileInfo = new FileInfo(path);
            if (!fileInfo.Exists)
            {
                return (false, 0, default);
            }

            return ((true, (ulong)fileInfo.Length, new DateTimeOffset(fileInfo.LastWriteTimeUtc)));
        }

        private static bool IsCurrentThumbnailCacheEntry(
            ThumbnailCacheEntry entry,
            (bool Exists, ulong FileSize, DateTimeOffset LastWriteTime) fileState)
        {
            return fileState.Exists
                && entry.FileSize == fileState.FileSize
                && entry.LastWriteTime == fileState.LastWriteTime;
        }

        private async Task ApplyThumbnailCacheEntryAsync(VideoFileItem item, ThumbnailCacheEntry entry)
        {
            if (entry.LoadFailed)
            {
                await DispatcherHelper.RunOnUIThreadAsync(() =>
                {
                    item.ThumbnailImage = null;
                    item.ThumbnailLoadFailed = true;
                    item.IsThumbnailLoading = false;
                });
                return;
            }

            if (entry.ImageData.Length == 0)
            {
                await DispatcherHelper.RunOnUIThreadAsync(() =>
                {
                    item.ThumbnailImage = null;
                    item.ThumbnailLoadFailed = false;
                    item.IsThumbnailLoading = false;
                });
                return;
            }

            await SetThumbnailImageAsync(item, entry.ImageData);
        }

        private async Task SetThumbnailImageAsync(VideoFileItem item, byte[] imageData)
        {
            await DispatcherHelper.RunOnUIThreadAsync(async () =>
            {
                try
                {
                    var bitmap = await VideoThumbnailImageProcessor.CreateBitmapImageAsync(imageData, decodePixelWidth: 360, decodePixelHeight: 320);
                    item.ThumbnailImage = bitmap;
                    item.ThumbnailLoadFailed = false;
                    item.IsThumbnailLoading = false;
                }
                catch
                {
                    item.ThumbnailImage = null;
                    item.ThumbnailLoadFailed = true;
                    item.IsThumbnailLoading = false;
                }
            });
        }

        private async Task LoadThumbnailAsync(
            VideoFileItem item,
            ObservableCollection<VideoFileItem> items,
            CancellationToken cancellationToken)
        {
            await _thumbnailReadSemaphore.WaitAsync(cancellationToken);
            try
            {
                await DispatcherHelper.RunOnUIThreadAsync(() =>
                {
                    item.ThumbnailImage = null;
                    item.ThumbnailLoadFailed = false;
                    item.IsThumbnailLoading = true;
                });

                var fileState = await Task.Run(() => GetThumbnailFileState(item.FullPath), cancellationToken);
                if (!fileState.Exists)
                {
                    if (Videos == items)
                    {
                        await DispatcherHelper.RunOnUIThreadAsync(() =>
                        {
                            item.ThumbnailImage = null;
                            item.ThumbnailLoadFailed = false;
                            item.IsThumbnailLoading = false;
                        });
                    }

                    return;
                }

                if (_thumbnailCache.TryGet(item.FullPath, out var cachedEntry)
                    && IsCurrentThumbnailCacheEntry(cachedEntry, fileState))
                {
                    if (Videos == items)
                    {
                        await ApplyThumbnailCacheEntryAsync(item, cachedEntry);
                    }

                    return;
                }

                var file = await VideoFileStorageService.GetFileAsync(item);
                var coverArt = await _metadataService.LoadThumbnailImageAsync(file, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                if (Videos != items)
                {
                    return;
                }

                if (coverArt is null)
                {
                    var emptyEntry = new ThumbnailCacheEntry
                    {
                        FileSize = fileState.FileSize,
                        LastWriteTime = fileState.LastWriteTime
                    };
                    _thumbnailCache.Set(item.FullPath, emptyEntry);

                    await DispatcherHelper.RunOnUIThreadAsync(() =>
                    {
                        item.ThumbnailImage = null;
                        item.ThumbnailLoadFailed = false;
                        item.IsThumbnailLoading = false;
                    });
                    return;
                }

                var imageData = coverArt.Data;
                var loadedEntry = new ThumbnailCacheEntry
                {
                    FileSize = fileState.FileSize,
                    LastWriteTime = fileState.LastWriteTime,
                    ImageData = imageData
                };
                _thumbnailCache.Set(item.FullPath, loadedEntry);

                await ApplyThumbnailCacheEntryAsync(item, loadedEntry);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                AppLogger.Error("一覧用サムネイルの読み込みに失敗しました", ex, item.FullPath);
                if (Videos == items)
                {
                    var fileState = await Task.Run(() => GetThumbnailFileState(item.FullPath));
                    if (fileState.Exists)
                    {
                        _thumbnailCache.Set(item.FullPath, new ThumbnailCacheEntry
                        {
                            FileSize = fileState.FileSize,
                            LastWriteTime = fileState.LastWriteTime,
                            LoadFailed = true
                        });
                    }

                    await DispatcherHelper.RunOnUIThreadAsync(() =>
                    {
                        item.ThumbnailImage = null;
                        item.ThumbnailLoadFailed = true;
                        item.IsThumbnailLoading = false;
                    });
                }
            }
            finally
            {
                _thumbnailReadSemaphore.Release();
            }
        }

        private async Task LoadBasicInfoInBackgroundAsync(ObservableCollection<VideoFileItem> items, CancellationToken cancellationToken)
        {
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Min(8, Math.Max(1, items.Count)),
                CancellationToken = cancellationToken
            };

            await Parallel.ForEachAsync(items, options, async (item, ct) =>
            {
                if (Videos != items || ct.IsCancellationRequested)
                {
                    return;
                }

                await LoadBasicInfoAsync(item);
            });
        }

        private async Task SaveCurrentFolderCacheAsync()
        {
            if (string.IsNullOrWhiteSpace(FolderPath))
            {
                return;
            }

            try
            {
                var cacheData = new FolderCacheData
                {
                    FolderPath = FolderPath,
                    LastUpdated = DateTime.UtcNow
                };

                foreach (var pair in _metadataCache)
                {
                    var filePath = pair.Key;
                    var metadata = pair.Value;
                    if (_fileSizeCache.TryGetValue(filePath, out var fileSize))
                    {
                        if (_lastWriteTimeCache.TryGetValue(filePath, out var lastWriteTime))
                        {
                            cacheData.Entries[filePath] = new CacheEntry
                            {
                                LastWriteTime = lastWriteTime,
                                FileSize = fileSize,
                                Metadata = metadata
                            };
                        }
                        else
                        {
                            try
                            {
                                var fileInfo = new System.IO.FileInfo(filePath);
                                if (fileInfo.Exists)
                                {
                                    cacheData.Entries[filePath] = new CacheEntry
                                    {
                                        LastWriteTime = fileInfo.LastWriteTimeUtc,
                                        FileSize = fileSize,
                                        Metadata = metadata
                                    };
                                }
                            }
                            catch
                            {
                                // ファイルが移動・削除・ロックなどで情報取得できない場合はキャッシュしない
                            }
                        }
                    }
                }

                await MetadataCacheManager.SaveCacheAsync(FolderPath, cacheData);
            }
            catch (Exception ex)
            {
                AppLogger.Error("現在のフォルダキャッシュの保存に失敗しました", ex, FolderPath);
            }
        }



        private async Task LoadSelectedVideoAsync(OperationCoordinator.OperationHandle operation)
        {
            if (SelectedVideo is null || SelectedVideo.IsDeleted || !operation.IsCurrent)
            {
                return;
            }

            var currentVideo = SelectedVideo;

            using var busy = _busyOperations.EnterBusy();
            try
            {
                operation.Token.ThrowIfCancellationRequested();

                // キャッシュに頼らず直接ファイルから読み込み直すために force: true を指定
                await LoadWindowsPropertiesAsync(currentVideo, force: true, cancellationToken: operation.Token);

                if (!operation.Token.IsCancellationRequested
                    && operation.IsCurrent
                    && SelectedVideo == currentVideo)
                {
                    await DispatcherHelper.RunOnUIThreadAsync(() =>
                    {
                        currentVideo.IsLoaded = true;
                        OnPropertyChanged(nameof(HasPendingChanges));
                    });
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                AppLogger.Error("選択中の動画の読み込みに失敗しました", ex, currentVideo.FullPath);
                if (operation.IsCurrent && SelectedVideo == currentVideo)
                {
                    SetStatusError(LanguageManager.GetString("Msg_SelectedLoadFailed"), ex, currentVideo.FullPath);
                }
            }
        }

        private async Task ObserveOperationAsync(Task operation)
        {
            try { await operation; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { AppLogger.Error("画面の非同期処理に失敗しました", ex, FolderPath); }
        }

        private async Task LoadBasicInfoAsync(VideoFileItem item)
        {
            try
            {
                var fileInfo = new System.IO.FileInfo(item.FullPath);
                if (_fileSizeCache.TryGetValue(item.FullPath, out var cachedSize)
                    && _lastWriteTimeCache.TryGetValue(item.FullPath, out var cachedLastWriteTime)
                    && MetadataCachePolicy.IsCurrent(cachedSize, cachedLastWriteTime, fileInfo))
                {
                    await DispatcherHelper.RunOnUIThreadAsync(() =>
                    {
                        item.FileSizeBytes = cachedSize;
                        item.FileSizeText = DisplayFormatHelper.FormatFileSize(cachedSize);
                    });
                    return;
                }

                // サイズと更新日時を同じファイルシステム情報から取得し、
                // GetBasicPropertiesAsync と FileInfo の二重アクセスを避ける。
                if (!fileInfo.Exists)
                {
                    return;
                }

                var size = (ulong)fileInfo.Length;
                var lastWriteTime = fileInfo.LastWriteTimeUtc;
                _fileSizeCache[item.FullPath] = size;
                _lastWriteTimeCache[item.FullPath] = lastWriteTime;
                await DispatcherHelper.RunOnUIThreadAsync(() =>
                {
                    item.FileSizeBytes = size;
                    item.FileSizeText = DisplayFormatHelper.FormatFileSize(size);
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("基本情報の読み込みに失敗しました", ex, item.FullPath);
                item.FileSizeBytes = 0;
                item.FileSizeText = string.Empty;
            }
        }

        private bool IsCachedFileVersionCurrent(string path)
        {
            if (!_fileSizeCache.TryGetValue(path, out var cachedSize)
                || !_lastWriteTimeCache.TryGetValue(path, out var cachedLastWriteTime))
            {
                return false;
            }

            try
            {
                return MetadataCachePolicy.IsCurrent(
                    cachedSize,
                    cachedLastWriteTime,
                    new System.IO.FileInfo(path));
            }
            catch (Exception ex)
            {
                AppLogger.Error("キャッシュのファイルバージョン検証に失敗しました", ex, path);
                return false;
            }
        }

        private async Task<bool> LoadWindowsPropertiesAsync(
            VideoFileItem item,
            bool force = false,
            CancellationToken cancellationToken = default,
            bool embeddedOnly = false)
        {
            var metadataRevision = item.MetadataRevision;
            try
            {
                return await _metadataLoadCoordinator.ExecuteAsync(async ct =>
                {
                    if (!force && item.IsLoaded && IsCachedFileVersionCurrent(item.FullPath))
                    {
                        return true;
                    }

                    if (!force && item.IsLoaded)
                    {
                        // 外部アプリケーションによる変更を検出した場合は、選択中でも再読込する。
                        item.IsLoaded = false;
                        _metadataCache.TryRemove(item.FullPath, out _);
                    }

                    if (!force && _metadataCache.TryGetValue(item.FullPath, out var cachedMetadata))
                    {
                        return await ApplyMetadataToItemAsync(item, cachedMetadata, metadataRevision);
                    }

                    var loadResult = await _metadataLoadCoordinator.LoadWithRetryAsync(async token =>
                    {
                        var file = await VideoFileStorageService.GetFileAsync(item);
                        return embeddedOnly
                            ? await _metadataService.LoadEmbeddedMetadataAsync(file, token)
                            : await _metadataService.LoadMetadataAsync(file, token);
                    }, ct, embeddedOnly);

                    if (!await ApplyMetadataToItemAsync(item, loadResult.Metadata, metadataRevision))
                    {
                        return false;
                    }

                    if (loadResult.EmbeddedMetadataLoaded
                        || loadResult.TechnicalPropertiesLoaded
                        || loadResult.WindowsPropertiesLoaded)
                    {
                        _metadataCache[item.FullPath] = loadResult.Metadata;
                        return true;
                    }

                    AppLogger.Error(
                        "Windows プロパティを再試行後も読み込めませんでした",
                        new InvalidOperationException(string.Join(Environment.NewLine, loadResult.WindowsPropertyErrors)),
                        item.FullPath);
                    return false;
                }, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogger.Error("メタデータの適用に失敗しました", ex, item.FullPath);
                return false;
            }
        }

        private async Task<bool> ApplyMetadataToItemAsync(
            VideoFileItem item,
            VideoMetadataSnapshot meta,
            long expectedRevision)
        {
            var applied = false;
            await DispatcherHelper.RunOnUIThreadAsync(() =>
            {
                applied = TryApplyLoadedMetadataToItem(item, meta, expectedRevision);
            });
            return applied;
        }

        internal static bool TryApplyLoadedMetadataToItem(
            VideoFileItem item,
            VideoMetadataSnapshot meta,
            long expectedRevision)
        {
            if (item.MetadataRevision != expectedRevision
                || item.IsFileSaveInProgress
                || item.HasPendingChanges)
            {
                return false;
            }

            ApplyMetadataToItem(item, meta);
            return true;
        }

        /// <summary>
        /// メタデータを表示用に変換して VideoFileItem に適用する共通処理。
        /// 一覧の初回読み込み、キャッシュ復元、選択時の再読み込みで同じ結果にする。
        /// </summary>
        private static void ApplyMetadataToItem(VideoFileItem item, VideoMetadataSnapshot meta)
        {
            item.StructuredMetadata = meta.StructuredMetadata;
            item.SetTechnicalInfo(meta.TechnicalInfo);
            item.Title = meta.Title;
            item.Participants = meta.Participants;
            item.CatalogNumber = meta.CatalogNumber;
            item.Category = meta.Category;
            item.Rating = meta.Rating;
            item.ContentDistributor = meta.ContentDistributor;
            item.Publisher = meta.Publisher;
            item.Duration = meta.Duration;
            item.FrameWidth = meta.FrameWidth;
            item.FrameHeight = meta.FrameHeight;
            item.FrameRate = meta.FrameRate;
            item.VideoBitrate = meta.VideoBitrate;
            item.VideoCompression = VideoMetadataService.MapVideoCompression(meta.VideoCompression);
            item.AudioSampleRate = meta.AudioSampleRate;
            item.AudioBitrate = meta.AudioBitrate;
            item.AudioFormat = VideoMetadataService.MapAudioFormat(meta.AudioFormat);
            item.Comment = meta.Comment;
            item.ReleaseDate = meta.ReleaseDate;
            item.ReleaseDateText = DisplayFormatHelper.FormatReleaseDateDisplayText(meta.ReleaseDate);

            item.ResetChangeTracking();
            item.AdvanceMetadataRevision();
        }

        public async Task ExportVideosToCsvAsync()
        {
            if (Videos == null || Videos.Count == 0)
            {
                return;
            }

            var savePicker = new FileSavePicker();
            savePicker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            savePicker.FileTypeChoices.Add(LanguageManager.GetString("FileChoice_Csv"), new List<string>() { ".csv" });
            savePicker.SuggestedFileName = LanguageManager.GetString("Csv_DefaultFileName");

            if (App.MainWindow is not null)
            {
                var hwnd = WindowNative.GetWindowHandle(App.MainWindow);
                InitializeWithWindow.Initialize(savePicker, hwnd);
            }

            var file = await savePicker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            var rows = Videos.Select(item => new VideoCsvRow(
                item.FileName,
                item.FileSizeText,
                item.Title,
                item.Participants,
                item.ReleaseDateText,
                item.CatalogNumber,
                item.Rating,
                item.Publisher,
                item.ContentDistributor,
                item.Category,
                item.Comment,
                item.Duration,
                item.FrameWidth,
                item.FrameHeight,
                item.FrameRate,
                item.VideoBitrate,
                item.VideoCompression,
                item.AudioSampleRate,
                item.AudioBitrate,
                item.AudioFormat)).ToArray();

            using var busy = _busyOperations.EnterBusy();
            HasOperationError = false;
            try
            {
                await _csvExportService.ExportAsync(file, rows);

                SetStatusSuccess(LanguageManager.GetString("Msg_CsvSaved", file.Name));
            }
            catch (Exception ex)
            {
                SetStatusError(LanguageManager.GetString("Msg_CsvSaveFailed", ex.Message), ex, file.Path);
            }
        }

        private void SelectedVideo_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(VideoFileItem.HasPendingChanges))
            {
                OnPropertyChanged(nameof(HasPendingChanges));
            }

            // 編集可能な標準タグは StructuredMetadata 配下の変更になる場合があり、
            // 変更元のプロパティ名が個別に通知されないことがある。選択中アイテム
            // から通知された変更は、常に保存可否へ反映する。
            NotifySelectedVideoActionProperties();
        }

        public void RefreshSelectedVideoActionStates()
            => NotifySelectedVideoActionProperties();

        private void NotifySelectedVideoActionProperties()
        {
            OnPropertyChanged(nameof(CanStartVideoFileActions));
            OnPropertyChanged(nameof(CanAddCoverArt));
            OnPropertyChanged(nameof(CanModifyCoverArt));
            OnPropertyChanged(nameof(CanSaveCoverArt));
            OnPropertyChanged(nameof(CanExportCoverArt));
            OnPropertyChanged(nameof(CanSaveMetadata));
            OnPropertyChanged(nameof(CanPasteMetadata));
        }

        private void SetStatusError(string message, Exception? ex = null, string? targetPath = null)
        {
            if (ex is not null)
            {
                AppLogger.Error(message, ex, targetPath);
            }

            HasOperationError = true;
            StatusMessage = message;
        }

        private void SetStatusProgress(VideoFileItem item, string message)
        {
            if (SelectedVideo != item)
            {
                return;
            }

            HasOperationError = false;
            StatusMessage = message;
        }

        private void SetStatusSuccess(string message)
        {
            HasOperationError = false;
            StatusMessage = message;
        }
    }

}
