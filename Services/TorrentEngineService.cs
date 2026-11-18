using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using MonoTorrent;
using MonoTorrent.Client;
using MinTorrent.Helpers;
using MinTorrent.Models;

namespace MinTorrent.Services;

public class TorrentEngineService
{
    private static readonly Lazy<TorrentEngineService> _instance = new(() => new TorrentEngineService());
    public static TorrentEngineService Instance => _instance.Value;

    private ClientEngine? _engine;
    private readonly string _cacheDirectory;
    private bool _isInitialized;

    public ObservableCollection<TorrentItemViewModel> Torrents { get; } = new();

    public long TotalDownloadRate => _engine?.TotalDownloadRate ?? 0;
    public long TotalUploadRate => _engine?.TotalUploadRate ?? 0;

    public TorrentEngineService()
    {
        _cacheDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MinTorrent",
            "Cache"
        );
        Directory.CreateDirectory(_cacheDirectory);
    }

    public async Task InitializeAsync()
    {
        if (_isInitialized) return;

        var settings = SettingsService.Instance.Current;
        var builder = new EngineSettingsBuilder
        {
            CacheDirectory = _cacheDirectory,
            AutoSaveLoadFastResume = true,
            AutoSaveLoadMagnetLinkMetadata = true,
            AutoSaveLoadDhtCache = true,
            AllowPortForwarding = settings.EnableUpnp,
            AllowLocalPeerDiscovery = settings.EnableLocalPeerDiscovery,
            MaximumDownloadRate = settings.MaxDownloadSpeedKb > 0 ? settings.MaxDownloadSpeedKb * 1024 : 0,
            MaximumUploadRate = settings.MaxUploadSpeedKb > 0 ? settings.MaxUploadSpeedKb * 1024 : 0
        };

        if (settings.ListenPort > 0 && settings.ListenPort <= 65535)
        {
            builder.ListenEndPoints = new Dictionary<string, IPEndPoint>
            {
                { "ipv4", new IPEndPoint(IPAddress.Any, settings.ListenPort) }
            };
        }

        _engine = new ClientEngine(builder.ToSettings());

        // Restore saved torrents
        var savedList = settings.SavedTorrents.ToList();
        foreach (var saved in savedList)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(saved.TorrentFilePath) && File.Exists(saved.TorrentFilePath))
                {
                    await AddTorrentFileInternalAsync(saved.TorrentFilePath, saved.SaveDirectory, autoStart: saved.WasRunning);
                }
                else if (!string.IsNullOrWhiteSpace(saved.MagnetUri))
                {
                    await AddMagnetInternalAsync(saved.MagnetUri, saved.SaveDirectory, autoStart: saved.WasRunning);
                }
            }
            catch
            {
                // Skip invalid entries
            }
        }

        _isInitialized = true;
    }

    public async Task<TorrentItemViewModel> AddMagnetAsync(string magnetUri, string? saveDir = null)
    {
        var dir = string.IsNullOrWhiteSpace(saveDir) ? SettingsService.Instance.Current.DefaultDownloadPath : saveDir;
        Directory.CreateDirectory(dir);
        var vm = await AddMagnetInternalAsync(magnetUri, dir, autoStart: true);
        SaveState();
        return vm;
    }

    public async Task<TorrentItemViewModel> AddTorrentFileAsync(string filePath, string? saveDir = null)
    {
        var dir = string.IsNullOrWhiteSpace(saveDir) ? SettingsService.Instance.Current.DefaultDownloadPath : saveDir;
        Directory.CreateDirectory(dir);
        var vm = await AddTorrentFileInternalAsync(filePath, dir, autoStart: true);
        SaveState();
        return vm;
    }

    private async Task<TorrentItemViewModel> AddMagnetInternalAsync(string magnetUri, string saveDir, bool autoStart)
    {
        if (_engine == null) throw new InvalidOperationException("Torrent engine not initialized");

        var magnet = MagnetLink.Parse(magnetUri);

        // Check if already exists
        var existing = Torrents.FirstOrDefault(t => t.InfoHash.Equals(magnet.InfoHashes.V1OrV2.ToHex(), StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            if (autoStart && existing.Manager.State != TorrentState.Downloading && existing.Manager.State != TorrentState.Seeding)
            {
                await existing.Manager.StartAsync();
            }
            return existing;
        }

        var manager = await _engine.AddAsync(magnet, saveDir);
        var vm = new TorrentItemViewModel(manager, saveDir, magnetUri: magnetUri);
        Torrents.Add(vm);

        if (autoStart)
        {
            await manager.StartAsync();
        }

        return vm;
    }

    private async Task<TorrentItemViewModel> AddTorrentFileInternalAsync(string filePath, string saveDir, bool autoStart)
    {
        if (_engine == null) throw new InvalidOperationException("Torrent engine not initialized");

        var torrent = await Torrent.LoadAsync(filePath);

        // Check if already exists
        var existing = Torrents.FirstOrDefault(t => t.InfoHash.Equals(torrent.InfoHashes.V1OrV2.ToHex(), StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            if (autoStart && existing.Manager.State != TorrentState.Downloading && existing.Manager.State != TorrentState.Seeding)
            {
                await existing.Manager.StartAsync();
            }
            return existing;
        }

        var manager = await _engine.AddAsync(torrent, saveDir);
        var vm = new TorrentItemViewModel(manager, saveDir, torrentFilePath: filePath);
        Torrents.Add(vm);

        if (autoStart)
        {
            await manager.StartAsync();
        }

        return vm;
    }

    public async Task StartAsync(TorrentItemViewModel item)
    {
        if (item.Manager.State != TorrentState.Downloading && item.Manager.State != TorrentState.Seeding)
        {
            await item.Manager.StartAsync();
            item.UpdateState();
            SaveState();
        }
    }

    public async Task PauseAsync(TorrentItemViewModel item)
    {
        if (item.Manager.State == TorrentState.Downloading || item.Manager.State == TorrentState.Seeding)
        {
            await item.Manager.PauseAsync();
            item.UpdateState();
            SaveState();
        }
    }

    public async Task StopAsync(TorrentItemViewModel item)
    {
        await item.Manager.StopAsync();
        item.UpdateState();
        SaveState();
    }

    public async Task RemoveAsync(TorrentItemViewModel item, bool deleteFiles)
    {
        if (_engine == null) return;

        var mode = deleteFiles ? RemoveMode.CacheDataAndDownloadedData : RemoveMode.CacheDataOnly;
        await _engine.RemoveAsync(item.Manager, mode);
        Torrents.Remove(item);
        SaveState();
    }

    public void UpdateAll()
    {
        foreach (var t in Torrents)
        {
            t.UpdateState();
        }
    }

    public void ApplySettings()
    {
        if (_engine == null) return;
        var settings = SettingsService.Instance.Current;
        var newSettings = new EngineSettingsBuilder
        {
            MaximumDownloadRate = settings.MaxDownloadSpeedKb > 0 ? settings.MaxDownloadSpeedKb * 1024 : 0,
            MaximumUploadRate = settings.MaxUploadSpeedKb > 0 ? settings.MaxUploadSpeedKb * 1024 : 0,
            AllowPortForwarding = settings.EnableUpnp,
            AllowLocalPeerDiscovery = settings.EnableLocalPeerDiscovery
        }.ToSettings();

        _engine.UpdateSettingsAsync(newSettings);
    }

    public void SaveState()
    {
        var settings = SettingsService.Instance.Current;
        settings.SavedTorrents = Torrents.Select(t => new SavedTorrentEntry
        {
            MagnetUri = t.MagnetUri,
            TorrentFilePath = t.TorrentFilePath,
            SaveDirectory = t.SaveDirectory,
            WasRunning = t.IsDownloadingOrSeeding
        }).ToList();

        SettingsService.Instance.Save();
    }

    public async Task ShutdownAsync()
    {
        SaveState();
        if (_engine != null)
        {
            await _engine.StopAllAsync();
            _engine.Dispose();
            _engine = null;
        }
    }
}
