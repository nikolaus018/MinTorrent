using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MinTorrent.Helpers;
using MinTorrent.Models;

namespace MinTorrent.Services;

public enum CheckStatus { Good, Warning, Problem, Info }

public sealed class OptimizationCheck
{
    public string Category { get; init; } = "";
    public string Title { get; init; } = "";
    public CheckStatus Status { get; init; }
    /// <summary>What was found.</summary>
    public string Finding { get; init; } = "";
    /// <summary>What would be faster, and why. Empty when already optimal.</summary>
    public string Advice { get; init; } = "";
    /// <summary>Applies the fix; null when it needs the user (router, cable, hardware).</summary>
    public Func<Task<string?>>? Fix { get; init; }
    public bool NeedsAdmin { get; init; }
    /// <summary>The fix is the speed test, which the page runs itself (it needs the page's progress display).</summary>
    public bool RunsSpeedTest { get; init; }

    public bool CanFix => Fix != null && Status is CheckStatus.Warning or CheckStatus.Problem;
    /// <summary>Something MinTorrent can do about it, from this page.</summary>
    public bool Actionable => CanFix || (RunsSpeedTest && Status is CheckStatus.Warning or CheckStatus.Problem);
}

/// <summary>The settings that give the highest throughput for one particular PC and internet line.</summary>
public sealed class Recommendation
{
    public int MaxDownloadSpeedKb { get; init; }
    public int? MaxUploadSpeedKb { get; init; }
    public int MaxConnections { get; init; }
    public int MaxHalfOpenConnections { get; init; }
    public int MaxConnectionsPerTorrent { get; init; }
    public int UploadSlotsPerTorrent { get; init; }
    public int MaxActiveDownloads { get; init; }
    public int DiskCacheMb { get; init; }
    public bool CacheReads { get; init; }
    public int MaxOpenFiles { get; init; }
}

public static class OptimizerService
{
    // Unknown line speed: plan for a typical broadband connection, and leave the upload limit alone.
    private const double AssumedDownMbps = 100;
    private const double AssumedUpMbps = 20;

    /// <summary>KB/s (the app's 1024-byte KB) that keeps upload at 80% of the line, leaving room for TCP ACKs.</summary>
    public static int UploadLimitFor(double upMbps) =>
        Math.Clamp((int)Math.Round(upMbps * 1_000_000 / 8 / 1024 * 0.8), 10, AppSettings.MaxRateKb);

    public static Recommendation Recommend(EnvironmentSnapshot env, double? downMbps, double? upMbps)
    {
        double down = downMbps ?? AssumedDownMbps;
        double up = upMbps ?? AssumedUpMbps;

        // More bandwidth needs more simultaneous peers to fill it; each peer typically gives 50-500 KB/s.
        var (conns, perTorrent, halfOpen, active) = down switch
        {
            < 25 => (200, 80, 20, 2),
            < 100 => (350, 120, 30, 3),
            < 500 => (600, 200, 50, 5),
            _ => (1000, 300, 80, 8),
        };

        // Upload slots: few fast uploads earn better tit-for-tat reciprocation than many slow ones.
        int slots = up switch
        {
            < 5 => 4,
            < 20 => 6,
            < 100 => 10,
            _ => 16,
        };

        // Disk cache: batches writes so the disk doesn't become the bottleneck. HDDs benefit most.
        int cache = env.RamGb switch
        {
            < 4 => 16,
            < 8 => 32,
            < 16 => 64,
            _ => 128,
        };
        if (env.DownloadDisk == DiskKind.Hdd || env.DownloadDisk == DiskKind.Network) cache *= 2;
        if (down >= 500) cache = Math.Max(cache, 128);
        cache = Math.Min(cache, 512);

        return new Recommendation
        {
            MaxDownloadSpeedKb = 0,
            MaxUploadSpeedKb = upMbps is > 0 ? UploadLimitFor(upMbps.Value) : null,
            MaxConnections = conns,
            MaxHalfOpenConnections = halfOpen,
            MaxConnectionsPerTorrent = perTorrent,
            UploadSlotsPerTorrent = slots,
            MaxActiveDownloads = active,
            DiskCacheMb = cache,
            CacheReads = env.RamGb >= 8,
            MaxOpenFiles = 512,
        };
    }

