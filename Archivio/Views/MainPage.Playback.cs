using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Archivio.Helpers;
using Archivio.ViewModels;
using Windows.System;

namespace Archivio.Views;

public partial class MainPage
{
    private void MainPage_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Delete
            && !e.KeyStatus.WasKeyDown
            && IsFileListFocused()
            && DeleteMenuItem.IsEnabled)
        {
            e.Handled = true;
            _ = DeleteSelectedVideoFromShortcutAsync();
            return;
        }

        _playbackController.HandleKeyDown(e);
    }

    private bool IsFileListFocused()
    {
        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        return focused is CommunityToolkit.WinUI.UI.Controls.DataGrid
            || focused is Microsoft.UI.Xaml.Controls.GridView
            || FindVisualParent<CommunityToolkit.WinUI.UI.Controls.DataGrid>(focused) is not null
            || FindVisualParent<Microsoft.UI.Xaml.Controls.GridView>(focused) is not null;
    }

    private async Task DeleteSelectedVideoFromShortcutAsync()
    {
        try
        {
            await ShowDeleteConfirmationAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Delete キーによるファイル削除処理に失敗しました", ex, ViewModel.SelectedVideo?.FullPath);
            ViewModel.SetOperationError(LanguageManager.GetString("Msg_DeleteFailed", ex.Message));
        }
    }
    private async void DataGrid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        => await RunUiActionSafelyAsync("動画再生", _playbackController.LaunchSelectedFileAsync);
    private async void CoverArtViewToggleButton_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("画像表示切り替え", _playbackController.SetCoverArtViewAsync);
    private async void VideoPlaybackToggleButton_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("動画表示切り替え", _playbackController.SetPlaybackViewAsync);
    private void CaptureFrameButton_Click(object sender, RoutedEventArgs e) => CaptureFrameButton_ClickCore(sender, e);
    private void CreateThumbnailSheetButton_Click(object sender, RoutedEventArgs e) => CreateThumbnailSheetButton_ClickCore(sender, e);
}
