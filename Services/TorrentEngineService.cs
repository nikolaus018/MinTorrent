using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.Connections;
using MonoTorrent.PieceWriter;
using MinTorrent.Models;

namespace MinTorrent.Services;

public class TorrentEngineService
{
    private static readonly Lazy<TorrentEngineService> _instance = new(() => new TorrentEngineService());
    public static TorrentEngineService Instance => _instance.Value;

    private static readonly TimeSpan StallGrace = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);
    // Errors (disk full, drive unplugged, folder locked) are often temporary: retry with growing pauses.
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxRetry = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan HealthyAfter = TimeSpan.FromMinutes(5);

    private ClientEngine? _engine;
    private readonly string _cacheDirectory;
    private readonly string _torrentsDirectory;
    // Exists while the engine runs; still there at startup means the last session crashed or was killed.
    private readonly string _runningMarker;
    private bool _recheckAfterCrash;
    private DispatcherQueue? _uiQueue;
    private bool _isInitialized;
    private bool _ticking;
    private bool _keepingAwake;

    // Saved torrents that failed to load this session. Kept so the next save doesn't silently drop them.
    private readonly List<SavedTorrentEntry> _unrestored = new();

    public ObservableCollection<TorrentItemViewModel> Torrents { get; } = new();

    /// <summary>A download finished while MinTorrent was running.</summary>
    public event EventHandler<TorrentItemViewModel>? DownloadCompleted;
    /// <summary>A download hit an error (raised once per episode; it retries by itself).</summary>
    public event EventHandler<TorrentItemViewModel>? DownloadFailed;
    /// <summary>The drive can't hold what's left of a download.</summary>
    public event EventHandler<TorrentItemViewModel>? DiskSpaceLow;

    private DateTime _lastDiskCheck = DateTime.MinValue;
    private static readonly TimeSpan DiskCheckInterval = TimeSpan.FromSeconds(30);

    public ClientEngine? Engine => _engine;
    public long TotalDownloadRate => _engine?.TotalDownloadRate ?? 0;
    public long TotalUploadRate => _engine?.TotalUploadRate ?? 0;

    public string DhtStatusText
    {
        get
        {
            if (_engine == null) return _isInitialized ? "Engine offline" : "Starting…";
            if (!SettingsService.Instance.Current.EnableDht) return "DHT off";
            var dht = _engine.Dht;
            return dht.State switch
            {
                MonoTorrent.Dht.DhtState.Ready => $"DHT: {dht.NodeCount} nodes",
                MonoTorrent.Dht.DhtState.Initialising => "DHT: connecting…",
                _ => $"DHT: {dht.State.ToString().ToLowerInvariant()}",
            };
        }
    }

    public TorrentEngineService()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MinTorrent");
        _cacheDirectory = Path.Combine(root, "Cache");
        _torrentsDirectory = Path.Combine(root, "Torrents");
        _runningMarker = Path.Combine(root, "running.marker");
        Directory.CreateDirectory(_cacheDirectory);
        Directory.CreateDirectory(_torrentsDirectory);
    }

    /// <summary>Must be called from the UI thread.</summary>
    public async Task InitializeAsync()
    {
        if (_isInitialized) return;
        _uiQueue = DispatcherQueue.GetForCurrentThread();

        var settings = SettingsService.Instance.Current;
        settings.Sanitize();

        // After a crash or power cut, resume data can be older than what is on disk (verified with MonoTorrent
        // 3.0.2: a killed download restarted at 0 % and fetched everything again). Re-checking the files instead
        // keeps every piece already downloaded. Never trusts stale data, so nothing can be corrupted either way.
        _recheckAfterCrash = File.Exists(_runningMarker);
        try { File.WriteAllText(_runningMarker, DateTime.UtcNow.ToString("o")); } catch { }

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
                TorrentItemViewModel? vm = null;
                bool recheck = _recheckAfterCrash && saved.WasRunning;
                if (!string.IsNullOrWhiteSpace(saved.TorrentFilePath) && File.Exists(saved.TorrentFilePath))
                    vm = await AddTorrentFileInternalAsync(saved.TorrentFilePath, saved.SaveDirectory, recheck);
                else if (!string.IsNullOrWhiteSpace(saved.MagnetUri))
                    vm = await AddMagnetInternalAsync(saved.MagnetUri, saved.SaveDirectory, recheck);

                if (vm == null)
                {
                    _unrestored.Add(saved);
                    failures.Add($"{Path.GetFileName(saved.TorrentFilePath) ?? "torrent"}: its .torrent file is missing");
                    continue;
                }
                vm.WantsToRun = saved.WasRunning;
                vm.ForceStart = saved.WasRunning && saved.ForceStart;
                foreach (var p in saved.SkippedFiles) vm.SkippedPaths.Add(p);
            }
            catch (Exception ex)
            {
                _unrestored.Add(saved);
                failures.Add(ex.Message);
            }
        }

        _isInitialized = true;
        SaveState();
        await TickAsync();
        if (failures.Count > 0)
            throw new AggregateException($"{failures.Count} saved torrent(s) could not be restored and were kept for next time: {string.Join("; ", failures)}");
    }

    private static EngineSettings BuildSettings(EngineSettingsBuilder builder, AppSettings settings)
    {
        settings.Sanitize();
        builder.AllowPortForwarding = settings.EnableUpnp;
        builder.AllowLocalPeerDiscovery = settings.EnableLocalPeerDiscovery;
        builder.MaximumDownloadRate = settings.MaxDownloadSpeedKb * 1024;
        builder.MaximumUploadRate = settings.MaxUploadSpeedKb * 1024;
        builder.MaximumConnections = settings.MaxConnections;
        builder.MaximumHalfOpenConnections = settings.MaxHalfOpenConnections;
        builder.MaximumOpenFiles = settings.MaxOpenFiles;
        builder.DiskCacheBytes = settings.DiskCacheMb * 1024 * 1024;
        builder.DiskCachePolicy = settings.CacheReads ? CachePolicy.ReadsAndWrites : CachePolicy.WritesOnly;
        builder.AllowedEncryption = settings.Encryption switch
        {
            EncryptionPreference.RequireEncrypted => new List<EncryptionType> { EncryptionType.RC4Header, EncryptionType.RC4Full },
            EncryptionPreference.PreferPlain => new List<EncryptionType> { EncryptionType.PlainText, EncryptionType.RC4Header, EncryptionType.RC4Full },
            _ => new List<EncryptionType> { EncryptionType.RC4Header, EncryptionType.RC4Full, EncryptionType.PlainText },
        };

        int port = settings.ListenPort;
        builder.ListenEndPoints = new Dictionary<string, IPEndPoint>
        {
            { "ipv4", new IPEndPoint(IPAddress.Any, port) },
            { "ipv6", new IPEndPoint(IPAddress.IPv6Any, port) }
        };
        builder.DhtEndPoint = settings.EnableDht ? new IPEndPoint(IPAddress.Any, port) : null;
        return builder.ToSettings();
    }

    private static TorrentSettings BuildTorrentSettings(AppSettings settings, TorrentSettings? current = null)
    {
        var b = current == null ? new TorrentSettingsBuilder() : new TorrentSettingsBuilder(current);
        b.MaximumConnections = settings.MaxConnectionsPerTorrent;
        b.UploadSlots = settings.UploadSlotsPerTorrent;
        b.AllowPeerExchange = settings.EnablePeerExchange;
        b.AllowDht = settings.EnableDht;
        return b.ToSettings();
    }

    public async Task<TorrentItemViewModel> AddMagnetAsync(string magnetUri, string? saveDir = null)
    {
        var magnet = MagnetLink.Parse(magnetUri);
        if (FindExisting(magnet.InfoHashes) is { } existing)
            throw new DuplicateTorrentException(existing);

        var dir = ResolveSaveDir(saveDir);
        var vm = await AddMagnetInternalAsync(magnetUri, dir);
        vm.WantsToRun = true;
        SaveState();
        await TickAsync();
        return vm;
    }

    public async Task<TorrentItemViewModel> AddTorrentFileAsync(string filePath, string? saveDir = null)
    {
        var dir = ResolveSaveDir(saveDir);

        // Keep our own copy so the torrent survives the user deleting/moving the original file.
        var torrent = await Torrent.LoadAsync(filePath);
        if (FindExisting(torrent.InfoHashes) is { } existing)
            throw new DuplicateTorrentException(existing);

        var storedPath = Path.Combine(_torrentsDirectory, torrent.InfoHashes.V1OrV2.ToHex() + ".torrent");
        if (!string.Equals(Path.GetFullPath(filePath), storedPath, StringComparison.OrdinalIgnoreCase))
            File.Copy(filePath, storedPath, overwrite: true);

        var vm = await AddTorrentFileInternalAsync(storedPath, dir);
        vm.WantsToRun = true;
        SaveState();
        await TickAsync();
        return vm;
    }

    private static string ResolveSaveDir(string? saveDir)
    {
        var dir = string.IsNullOrWhiteSpace(saveDir) ? SettingsService.Instance.Current.DefaultDownloadPath : saveDir.Trim();
        // A relative path would resolve against the install folder, which install.ps1 wipes on every update.
        if (!Path.IsPathFullyQualified(dir))
            throw new ArgumentException($"'{dir}' is not a full folder path (for example C:\\Downloads).");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private async Task<TorrentItemViewModel> AddMagnetInternalAsync(string magnetUri, string saveDir, bool recheck = false)
    {
        if (_engine == null) throw new InvalidOperationException("Torrent engine not initialized");

        var magnet = MagnetLink.Parse(magnetUri);
        var existing = FindExisting(magnet.InfoHashes);
        if (existing != null) return existing;
        if (recheck) DropResumeData(magnet.InfoHashes);

        var settings = SettingsService.Instance.Current;
        var manager = await _engine.AddAsync(magnet, saveDir, BuildTorrentSettings(settings));
        var vm = await CreateViewModelAsync(manager, saveDir, magnetUri, null);

        // Private torrents are almost always shared as .torrent files; if this one turns out private once
        // metadata arrives, TickAsync takes the extra trackers back off.
        if (settings.AddPublicTrackers)
            await AddPublicTrackersAsync(vm);
        return vm;
    }

    private async Task<TorrentItemViewModel> AddTorrentFileInternalAsync(string filePath, string saveDir, bool recheck = false)
    {
        if (_engine == null) throw new InvalidOperationException("Torrent engine not initialized");

        var torrent = await Torrent.LoadAsync(filePath);
        var existing = FindExisting(torrent.InfoHashes);
        if (existing != null) return existing;
        if (recheck) DropResumeData(torrent.InfoHashes);

        var settings = SettingsService.Instance.Current;
        var manager = await _engine.AddAsync(torrent, saveDir, BuildTorrentSettings(settings));
        var vm = await CreateViewModelAsync(manager, saveDir, null, filePath);

        if (settings.AddPublicTrackers && !torrent.IsPrivate)
            await AddPublicTrackersAsync(vm);
        return vm;
    }

    private async Task<TorrentItemViewModel> CreateViewModelAsync(TorrentManager manager, string saveDir, string? magnet, string? file)
    {
        // View models own XAML brushes and raise bound PropertyChanged, so they live on the UI thread.
        TorrentItemViewModel vm = null!;
        await RunOnUiAsync(() =>
        {
            vm = new TorrentItemViewModel(manager, saveDir, magnetUri: magnet, torrentFilePath: file);
            Torrents.Add(vm);
        });
        return vm;
    }

    /// <summary>Where the torrent's data is on disk: the file for a single-file torrent, else its folder. Null if not there yet.</summary>
    public static string? GetContentPath(TorrentItemViewModel vm)
    {
        try
        {
            var m = vm.Manager;
            if (!m.HasMetadata || m.Files.Count == 0) return null;
            if (m.Files.Count == 1)
            {
                var f = m.Files[0];
                return File.Exists(f.FullPath) ? f.FullPath
                    : File.Exists(f.DownloadIncompleteFullPath) ? f.DownloadIncompleteFullPath : null;
            }
            return Directory.Exists(m.ContainingDirectory) ? m.ContainingDirectory : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Deletes saved resume data so the engine hash-checks the files on disk when the torrent starts.</summary>
    private void DropResumeData(InfoHashes hashes)
    {
        try
        {
            var path = _engine?.Settings.GetFastResumePath(hashes);
            if (path != null && File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Couldn't drop resume data: {ex.Message}");
        }
    }

    /// <summary>
    /// MonoTorrent 3.0.2 leaks a file handle when a write fails (verified: the finished file stayed locked).
    /// The handle is unreachable, so a collection closes it; cheap, and only run after errors and completions.
    /// </summary>
    private static void ReleaseLeakedFileHandles()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    private TorrentItemViewModel? FindExisting(InfoHashes hashes)
    {
        var hex = hashes.V1OrV2.ToHex();
        return Torrents.FirstOrDefault(t => t.InfoHash.Equals(hex, StringComparison.OrdinalIgnoreCase));
    }

    public bool Contains(InfoHashes hashes) => FindExisting(hashes) != null;

    private static IEnumerable<Uri> KnownTrackerUris(TorrentManager manager) =>
        manager.TrackerManager.Tiers.SelectMany(t => t.Trackers).Select(t => t.Uri);

    private static async Task AddPublicTrackersAsync(TorrentItemViewModel vm)
    {
        var settings = SettingsService.Instance.Current;
        var list = settings.PublicTrackers.Count > 0 ? settings.PublicTrackers : PublicTrackerService.BuiltIn.ToList();
        var known = new HashSet<Uri>(KnownTrackerUris(vm.Manager));
        foreach (var url in list)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || known.Contains(uri)) continue;
            try
            {
                await vm.Manager.TrackerManager.AddTrackerAsync(uri);
                vm.AddedTrackers.Add(uri);
            }
            catch
            {
                // Unsupported scheme or a malformed tracker: skip it.
            }
        }
    }

    private static async Task RemoveAddedTrackersAsync(TorrentItemViewModel vm)
    {
        var added = vm.AddedTrackers.ToHashSet();
        foreach (var tracker in vm.Manager.TrackerManager.Tiers.SelectMany(t => t.Trackers).Where(t => added.Contains(t.Uri)).ToList())
        {
            try { await vm.Manager.TrackerManager.RemoveTrackerAsync(tracker); } catch { }
        }
        vm.AddedTrackers.Clear();
    }

    // ---- User actions ----

    public async Task StartAsync(TorrentItemViewModel item, bool force = false)
    {
        item.WantsToRun = true;
        item.ForceStart = force;
        item.SlowSince = null;
        item.NextRetryUtc = null;
        item.RetryDelay = TimeSpan.Zero;
        // A torrent in the Error state can't be started directly: stopping it clears the error first.
        if (item.Manager.State == TorrentState.Error)
            await item.Manager.StopAsync(StopTimeout);
        SaveState();
        await TickAsync();
    }

    public async Task PauseAsync(TorrentItemViewModel item)
    {
        item.WantsToRun = false;
        item.ForceStart = false;
        item.IsQueued = false;
        item.NextRetryUtc = null;
        // Stop rather than MonoTorrent's Pause: a paused torrent keeps its peer connections (using up the
        // connection limit) and comes back as Stopped after a restart anyway. The UI calls a stopped torrent
        // the user doesn't want running "Paused".
        if (item.Manager.State is not (TorrentState.Stopped or TorrentState.Stopping or TorrentState.Error))
            await item.Manager.StopAsync(StopTimeout);
        await RunOnUiAsync(item.UpdateState);
        SaveState();
    }

    public async Task RemoveAsync(TorrentItemViewModel item, bool deleteFiles)
    {
        if (_engine == null || !Torrents.Contains(item)) return;

        item.WantsToRun = false;
        if (item.Manager.State != TorrentState.Stopped)
            await item.Manager.StopAsync(StopTimeout);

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

    public async Task SetFileIncludedAsync(TorrentItemViewModel vm, TorrentFileItem file, bool include)
    {
        if (file.File == null) return;
        await vm.Manager.SetFilePriorityAsync(file.File, include ? Priority.Normal : Priority.DoNotDownload);
        if (include) vm.SkippedPaths.Remove(file.Path); else vm.SkippedPaths.Add(file.Path);
        file.IsIncluded = include;
        SaveState();
    }

    // ---- Periodic work: refresh view models, run the queue, keep the PC awake ----

    /// <summary>Called by the UI timer. Must run on the UI thread.</summary>
    public async Task TickAsync()
    {
        if (_ticking || _engine == null || !_isInitialized) return;
        _ticking = true;
        try
        {
            var now = DateTime.UtcNow;
            var settings = SettingsService.Instance.Current;
            long stallBytes = settings.StalledThresholdKb * 1024L;

            foreach (var vm in Torrents.ToList())
            {
                vm.UpdateState();

                if (vm.Manager.State == TorrentState.Downloading && stallBytes > 0 && vm.Manager.Monitor.DownloadRate < stallBytes)
                    vm.SlowSince ??= now;
                else
                    vm.SlowSince = null;

                await RetryIfFailedAsync(vm, now);
                RaiseEvents(vm);

                if (vm.Manager.HasMetadata)
                {
                    if (vm.AddedTrackers.Count > 0 && vm.Manager.Torrent?.IsPrivate == true)
                        await RemoveAddedTrackersAsync(vm);
                    if (!vm.PrioritiesApplied)
                        await ApplySkippedFilesAsync(vm);
                }
            }

            await RunQueueAsync(settings, now);
            UpdateKeepAwake(settings);
            if (now - _lastDiskCheck > DiskCheckInterval)
            {
                _lastDiskCheck = now;
                CheckDiskSpace();
            }
        }
        finally
        {
            _ticking = false;
        }
    }

    private void RaiseEvents(TorrentItemViewModel vm)
    {
        var state = vm.Manager.State;
        bool done = vm.IsDownloadDone;

        // "Finished" only counts if we saw it downloading, so restored complete torrents don't announce themselves.
        if (vm.WasDownloading && done)
        {
            ReleaseLeakedFileHandles(); // so the finished file can be opened, moved or deleted right away
            DownloadCompleted?.Invoke(this, vm);
        }
        vm.WasDownloading = state is TorrentState.Downloading && !done;

        if (state == TorrentState.Error && vm.WantsToRun && !vm.ErrorNotified)
        {
            vm.ErrorNotified = true;
            DownloadFailed?.Invoke(this, vm);
        }
        else if (state is TorrentState.Downloading or TorrentState.Seeding)
        {
            vm.ErrorNotified = false;
        }
    }

    /// <summary>
    /// MonoTorrent doesn't reserve space up front, so a big download fails only when the disk is full.
    /// Warn early: per drive, compare free space with what all active downloads on it still need.
    /// </summary>
    private void CheckDiskSpace()
    {
        var active = Torrents.Where(t => t.WantsToRun && !t.IsDownloadDone && t.RemainingBytes > 0).ToList();
        foreach (var drive in active.GroupBy(t => SafeRoot(t.SaveDirectory), StringComparer.OrdinalIgnoreCase))
        {
            long? free = null;
            try { if (drive.Key != null) free = new DriveInfo(drive.Key).AvailableFreeSpace; } catch { }
            long needed = drive.Sum(t => t.RemainingBytes);
            const long Margin = 100L * 1024 * 1024;
            bool low = free is { } f && f < needed + Margin;
            foreach (var vm in drive)
            {
                vm.DiskWarning = low
                    ? $"Not enough space on {drive.Key}: {Helpers.FormatHelper.FormatBytes(free!.Value)} free, {Helpers.FormatHelper.FormatBytes(needed)} still to download"
                    : "";
                if (low && !vm.DiskWarningNotified)
                {
                    vm.DiskWarningNotified = true;
                    DiskSpaceLow?.Invoke(this, vm);
                }
                else if (!low) vm.DiskWarningNotified = false;
            }
        }
        foreach (var vm in Torrents.Except(active)) vm.DiskWarning = "";
    }

    private static string? SafeRoot(string path)
    {
        try { return Path.GetPathRoot(Path.GetFullPath(path)); } catch { return null; }
    }

    /// <summary>
    /// A torrent the user wants running that hit an error is stopped (which clears the error) after a pause,
    /// and the queue starts it again. Pauses grow 15 s, 30 s, 1 min ... up to 10 min, so a full disk isn't hammered.
    /// </summary>
    private static async Task RetryIfFailedAsync(TorrentItemViewModel vm, DateTime now)
    {
        var state = vm.Manager.State;
        if (state != TorrentState.Error || !vm.WantsToRun)
        {
            vm.NextRetryUtc = null;
            // Running fine for a while: the next error starts again from a short pause.
            if (state is TorrentState.Downloading or TorrentState.Seeding && vm.Manager.StartTime < now.ToLocalTime() - HealthyAfter)
                vm.RetryDelay = TimeSpan.Zero;
            return;
        }

        if (vm.NextRetryUtc == null)
        {
            vm.RetryDelay = vm.RetryDelay == TimeSpan.Zero ? FirstRetry : TimeSpan.FromTicks(Math.Min(vm.RetryDelay.Ticks * 2, MaxRetry.Ticks));
            vm.NextRetryUtc = now + vm.RetryDelay;
            System.Diagnostics.Debug.WriteLine($"{vm.Name}: {vm.ErrorText}; retrying in {vm.RetryDelay}");
            return;
        }

        if (now >= vm.NextRetryUtc)
        {
            vm.NextRetryUtc = null;
            await TryAsync(() => vm.Manager.StopAsync(StopTimeout)); // RunQueueAsync starts it again
            ReleaseLeakedFileHandles();
        }
    }

    /// <summary>
    /// Asks trackers, DHT and the local network for peers again. Used after the PC wakes up or the network
    /// changes: every old connection is dead then, and the next regular announce could be 30 minutes away.
    /// </summary>
    public async Task ReannounceAllAsync()
    {
        if (_engine == null) return;
        foreach (var vm in Torrents.ToList())
        {
            if (vm.Manager.State is not (TorrentState.Downloading or TorrentState.Seeding or TorrentState.Metadata)) continue;
            await TryAsync(async () => await vm.Manager.TrackerManager.AnnounceAsync(System.Threading.CancellationToken.None));
            if (vm.Manager.Torrent?.IsPrivate != true)
            {
                await TryAsync(async () => await vm.Manager.DhtAnnounceAsync());
                await TryAsync(async () => await vm.Manager.LocalPeerAnnounceAsync());
            }
        }
    }

    public async Task PauseAllAsync()
    {
        foreach (var vm in Torrents.ToList().Where(t => t.WantsToRun))
            await TryAsync(() => PauseAsync(vm));
    }

    public async Task ResumeAllAsync()
    {
        foreach (var vm in Torrents.ToList().Where(t => !t.WantsToRun || t.Manager.State == TorrentState.Error))
            await TryAsync(() => StartAsync(vm));
    }

    /// <summary>
    /// Windows is shutting down or signing out and will end the process within seconds. Stops every torrent
    /// so fast-resume data is written (otherwise the next start re-checks every file). Blocks the UI thread,
    /// so the engine work runs on the thread pool, not through the blocked UI context.
    /// </summary>
    public void StopForSessionEnd()
    {
        SaveState();
        var engine = _engine;
        if (engine == null) return;
        try
        {
            // Only a stop that finished in time counts as clean; otherwise the next start re-checks the files.
            if (Task.Run(() => engine.StopAllAsync(TimeSpan.FromSeconds(3))).Wait(TimeSpan.FromSeconds(5)))
                File.Delete(_runningMarker);
        }
        catch
        {
            // Out of time: the next start re-checks the files, nothing is lost.
        }
        if (_keepingAwake) SetThreadExecutionState(ExecutionState.Continuous);
    }

    private static async Task ApplySkippedFilesAsync(TorrentItemViewModel vm)
    {
        vm.PrioritiesApplied = true;
        if (vm.SkippedPaths.Count == 0) return;
        foreach (var f in vm.Manager.Files)
        {
            if (vm.SkippedPaths.Contains(f.Path))
            {
                try { await vm.Manager.SetFilePriorityAsync(f, Priority.DoNotDownload); } catch { }
            }
        }
        vm.UpdateState();
    }

    private async Task RunQueueAsync(AppSettings settings, DateTime now)
    {
        int slots = settings.MaxActiveDownloads == 0 ? int.MaxValue : settings.MaxActiveDownloads;

        foreach (var vm in Torrents.ToList())
        {
            var state = vm.Manager.State;
            if (!vm.WantsToRun || state is TorrentState.Error or TorrentState.Stopping)
            {
                vm.IsQueued = false;
                continue;
            }

            bool running = state is TorrentState.Downloading or TorrentState.Metadata or TorrentState.Hashing
                or TorrentState.Starting or TorrentState.Seeding;

            // Finished (or every wanted file finished): seeding is never queued.
            if (vm.IsDownloadDone || vm.ForceStart)
            {
                vm.IsQueued = false;
                if (!running) await TryAsync(vm.Manager.StartAsync);
                continue;
            }

            // A download that has crawled along for a minute doesn't hold a slot, so the next one can use the bandwidth.
            bool stalled = vm.SlowSince is { } since && now - since > StallGrace;
            if (running && stalled)
            {
                vm.IsQueued = false;
                continue;
            }

            if (slots > 0)
            {
                slots--;
                vm.IsQueued = false;
                if (!running) await TryAsync(vm.Manager.StartAsync);
            }
            else
            {
                vm.IsQueued = true;
                if (running || state == TorrentState.Paused) await TryAsync(() => vm.Manager.StopAsync(StopTimeout));
            }
        }
    }

    private static async Task TryAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Queue action failed: {ex.Message}"); }
    }

    [Flags]
    private enum ExecutionState : uint { SystemRequired = 0x1, Continuous = 0x80000000 }

    [DllImport("kernel32.dll")]
    private static extern ExecutionState SetThreadExecutionState(ExecutionState flags);

    private void UpdateKeepAwake(AppSettings settings)
    {
        bool busy = settings.PreventSleepWhileDownloading && Torrents.Any(t =>
            t.Manager.State is TorrentState.Downloading or TorrentState.Metadata or TorrentState.Hashing);
        if (busy == _keepingAwake) return;
        _keepingAwake = busy;
        SetThreadExecutionState(busy ? ExecutionState.Continuous | ExecutionState.SystemRequired : ExecutionState.Continuous);
    }

    // ---- Settings & persistence ----

    public async Task ApplySettingsAsync()
    {
        if (_engine == null) return;
        var settings = SettingsService.Instance.Current;
        // Start from the engine's current settings so cache dir / fast-resume options are preserved.
        var newSettings = BuildSettings(new EngineSettingsBuilder(_engine.Settings), settings);
        await _engine.UpdateSettingsAsync(newSettings);

        foreach (var vm in Torrents.ToList())
        {
            await vm.Manager.UpdateSettingsAsync(BuildTorrentSettings(settings, vm.Manager.Settings));
            bool isPrivate = vm.Manager.Torrent?.IsPrivate == true;
            if (settings.AddPublicTrackers && !isPrivate)
                await AddPublicTrackersAsync(vm); // only adds the ones it doesn't have yet, so a refreshed list reaches it
            else if (!settings.AddPublicTrackers && vm.AddedTrackers.Count > 0)
                await RemoveAddedTrackersAsync(vm);
        }
        await TickAsync();
    }

    /// <summary>
    /// Holds torrent traffic to a trickle so a speed test measures the line, not the line minus torrents.
    /// Dispose to restore the user's limits.
    /// </summary>
    public async Task<IAsyncDisposable> ThrottleForSpeedTestAsync()
    {
        if (_engine == null) return new Restore(null);
        var original = _engine.Settings;
        var b = new EngineSettingsBuilder(original) { MaximumDownloadRate = 1024, MaximumUploadRate = 1024 };
        await _engine.UpdateSettingsAsync(b.ToSettings());
        // Let in-flight piece requests drain before measuring.
        await Task.Delay(1500);
        return new Restore(async () =>
        {
            if (_engine != null)
                await _engine.UpdateSettingsAsync(BuildSettings(new EngineSettingsBuilder(_engine.Settings), SettingsService.Instance.Current));
        });
    }

    private sealed class Restore(Func<Task>? undo) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            if (undo != null) await undo();
        }
    }

    public void SaveState()
    {
        // Saving before the restore finishes would write a partial list and lose the rest.
        if (!_isInitialized) return;

        var settings = SettingsService.Instance.Current;
        settings.SavedTorrents = Torrents.Select(t => new SavedTorrentEntry
        {
            MagnetUri = t.MagnetUri,
            TorrentFilePath = t.TorrentFilePath,
            SaveDirectory = t.SaveDirectory,
            WasRunning = t.WantsToRun,
            ForceStart = t.ForceStart,
            SkippedFiles = t.SkippedPaths.ToList(),
        }).Concat(_unrestored).ToList();

        SettingsService.Instance.Save();
    }

    public async Task ShutdownAsync()
    {
        SaveState();
        if (_keepingAwake) SetThreadExecutionState(ExecutionState.Continuous);
        if (_engine != null)
        {
            // Bound the tracker "stopped" announces so fast-resume data is written before the window's own timeout.
            await _engine.StopAllAsync(StopTimeout);
            _engine.Dispose();
            _engine = null;
        }
        // Every torrent stopped and wrote its resume data: the next start can trust it.
        try { File.Delete(_runningMarker); } catch { }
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

/// <summary>Thrown when the user adds a torrent that is already in the list.</summary>
public sealed class DuplicateTorrentException(TorrentItemViewModel existing)
    : InvalidOperationException($"'{existing.Name}' is already in your list.")
{
    public TorrentItemViewModel Existing { get; } = existing;
}
