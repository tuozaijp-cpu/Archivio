using System;
using System.Collections.Generic;
using System.Linq;
using Archivio.Helpers;
using Archivio.Models;
using Archivio.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Archivio.Views;

public partial class MainPage
{
    private sealed record BatchMetadataFieldInput(MetadataFieldDefinition Definition, CheckBox CheckBox, TextBox TextBox);

    private sealed record BatchRenamePreview(VideoFileItem Video, string? NewName, string Status, bool CanRename);

    private bool _isBatchOperationRunning;

    private async void BatchEditMetadataMenuItem_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync(
            "タグの一括編集",
            () => BatchEditMetadataMenuItem_ClickCoreAsync(sender, e));

    private async Task BatchEditMetadataMenuItem_ClickCoreAsync(object sender, RoutedEventArgs e)
    {
        var videos = ViewModel.SelectedVideos.ToArray();
        if (_isBatchOperationRunning || videos.Length < 2 || videos.Any(video => video.IsFileSaveInProgress))
        {
            return;
        }

        var activeVideo = ViewModel.SelectedVideo ?? videos[0];
        var inputs = new List<BatchMetadataFieldInput>();
        var content = new StackPanel { Spacing = 8, MinWidth = 680 };
        content.Children.Add(new TextBlock
        {
            Text = LanguageManager.GetString("Dialog_BatchEditMetadata_Instruction"),
            TextWrapping = TextWrapping.Wrap
        });

        foreach (var category in BatchMetadataEditService.EditableFields.GroupBy(definition => definition.Category))
        {
            content.Children.Add(new TextBlock
            {
                Text = LanguageManager.GetString($"Dialog_ColumnCategory_{category.Key}"),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 0)
            });

            foreach (var definition in category)
            {
                MetadataFieldValueResolver.TryResolve(activeVideo, definition.Id, out var currentValue);
                var checkBox = new CheckBox
                {
                    Content = GetMetadataFieldName(definition),
                    Width = 260,
                    VerticalAlignment = VerticalAlignment.Top
                };
                var textBox = new TextBox
                {
                    Text = currentValue,
                    AcceptsReturn = definition.ValueType == MetadataFieldValueType.MultipleText,
                    TextWrapping = definition.ValueType == MetadataFieldValueType.MultipleText
                        ? TextWrapping.Wrap
                        : TextWrapping.NoWrap,
                    MinHeight = definition.ValueType == MetadataFieldValueType.MultipleText ? 56 : 32
                };
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(checkBox);
                Grid.SetColumn(textBox, 1);
                row.Children.Add(textBox);
                content.Children.Add(row);
                inputs.Add(new BatchMetadataFieldInput(definition, checkBox, textBox));
            }
        }

