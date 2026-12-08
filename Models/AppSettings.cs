using System;
using System.Collections.Generic;
using System.IO;

namespace MinTorrent.Models;

public class SavedTorrentEntry
{
    public string? MagnetUri { get; set; }
    public string? TorrentFilePath { get; set; }
    public string SaveDirectory { get; set; } = string.Empty;
    public bool WasRunning { get; set; } = true;
    public bool ForceStart { get; set; }

    /// <summary>Paths (relative to the torrent) the user chose not to download. MonoTorrent does not persist priorities itself.</summary>
    public List<string> SkippedFiles { get; set; } = new();
}

public enum EncryptionPreference
{
    /// <summary>Try encrypted first, fall back to plain text: the most peers, and harder for ISPs to throttle.</summary>
    PreferEncrypted,
    /// <summary>Only encrypted peers. Fewer peers, so usually slower.</summary>
    RequireEncrypted,
    /// <summary>Try plain text first, fall back to encrypted.</summary>
    PreferPlain,
}

public class AppSettings
{
    public const int MaxRateKb = 2_000_000; // ~2 GB/s; keeps KB * 1024 inside int, which MonoTorrent requires

    public string DefaultDownloadPath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    public int MaxDownloadSpeedKb { get; set; } = 0; // 0 = unlimited
    public int MaxUploadSpeedKb { get; set; } = 0;   // 0 = unlimited

    public int ListenPort { get; set; } = 55123;
    public bool EnableDht { get; set; } = true;
    public bool EnableUpnp { get; set; } = true;
    public bool EnableLocalPeerDiscovery { get; set; } = true;

    /// <summary>Format of this file. Missing in files from before version 2, which had MonoTorrent's stock tuning.</summary>
    public int SettingsVersion { get; set; }
    public const int CurrentVersion = 2;

    // ---- Speed tuning ----
    // Sized for a typical 100+ Mbps line, so a fast download doesn't need the Speed check first.
    // (MonoTorrent's own defaults, 150 / 8 / 60 / 5 MB, top out far below a modern connection.)
    public int MaxConnections { get; set; } = 500;
    public int MaxHalfOpenConnections { get; set; } = 50;
    public int MaxConnectionsPerTorrent { get; set; } = 200;
    public int UploadSlotsPerTorrent { get; set; } = 8;
    public int DiskCacheMb { get; set; } = 64;
    public bool CacheReads { get; set; } = false;
    public int MaxOpenFiles { get; set; } = 512;
    public EncryptionPreference Encryption { get; set; } = EncryptionPreference.PreferEncrypted;
    public bool EnablePeerExchange { get; set; } = true;

    /// <summary>Downloads beyond this many wait in a queue, so bandwidth isn't split thin. 0 = no limit.</summary>
    public int MaxActiveDownloads { get; set; } = 0;
    /// <summary>Downloads slower than this for a minute stop holding a queue slot.</summary>
    public int StalledThresholdKb { get; set; } = 5;

    public bool AddPublicTrackers { get; set; } = false;
    public List<string> PublicTrackers { get; set; } = new();
    public DateTime? PublicTrackersUpdatedUtc { get; set; }

    public bool PreventSleepWhileDownloading { get; set; } = false;

    /// <summary>The close button hides the window to the tray; downloads keep running until Exit.</summary>
    public bool CloseToTray { get; set; } = true;
    /// <summary>Whether the "still running in the tray" notice was shown (once).</summary>
    public bool TrayHintShown { get; set; }

    // ---- Last speed check ----
    public double? MeasuredDownloadMbps { get; set; }
    public double? MeasuredUploadMbps { get; set; }
    public DateTime? LastOptimizedUtc { get; set; }

    public List<SavedTorrentEntry> SavedTorrents { get; set; } = new();

    /// <summary>Clamps every value into a range MonoTorrent accepts, so a bad settings.json can't stop the engine from starting.</summary>
    public void Sanitize()
    {
        if (SettingsVersion < 2)
        {
            // Values still at the old stock defaults were never chosen by the user: move them up.
            if (MaxConnections == 150) MaxConnections = 500;
            if (MaxHalfOpenConnections == 8) MaxHalfOpenConnections = 50;
            if (MaxConnectionsPerTorrent == 60) MaxConnectionsPerTorrent = 200;
            if (DiskCacheMb == 5) DiskCacheMb = 64;
            if (MaxOpenFiles == 196) MaxOpenFiles = 512;
            SettingsVersion = CurrentVersion;
        }

        MaxDownloadSpeedKb = Math.Clamp(MaxDownloadSpeedKb, 0, MaxRateKb);
        MaxUploadSpeedKb = Math.Clamp(MaxUploadSpeedKb, 0, MaxRateKb);
        if (ListenPort is < 1 or > 65535) ListenPort = 55123;
        MaxConnections = Math.Clamp(MaxConnections, 10, 5000);
        MaxHalfOpenConnections = Math.Clamp(MaxHalfOpenConnections, 1, 500);
        MaxConnectionsPerTorrent = Math.Clamp(MaxConnectionsPerTorrent, 5, 2000);
        UploadSlotsPerTorrent = Math.Clamp(UploadSlotsPerTorrent, 0, 200);
        DiskCacheMb = Math.Clamp(DiskCacheMb, 0, 1024);
        MaxOpenFiles = Math.Clamp(MaxOpenFiles, 16, 8192);
        MaxActiveDownloads = Math.Clamp(MaxActiveDownloads, 0, 100);
        StalledThresholdKb = Math.Clamp(StalledThresholdKb, 0, 10_000);
        PublicTrackers ??= new();
        SavedTorrents ??= new();
        foreach (var s in SavedTorrents) s.SkippedFiles ??= new();
    }
}
