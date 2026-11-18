using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using MinTorrent.Dialogs;
using MinTorrent.Helpers;
using MinTorrent.Models;
using MinTorrent.Services;

namespace MinTorrent;

public sealed partial class MainWindow : Window
{
    private readonly DispatcherTimer _updateTimer;
    private TorrentItemViewModel? _selectedTorrent;

    public MainWindow()
    {
        InitializeComponent();

        // TitleBar customization
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        // Center window with nice default dimensions
        var appWindow = WindowHelper.GetAppWindow(this);
        appWindow.Resize(new Windows.Graphics.SizeInt32(960, 640));

        // Hook up data source
        TorrentListView.ItemsSource = TorrentEngineService.Instance.Torrents;

        // UI Refresh Timer
        _updateTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(800)
        };
        _updateTimer.Tick += UpdateTimer_Tick;

        // Window closing handler
        this.Closed += MainWindow_Closed;

        // Initialize selector bar
        DetailsSelectorBar.SelectedItem = FilesTabItem;

        // Initialize engine async
        _ = InitializeEngineAsync();
    }

    private async Task InitializeEngineAsync()
    {
        await TorrentEngineService.Instance.InitializeAsync();
        UpdateUiState();
        _updateTimer.Start();
    }

    private void UpdateTimer_Tick(object? sender, object e)
    {
        TorrentEngineService.Instance.UpdateAll();
        UpdateUiState();
    }

    private void UpdateUiState()
    {
        var torrents = TorrentEngineService.Instance.Torrents;
        bool hasTorrents = torrents.Count > 0;

        EmptyStatePanel.Visibility = hasTorrents ? Visibility.Collapsed : Visibility.Visible;
        TorrentContentGrid.Visibility = hasTorrents ? Visibility.Visible : Visibility.Collapsed;

        // Global download and upload speeds
        long downRate = TorrentEngineService.Instance.TotalDownloadRate;
        long upRate = TorrentEngineService.Instance.TotalUploadRate;
        GlobalDownloadSpeedText.Text = $"↓ {FormatHelper.FormatSpeed(downRate)}";
        GlobalUploadSpeedText.Text = $"↑ {FormatHelper.FormatSpeed(upRate)}";

        // Count summary
        int activeCount = torrents.Count(t => t.IsDownloadingOrSeeding);
        ActiveTorrentsCountText.Text = $"{activeCount} active / {torrents.Count} total";

        // If selected torrent exists, update details
        if (_selectedTorrent != null)
        {
            UpdateDetailsPanel(_selectedTorrent);
        }
    }

    private void UpdateDetailsPanel(TorrentItemViewModel item)
    {
        DetailSavePathText.Text = item.SaveDirectory;
        DetailHashText.Text = item.InfoHash;

        if (item.Manager.Torrent != null)
        {
            DetailPieceSizeText.Text = FormatHelper.FormatBytes(item.Manager.Torrent.PieceLength);
            DetailPiecesCountText.Text = item.Manager.Torrent.PieceCount.ToString();
        }
        else
        {
            DetailPieceSizeText.Text = "Retrieving metadata...";
            DetailPiecesCountText.Text = "—";
        }
    }

    private async void AddFileButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.List,
            SuggestedStartLocation = PickerLocationId.Downloads
        };
        picker.FileTypeFilter.Add(".torrent");
        WindowHelper.InitializePickerWithWindow(picker, this);

        var file = await picker.PickSingleFileAsync();
        if (file != null)
        {
            try
            {
                await TorrentEngineService.Instance.AddTorrentFileAsync(file.Path);
                UpdateUiState();
            }
            catch (Exception ex)
            {
                await ShowErrorDialogAsync("Failed to add torrent file", ex.Message);
            }
        }
    }

    private async void AddMagnetButton_Click(object sender, RoutedEventArgs e)
    {
        var dialogContent = new AddMagnetDialogContent(this);
        var dialog = new ContentDialog
        {
            Title = "Add Magnet Link",
            Content = dialogContent,
            PrimaryButtonText = "Download",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.Content.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            if (!dialogContent.Validate())
            {
                return;
            }

            try
            {
                await TorrentEngineService.Instance.AddMagnetAsync(dialogContent.MagnetUri, dialogContent.SavePath);
                UpdateUiState();
            }
            catch (Exception ex)
            {
                await ShowErrorDialogAsync("Failed to add magnet link", ex.Message);
            }
        }
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (TorrentListView.SelectedItem is TorrentItemViewModel item)
        {
            await TorrentEngineService.Instance.StartAsync(item);
        }
    }

    private async void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (TorrentListView.SelectedItem is TorrentItemViewModel item)
        {
            await TorrentEngineService.Instance.PauseAsync(item);
        }
    }

    private async void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (TorrentListView.SelectedItem is TorrentItemViewModel item)
        {
            await PromptRemoveTorrentAsync(item);
        }
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (TorrentListView.SelectedItem is TorrentItemViewModel item)
        {
            OpenContainingFolder(item);
        }
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialogContent = new SettingsDialogContent(this);
        var dialog = new ContentDialog
        {
            Title = "Preferences",
            Content = dialogContent,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.Content.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            dialogContent.SaveSettings();
        }
    }

    private void TorrentListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedTorrent = TorrentListView.SelectedItem as TorrentItemViewModel;
        if (_selectedTorrent != null)
        {
            FilesListView.ItemsSource = _selectedTorrent.Files;
            UpdateDetailsPanel(_selectedTorrent);
            DetailsRow.Height = new GridLength(220);
        }
    }

    private void DetailsSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem == FilesTabItem)
        {
            FilesListView.Visibility = Visibility.Visible;
            GeneralInfoPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            FilesListView.Visibility = Visibility.Collapsed;
            GeneralInfoPanel.Visibility = Visibility.Visible;
        }
    }

    #region Context Menu Handlers

    private TorrentItemViewModel? GetSelectedOrContextTorrent(object sender)
    {
        if (sender is FrameworkElement fe && fe.DataContext is TorrentItemViewModel item)
        {
            return item;
        }
        return TorrentListView.SelectedItem as TorrentItemViewModel;
    }

    private async void ContextResume_Click(object sender, RoutedEventArgs e)
    {
        var item = GetSelectedOrContextTorrent(sender);
        if (item != null)
        {
            await TorrentEngineService.Instance.StartAsync(item);
        }
    }

    private async void ContextPause_Click(object sender, RoutedEventArgs e)
    {
        var item = GetSelectedOrContextTorrent(sender);
        if (item != null)
        {
            await TorrentEngineService.Instance.PauseAsync(item);
        }
    }

    private void ContextOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var item = GetSelectedOrContextTorrent(sender);
        if (item != null)
        {
            OpenContainingFolder(item);
        }
    }

    private void ContextCopyMagnet_Click(object sender, RoutedEventArgs e)
    {
        var item = GetSelectedOrContextTorrent(sender);
        if (item != null)
        {
            string? magnet = item.MagnetUri ?? item.Manager.MagnetLink?.ToV1String();
            if (!string.IsNullOrEmpty(magnet))
            {
                var package = new DataPackage();
                package.SetText(magnet);
                Clipboard.SetContent(package);
            }
        }
    }

    private void ContextCopyHash_Click(object sender, RoutedEventArgs e)
    {
        var item = GetSelectedOrContextTorrent(sender);
        if (item != null && !string.IsNullOrEmpty(item.InfoHash))
        {
            var package = new DataPackage();
            package.SetText(item.InfoHash);
            Clipboard.SetContent(package);
        }
    }

    private async void ContextRemove_Click(object sender, RoutedEventArgs e)
    {
        var item = GetSelectedOrContextTorrent(sender);
        if (item != null)
        {
            await PromptRemoveTorrentAsync(item);
        }
    }

    private async void ContextRemoveWithData_Click(object sender, RoutedEventArgs e)
    {
        var item = GetSelectedOrContextTorrent(sender);
        if (item != null)
        {
            await TorrentEngineService.Instance.RemoveAsync(item, deleteFiles: true);
            UpdateUiState();
        }
    }

    #endregion

    #region Drag & Drop

    private void Grid_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Add to MinTorrent";
            e.DragUIOverride.IsCaptionVisible = true;
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private async void Grid_Drop(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            var items = await e.DataView.GetStorageItemsAsync();
            foreach (var item in items)
            {
                if (item is StorageFile file && file.FileType.Equals(".torrent", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        await TorrentEngineService.Instance.AddTorrentFileAsync(file.Path);
                    }
                    catch (Exception ex)
                    {
                        await ShowErrorDialogAsync("Error adding torrent", ex.Message);
                    }
                }
            }
            UpdateUiState();
        }
    }

    #endregion

    #region Helpers

    private void OpenContainingFolder(TorrentItemViewModel item)
    {
        try
        {
            var path = item.SaveDirectory;
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            _ = ShowErrorDialogAsync("Cannot open folder", ex.Message);
        }
    }

    private async Task PromptRemoveTorrentAsync(TorrentItemViewModel item)
    {
        var checkContent = new CheckBox
        {
            Content = "Also delete downloaded files from disk",
            IsChecked = false
        };

        var dialog = new ContentDialog
        {
            Title = "Remove Torrent",
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = $"Are you sure you want to remove '{item.Name}' from MinTorrent?", TextWrapping = TextWrapping.Wrap },
                    checkContent
                }
            },
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.Content.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            bool deleteData = checkContent.IsChecked ?? false;
            await TorrentEngineService.Instance.RemoveAsync(item, deleteData);
            UpdateUiState();
        }
    }

    private async Task ShowErrorDialogAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
            XamlRoot = this.Content.XamlRoot
        };
        await dialog.ShowAsync();
    }

    private async void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _updateTimer.Stop();
        await TorrentEngineService.Instance.ShutdownAsync();
    }

    #endregion
}
