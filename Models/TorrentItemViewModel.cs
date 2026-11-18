using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using MonoTorrent.Client;
using MinTorrent.Helpers;
using Windows.UI;

namespace MinTorrent.Models;

public class TorrentItemViewModel : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private double _progress;
    private string _formattedProgress = "0.0%";
    private string _formattedProgressDetail = "0 B / 0 B";
    private string _stateText = "Stopped";
    private SolidColorBrush _statusBrush = new SolidColorBrush(Colors.Gray);
    private string _formattedDownloadSpeed = "0 B/s";
    private string _formattedUploadSpeed = "0 B/s";
    private string _peersText = "0 / 0";
    private string _etaText = "—";
    private bool _isDownloadingOrSeeding;
    private TorrentState? _lastBrushState;

    public TorrentManager Manager { get; }
    public string? MagnetUri { get; set; }
    public string? TorrentFilePath { get; set; }
    public string SaveDirectory { get; }
    public string InfoHash { get; }

    public ObservableCollection<TorrentFileItem> Files { get; } = new();
    public ObservableCollection<PeerItem> Peers { get; } = new();
    public ObservableCollection<string> Trackers { get; } = new();

    public TorrentItemViewModel(TorrentManager manager, string saveDir, string? magnetUri = null, string? torrentFilePath = null)
    {
        Manager = manager ?? throw new ArgumentNullException(nameof(manager));
        SaveDirectory = saveDir;
        MagnetUri = magnetUri;
        TorrentFilePath = torrentFilePath;
        InfoHash = manager.InfoHashes.V1OrV2.ToHex();
        _name = manager.Torrent?.Name ?? manager.MagnetLink?.Name ?? "Retrieving metadata...";
        UpdateState();
    }

    public string Name
    {
        get => _name;
        set
        {
            if (_name != value)
            {
                _name = value;
                OnPropertyChanged();
            }
        }
    }

    public double Progress
    {
        get => _progress;
        set
        {
            if (Math.Abs(_progress - value) > 0.05)
            {
                _progress = value;
                OnPropertyChanged();
            }
        }
    }

    public string FormattedProgress
    {
        get => _formattedProgress;
        set
        {
            if (_formattedProgress != value)
            {
                _formattedProgress = value;
                OnPropertyChanged();
            }
        }
    }

    public string FormattedProgressDetail
    {
        get => _formattedProgressDetail;
        set
        {
            if (_formattedProgressDetail != value)
            {
                _formattedProgressDetail = value;
                OnPropertyChanged();
            }
        }
    }

    public string StateText
    {
        get => _stateText;
        set
        {
            if (_stateText != value)
            {
                _stateText = value;
                OnPropertyChanged();
            }
        }
    }

    public SolidColorBrush StatusBrush
    {
        get => _statusBrush;
        set
        {
            if (_statusBrush != value)
            {
                _statusBrush = value;
                OnPropertyChanged();
            }
        }
    }

    public string FormattedDownloadSpeed
    {
        get => _formattedDownloadSpeed;
        set
        {
            if (_formattedDownloadSpeed != value)
            {
                _formattedDownloadSpeed = value;
                OnPropertyChanged();
            }
        }
    }

    public string FormattedUploadSpeed
    {
        get => _formattedUploadSpeed;
        set
        {
            if (_formattedUploadSpeed != value)
            {
                _formattedUploadSpeed = value;
                OnPropertyChanged();
            }
        }
    }

    public string PeersText
    {
        get => _peersText;
        set
        {
            if (_peersText != value)
            {
                _peersText = value;
                OnPropertyChanged();
            }
        }
    }

    public string EtaText
    {
        get => _etaText;
        set
        {
            if (_etaText != value)
            {
                _etaText = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsDownloadingOrSeeding
    {
        get => _isDownloadingOrSeeding;
        set
        {
            if (_isDownloadingOrSeeding != value)
            {
                _isDownloadingOrSeeding = value;
                OnPropertyChanged();
            }
        }
    }

    public void UpdateState()
    {
        // Swap the placeholder name for the real one once metadata arrives.
        if (Manager.Torrent != null && (string.IsNullOrEmpty(_name) || _name == "Retrieving metadata..."))
        {
            Name = string.IsNullOrEmpty(Manager.Torrent.Name) ? "Unnamed Torrent" : Manager.Torrent.Name;
        }

        double prog = Manager.Progress;
        Progress = prog;
        FormattedProgress = $"{prog:F1}%";

        long totalBytes = Manager.Torrent?.Size ?? 0;
        long bytesDownloaded = Manager.Monitor.DataBytesReceived;
        if (totalBytes > 0)
        {
            long completedBytes = (long)(totalBytes * (prog / 100.0));
            FormattedProgressDetail = $"{FormatHelper.FormatBytes(completedBytes)} / {FormatHelper.FormatBytes(totalBytes)}";
        }
        else
        {
            FormattedProgressDetail = $"{FormatHelper.FormatBytes(bytesDownloaded)} downloaded";
        }

        long downRate = Manager.Monitor.DownloadRate;
        long upRate = Manager.Monitor.UploadRate;
        FormattedDownloadSpeed = FormatHelper.FormatSpeed(downRate);
        FormattedUploadSpeed = FormatHelper.FormatSpeed(upRate);

        int connectedPeers = Manager.OpenConnections;
        int seeds = Manager.Peers.Seeds;
        PeersText = $"{connectedPeers} peers ({seeds} seeds)";

        if (downRate > 0 && totalBytes > 0 && prog < 100)
        {
            long remainingBytes = totalBytes - (long)(totalBytes * (prog / 100.0));
            if (remainingBytes > 0)
            {
                long seconds = remainingBytes / downRate;
                EtaText = FormatHelper.FormatEta(TimeSpan.FromSeconds(seconds));
            }
            else
            {
                EtaText = "—";
            }
        }
        else
        {
            EtaText = "—";
        }

        var state = Manager.State;
        StateText = state switch
        {
            TorrentState.Downloading => "Downloading",
            TorrentState.Seeding => "Seeding",
            TorrentState.Paused => "Paused",
            TorrentState.Stopped => "Stopped",
            TorrentState.Starting => "Starting",
            TorrentState.Stopping => "Stopping",
            TorrentState.Hashing => "Hashing...",
            TorrentState.Metadata => "Downloading Metadata...",
            TorrentState.Error => "Error: " + (Manager.Error?.Exception?.Message ?? "Unknown error"),
            _ => state.ToString()
        };

        // Only swap the brush when the state actually changes (a new brush every tick re-renders every badge).
        if (state != _lastBrushState)
        {
            _lastBrushState = state;
            StatusBrush = new SolidColorBrush(state switch
            {
                TorrentState.Downloading => Color.FromArgb(255, 16, 124, 65),  // Green
                TorrentState.Seeding => Color.FromArgb(255, 0, 120, 215),      // Blue
                TorrentState.Paused => Color.FromArgb(255, 202, 80, 16),       // Orange
                TorrentState.Metadata => Color.FromArgb(255, 136, 23, 152),    // Purple
                TorrentState.Hashing => Color.FromArgb(255, 0, 153, 188),      // Cyan
                TorrentState.Error => Color.FromArgb(255, 216, 59, 1),         // Red
                _ => Color.FromArgb(255, 128, 128, 128)                        // Gray
            });
        }

        IsDownloadingOrSeeding = state == TorrentState.Downloading || state == TorrentState.Seeding;

        // Populate Files once metadata is available
        if (Manager.Files != null && Manager.Files.Count > 0 && Files.Count != Manager.Files.Count)
        {
            Files.Clear();
            foreach (var f in Manager.Files)
            {
                Files.Add(new TorrentFileItem
                {
                    Path = f.Path,
                    Length = f.Length,
                    Progress = f.BitField?.PercentComplete ?? 0
                });
            }
        }
        else if (Manager.Files != null && Files.Count == Manager.Files.Count)
        {
            for (int i = 0; i < Files.Count; i++)
            {
                Files[i].Progress = Manager.Files[i].BitField?.PercentComplete ?? 0;
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
