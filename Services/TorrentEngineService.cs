using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using MonoTorrent;
using MonoTorrent.Client;
using MinTorrent.Models;

namespace MinTorrent.Services;

public class TorrentEngineService
{
    private static readonly Lazy<TorrentEngineService> _instance = new(() => new TorrentEngineService());
    public static TorrentEngineService Instance => _instance.Value;

    private ClientEngine? _engine;
    private readonly string _cacheDirectory;
    private readonly string _torrentsDirectory;
    private DispatcherQueue? _uiQueue;
    private bool _isInitialized;

    public ObservableCollection<TorrentItemViewModel> Torrents { get; } = new();

    public long TotalDownloadRate => _engine?.TotalDownloadRate ?? 0;
    public long TotalUploadRate => _engine?.TotalUploadRate ?? 0;

    public string DhtStatusText
    {
        get
        {
            if (_engine == null) return "Engine offline";
            if (!SettingsService.Instance.Current.EnableDht) return "DHT off";
            var dht = _engine.Dht;
            return $"DHT {dht.State} ({dht.NodeCount} nodes)";
        }
    }

    public TorrentEngineService()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MinTorrent");
        _cacheDirectory = Path.Combine(root, "Cache");
        _torrentsDirectory = Path.Combine(root, "Torrents");
        Directory.CreateDirectory(_cacheDirectory);
        Directory.CreateDirectory(_torrentsDirectory);
    }

    /// <summary>Must be called from the UI thread.</summary>
    public async Task InitializeAsync()
    {
        if (_isInitialized) return;
        _uiQueue = DispatcherQueue.GetForCurrentThread();

        var settings = SettingsService.Instance.Current;
        _engine = new ClientEngine(BuildSettings(new EngineSettingsBuilder
        {
            CacheDirectory = _cacheDirectory,
            AutoSaveLoadFastResume = true,
            AutoSaveLoadMagnetLinkMetadata = true,
            AutoSaveLoadDhtCache = true,
        }, settings));

        var failures = new List<string>();
        foreach (var saved in settings.SavedTorrents.ToList())
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(saved.TorrentFilePath) && File.Exists(saved.TorrentFilePath))
                    await AddTorrentFileInternalAsync(saved.TorrentFilePath, saved.SaveDirectory, saved.WasRunning);
                else if (!string.IsNullOrWhiteSpace(saved.MagnetUri))
                    await AddMagnetInternalAsync(saved.MagnetUri, saved.SaveDirectory, saved.WasRunning);
            }
            catch (Exception ex)
            {
                failures.Add(ex.Message);
            }
        }

        _isInitialized = true;
        if (failures.Count > 0)
            throw new AggregateException($"{failures.Count} saved torrent(s) could not be restored: {string.Join("; ", failures)}");
    }

    private static EngineSettings BuildSettings(EngineSettingsBuilder builder, AppSettings settings)
    {
        builder.AllowPortForwarding = settings.EnableUpnp;
        builder.AllowLocalPeerDiscovery = settings.EnableLocalPeerDiscovery;
        builder.MaximumDownloadRate = Math.Max(0, settings.MaxDownloadSpeedKb) * 1024;
        builder.MaximumUploadRate = Math.Max(0, settings.MaxUploadSpeedKb) * 1024;

        int port = settings.ListenPort is > 0 and <= 65535 ? settings.ListenPort : 55123;
        builder.ListenEndPoints = new Dictionary<string, IPEndPoint>
        {
            { "ipv4", new IPEndPoint(IPAddress.Any, port) },
            { "ipv6", new IPEndPoint(IPAddress.IPv6Any, port) }
        };
        builder.DhtEndPoint = settings.EnableDht ? new IPEndPoint(IPAddress.Any, port) : null;
        return builder.ToSettings();
    }

    public async Task<TorrentItemViewModel> AddMagnetAsync(string magnetUri, string? saveDir = null)
    {
        var dir = ResolveSaveDir(saveDir);
        var vm = await AddMagnetInternalAsync(magnetUri, dir, autoStart: true);
        SaveState();
        return vm;
    }

    public async Task<TorrentItemViewModel> AddTorrentFileAsync(string filePath, string? saveDir = null)
    {
        var dir = ResolveSaveDir(saveDir);

        // Keep our own copy so the torrent survives the user deleting/moving the original file.
        var torrent = await Torrent.LoadAsync(filePath);
        var storedPath = Path.Combine(_torrentsDirectory, torrent.InfoHashes.V1OrV2.ToHex() + ".torrent");
        if (!string.Equals(Path.GetFullPath(filePath), storedPath, StringComparison.OrdinalIgnoreCase))
            File.Copy(filePath, storedPath, overwrite: true);

        var vm = await AddTorrentFileInternalAsync(storedPath, dir, autoStart: true);
        SaveState();
        return vm;
    }

    private static string ResolveSaveDir(string? saveDir)
    {
        var dir = string.IsNullOrWhiteSpace(saveDir) ? SettingsService.Instance.Current.DefaultDownloadPath : saveDir;
        Directory.CreateDirectory(dir);
        return dir;
    }

    private async Task<TorrentItemViewModel> AddMagnetInternalAsync(string magnetUri, string saveDir, bool autoStart)
    {
        if (_engine == null) throw new InvalidOperationException("Torrent engine not initialized");

        var magnet = MagnetLink.Parse(magnetUri);
        var existing = FindExisting(magnet.InfoHashes);
        if (existing != null)
        {
            if (autoStart) await StartAsync(existing);
            return existing;
        }

        var manager = await _engine.AddAsync(magnet, saveDir);
        // View models own XAML brushes and raise bound PropertyChanged, so they live on the UI thread.
        TorrentItemViewModel vm = null!;
        await RunOnUiAsync(() =>
        {
            vm = new TorrentItemViewModel(manager, saveDir, magnetUri: magnetUri);
            Torrents.Add(vm);
        });

        if (autoStart) await manager.StartAsync();
        return vm;
    }

    private async Task<TorrentItemViewModel> AddTorrentFileInternalAsync(string filePath, string saveDir, bool autoStart)
    {
        if (_engine == null) throw new InvalidOperationException("Torrent engine not initialized");

        var torrent = await Torrent.LoadAsync(filePath);
        var existing = FindExisting(torrent.InfoHashes);
        if (existing != null)
        {
            if (autoStart) await StartAsync(existing);
            return existing;
        }

        var manager = await _engine.AddAsync(torrent, saveDir);
        // View models own XAML brushes and raise bound PropertyChanged, so they live on the UI thread.
        TorrentItemViewModel vm = null!;
        await RunOnUiAsync(() =>
        {
            vm = new TorrentItemViewModel(manager, saveDir, torrentFilePath: filePath);
            Torrents.Add(vm);
        });

        if (autoStart) await manager.StartAsync();
        return vm;
    }

    private TorrentItemViewModel? FindExisting(InfoHashes hashes)
    {
        var hex = hashes.V1OrV2.ToHex();
        return Torrents.FirstOrDefault(t => t.InfoHash.Equals(hex, StringComparison.OrdinalIgnoreCase));
    }

    public async Task StartAsync(TorrentItemViewModel item)
    {
        var state = item.Manager.State;
        if (state is TorrentState.Stopped or TorrentState.Paused or TorrentState.Error)
        {
            await item.Manager.StartAsync();
            await RunOnUiAsync(item.UpdateState);
            SaveState();
        }
    }

    public async Task PauseAsync(TorrentItemViewModel item)
    {
        var state = item.Manager.State;
        if (state is TorrentState.Downloading or TorrentState.Seeding or TorrentState.Metadata)
        {
            await item.Manager.PauseAsync();
            await RunOnUiAsync(item.UpdateState);
            SaveState();
        }
    }

    public async Task RemoveAsync(TorrentItemViewModel item, bool deleteFiles)
    {
        if (_engine == null) return;

        if (item.Manager.State != TorrentState.Stopped)
            await item.Manager.StopAsync();

        var mode = deleteFiles ? RemoveMode.CacheDataAndDownloadedData : RemoveMode.CacheDataOnly;
        await _engine.RemoveAsync(item.Manager, mode);
        await RunOnUiAsync(() => Torrents.Remove(item));

        // Drop our private copy of the .torrent file.
        if (item.TorrentFilePath != null &&
            item.TorrentFilePath.StartsWith(_torrentsDirectory, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(item.TorrentFilePath); } catch { }
        }

        SaveState();
    }

    public void UpdateAll()
    {
        foreach (var t in Torrents)
            t.UpdateState();
    }

    public async Task ApplySettingsAsync()
    {
        if (_engine == null) return;
        // Start from the engine's current settings so cache dir / fast-resume options are preserved.
        var newSettings = BuildSettings(new EngineSettingsBuilder(_engine.Settings), SettingsService.Instance.Current);
        await _engine.UpdateSettingsAsync(newSettings);
    }

    public void SaveState()
    {
        var settings = SettingsService.Instance.Current;
        settings.SavedTorrents = Torrents.Select(t => new SavedTorrentEntry
        {
            MagnetUri = t.MagnetUri,
            TorrentFilePath = t.TorrentFilePath,
            SaveDirectory = t.SaveDirectory,
            WasRunning = t.Manager.State is not (TorrentState.Stopped or TorrentState.Stopping or TorrentState.Paused)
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

    private Task RunOnUiAsync(Action action)
    {
        if (_uiQueue == null || _uiQueue.HasThreadAccess)
        {
            action();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource();
        if (!_uiQueue.TryEnqueue(() =>
            {
                try { action(); tcs.SetResult(); }
                catch (Exception ex) { tcs.SetException(ex); }
            }))
        {
            tcs.SetException(new InvalidOperationException("UI dispatcher is unavailable"));
        }
        return tcs.Task;
    }
}
