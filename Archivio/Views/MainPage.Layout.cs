using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Archivio.Views;

public partial class MainPage
{
    private void DetailFieldColumnsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => DetailFieldColumnsComboBox_SelectionChangedCore(sender, e);

    private async void ConfigureDetailsButton_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("詳細表示設定", () => ConfigureDetailsButton_ClickCoreAsync(sender, e));

    private async void ConfigureColumnsButton_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("一覧表示設定", () => ConfigureColumnsButton_ClickCoreAsync(sender, e));

    private async void ConfigureCustomFieldsButton_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("カスタム項目設定", () => ConfigureCustomFieldsButton_ClickCoreAsync(sender, e));
}
