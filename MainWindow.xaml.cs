using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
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
    private bool _shutdownComplete;

    public MainWindow()
    {
        InitializeComponent();

        // TitleBar customization
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var appWindow = WindowHelper.GetAppWindow(this);
        appWindow.Resize(new Windows.Graphics.SizeInt32(960, 640));

        // Intercept close so the engine can stop cleanly and write fast-resume data before the process exits.
        appWindow.Closing += AppWindow_Closing;

        TorrentListView.ItemsSource = TorrentEngineService.Instance.Torrents;

        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _updateTimer.Tick += UpdateTimer_Tick;

        DetailsSelectorBar.SelectedItem = FilesTabItem;

        _ = InitializeEngineAsync();
    }

    private async Task InitializeEngineAsync()
    {
        try
        {
            await TorrentEngineService.Instance.InitializeAsync();
        }
        catch (Exception ex)
        {
            await WhenLoadedAsync();
            await ShowErrorDialogAsync("Problem starting the torrent engine", ex.Message);
        }
        UpdateUiState();
        _updateTimer.Start();
    }

    // ContentDialogs need a XamlRoot, which isn't available until the content has loaded.
    private Task WhenLoadedAsync()
    {
        if (Content.XamlRoot != null) return Task.CompletedTask;
        var tcs = new TaskCompletionSource();
        ((FrameworkElement)Content).Loaded += (_, _) => tcs.TrySetResult();
        return tcs.Task;
    }

    private void UpdateTimer_Tick(object? sender, object e)
    {
        TorrentEngineService.Instance.UpdateAll();
        UpdateUiState();
    }

    private void UpdateUiState()
    {
        var engine = TorrentEngineService.Instance;
        var torrents = engine.Torrents;
        bool hasTorrents = torrents.Count > 0;

        EmptyStatePanel.Visibility = hasTorrents ? Visibility.Collapsed : Visibility.Visible;
        TorrentContentGrid.Visibility = hasTorrents ? Visibility.Visible : Visibility.Collapsed;

        GlobalDownloadSpeedText.Text = $"↓ {FormatHelper.FormatSpeed(engine.TotalDownloadRate)}";
        GlobalUploadSpeedText.Text = $"↑ {FormatHelper.FormatSpeed(engine.TotalUploadRate)}";

        int activeCount = torrents.Count(t => t.IsDownloadingOrSeeding);
        ActiveTorrentsCountText.Text = $"{activeCount} active / {torrents.Count} total";
        DhtStatusText.Text = engine.DhtStatusText;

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
            XamlRoot = Content.XamlRoot
        };
        // Validate before the dialog closes so the error InfoBar is actually visible.
        dialog.PrimaryButtonClick += (_, args) => args.Cancel = !dialogContent.Validate();

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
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
            await RunGuardedAsync(() => TorrentEngineService.Instance.StartAsync(item));
        }
    }

    private async void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (TorrentListView.SelectedItem is TorrentItemViewModel item)
        {
            await RunGuardedAsync(() => TorrentEngineService.Instance.PauseAsync(item));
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
            XamlRoot = Content.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            try
            {
                await dialogContent.SaveSettingsAsync();
            }
            catch (Exception ex)
            {
                await ShowErrorDialogAsync("Some settings could not be applied", ex.Message);
            }
        }
    }

    private void TorrentListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedTorrent = TorrentListView.SelectedItem as TorrentItemViewModel;
        if (_selectedTorrent != null)
        {
            FilesListView.ItemsSource = _selectedTorrent.Files;
            UpdateDetailsPanel(_selectedTorrent);
            DetailsPanel.Visibility = Visibility.Visible;
            DetailsRow.Height = new GridLength(220);
        }
        else
        {
            FilesListView.ItemsSource = null;
            DetailsPanel.Visibility = Visibility.Collapsed;
            DetailsRow.Height = new GridLength(0);
        }
    }

    // Right-click should act on the row under the cursor, not whatever happened to be selected.
    private void TorrentListView_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TorrentItemViewModel item)
        {
            TorrentListView.SelectedItem = item;
        }
    }

    private void DetailsSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        bool files = sender.SelectedItem == FilesTabItem;
        FilesListView.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
        GeneralInfoPanel.Visibility = files ? Visibility.Collapsed : Visibility.Visible;
    }

    #region Context Menu Handlers

    private TorrentItemViewModel? GetSelectedTorrent() => TorrentListView.SelectedItem as TorrentItemViewModel;

    private async void ContextResume_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
            await RunGuardedAsync(() => TorrentEngineService.Instance.StartAsync(item));
    }

    private async void ContextPause_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
            await RunGuardedAsync(() => TorrentEngineService.Instance.PauseAsync(item));
    }

    private void ContextOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
            OpenContainingFolder(item);
    }

    private void ContextCopyMagnet_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
        {
            string? magnet = item.MagnetUri ?? item.Manager.MagnetLink?.ToV1String();
            if (!string.IsNullOrEmpty(magnet))
                CopyToClipboard(magnet);
        }
    }

    private void ContextCopyHash_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item && !string.IsNullOrEmpty(item.InfoHash))
            CopyToClipboard(item.InfoHash);
    }

    private async void ContextRemove_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
            await PromptRemoveTorrentAsync(item);
    }

    private async void ContextRemoveWithData_Click(object sender, RoutedEventArgs e)
    {
        // Deleting data from disk always gets a confirmation.
        if (GetSelectedTorrent() is { } item)
            await PromptRemoveTorrentAsync(item, deleteFilesByDefault: true);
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
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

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
                    await ShowErrorDialogAsync($"Error adding {file.Name}", ex.Message);
                }
            }
        }
        UpdateUiState();
    }

    #endregion

    #region Helpers

    private static void CopyToClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    private void OpenContainingFolder(TorrentItemViewModel item)
    {
        try
        {
            var path = item.SaveDirectory;
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            _ = ShowErrorDialogAsync("Cannot open folder", ex.Message);
        }
    }

    private async Task PromptRemoveTorrentAsync(TorrentItemViewModel item, bool deleteFilesByDefault = false)
    {
        var checkContent = new CheckBox
        {
            Content = "Also delete downloaded files from disk",
            IsChecked = deleteFilesByDefault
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
            XamlRoot = Content.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            bool deleteData = checkContent.IsChecked ?? false;
            await RunGuardedAsync(() => TorrentEngineService.Instance.RemoveAsync(item, deleteData));
            UpdateUiState();
        }
    }

    private async Task RunGuardedAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            await ShowErrorDialogAsync("Something went wrong", ex.Message);
        }
    }

    private async Task ShowErrorDialogAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
            XamlRoot = Content.XamlRoot
        };
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception)
        {
            // Another dialog is already open; WinUI allows only one at a time.
            Debug.WriteLine($"{title}: {message}");
        }
    }

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_shutdownComplete) return;

        args.Cancel = true;
        sender.Hide();
        _updateTimer.Stop();
        try
        {
            // Give the engine time to announce "stopped" and save resume data, but don't hang on dead trackers.
            await Task.WhenAny(TorrentEngineService.Instance.ShutdownAsync(), Task.Delay(TimeSpan.FromSeconds(10)));
        }
        catch
        {
            // Closing anyway.
        }
        _shutdownComplete = true;
        Close();
    }

    #endregion
}