    public static List<OptimizationCheck> Evaluate(EnvironmentSnapshot env)
    {
        var s = SettingsService.Instance.Current;
        var engine = TorrentEngineService.Instance;
        var rec = Recommend(env, s.MeasuredDownloadMbps, s.MeasuredUploadMbps);
        var checks = new List<OptimizationCheck>();
        bool measured = s.MeasuredDownloadMbps is > 0 && s.MeasuredUploadMbps is > 0;

        Task<string?> Apply(Action<AppSettings> change, string done)
        {
            change(s);
            return SaveAndApplyAsync(done);
        }

        // ---------------- Your connection ----------------
        checks.Add(measured
            ? new OptimizationCheck
            {
                Category = "Your connection",
                Title = "Line speed",
                Status = CheckStatus.Info,
                Finding = $"{s.MeasuredDownloadMbps:F0} Mbps down / {s.MeasuredUploadMbps:F0} Mbps up" +
                          (s.LastOptimizedUtc is { } t ? $", measured {t.ToLocalTime():g}" : ""),
            }
            : new OptimizationCheck
            {
                Category = "Your connection",
                Title = "Line speed",
                Status = CheckStatus.Warning,
                Finding = "Not measured yet",
                Advice = "Run the speed test so the upload limit and connection counts can be sized to your line. " +
                         "Until then, settings assume 100/20 Mbps.",
                RunsSpeedTest = true,
            });

        if (env.Adapter is { } nic)
        {
            if (nic.IsWireless)
                checks.Add(new OptimizationCheck
                {
                    Category = "Your connection",
                    Title = "Network adapter",
                    Status = CheckStatus.Warning,
                    Finding = $"Wi-Fi ({nic.Description}, link {FormatMbps(nic.LinkMbps)})",
                    Advice = "Wi-Fi drops packets under hundreds of peer connections, which slows TCP. An Ethernet cable is usually faster and steadier.",
                });
            else
                checks.Add(new OptimizationCheck
                {
                    Category = "Your connection",
                    Title = "Network adapter",
                    Status = CheckStatus.Good,
                    Finding = $"{(nic.Type == System.Net.NetworkInformation.NetworkInterfaceType.Ethernet ? "Ethernet" : nic.Type.ToString())} ({nic.Description}, link {FormatMbps(nic.LinkMbps)})",
                });

            if (measured && nic.LinkMbps > 0 && !nic.LooksLikeVpn && nic.LinkMbps < s.MeasuredDownloadMbps!.Value * 1.1)
                checks.Add(new OptimizationCheck
                {
                    Category = "Your connection",
                    Title = "Adapter link speed",
                    Status = CheckStatus.Warning,
                    Finding = $"The adapter links at {FormatMbps(nic.LinkMbps)}, about what your line delivers",
                    Advice = "The adapter or cable may be the bottleneck. A gigabit port, Cat5e/6 cable, or 5 GHz / Wi-Fi 6 band may raise the ceiling.",
                });

            if (nic.LooksLikeVpn)
                checks.Add(new OptimizationCheck
                {
                    Category = "Your connection",
                    Title = "VPN",
                    Status = CheckStatus.Info,
                    Finding = $"Traffic goes through {nic.Description}",
                    Advice = "UPnP can't open a port through a VPN. If your VPN offers port forwarding, set MinTorrent's port to the one it gives you, " +
                             "otherwise only outgoing connections work. VPN encryption also caps speed on slower CPUs.",
                });
        }

        if (env.IsMetered == true)
            checks.Add(new OptimizationCheck
            {
                Category = "Your connection",
                Title = "Metered connection",
                Status = CheckStatus.Warning,
                Finding = "Windows treats this network as metered",
                Advice = "Windows may hold back background traffic on metered networks. Turn off 'Metered connection' in Settings > Network & internet if your plan allows.",
            });

        // ---------------- Reachability ----------------
        checks.Add(env.Firewall switch
        {
            FirewallState.Allowed or FirewallState.Off => new OptimizationCheck
            {
                Category = "Reachability",
                Title = "Windows Firewall",
                Status = CheckStatus.Good,
                Finding = env.FirewallDetail ?? "Peers can connect in",
            },
            FirewallState.Unknown => new OptimizationCheck
            {
                Category = "Reachability",
                Title = "Windows Firewall",
                Status = CheckStatus.Info,
                Finding = "Couldn't read the firewall rules" + (env.FirewallDetail is { } d ? $" ({d})" : ""),
            },
            _ => new OptimizationCheck
            {
                Category = "Reachability",
                Title = "Windows Firewall",
                Status = CheckStatus.Problem,
                Finding = env.FirewallDetail ?? "Incoming connections are blocked",
                Advice = "Without incoming connections you can only reach peers that can accept connections themselves. Often that's under half the swarm. " +
                         "The fix adds an inbound allow rule for MinTorrent; Windows will ask for admin rights.",
                NeedsAdmin = true,
                Fix = async () => await SystemProbe.AllowThroughFirewallAsync(Environment.ProcessPath ?? "")
                    ? "Allowed MinTorrent through Windows Firewall"
                    : throw new InvalidOperationException("Windows Firewall wasn't changed: the admin prompt was declined or the rule couldn't be added."),
            },
        });

        var mappings = engine.Engine?.PortMappings;
        if (!s.EnableUpnp)
            checks.Add(new OptimizationCheck
            {
                Category = "Reachability",
                Title = "Router port forwarding (UPnP / NAT-PMP)",
                Status = CheckStatus.Problem,
                Finding = "Off",
                Advice = "Lets MinTorrent ask your router to open its port, so peers outside your network can connect to you.",
                Fix = () => Apply(x => x.EnableUpnp = true, "Turned on UPnP / NAT-PMP"),
            });
        else if (mappings != null && mappings.Created.Any(m => m.PrivatePort == s.ListenPort))
            checks.Add(new OptimizationCheck
            {
                Category = "Reachability",
                Title = "Router port forwarding (UPnP / NAT-PMP)",
                Status = CheckStatus.Good,
                Finding = $"Router opened port {s.ListenPort} ({string.Join(", ", mappings.Created.Where(m => m.PrivatePort == s.ListenPort).Select(m => m.Protocol).Distinct())})",
            });
        else if (mappings != null && mappings.Failed.Count > 0)
            checks.Add(new OptimizationCheck
            {
                Category = "Reachability",
                Title = "Router port forwarding (UPnP / NAT-PMP)",
                Status = CheckStatus.Warning,
                Finding = "The router refused the port mapping",
                Advice = $"Turn on UPnP in your router's admin page, or forward TCP and UDP port {s.ListenPort} to this PC by hand.",
            });
        else
            checks.Add(new OptimizationCheck
            {
                Category = "Reachability",
                Title = "Router port forwarding (UPnP / NAT-PMP)",
                Status = CheckStatus.Warning,
                Finding = "No UPnP / NAT-PMP router answered yet",
                Advice = $"If this stays, your router has UPnP off or doesn't support it. Forward TCP and UDP port {s.ListenPort} to this PC in the router's admin page.",
            });

        checks.Add(SystemProbe.IsThrottledPort(s.ListenPort)
            ? new OptimizationCheck
            {
                Category = "Reachability",
                Title = "Listening port",
                Status = CheckStatus.Warning,
                Finding = $"Port {s.ListenPort}",
                Advice = "Ports 6881-6999 are BitTorrent's well-known range and some ISPs throttle them. A random high port avoids that.",
                Fix = () => Apply(x => x.ListenPort = SystemProbe.PickFreePort(x.ListenPort), "Moved to a random high port"),
            }
            : new OptimizationCheck
            {
                Category = "Reachability",
                Title = "Listening port",
                Status = CheckStatus.Good,
                Finding = $"Port {s.ListenPort}, outside the commonly throttled range",
            });

        // ---------------- Bandwidth ----------------
        if (measured)
        {
            int ideal = rec.MaxUploadSpeedKb!.Value;
            int cur = s.MaxUploadSpeedKb;
            bool ok = cur > 0 && cur >= ideal * 0.7 && cur <= ideal * 1.1;
            checks.Add(new OptimizationCheck
            {
                Category = "Bandwidth",
                Title = "Upload limit",
                Status = ok ? CheckStatus.Good : cur == 0 ? CheckStatus.Problem : CheckStatus.Warning,
                Finding = cur == 0 ? "Unlimited" : $"{FormatHelper.FormatSpeed(cur * 1024L)}",
                Advice = ok ? "" : cur == 0
                    ? $"A saturated upload delays the acknowledgements your downloads depend on, and download speed collapses. Capping at about 80% of your upload ({FormatHelper.FormatSpeed(ideal * 1024L)}) avoids it."
                    : $"About 80% of your measured upload ({FormatHelper.FormatSpeed(ideal * 1024L)}) gives the best mix: peers reward uploaders, but a full upload pipe chokes downloads.",
                Fix = () => Apply(x => x.MaxUploadSpeedKb = ideal, $"Set upload limit to {FormatHelper.FormatSpeed(ideal * 1024L)}"),
            });
        }
        else
            checks.Add(new OptimizationCheck
            {
                Category = "Bandwidth",
                Title = "Upload limit",
                Status = CheckStatus.Info,
                Finding = s.MaxUploadSpeedKb == 0 ? "Unlimited" : FormatHelper.FormatSpeed(s.MaxUploadSpeedKb * 1024L),
                Advice = "Run the speed test to size this. An unlimited upload often slows downloads.",
            });

        checks.Add(s.MaxDownloadSpeedKb == 0
            ? new OptimizationCheck { Category = "Bandwidth", Title = "Download limit", Status = CheckStatus.Good, Finding = "Unlimited" }
            : new OptimizationCheck
            {
                Category = "Bandwidth",
                Title = "Download limit",
                Status = CheckStatus.Warning,
                Finding = FormatHelper.FormatSpeed(s.MaxDownloadSpeedKb * 1024L),
                Advice = "A download cap stops MinTorrent from using your full line.",
                Fix = () => Apply(x => x.MaxDownloadSpeedKb = 0, "Removed the download limit"),
            });

        checks.Add(Compare("Bandwidth", "Downloads at once", s.MaxActiveDownloads, rec.MaxActiveDownloads,
            v => v == 0 ? "No limit" : $"{v}",
            cur => cur != 0 && cur >= rec.MaxActiveDownloads / 2 && cur <= rec.MaxActiveDownloads * 2,
            $"Splitting your line across too many downloads makes each one slow. {rec.MaxActiveDownloads} at a time suits your speed; stalled ones step aside automatically.",
            x => x.MaxActiveDownloads = rec.MaxActiveDownloads));

        // ---------------- Connections ----------------
        checks.Add(Compare("Connections", "Total connections", s.MaxConnections, rec.MaxConnections,
            v => $"{v}", cur => cur >= rec.MaxConnections * 0.7,
            "Filling a fast line takes many peers at once; each one gives only part of your speed.",
            x => x.MaxConnections = rec.MaxConnections));

        checks.Add(Compare("Connections", "Connections per torrent", s.MaxConnectionsPerTorrent, rec.MaxConnectionsPerTorrent,
            v => $"{v}", cur => cur >= rec.MaxConnectionsPerTorrent * 0.7,
            "A higher per-torrent cap lets a single download reach your full speed.",
            x => x.MaxConnectionsPerTorrent = rec.MaxConnectionsPerTorrent));

        checks.Add(Compare("Connections", "Simultaneous connection attempts", s.MaxHalfOpenConnections, rec.MaxHalfOpenConnections,
            v => $"{v}", cur => cur >= rec.MaxHalfOpenConnections * 0.7,
            "With only a few attempts in flight it takes minutes to find enough peers. Windows no longer limits this.",
            x => x.MaxHalfOpenConnections = rec.MaxHalfOpenConnections));

        checks.Add(Compare("Connections", "Upload slots per torrent", s.UploadSlotsPerTorrent, rec.UploadSlotsPerTorrent,
            v => v == 0 ? "Unlimited" : $"{v}", cur => cur != 0 && Math.Abs(cur - rec.UploadSlotsPerTorrent) <= rec.UploadSlotsPerTorrent / 2,
            "Peers send faster to whoever uploads to them fastest. A few well-fed upload slots earn more in return than many slow ones.",
            x => x.UploadSlotsPerTorrent = rec.UploadSlotsPerTorrent));

        // ---------------- Peer discovery ----------------
        var discoveryOff = new List<string>();
        if (!s.EnableDht) discoveryOff.Add("DHT");
        if (!s.EnablePeerExchange) discoveryOff.Add("Peer Exchange");
        if (!s.EnableLocalPeerDiscovery) discoveryOff.Add("Local Peer Discovery");
        checks.Add(discoveryOff.Count == 0
            ? new OptimizationCheck { Category = "Finding peers", Title = "DHT, Peer Exchange, Local Peer Discovery", Status = CheckStatus.Good, Finding = "All on" }
            : new OptimizationCheck
            {
                Category = "Finding peers",
                Title = "DHT, Peer Exchange, Local Peer Discovery",
                Status = CheckStatus.Problem,
                Finding = $"{string.Join(", ", discoveryOff)} off",
                Advice = "Each finds peers trackers don't know about. Private torrents ignore DHT and PEX automatically.",
                Fix = () => Apply(x => { x.EnableDht = x.EnablePeerExchange = x.EnableLocalPeerDiscovery = true; }, "Turned on DHT, PEX and LPD"),
            });

        checks.Add(s.AddPublicTrackers
            ? new OptimizationCheck
            {
                Category = "Finding peers",
                Title = "Extra public trackers",
                Status = s.PublicTrackers.Count > 0 && s.PublicTrackersUpdatedUtc > DateTime.UtcNow.AddDays(-14) ? CheckStatus.Good : CheckStatus.Warning,
                Finding = s.PublicTrackers.Count > 0
                    ? $"On, {s.PublicTrackers.Count} trackers" + (s.PublicTrackersUpdatedUtc is { } u ? $", list from {u.ToLocalTime():d}" : "")
                    : $"On, using {PublicTrackerService.BuiltIn.Count} built-in trackers",
                Advice = s.PublicTrackers.Count > 0 && s.PublicTrackersUpdatedUtc > DateTime.UtcNow.AddDays(-14)
                    ? "" : "Trackers come and go. Refreshing the list keeps only ones that currently answer.",
                Fix = RefreshTrackersAsync,
            }
            : new OptimizationCheck
            {
                Category = "Finding peers",
                Title = "Extra public trackers",
                Status = CheckStatus.Warning,
                Finding = "Off",
                Advice = "Adding well-known public trackers to public torrents finds far more peers, especially for torrents with few or dead trackers. Never added to private torrents.",
                Fix = async () =>
                {
                    s.AddPublicTrackers = true;
                    var r = await RefreshTrackersAsync();
                    return "Turned on extra public trackers. " + r;
                },
            });

        checks.Add(s.Encryption == EncryptionPreference.RequireEncrypted
            ? new OptimizationCheck
            {
                Category = "Finding peers",
                Title = "Protocol encryption",
                Status = CheckStatus.Warning,
                Finding = "Encrypted peers only",
                Advice = "Requiring encryption turns away every peer that doesn't support it. 'Prefer encrypted' still dodges ISP throttling but keeps all peers.",
                Fix = () => Apply(x => x.Encryption = EncryptionPreference.PreferEncrypted, "Set encryption to 'prefer encrypted'"),
            }
            : new OptimizationCheck
            {
                Category = "Finding peers",
                Title = "Protocol encryption",
                Status = CheckStatus.Good,
                Finding = s.Encryption == EncryptionPreference.PreferEncrypted ? "Prefer encrypted, allow plain" : "Prefer plain, allow encrypted",
            });

        // ---------------- Disk ----------------
        string diskName = env.DownloadDisk switch
        {
            DiskKind.Ssd => "SSD",
            DiskKind.Hdd => "Hard disk",
            DiskKind.Network => "Network drive",
            DiskKind.Removable => "Removable drive",
            _ => "Unknown drive type",
        };
        var free = env.FreeBytes is { } f ? $", {FormatHelper.FormatBytes(f)} free" : "";
        checks.Add(env.DownloadDisk switch
        {
            DiskKind.Network or DiskKind.Removable => new OptimizationCheck
            {
                Category = "Disk",
                Title = "Download drive",
                Status = CheckStatus.Warning,
                Finding = $"{diskName} ({env.DownloadPath}{free})",
                Advice = "Torrents write in small random pieces, which network and USB drives handle slowly. Download to an internal SSD and move the files afterwards.",
            },
            _ when env.FreeBytes is < 5L * 1024 * 1024 * 1024 => new OptimizationCheck
            {
                Category = "Disk",
                Title = "Download drive",
                Status = CheckStatus.Problem,
                Finding = $"{diskName} ({env.DownloadPath}{free})",
                Advice = "Downloads stop with an error when the drive fills up. Free some space or choose another folder in Settings.",
            },
            _ => new OptimizationCheck
            {
                Category = "Disk",
                Title = "Download drive",
                Status = env.DownloadDisk == DiskKind.Hdd ? CheckStatus.Info : CheckStatus.Good,
                Finding = $"{diskName} ({env.DownloadPath}{free})",
                Advice = env.DownloadDisk == DiskKind.Hdd ? "A hard disk is fine up to a few hundred Mbps with a large write cache (set below). An SSD removes the limit." : "",
            },
        });

        checks.Add(Compare("Disk", "Write cache", s.DiskCacheMb, rec.DiskCacheMb,
            v => $"{v} MB", cur => cur >= rec.DiskCacheMb / 2,
            $"Collects pieces in memory and writes them in larger batches, so the disk keeps up. {rec.DiskCacheMb} MB suits {env.RamGb:F0} GB of RAM" +
            (env.DownloadDisk == DiskKind.Hdd ? " and a hard disk." : "."),
            x => { x.DiskCacheMb = rec.DiskCacheMb; x.CacheReads = rec.CacheReads; x.MaxOpenFiles = rec.MaxOpenFiles; }));

        // ---------------- Power ----------------
        checks.Add(s.PreventSleepWhileDownloading
            ? new OptimizationCheck { Category = "Power", Title = "Keep PC awake while downloading", Status = CheckStatus.Good, Finding = "On" }
            : new OptimizationCheck
            {
                Category = "Power",
                Title = "Keep PC awake while downloading",
                Status = CheckStatus.Warning,
                Finding = "Off",
                Advice = "If Windows sleeps, every connection drops and downloads stop until you're back. The screen can still turn off.",
                Fix = () => Apply(x => x.PreventSleepWhileDownloading = true, "PC now stays awake while downloading"),
            });

        return checks;
    }

