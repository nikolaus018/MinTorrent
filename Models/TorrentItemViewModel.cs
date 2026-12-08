using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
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
    private string? _lastBrushKey;
    private string _errorText = string.Empty;
    private bool _isQueued;

    public TorrentManager Manager { get; }
    public string? MagnetUri { get; set; }
    public string? TorrentFilePath { get; set; }
    public string SaveDirectory { get; }
    public string InfoHash { get; }

    public ObservableCollection<TorrentFileItem> Files { get; } = new();

    /// <summary>What the user asked for (Resume vs Pause). The queue decides whether it actually runs right now.</summary>
    public bool WantsToRun { get; set; }
    /// <summary>Bypasses the download queue.</summary>
    public bool ForceStart { get; set; }
    /// <summary>When the download first dropped below the stall threshold; null while it's going fast enough.</summary>
    public DateTime? SlowSince { get; set; }
    public HashSet<string> SkippedPaths { get; } = new(StringComparer.Ordinal);
    public bool PrioritiesApplied { get; set; }
    /// <summary>When an errored torrent is next restarted automatically; null when no retry is pending.</summary>
    public DateTime? NextRetryUtc { get; set; }
    /// <summary>Wait before the next automatic retry; doubles after each failure, resets once it runs fine.</summary>
    public TimeSpan RetryDelay { get; set; }
    /// <summary>Bytes of the wanted files not downloaded yet (0 until the torrent's info is known).</summary>
    public long RemainingBytes { get; private set; }
    /// <summary>Set by the engine when the drive can't hold what's left to download; shown on the card.</summary>
    public string DiskWarning { get; set; } = "";
    // Notification bookkeeping, so each event is announced once.
    public bool WasDownloading { get; set; }
    public bool ErrorNotified { get; set; }
    public bool DiskWarningNotified { get; set; }
    /// <summary>Public trackers this app added, so they can be taken off again if the torrent turns out private.</summary>
    public List<Uri> AddedTrackers { get; } = new();

    /// <summary>True once everything the user wants from this torrent is on disk.</summary>
    public bool IsDownloadDone => Manager.Complete || (Manager.HasMetadata && SkippedPaths.Count > 0 && Manager.PartialProgress >= 99.999);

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
            // Small steps are skipped to save redraws, but reaching 0 or 100 always shows.
            if (Math.Abs(_progress - value) > 0.05 || (value != _progress && (value >= 100 || value <= 0)))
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

    public bool IsQueued
    {
        get => _isQueued;
        set
        {
            if (_isQueued != value)
            {
                _isQueued = value;
                OnPropertyChanged();
                UpdateState();
            }
        }
    }

    /// <summary>The engine's error, shown in the details panel and the badge tooltip instead of inside the badge.</summary>
    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (_errorText != value)
            {
                _errorText = value;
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

        // With skipped files, progress and size mean "of what you asked for", not of the whole torrent.
        bool partial = SkippedPaths.Count > 0 && Manager.HasMetadata;
        double prog = partial ? Manager.PartialProgress : Manager.Progress;
        Progress = prog;
        FormattedProgress = $"{prog:F1}%";

        long totalBytes = 0;
        if (Manager.HasMetadata)
        {
            totalBytes = partial
                ? Manager.Files.Where(f => f.Priority != MonoTorrent.Priority.DoNotDownload).Sum(f => f.Length)
                : Manager.Torrent?.Size ?? 0;
        }
        RemainingBytes = totalBytes > 0 ? Math.Max(0, totalBytes - (long)(totalBytes * (prog / 100.0))) : 0;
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
        PeersText = $"{connectedPeers} ({seeds} seed{(seeds == 1 ? "" : "s")})";

        EtaText = "—";
        if (downRate > 0 && totalBytes > 0 && prog < 100)
        {
            long remainingBytes = totalBytes - (long)(totalBytes * (prog / 100.0));
            if (remainingBytes > 0)
                EtaText = FormatHelper.FormatEta(TimeSpan.FromSeconds(remainingBytes / downRate));
        }

        var state = Manager.State;
        bool queued = IsQueued && state is TorrentState.Stopped or TorrentState.Stopping;
        ErrorText = state == TorrentState.Error ? Manager.Error?.Exception?.Message ?? "Unknown error" : string.Empty;
        StateText = queued ? "Queued" : state switch
        {
            TorrentState.Downloading when IsDownloadDone => "Done",
            TorrentState.Downloading => "Downloading",
            TorrentState.Seeding => "Seeding",
            TorrentState.Paused => "Paused",
            // Pausing stops the torrent, so "stopped and not wanted" is what the user knows as paused.
            TorrentState.Stopped when !WantsToRun => "Paused",
            TorrentState.Stopped => "Starting",
            TorrentState.Starting => "Starting",
            TorrentState.Stopping => "Stopping",
            TorrentState.Hashing => "Checking",
            TorrentState.Metadata => "Fetching info",
            TorrentState.Error => "Error",
            _ => state.ToString()
        };

        // Only swap the brush when the label changes (a new brush every tick re-renders every badge).
        // All colors keep white 11px text at WCAG AA contrast (4.5:1) or better.
        if (StateText != _lastBrushKey)
        {
            _lastBrushKey = StateText;
            StatusBrush = new SolidColorBrush(StateText switch
            {
                "Queued" => Color.FromArgb(255, 92, 92, 140),                 // Indigo
                "Downloading" or "Done" => Color.FromArgb(255, 16, 124, 65),  // Green
                "Seeding" => Color.FromArgb(255, 0, 99, 177),                 // Blue
                "Paused" => Color.FromArgb(255, 176, 70, 14),                 // Orange
                "Fetching info" => Color.FromArgb(255, 136, 23, 152),         // Purple
                "Checking" => Color.FromArgb(255, 0, 110, 140),               // Teal
                "Error" => Color.FromArgb(255, 196, 43, 28),                  // Red
                _ => Color.FromArgb(255, 96, 96, 96)                          // Gray
            });
        }

        // The error goes where the eye already is, instead of only into the details panel.
        if (state == TorrentState.Error)
        {
            var retry = NextRetryUtc is { } at && WantsToRun
                ? $" (retrying in {FormatHelper.FormatEta(at - DateTime.UtcNow) switch { "—" => "a moment", var t => t }})"
                : "";
            FormattedProgressDetail = $"Error: {ErrorText}{retry}";
        }
        else if (!string.IsNullOrEmpty(DiskWarning))
        {
            FormattedProgressDetail += $"  ·  {DiskWarning}";
        }

        IsDownloadingOrSeeding = state == TorrentState.Downloading || state == TorrentState.Seeding;

        // Populate Files once metadata is available
        if (Manager.HasMetadata && Manager.Files.Count > 0 && Files.Count != Manager.Files.Count)
        {
            Files.Clear();
            foreach (var f in Manager.Files)
            {
                Files.Add(new TorrentFileItem
                {
                    File = f,
                    Path = f.Path,
                    Length = f.Length,
                    IsIncluded = !SkippedPaths.Contains(f.Path),
                    Progress = f.BitField?.PercentComplete ?? 0
                });
            }
        }
        else if (Manager.HasMetadata && Files.Count == Manager.Files.Count)
        {
            for (int i = 0; i < Files.Count; i++)
            {
                Files[i].Progress = Manager.Files[i].BitField?.PercentComplete ?? 0;
            }
        }
    }

    /// <summary>What screen readers announce for the list row.</summary>
    public override string ToString() => $"{Name}, {StateText}, {FormattedProgress}";

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
