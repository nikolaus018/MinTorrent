using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using MinTorrent.Helpers;
using MinTorrent.Models;
using MinTorrent.Services;

namespace MinTorrent.Dialogs;

public sealed partial class SettingsDialogContent : UserControl
{
    private readonly Window _parentWindow;

    public SettingsDialogContent(Window parentWindow)
    {
        InitializeComponent();
        _parentWindow = parentWindow;
        LoadCurrentSettings();
    }

    private void LoadCurrentSettings()
    {
        var s = SettingsService.Instance.Current;
        DefaultPathTextBox.Text = s.DefaultDownloadPath;
        MaxActiveNumberBox.Value = s.MaxActiveDownloads;
        KeepAwakeToggle.IsOn = s.PreventSleepWhileDownloading;
        MaxDownloadNumberBox.Value = s.MaxDownloadSpeedKb;
        MaxUploadNumberBox.Value = s.MaxUploadSpeedKb;
        MaxConnectionsNumberBox.Value = s.MaxConnections;
        PerTorrentNumberBox.Value = s.MaxConnectionsPerTorrent;
        HalfOpenNumberBox.Value = s.MaxHalfOpenConnections;
        UploadSlotsNumberBox.Value = s.UploadSlotsPerTorrent;
        DiskCacheNumberBox.Value = s.DiskCacheMb;
        OpenFilesNumberBox.Value = s.MaxOpenFiles;
        CacheReadsToggle.IsOn = s.CacheReads;
        PortNumberBox.Value = s.ListenPort;
        EncryptionComboBox.SelectedItem = EncryptionComboBox.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == s.Encryption.ToString()) ?? EncryptionComboBox.Items[0];
        UpnpToggle.IsOn = s.EnableUpnp;
        DhtToggle.IsOn = s.EnableDht;
        PexToggle.IsOn = s.EnablePeerExchange;
        LpdToggle.IsOn = s.EnableLocalPeerDiscovery;
        PublicTrackersToggle.IsOn = s.AddPublicTrackers;
        CloseToTrayToggle.IsOn = s.CloseToTray;
        try { StartWithWindowsToggle.IsOn = StartupService.IsEnabled(); } catch { StartWithWindowsToggle.IsEnabled = false; }
        UpdateDefaultAppStatus();
    }

    private void UpdateDefaultAppStatus()
    {
        bool here = FileAssociationService.IsRegisteredHere();
        DefaultAppStatusText.Text = here
            ? "Magnet links and .torrent files open in MinTorrent."
            : "Magnet links and .torrent files don't open in MinTorrent yet.";
        DefaultAppButton.Visibility = here ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void DefaultAppButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            FileAssociationService.Register();
            // Windows won't let an app override a default the user picked; if one is set, show where to change it.
            if (FileAssociationService.HasUserChoiceForOtherApp())
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:defaultapps?registeredAppUser=MinTorrent"));
                DefaultAppStatusText.Text = "Another app is set as the default. In the Settings window that opened, choose MinTorrent for MAGNET and .torrent.";
                return;
            }
            UpdateDefaultAppStatus();
        }
        catch (Exception ex)
        {
            DefaultAppStatusText.Text = $"Couldn't register MinTorrent: {ex.Message}";
        }
    }

    private async void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.Downloads
        };
        picker.FileTypeFilter.Add("*");
        WindowHelper.InitializePickerWithWindow(picker, _parentWindow);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null)
        {
            DefaultPathTextBox.Text = folder.Path;
        }
    }

    /// <summary>Called before the dialog closes; returning false keeps it open with the error visible.</summary>
    public bool Validate()
    {
        var path = DefaultPathTextBox.Text.Trim();
        string? error = null;
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            error = "The save location must be a full folder path, like C:\\Users\\you\\Downloads.";
        else
        {
            try { Directory.CreateDirectory(path); }
            catch (Exception ex) { error = $"Can't use that folder: {ex.Message}"; }
        }

        ErrorInfoBar.Message = error ?? "";
        ErrorInfoBar.IsOpen = error != null;
        ErrorInfoBar.Visibility = error != null ? Visibility.Visible : Visibility.Collapsed; // no empty gap when closed
        if (error != null) SettingsScroller.ChangeView(null, 0, null); // the error is at the top
        return error == null;
    }

    private static int Read(NumberBox box, int fallback) =>
        double.IsNaN(box.Value) ? fallback : (int)Math.Clamp(Math.Round(box.Value), box.Minimum, box.Maximum);

    public async Task SaveSettingsAsync()
    {
        var s = SettingsService.Instance.Current;
        s.DefaultDownloadPath = DefaultPathTextBox.Text.Trim();
        s.MaxActiveDownloads = Read(MaxActiveNumberBox, s.MaxActiveDownloads);
        s.PreventSleepWhileDownloading = KeepAwakeToggle.IsOn;
        s.MaxDownloadSpeedKb = Read(MaxDownloadNumberBox, 0);
        s.MaxUploadSpeedKb = Read(MaxUploadNumberBox, 0);
        s.MaxConnections = Read(MaxConnectionsNumberBox, s.MaxConnections);
        s.MaxConnectionsPerTorrent = Read(PerTorrentNumberBox, s.MaxConnectionsPerTorrent);
        s.MaxHalfOpenConnections = Read(HalfOpenNumberBox, s.MaxHalfOpenConnections);
        s.UploadSlotsPerTorrent = Read(UploadSlotsNumberBox, s.UploadSlotsPerTorrent);
        s.DiskCacheMb = Read(DiskCacheNumberBox, s.DiskCacheMb);
        s.MaxOpenFiles = Read(OpenFilesNumberBox, s.MaxOpenFiles);
        s.CacheReads = CacheReadsToggle.IsOn;
        s.ListenPort = Read(PortNumberBox, s.ListenPort); // a cleared box keeps the current port
        if (EncryptionComboBox.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<EncryptionPreference>(tag, out var enc))
            s.Encryption = enc;
        s.EnableUpnp = UpnpToggle.IsOn;
        s.EnableDht = DhtToggle.IsOn;
        s.EnablePeerExchange = PexToggle.IsOn;
        s.EnableLocalPeerDiscovery = LpdToggle.IsOn;
        s.AddPublicTrackers = PublicTrackersToggle.IsOn;
        s.CloseToTray = CloseToTrayToggle.IsOn;
        s.Sanitize();
        if (StartWithWindowsToggle.IsEnabled && StartWithWindowsToggle.IsOn != StartupService.IsEnabled())
            StartupService.SetEnabled(StartWithWindowsToggle.IsOn);

        // Apply first: if the engine rejects something, the old file stays on disk instead of a broken one.
        await TorrentEngineService.Instance.ApplySettingsAsync();
        SettingsService.Instance.Save();
    }
}