    private static OptimizationCheck Compare(string category, string title, int current, int recommended,
        Func<int, string> format, Func<int, bool> isOk, string advice, Action<AppSettings> fix)
    {
        bool ok = isOk(current);
        return new OptimizationCheck
        {
            Category = category,
            Title = title,
            Status = ok ? CheckStatus.Good : CheckStatus.Warning,
            Finding = ok ? format(current) : $"{format(current)} (recommended {format(recommended)})",
            Advice = ok ? "" : advice,
            Fix = () =>
            {
                fix(SettingsService.Instance.Current);
                return SaveAndApplyAsync($"{title}: {format(recommended)}");
            },
        };
    }

    private static string FormatMbps(double mbps) =>
        mbps <= 0 ? "unknown" : mbps >= 1000 ? $"{mbps / 1000:0.#} Gbps" : $"{mbps:0} Mbps";

    // While FixAllAsync runs, each fix only changes the settings; the engine is updated once at the end.
    private static bool _batching;

    private static async Task<string?> SaveAndApplyAsync(string done)
    {
        SettingsService.Instance.Current.Sanitize();
        SettingsService.Instance.Save();
        if (!_batching) await TorrentEngineService.Instance.ApplySettingsAsync();
        return done;
    }

    private static readonly HttpClient TrackerHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<string?> RefreshTrackersAsync()
    {
        var s = SettingsService.Instance.Current;
        string result;
        try
        {
            s.PublicTrackers = await PublicTrackerService.FetchAsync(TrackerHttp, CancellationToken.None);
            s.PublicTrackersUpdatedUtc = DateTime.UtcNow;
            result = $"Tracker list refreshed ({s.PublicTrackers.Count} trackers)";
        }
        catch (Exception ex)
        {
            result = $"Couldn't download the tracker list ({ex.Message}); using the built-in list";
        }
        await SaveAndApplyAsync(result);
        return result;
    }

    /// <summary>Applies every fix that doesn't need the user. Returns what was done, in order.</summary>
    public static async Task<List<string>> FixAllAsync(EnvironmentSnapshot env, bool includeAdminFixes)
    {
        var done = new List<string>();
        _batching = true;
        try
        {
            foreach (var check in Evaluate(env).Where(c => c.CanFix && (includeAdminFixes || !c.NeedsAdmin)))
            {
                try
                {
                    if (await check.Fix!() is { } msg) done.Add(msg);
                }
                catch (Exception ex)
                {
                    done.Add($"{check.Title}: failed ({ex.Message})");
                }
            }
        }
        finally
        {
            _batching = false;
        }
        SettingsService.Instance.Current.LastOptimizedUtc = DateTime.UtcNow;
        SettingsService.Instance.Save();
        await TorrentEngineService.Instance.ApplySettingsAsync();
        if (done.Count == 0) done.Add("Everything MinTorrent can change was already optimal");
        if (SettingsService.Instance.LastSaveError is { } err)
            done.Add($"These settings work now but couldn't be saved, so they'll be lost when MinTorrent restarts ({err}). Details in %LOCALAPPDATA%\\MinTorrent\\crash.log");
        return done;
    }
}
