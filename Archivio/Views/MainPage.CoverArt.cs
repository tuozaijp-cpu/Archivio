using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Archivio.Views;

public partial class MainPage
{
    private async void AddImageButton_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("画像追加", () => AddImageButton_ClickCoreAsync(sender, e));
    private void CoverArt_DragOver(object sender, DragEventArgs e) => CoverArt_DragOverCore(sender, e);
    private async void CoverArt_Drop(object sender, DragEventArgs e)
        => await RunUiActionSafelyAsync("画像ドロップ", () => CoverArt_DropCoreAsync(sender, e));
    private async void ReplaceImageButton_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("画像置換", () => ReplaceImageButton_ClickCoreAsync(sender, e));
    private void DeleteImageButton_Click(object sender, RoutedEventArgs e) => DeleteImageButton_ClickCore(sender, e);
    private async void CoverArt_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        => await RunUiActionSafelyAsync("動画再生", _playbackController.LaunchSelectedFileAsync);
    private void CoverArtFlipView_SelectionChanged(object sender, SelectionChangedEventArgs e) => CoverArtFlipView_SelectionChangedCore(sender, e);
    private async void SaveImageButton_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("画像保存", () => SaveImageButton_ClickCoreAsync(sender, e));
    private async void ExportImageButton_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("画像書き出し", () => ExportImageButton_ClickCoreAsync(sender, e));
}
