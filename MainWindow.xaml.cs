using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MonoTorrent.Client;
using Windows.System;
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
    // Effective (DPI-independent) sizes.
    private const int InitialWidth = 1000, InitialHeight = 680;
    private const int MinWidth = 720, MinHeight = 500;
    // Below this width the toolbar shows icons only, so its two halves don't overlap.
    private const double CompactToolbarWidth = 860;
    private const double DetailsHeight = 230;

    private readonly DispatcherTimer _updateTimer;
    private readonly DispatcherTimer _statusMessageTimer;
    private TorrentItemViewModel? _selectedTorrent;
    private bool _shutdownComplete;
    private bool _showingOptimizer;
    private bool _detailsHidden;
    private bool _dialogOpen;
    private bool _closing;
    private bool _exitRequested;
    private TrayIcon? _tray;
    private readonly IntPtr _hwnd;
    private readonly DispatcherTimer _reannounceTimer;

    public MainWindow()
    {
        InitializeComponent();

        // TitleBar customization
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        _hwnd = WindowHelper.GetWindowHandle(this);
        var appWindow = WindowHelper.GetAppWindow(this);
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "MinTorrent.ico");
        if (File.Exists(iconPath))
        {
            appWindow.SetIcon(iconPath);
            _tray = new TrayIcon(_hwnd, iconPath, "MinTorrent");
            _tray.LeftClick += (_, _) => ToggleWindow();
            _tray.MenuProvider = BuildTrayMenu;
        }
        WindowHelper.AddMessageHook(_hwnd, OnWindowMessage);

        // After sleep or a network switch every peer connection is dead; ask for fresh peers once things settle.
        _reannounceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _reannounceTimer.Tick += async (_, _) =>
        {
            _reannounceTimer.Stop();
            try { await TorrentEngineService.Instance.ReannounceAllAsync(); } catch (Exception ex) { App.LogCrash(ex); }
        };
        Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += _ =>
            DispatcherQueue.TryEnqueue(() => { _reannounceTimer.Stop(); _reannounceTimer.Start(); });
        // AppWindow sizes are physical pixels, so scale for the display (960 px is tiny at 150 %).
        double scale = WindowHelper.GetScale(this);
        appWindow.Resize(new Windows.Graphics.SizeInt32((int)(InitialWidth * scale), (int)(InitialHeight * scale)));
        WindowHelper.SetMinimumSize(this, MinWidth, MinHeight);

        // Intercept close so the engine can stop cleanly and write fast-resume data before the process exits.
        appWindow.Closing += AppWindow_Closing;

        TorrentListView.ItemsSource = TorrentEngineService.Instance.Torrents;
        TorrentEngineService.Instance.DownloadCompleted += (_, vm) =>
            Notify("Download complete", vm.Name, $"Finished '{vm.Name}'");
        TorrentEngineService.Instance.DownloadFailed += (_, vm) =>
            Notify("Download problem", $"{vm.Name}: {vm.ErrorText}. MinTorrent will retry automatically.", $"'{vm.Name}' hit an error; retrying automatically");
        TorrentEngineService.Instance.DiskSpaceLow += (_, vm) =>
            Notify("Running out of disk space", vm.DiskWarning, vm.DiskWarning);

        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _updateTimer.Tick += UpdateTimer_Tick;

        _statusMessageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _statusMessageTimer.Tick += (_, _) =>
        {
            _statusMessageTimer.Stop();
            StatusMessageText.Text = "";
        };

        DetailsSelectorBar.SelectedItem = FilesTabItem;

        Optimizer.CloseRequested += (_, _) => ShowOptimizer(false);
        Optimizer.IssueCountChanged += (_, count) =>
        {
            IssueBadge.Value = count;
            IssueBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(SpeedCheckButton, count > 0 ? $"Speed check, {count} settings can be faster" : "Speed check");
        };

        // Esc closes the speed check page, or hides the details panel.
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, args) =>
        {
            if (_showingOptimizer) ShowOptimizer(false);
            else if (_selectedTorrent != null && !_detailsHidden) SetDetailsVisible(false);
            else return;
            args.Handled = true;
        };
        RootGrid.KeyboardAccelerators.Add(escape);
        // Ctrl+Q quits for real (the close button only hides to the tray).
        var quit = new KeyboardAccelerator { Key = VirtualKey.Q, Modifiers = VirtualKeyModifiers.Control };
        quit.Invoked += (_, args) => { args.Handled = true; ExitApp(); };
        RootGrid.KeyboardAccelerators.Add(quit);
        RootGrid.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        _initTask = InitializeEngineAsync();
    }

    private readonly Task _initTask;

    /// <summary>Shows, restores and focuses the window (tray click, or another launch handed us a link or file).</summary>
    public void BringToFront()
    {
        if (_closing) return;
        var appWindow = WindowHelper.GetAppWindow(this);
        if (!appWindow.IsVisible) appWindow.Show();
        if (appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Activate();
        WindowHelper.ForceForeground(_hwnd);
        UpdateUiState();
    }

    // ---- Tray ----

    /// <summary>Left click on the tray icon: bring the window up, or hide it if it's already in front.</summary>
    private void ToggleWindow()
    {
        var appWindow = WindowHelper.GetAppWindow(this);
        bool inFront = appWindow.IsVisible && GetForegroundWindow() == _hwnd
                       && appWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (inFront) HideToTray();
        else BringToFront();
    }

    private void HideToTray()
    {
        WindowHelper.GetAppWindow(this).Hide();
        var s = SettingsService.Instance.Current;
        if (!s.TrayHintShown && _tray != null)
        {
            _tray.ShowNotification("MinTorrent is still running",
                "Downloads continue in the background. Click the tray icon to open it, or right-click > Exit to quit.");
            s.TrayHintShown = true;
            SettingsService.Instance.Save();
        }
    }

    private IReadOnlyList<TrayIcon.MenuItem> BuildTrayMenu()
    {
        var torrents = TorrentEngineService.Instance.Torrents;
        bool visible = WindowHelper.GetAppWindow(this).IsVisible;
        return new List<TrayIcon.MenuItem>
        {
            new(visible ? "Hide MinTorrent" : "Show MinTorrent", () => { if (visible) HideToTray(); else BringToFront(); }),
            TrayIcon.MenuItem.Separator,
            new("Resume all", () => _ = RunTrayActionAsync(TorrentEngineService.Instance.ResumeAllAsync),
                torrents.Any(t => CanResume(t))),
            new("Pause all", () => _ = RunTrayActionAsync(TorrentEngineService.Instance.PauseAllAsync),
                torrents.Any(t => CanPause(t))),
            TrayIcon.MenuItem.Separator,
            new("Exit", ExitApp),
        };
    }

    private async Task RunTrayActionAsync(Func<Task> action)
    {
        try { await action(); } catch (Exception ex) { App.LogCrash(ex); }
        UpdateUiState();
    }

    private void UpdateTrayTooltip()
    {
        if (_tray == null) return;
        var engine = TorrentEngineService.Instance;
        int downloading = engine.Torrents.Count(t => t.Manager.State is TorrentState.Downloading or TorrentState.Metadata);
        _tray.Tooltip = $"MinTorrent\n↓ {FormatHelper.FormatSpeed(engine.TotalDownloadRate)}   ↑ {FormatHelper.FormatSpeed(engine.TotalUploadRate)}" +
                        (downloading > 0 ? $"\n{downloading} downloading" : "");
    }

    /// <summary>A Windows notification when the window isn't in front (the usual case in the tray), else a status message.</summary>
    private void Notify(string title, string text, string statusText)
    {
        bool inFront = WindowHelper.GetAppWindow(this).IsVisible && GetForegroundWindow() == _hwnd;
        if (!inFront && _tray != null) _tray.ShowNotification(title, text);
        else ShowStatusMessage(statusText);
    }

    /// <summary>Quits for real: stops every torrent cleanly, then closes.</summary>
    public void ExitApp()
    {
        _exitRequested = true;
        _ = ShutdownAndCloseAsync(); // runs once; repeated requests are ignored there
    }

    // ---- Windows messages: shutdown / sign-out, sleep ----

    private const uint WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016, WM_POWERBROADCAST = 0x0218;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;

    private IntPtr? OnWindowMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_QUERYENDSESSION:
                return new IntPtr(1); // never block Windows from shutting down
            case WM_ENDSESSION when wParam != IntPtr.Zero:
                // The process ends right after this returns: stop torrents now so their resume data is saved.
                _exitRequested = _closing = true;
                _updateTimer.Stop();
                TorrentEngineService.Instance.StopForSessionEnd();
                _tray?.Dispose();
                _tray = null;
                return IntPtr.Zero;
            case WM_POWERBROADCAST when wParam.ToInt64() == PBT_APMRESUMEAUTOMATIC:
                _reannounceTimer.Stop();
                _reannounceTimer.Start();
                return null;
        }
        return null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>Magnet links and .torrent files handed over by Windows (link clicked, file double-clicked).</summary>
    public async void OpenExternal(IReadOnlyList<string> items)
    {
        try
        {
            await _initTask;
            await WhenLoadedAsync();
            if (_showingOptimizer) ShowOptimizer(false);

            var files = items.Where(i => !i.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)).ToList();
            if (files.Count > 0) await AddTorrentFilesAsync(files);

            foreach (var magnet in items.Where(i => i.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)))
            {
                // A clicked link gets the usual dialog, so nothing is downloaded without a yes. Only one dialog
                // can be open at a time, so a link that arrives meanwhile waits its turn.
                while (_dialogOpen && !_closing) await Task.Delay(300);
                if (_closing) return;
                await ShowAddMagnetDialogAsync(magnet);
            }
        }
        catch (Exception ex)
        {
            App.LogCrash(ex);
        }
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

        TuneInfoBar.IsOpen = SettingsService.Instance.Current.LastOptimizedUtc == null;
        try { await Optimizer.RefreshAsync(); } catch { /* only feeds the badge */ }
    }

    private async void ShowOptimizer(bool show)
    {
        if (_showingOptimizer == show)
        {
            if (show) await RefreshOptimizerAsync();
            return;
        }
        _showingOptimizer = show;
        Optimizer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpdateUiState();
        if (show)
        {
            TuneInfoBar.IsOpen = false;
            await RefreshOptimizerAsync();
        }
        else
        {
            // Back on the list: put focus somewhere sensible for keyboard users.
            if (TorrentContentGrid.Visibility == Visibility.Visible) TorrentListView.Focus(FocusState.Programmatic);
        }
    }

    private async Task RefreshOptimizerAsync()
    {
        try { await Optimizer.RefreshAsync(); }
        catch (Exception ex) { ShowStatusMessage($"Speed check couldn't read this PC: {ex.Message}"); }
    }

    private void SpeedCheckButton_Click(object sender, RoutedEventArgs e) => ShowOptimizer(true);

    // ContentDialogs need a XamlRoot, which isn't available until the content has loaded.
    private Task WhenLoadedAsync()
    {
        if (Content.XamlRoot != null) return Task.CompletedTask;
        var tcs = new TaskCompletionSource();
        ((FrameworkElement)Content).Loaded += (_, _) => tcs.TrySetResult();
        return tcs.Task;
    }

    private async void UpdateTimer_Tick(object? sender, object e)
    {
        try
        {
            await TorrentEngineService.Instance.TickAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Tick failed: {ex.Message}");
        }
        UpdateTrayTooltip();
        // Nothing to draw while the window is hidden in the tray; the engine work above still runs.
        if (WindowHelper.GetAppWindow(this).IsVisible) UpdateUiState();
    }

    private void UpdateUiState()
    {
        var engine = TorrentEngineService.Instance;
        var torrents = engine.Torrents;
        bool hasTorrents = torrents.Count > 0;

        EmptyStatePanel.Visibility = !_showingOptimizer && !hasTorrents ? Visibility.Visible : Visibility.Collapsed;
        TorrentContentGrid.Visibility = !_showingOptimizer && hasTorrents ? Visibility.Visible : Visibility.Collapsed;
        UpdateCommandStates();

        GlobalDownloadSpeedText.Text = FormatHelper.FormatSpeed(engine.TotalDownloadRate);
        GlobalUploadSpeedText.Text = FormatHelper.FormatSpeed(engine.TotalUploadRate);

        int activeCount = torrents.Count(t => t.IsDownloadingOrSeeding);
        ActiveTorrentsCountText.Text = torrents.Count == 0
            ? "No torrents"
            : $"{activeCount} active of {torrents.Count}";
        DhtStatusText.Text = engine.DhtStatusText;

        if (_selectedTorrent != null)
        {
            UpdateDetailsPanel(_selectedTorrent);
        }
    }

    // Toolbar buttons only enable when they would do something for the selected torrent.
    private void UpdateCommandStates()
    {
        var item = _showingOptimizer ? null : _selectedTorrent;
        StartButton.IsEnabled = item != null && CanResume(item);
        PauseButton.IsEnabled = item != null && CanPause(item);
        RemoveButton.IsEnabled = item != null;
        OpenFolderButton.IsEnabled = item != null;
    }

    private static bool CanResume(TorrentItemViewModel item) => !item.WantsToRun || item.Manager.State is TorrentState.Error;
    private static bool CanPause(TorrentItemViewModel item) => item.WantsToRun;

    private void UpdateDetailsPanel(TorrentItemViewModel item)
    {
        var m = item.Manager;
        DetailStatusText.Text = string.IsNullOrEmpty(item.ErrorText) ? item.StateText : $"Error: {item.ErrorText}";
        DetailSavePathText.Text = item.SaveDirectory;
        DetailHashText.Text = item.InfoHash;
        DetailTransferText.Text = $"{FormatHelper.FormatBytes(m.Monitor.DataBytesReceived)} down, " +
                                  $"{FormatHelper.FormatBytes(m.Monitor.DataBytesSent)} up this session";

        if (m.Torrent is { } t)
        {
            DetailSizeText.Text = $"{FormatHelper.FormatBytes(t.Size)} in {t.Files.Count} file{(t.Files.Count == 1 ? "" : "s")}";
            DetailPiecesText.Text = $"{t.PieceCount:N0} × {FormatHelper.FormatBytes(t.PieceLength)}";
            DetailPrivateText.Text = t.IsPrivate
                ? "Private torrent: peers come only from its trackers (no DHT or Peer Exchange)"
                : "Public torrent";
        }
        else
        {
            DetailSizeText.Text = "Waiting for torrent info…";
            DetailPiecesText.Text = "—";
            DetailPrivateText.Text = "—";
        }

        FilesEmptyText.Visibility = item.Files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetDetailsVisible(bool visible)
    {
        _detailsHidden = !visible;
        bool show = visible && _selectedTorrent != null;
        DetailsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailsRow.Height = new GridLength(show ? DetailsHeight : 0);
    }

    private void CloseDetailsButton_Click(object sender, RoutedEventArgs e) => SetDetailsVisible(false);

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var labelVisibility = e.NewSize.Width < CompactToolbarWidth ? Visibility.Collapsed : Visibility.Visible;
        AddFileLabel.Visibility = AddMagnetLabel.Visibility = SpeedCheckLabel.Visibility = SettingsLabel.Visibility = labelVisibility;
    }

    // ---- Adding torrents ----

    private async void AddFileButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.List,
            SuggestedStartLocation = PickerLocationId.Downloads
        };
        picker.FileTypeFilter.Add(".torrent");
        WindowHelper.InitializePickerWithWindow(picker, this);

        var files = await picker.PickMultipleFilesAsync();
        if (files != null && files.Count > 0)
            await AddTorrentFilesAsync(files.Select(f => f.Path).ToList());
    }

    private async Task AddTorrentFilesAsync(IReadOnlyList<string> paths)
    {
        TorrentItemViewModel? last = null;
        var errors = new List<string>();
        int added = 0;
        foreach (var path in paths)
        {
            try
            {
                last = await TorrentEngineService.Instance.AddTorrentFileAsync(path);
                added++;
            }
            catch (DuplicateTorrentException dup)
            {
                last = dup.Existing;
                if (paths.Count == 1) ShowStatusMessage(dup.Message);
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        UpdateUiState();
        if (last != null) SelectTorrent(last);
        if (added == 1 && last != null) ShowStatusMessage($"Added '{last.Name}'");
        else if (added > 1) ShowStatusMessage($"Added {added} torrents");

        if (errors.Count > 0)
            await ShowErrorDialogAsync(errors.Count == 1 ? "Couldn't add the torrent" : "Some torrents couldn't be added",
                string.Join("\n\n", errors));
    }

    private async Task AddMagnetAsync(string magnet, string? saveDir = null)
    {
        try
        {
            var vm = await TorrentEngineService.Instance.AddMagnetAsync(magnet, saveDir);
            UpdateUiState();
            SelectTorrent(vm);
            ShowStatusMessage("Magnet link added. Fetching torrent info from peers…");
        }
        catch (DuplicateTorrentException dup)
        {
            SelectTorrent(dup.Existing);
            ShowStatusMessage(dup.Message);
        }
        catch (Exception ex)
        {
            await ShowErrorDialogAsync("Couldn't add the magnet link", ex.Message);
        }
    }

    private async void AddMagnetButton_Click(object sender, RoutedEventArgs e) => await ShowAddMagnetDialogAsync(null);

    private async Task ShowAddMagnetDialogAsync(string? magnet)
    {
        if (_dialogOpen) return;
        var dialogContent = new AddMagnetDialogContent(this, magnet);
        var dialog = new ContentDialog
        {
            Title = "Add magnet link",
            Content = dialogContent,
            PrimaryButtonText = "Download",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot
        };
        // Validate before the dialog closes so the error InfoBar is actually visible.
        dialog.PrimaryButtonClick += (_, args) => args.Cancel = !dialogContent.Validate();

        var result = await ShowDialogAsync(dialog);
        if (result == ContentDialogResult.Primary)
            await AddMagnetAsync(dialogContent.MagnetUri, dialogContent.SavePath);
    }

    private void SelectTorrent(TorrentItemViewModel vm)
    {
        if (_showingOptimizer) return;
        SetDetailsVisible(true);
        TorrentListView.SelectedItem = vm;
        TorrentListView.ScrollIntoView(vm);
    }

    // ---- Toolbar ----

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
            await RunGuardedAsync(() => TorrentEngineService.Instance.StartAsync(item));
        UpdateUiState();
    }

    private async void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
        {
            PauseButton.IsEnabled = false; // stopping can take a few seconds (tracker announce)
            await RunGuardedAsync(() => TorrentEngineService.Instance.PauseAsync(item));
        }
        UpdateUiState();
    }

    private async void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
            await PromptRemoveTorrentAsync(item);
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
            OpenContainingFolder(item);
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen) return;
        var dialogContent = new SettingsDialogContent(this);
        var dialog = new ContentDialog
        {
            Title = "Settings",
            Content = dialogContent,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot
        };
        dialog.PrimaryButtonClick += (_, args) => args.Cancel = !dialogContent.Validate();

        var result = await ShowDialogAsync(dialog);
        if (result == ContentDialogResult.Primary)
        {
            try
            {
                await dialogContent.SaveSettingsAsync();
                ShowStatusMessage("Settings saved");
            }
            catch (Exception ex)
            {
                await ShowErrorDialogAsync("Some settings could not be applied", ex.Message);
            }
            try { await Optimizer.RefreshAsync(); } catch { }
        }
    }

    // ---- List & details ----

    private void TorrentListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedTorrent = TorrentListView.SelectedItem as TorrentItemViewModel;
        if (_selectedTorrent != null)
        {
            FilesListView.ItemsSource = _selectedTorrent.Files;
            UpdateDetailsPanel(_selectedTorrent);
        }
        else
        {
            FilesListView.ItemsSource = null;
        }
        SetDetailsVisible(!_detailsHidden);
        UpdateCommandStates();
    }

    private void TorrentListView_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (GetSelectedTorrent() is not { } item) return;
        switch (e.Key)
        {
            case VirtualKey.Delete:
                e.Handled = true;
                _ = PromptRemoveTorrentAsync(item);
                break;
            case VirtualKey.Enter:
                e.Handled = true;
                if (_detailsHidden) SetDetailsVisible(true); else OpenContainingFolder(item);
                break;
        }
    }

    private void TorrentListView_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TorrentItemViewModel item)
            OpenContainingFolder(item);
    }

    private async void FileIncluded_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: TorrentFileItem file } box && _selectedTorrent is { } torrent)
        {
            bool include = box.IsChecked == true;
            if (!include && torrent.Files.Count(f => f.IsIncluded) <= 1)
            {
                box.IsChecked = true; // keep at least one file; pausing is the way to download nothing
                ShowStatusMessage("At least one file must stay selected. Pause the torrent to download nothing.");
                return;
            }
            await RunGuardedAsync(() => TorrentEngineService.Instance.SetFileIncludedAsync(torrent, file, include));
            box.IsChecked = file.IsIncluded; // undo the tick if the engine refused it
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
        FilesTab.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
        GeneralInfoPanel.Visibility = files ? Visibility.Collapsed : Visibility.Visible;
    }

    #region Context Menu Handlers

    private TorrentItemViewModel? GetSelectedTorrent() => TorrentListView.SelectedItem as TorrentItemViewModel;

    // Only offer what makes sense for this torrent right now.
    private void TorrentContextMenu_Opening(object sender, object e)
    {
        var item = GetSelectedTorrent();
        bool any = item != null;
        ContextResumeItem.IsEnabled = any && CanResume(item!);
        ContextForceStartItem.IsEnabled = any && (CanResume(item!) || item!.IsQueued);
        ContextPauseItem.IsEnabled = any && CanPause(item!);
        ContextOpenFolderItem.IsEnabled = any;
        ContextCopyMagnetItem.IsEnabled = any;
        ContextCopyHashItem.IsEnabled = any;
        ContextRemoveItem.IsEnabled = any;
        ContextRemoveWithDataItem.IsEnabled = any;
    }

    private async void ContextResume_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
            await RunGuardedAsync(() => TorrentEngineService.Instance.StartAsync(item));
        UpdateUiState();
    }

    private async void ContextForceStart_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
            await RunGuardedAsync(() => TorrentEngineService.Instance.StartAsync(item, force: true));
        UpdateUiState();
    }

    private async void ContextPause_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item)
            await RunGuardedAsync(() => TorrentEngineService.Instance.PauseAsync(item));
        UpdateUiState();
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
            if (string.IsNullOrEmpty(magnet))
            {
                ShowStatusMessage("This torrent has no magnet link");
                return;
            }
            CopyToClipboard(magnet);
            ShowStatusMessage("Magnet link copied");
        }
    }

    private void ContextCopyHash_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedTorrent() is { } item && !string.IsNullOrEmpty(item.InfoHash))
        {
            CopyToClipboard(item.InfoHash);
            ShowStatusMessage("Info hash copied");
        }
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
        if (e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Contains(StandardDataFormats.Text))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Add to MinTorrent";
            e.DragUIOverride.IsCaptionVisible = true;
            DropOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private void Grid_DragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void Grid_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (_showingOptimizer) ShowOptimizer(false);

        if (!e.DataView.Contains(StandardDataFormats.StorageItems) && e.DataView.Contains(StandardDataFormats.Text))
        {
            var text = (await e.DataView.GetTextAsync()).Trim();
            if (text.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
                await AddMagnetAsync(text);
            else
                ShowStatusMessage("That text isn't a magnet link");
            return;
        }
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        var items = await e.DataView.GetStorageItemsAsync();
        var torrents = items.OfType<StorageFile>()
            .Where(f => f.FileType.Equals(".torrent", StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Path)
            .ToList();
        if (torrents.Count == 0)
        {
            ShowStatusMessage("Only .torrent files can be dropped here");
            return;
        }
        await AddTorrentFilesAsync(torrents);
        if (torrents.Count < items.Count)
            ShowStatusMessage($"Skipped {items.Count - torrents.Count} item(s) that aren't .torrent files");
    }

    #endregion

    #region Helpers

    private void ShowStatusMessage(string message)
    {
        StatusMessageText.Text = message;
        ToolTipService.SetToolTip(StatusMessageText, message);
        _statusMessageTimer.Stop();
        _statusMessageTimer.Start();
        // Screen readers announce it without moving focus.
        if (FrameworkElementAutomationPeer.FromElement(StatusMessageText) is { } peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static void CopyToClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    /// <summary>Opens Explorer with the torrent's file or folder selected, or the save folder if nothing is on disk yet.</summary>
    private void OpenContainingFolder(TorrentItemViewModel item)
    {
        try
        {
            if (TorrentEngineService.GetContentPath(item) is { } content)
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{content}\"") { UseShellExecute = true });
                return;
            }
            if (Directory.Exists(item.SaveDirectory))
            {
                Process.Start(new ProcessStartInfo { FileName = item.SaveDirectory, UseShellExecute = true });
                return;
            }
            ShowStatusMessage($"The folder {item.SaveDirectory} doesn't exist (yet)");
        }
        catch (Exception ex)
        {
            _ = ShowErrorDialogAsync("Can't open the folder", ex.Message);
        }
    }

    private async Task PromptRemoveTorrentAsync(TorrentItemViewModel item, bool deleteFilesByDefault = false)
    {
        if (_dialogOpen) return;
        var checkContent = new CheckBox
        {
            Content = "Also delete the downloaded files",
            IsChecked = deleteFilesByDefault
        };
        var warning = new TextBlock
        {
            Text = "The files will be deleted permanently, not moved to the Recycle Bin.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            Visibility = deleteFilesByDefault ? Visibility.Visible : Visibility.Collapsed,
        };

        var dialog = new ContentDialog
        {
            Title = "Remove torrent?",
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = $"'{item.Name}' will be removed from MinTorrent.", TextWrapping = TextWrapping.Wrap },
                    checkContent,
                    warning,
                }
            },
            PrimaryButtonText = deleteFilesByDefault ? "Remove and delete" : "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot
        };
        checkContent.Checked += (_, _) => { warning.Visibility = Visibility.Visible; dialog.PrimaryButtonText = "Remove and delete"; };
        checkContent.Unchecked += (_, _) => { warning.Visibility = Visibility.Collapsed; dialog.PrimaryButtonText = "Remove"; };

        var result = await ShowDialogAsync(dialog);
        if (result == ContentDialogResult.Primary)
        {
            bool deleteData = checkContent.IsChecked ?? false;
            string name = item.Name;
            int index = TorrentEngineService.Instance.Torrents.IndexOf(item);
            await RunGuardedAsync(() => TorrentEngineService.Instance.RemoveAsync(item, deleteData));
            UpdateUiState();
            if (TorrentEngineService.Instance.Torrents.Contains(item)) return; // failed; the error was already shown

            // Keep a selection nearby so the keyboard user can carry on.
            var list = TorrentEngineService.Instance.Torrents;
            if (list.Count > 0 && index >= 0)
            {
                TorrentListView.SelectedItem = list[Math.Min(index, list.Count - 1)];
                TorrentListView.Focus(FocusState.Programmatic);
            }
            ShowStatusMessage(deleteData ? $"Removed '{name}' and deleted its files" : $"Removed '{name}'");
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

    /// <summary>WinUI allows one ContentDialog at a time; a second ShowAsync throws.</summary>
    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        if (_dialogOpen) return ContentDialogResult.None;
        _dialogOpen = true;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task ShowErrorDialogAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new ScrollViewer
            {
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            },
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot
        };
        try
        {
            if (_dialogOpen)
            {
                ShowStatusMessage($"{title}: {message}");
                return;
            }
            await ShowDialogAsync(dialog);
        }
        catch (Exception)
        {
            ShowStatusMessage($"{title}: {message}");
        }
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_shutdownComplete) return;
        args.Cancel = true;

        // The close button keeps MinTorrent (and the downloads) running in the tray; Exit really quits.
        if (!_exitRequested && _tray != null && SettingsService.Instance.Current.CloseToTray)
        {
            HideToTray();
            return;
        }
        _exitRequested = true;
        _ = ShutdownAndCloseAsync();
    }

    private bool _shuttingDown;

    private async Task ShutdownAndCloseAsync()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _closing = true;
        WindowHelper.GetAppWindow(this).Hide();
        _updateTimer.Stop();
        _statusMessageTimer.Stop();
        _reannounceTimer.Stop();
        Optimizer.CancelWork();
        try
        {
            // Give the engine time to flush its write cache and save resume data (tracker announces are capped
            // separately). The window is already hidden, so waiting costs the user nothing.
            await Task.WhenAny(TorrentEngineService.Instance.ShutdownAsync(), Task.Delay(TimeSpan.FromSeconds(30)));
        }
        catch (Exception ex)
        {
            App.LogCrash(ex); // closing anyway
        }
        _tray?.Dispose();
        _tray = null;
        _shutdownComplete = true;
        Close();
    }

    #endregion
}