        var validationMessage = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };
        content.Children.Add(validationMessage);

        var dialog = new ContentDialog
        {
            Title = LanguageManager.GetString("Dialog_BatchEditMetadata_Title", videos.Length),
            Content = new ScrollViewer
            {
                Content = content,
                MaxHeight = 620,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            PrimaryButtonText = LanguageManager.GetString("Button_Save"),
            CloseButtonText = LanguageManager.GetString("Button_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        IReadOnlyList<BatchMetadataEditPlanItem>? editPlan = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var edits = inputs
                .Where(input => input.CheckBox.IsChecked == true)
                .Select(input => new BatchMetadataFieldEdit(input.Definition.Id, input.TextBox.Text))
                .ToArray();
            if (edits.Length == 0)
            {
                validationMessage.Text = LanguageManager.GetString("Dialog_BatchEditMetadata_NoFields");
                args.Cancel = true;
                return;
            }

            if (!BatchMetadataEditService.TryCreatePlan(edits, out var plan, out var invalidFieldId))
            {
                var invalidField = inputs.FirstOrDefault(input => input.Definition.Id == invalidFieldId)?.Definition;
                validationMessage.Text = LanguageManager.GetString(
                    "Dialog_BatchEditMetadata_InvalidValue",
                    invalidField is null ? invalidFieldId : GetMetadataFieldName(invalidField));
                args.Cancel = true;
                return;
            }

            validationMessage.Text = string.Empty;
            editPlan = plan;
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary || editPlan is null)
        {
            return;
        }

        await RunBatchMetadataEditAsync(videos, editPlan);
    }

    private async Task RunBatchMetadataEditAsync(
        IReadOnlyList<VideoFileItem> videos,
        IReadOnlyList<BatchMetadataEditPlanItem> editPlan)
    {
        SetBatchOperationRunning(true);
        try
        {
            var results = new List<string>(videos.Count);
            var succeededCount = 0;
            var failedCount = 0;
            for (var index = 0; index < videos.Count; index++)
            {
                var video = videos[index];
                ViewModel.SetOperationProgress(LanguageManager.GetString(
                    "Status_BatchMetadataProgress", video.FileName, index + 1, videos.Count));
                try
                {
                    BatchMetadataEditService.Apply(video, editPlan);
                    var result = await _featureControllers.Details.SaveMetadataForBatchAsync(video);
                    if (result?.Succeeded == true)
                    {
                        succeededCount++;
                        results.Add($"{video.FileName}: {DisplayFormatHelper.FormatOperationMessage(result)}");
                    }
                    else
                    {
                        failedCount++;
                        var message = result is null
                            ? LanguageManager.GetString("Msg_SaveError", string.Empty)
                            : DisplayFormatHelper.FormatOperationMessage(result);
                        results.Add($"{video.FileName}: {message}");
                    }
                }
                catch (Exception ex)
                {
                    failedCount++;
                    AppLogger.Error("一括タグ保存に失敗しました", ex, video.FullPath);
                    results.Add($"{video.FileName}: {LanguageManager.GetString("Msg_SaveError", ex.Message)}");
                }
            }

            var summary = LanguageManager.GetString("Status_BatchMetadataComplete", succeededCount, failedCount);
            await ShowBatchResultsAsync(summary, results);
            var status = string.Join(Environment.NewLine, new[] { summary }.Concat(results));
            if (failedCount > 0)
            {
                ViewModel.SetOperationError(status);
            }
            else
            {
                ViewModel.SetOperationSuccess(status);
            }
        }
        finally
        {
            SetBatchOperationRunning(false);
        }
    }

    private async void BatchRenameFromMetadataMenuItem_Click(object sender, RoutedEventArgs e)
        => await RunUiActionSafelyAsync(
            "タグからの一括リネーム",
            () => BatchRenameFromMetadataMenuItem_ClickCoreAsync(sender, e));

    private async Task BatchRenameFromMetadataMenuItem_ClickCoreAsync(object sender, RoutedEventArgs e)
    {
        var videos = ViewModel.SelectedVideos.ToArray();
        if (_isBatchOperationRunning || videos.Length < 2 || videos.Any(video => video.IsFileSaveInProgress))
        {
            return;
        }

        var settings = SettingsManager.LoadSettings();
        var templateBox = new TextBox
        {
            Text = settings.FileNameTemplate,
            PlaceholderText = LanguageManager.GetString("Dialog_RenameFromMetadata_Hint"),
            Width = 560,
            TextWrapping = TextWrapping.Wrap
        };
        var previewStack = new StackPanel { Spacing = 4 };
        var previewScrollViewer = new ScrollViewer
        {
            Content = previewStack,
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        IReadOnlyList<BatchRenamePreview> previews = Array.Empty<BatchRenamePreview>();
        void UpdatePreview()
        {
            previews = BuildBatchRenamePreview(videos, templateBox.Text.Trim());
            previewStack.Children.Clear();
            foreach (var preview in previews)
            {
                var target = preview.NewName ?? preview.Status;
                var status = preview.NewName is null ? string.Empty : $" ({preview.Status})";
                previewStack.Children.Add(new TextBlock
                {
                    Text = $"{preview.Video.FileName} → {target}{status}",
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }
        templateBox.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock { Text = LanguageManager.GetString("Dialog_RenameFromMetadata_Template") });
        content.Children.Add(templateBox);
        content.Children.Add(new TextBlock
        {
            Text = LanguageManager.GetString("Dialog_RenameFromMetadata_Hint"),
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(previewScrollViewer);

        var dialog = new ContentDialog
        {
            Title = LanguageManager.GetString("Dialog_BatchRename_Title", videos.Length),
            Content = content,
            PrimaryButtonText = LanguageManager.GetString("Button_Save"),
            CloseButtonText = LanguageManager.GetString("Button_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        previews = BuildBatchRenamePreview(videos, templateBox.Text.Trim());
        if (previews.Any(preview => preview.CanRename))
        {
            settings.FileNameTemplate = templateBox.Text.Trim();
            SettingsManager.SaveSettings(settings);
        }

        await RunBatchRenameAsync(previews);
    }

    private async Task RunBatchRenameAsync(IReadOnlyList<BatchRenamePreview> previews)
    {
        SetBatchOperationRunning(true);
        try
        {
            var results = new List<string>(previews.Count);
            var succeededCount = 0;
            var skippedCount = 0;
            var failedCount = 0;
            for (var index = 0; index < previews.Count; index++)
            {
                var preview = previews[index];
                if (!preview.CanRename)
                {
                    if (preview.NewName is null)
                    {
                        failedCount++;
                    }
                    else
                    {
                        skippedCount++;
                    }

                    results.Add($"{preview.Video.FileName}: {preview.Status}");
                    continue;
                }

                ViewModel.SetOperationProgress(LanguageManager.GetString(
                    "Status_BatchRenameProgress", preview.Video.FileName, index + 1, previews.Count));
                try
                {
                    var result = await _featureControllers.FileOperations.RenameForBatchAsync(
                        preview.Video, preview.NewName!);
                    if (result.Succeeded)
                    {
                        succeededCount++;
                        results.Add($"{preview.Video.FileName} → {preview.NewName}: {LanguageManager.GetString("Msg_RenameSuccess")}");
                    }
                    else
                    {
                        failedCount++;
                        results.Add($"{preview.Video.FileName}: {LanguageManager.GetString("Msg_RenameFailed", result.ErrorMessage ?? string.Empty)}");
                    }
                }
                catch (Exception ex)
                {
                    failedCount++;
                    AppLogger.Error("一括ファイル名変更に失敗しました", ex, preview.Video.FullPath);
                    results.Add($"{preview.Video.FileName}: {LanguageManager.GetString("Msg_RenameFailed", ex.Message)}");
                }
            }

            var summary = LanguageManager.GetString(
                "Status_BatchRenameComplete", succeededCount, skippedCount, failedCount);
            await ShowBatchResultsAsync(summary, results);
            var status = string.Join(Environment.NewLine, new[] { summary }.Concat(results));
            if (failedCount > 0)
            {
                ViewModel.SetOperationError(status);
            }
            else
            {
                ViewModel.SetOperationSuccess(status);
            }
        }
        finally
        {
            SetBatchOperationRunning(false);
        }
    }

    private void SetBatchOperationRunning(bool isRunning)
    {
        _isBatchOperationRunning = isRunning;
        TopCommandsPanel.IsEnabled = !isRunning;
        VideoListDataGrid.IsEnabled = !isRunning;
        VideoThumbnailGridView.IsEnabled = !isRunning;
        DetailsPanel.IsEnabled = !isRunning;
        UpdateActionButtonStates();
        UpdateContextMenuState();
    }

    private IReadOnlyList<BatchRenamePreview> BuildBatchRenamePreview(
        IReadOnlyList<VideoFileItem> videos,
        string template)
    {
        return new BatchRenamePlanningService().Build(videos, template).Select(candidate =>
        {
            var status = candidate.Disposition switch
            {
                BatchRenameDisposition.InvalidTemplate => candidate.InvalidFieldIds.Count > 0
                    ? LanguageManager.GetString(
                        "Msg_RenameFromMetadata_InvalidTemplate",
                        string.Join(", ", candidate.InvalidFieldIds))
                    : LanguageManager.GetString("Msg_RenameFromMetadata_Empty"),
                BatchRenameDisposition.Collision => LanguageManager.GetString("Dialog_BatchRename_Collision"),
                BatchRenameDisposition.Unchanged => LanguageManager.GetString("Dialog_BatchRename_Unchanged"),
                _ => LanguageManager.GetString("Dialog_BatchRename_Ready")
            };
            return new BatchRenamePreview(
                candidate.Video,
                candidate.NewName,
                status,
                candidate.Disposition == BatchRenameDisposition.Ready);
        }).ToArray();
    }

    private static string GetMetadataFieldName(MetadataFieldDefinition definition)
        => definition.CustomDisplayName ?? LanguageManager.GetString(definition.LocalizationKey);

    private async Task ShowBatchResultsAsync(string summary, IReadOnlyList<string> results)
    {
        var text = string.Join(Environment.NewLine, new[] { summary }.Concat(results));
        var dialog = new ContentDialog
        {
            Title = LanguageManager.GetString("Dialog_BatchResult_Title"),
            Content = new ScrollViewer
            {
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.WrapWholeWords },
                MaxHeight = 560,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            CloseButtonText = LanguageManager.GetString("Button_Close"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };
        await dialog.ShowAsync();
    }
}
