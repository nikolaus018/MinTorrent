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
}

public class AppSettings
{
    public string DefaultDownloadPath { get; set; } = 
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    public int MaxDownloadSpeedKb { get; set; } = 0; // 0 = unlimited
    public int MaxUploadSpeedKb { get; set; } = 0;   // 0 = unlimited

    public int ListenPort { get; set; } = 55123;
    public bool EnableDht { get; set; } = true;
    public bool EnableUpnp { get; set; } = true;
    public bool EnableLocalPeerDiscovery { get; set; } = true;

    public List<SavedTorrentEntry> SavedTorrents { get; set; } = new();
}
