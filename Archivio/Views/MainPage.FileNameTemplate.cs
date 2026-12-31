using Microsoft.UI.Xaml;

namespace Archivio.Views;

public partial class MainPage
{
    // Filename-template commands are isolated from the list/context-menu plumbing.
    // The existing resolver is intentionally reused to preserve aliases and syntax.
    private async void RenameMenuItem_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("ファイル名変更", () => RenameMenuItem_ClickCoreAsync(sender, e));

    private async void RenameFromMetadataMenuItem_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("タグからのファイル名生成", () => RenameFromMetadataMenuItem_ClickCoreAsync(sender, e));
}
