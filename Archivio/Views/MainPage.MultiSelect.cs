using System.Collections.Generic;
using System.Linq;
using Archivio.Models;
using CommunityToolkit.WinUI.UI.Controls;
using Microsoft.UI.Xaml.Controls;

namespace Archivio.Views;

public partial class MainPage
{
    private bool _isSyncingVideoSelection;

    private void VideoListDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => UpdateVideoSelection(
            VideoListDataGrid.SelectedItems.OfType<VideoFileItem>(),
            VideoListDataGrid.SelectedItem as VideoFileItem,
            fromDataGrid: true);

    private void VideoThumbnailGridView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => UpdateVideoSelection(
            VideoThumbnailGridView.SelectedItems.OfType<VideoFileItem>(),
            VideoThumbnailGridView.SelectedItem as VideoFileItem,
            fromDataGrid: false);

    private void UpdateVideoSelection(
        IEnumerable<VideoFileItem> selectedVideos,
        VideoFileItem? activeVideo,
        bool fromDataGrid)
    {
        if (_isSyncingVideoSelection)
        {
            return;
        }

        _isSyncingVideoSelection = true;
        try
        {
            ViewModel.SetSelectedVideos(selectedVideos, activeVideo);
            if (fromDataGrid)
            {
                VideoThumbnailGridView.SelectedItems.Clear();
                foreach (var video in ViewModel.SelectedVideos)
                {
                    VideoThumbnailGridView.SelectedItems.Add(video);
                }

                VideoThumbnailGridView.SelectedItem = ViewModel.SelectedVideo;
            }
            else
            {
                VideoListDataGrid.SelectedItems.Clear();
                foreach (var video in ViewModel.SelectedVideos)
                {
                    VideoListDataGrid.SelectedItems.Add(video);
                }

                VideoListDataGrid.SelectedItem = ViewModel.SelectedVideo;
            }
        }
        finally
        {
            _isSyncingVideoSelection = false;
        }

        UpdateContextMenuState();
    }

    private void SyncVideoSelectionToControls()
    {
        if (_isSyncingVideoSelection)
        {
            return;
        }

        _isSyncingVideoSelection = true;
        try
        {
            VideoListDataGrid.SelectedItems.Clear();
            VideoThumbnailGridView.SelectedItems.Clear();
            foreach (var video in ViewModel.SelectedVideos)
            {
                VideoListDataGrid.SelectedItems.Add(video);
                VideoThumbnailGridView.SelectedItems.Add(video);
            }

            VideoListDataGrid.SelectedItem = ViewModel.SelectedVideo;
            VideoThumbnailGridView.SelectedItem = ViewModel.SelectedVideo;
        }
        finally
        {
            _isSyncingVideoSelection = false;
        }
    }
}
