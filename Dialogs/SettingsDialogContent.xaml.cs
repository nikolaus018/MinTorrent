using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using MinTorrent.Helpers;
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
        var settings = SettingsService.Instance.Current;
        DefaultPathTextBox.Text = settings.DefaultDownloadPath;
        MaxDownloadNumberBox.Value = settings.MaxDownloadSpeedKb;
        MaxUploadNumberBox.Value = settings.MaxUploadSpeedKb;
        PortNumberBox.Value = settings.ListenPort;
        DhtToggle.IsOn = settings.EnableDht;
        UpnpToggle.IsOn = settings.EnableUpnp;
        LpdToggle.IsOn = settings.EnableLocalPeerDiscovery;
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

    public async Task SaveSettingsAsync()
    {
        var settings = SettingsService.Instance.Current;
        settings.DefaultDownloadPath = DefaultPathTextBox.Text.Trim();
        settings.MaxDownloadSpeedKb = double.IsNaN(MaxDownloadNumberBox.Value) ? 0 : (int)MaxDownloadNumberBox.Value;
        settings.MaxUploadSpeedKb = double.IsNaN(MaxUploadNumberBox.Value) ? 0 : (int)MaxUploadNumberBox.Value;
        settings.ListenPort = double.IsNaN(PortNumberBox.Value) ? 55123 : (int)PortNumberBox.Value;
        settings.EnableDht = DhtToggle.IsOn;
        settings.EnableUpnp = UpnpToggle.IsOn;
        settings.EnableLocalPeerDiscovery = LpdToggle.IsOn;

        SettingsService.Instance.Save();
        await TorrentEngineService.Instance.ApplySettingsAsync();
    }
}
