using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Archivio.Views;

public partial class MainPage
{
    private void RatingComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => ViewModel.RefreshSelectedVideoActionStates();

    // XAML-facing metadata commands stay in this partial. The implementation remains
    // in the existing page core until the metadata service extraction is completed.
    private async void OnSaveClicked(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("メタデータ保存", () => OnSaveClickedCoreAsync(sender, e));

    private async void DirectFileWriteModeCheckBox_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync("直接書き込み設定", () => DirectFileWriteModeCheckBox_ClickCoreAsync(sender, e));
}
