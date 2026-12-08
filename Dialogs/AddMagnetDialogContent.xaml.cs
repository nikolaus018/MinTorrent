using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using MinTorrent.Helpers;
using MinTorrent.Services;

namespace MinTorrent.Dialogs;

public sealed partial class AddMagnetDialogContent : UserControl
{
    private readonly Window _parentWindow;

    public string MagnetUri => MagnetTextBox.Text.Trim();
    public string SavePath => SavePathTextBox.Text.Trim();

    public AddMagnetDialogContent(Window parentWindow, string? magnet = null)
    {
        InitializeComponent();
        _parentWindow = parentWindow;
        SavePathTextBox.Text = SettingsService.Instance.Current.DefaultDownloadPath;
        if (!string.IsNullOrWhiteSpace(magnet)) MagnetTextBox.Text = magnet;
        Loaded += OnLoaded;
    }

    // Most people copy the link first, so offer it straight away.
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var data = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                var text = (await data.GetTextAsync()).Trim();
                if (string.IsNullOrEmpty(MagnetTextBox.Text) && text.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
                {
                    MagnetTextBox.Text = text;
                    MagnetTextBox.SelectAll();
                }
            }
        }
        catch
        {
            // Clipboard busy or unavailable: the user can paste by hand.
        }
        MagnetTextBox.Focus(FocusState.Programmatic);
    }

    private void MagnetTextBox_TextChanged(object sender, TextChangedEventArgs e) => ErrorInfoBar.IsOpen = false;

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
            SavePathTextBox.Text = folder.Path;
        }
    }

    public bool Validate()
    {
        if (string.IsNullOrWhiteSpace(MagnetUri))
        {
            ErrorInfoBar.Message = "Please enter a magnet link.";
            ErrorInfoBar.IsOpen = true;
            return false;
        }

        if (!MagnetUri.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            ErrorInfoBar.Message = "The URI must begin with 'magnet:?'.";
            ErrorInfoBar.IsOpen = true;
            return false;
        }

        if (string.IsNullOrWhiteSpace(SavePath) || !System.IO.Path.IsPathFullyQualified(SavePath))
        {
            ErrorInfoBar.Message = @"Enter a full folder path, like C:\Users\you\Downloads.";
            ErrorInfoBar.IsOpen = true;
            return false;
        }

        try
        {
            var magnet = MonoTorrent.MagnetLink.Parse(MagnetUri);
            if (TorrentEngineService.Instance.Contains(magnet.InfoHashes))
            {
                ErrorInfoBar.Message = "This torrent is already in your list.";
                ErrorInfoBar.IsOpen = true;
                return false;
            }
        }
        catch (Exception ex)
        {
            ErrorInfoBar.Message = $"That magnet link isn't valid: {ex.Message}";
            ErrorInfoBar.IsOpen = true;
            return false;
        }

        ErrorInfoBar.IsOpen = false;
        return true;
    }
}
