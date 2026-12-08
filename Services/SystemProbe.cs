using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace MinTorrent.Services;

public enum DiskKind { Unknown, Ssd, Hdd, Network, Removable }
public enum FirewallState { Unknown, Off, Allowed, Blocked, NoRule }

public sealed class NetworkAdapterInfo
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public NetworkInterfaceType Type { get; init; }
    public long LinkSpeedBitsPerSecond { get; init; }
    public bool LooksLikeVpn { get; init; }
    public bool IsWireless => Type == NetworkInterfaceType.Wireless80211;
    public double LinkMbps => LinkSpeedBitsPerSecond / 1_000_000.0;
}

public sealed class EnvironmentSnapshot
{
    public long TotalRamBytes { get; init; }
    public int CpuCores { get; init; }
    public string DownloadPath { get; init; } = "";
    public DiskKind DownloadDisk { get; init; }
    public long? FreeBytes { get; init; }
    public NetworkAdapterInfo? Adapter { get; init; }
    public bool? IsMetered { get; init; }
    public FirewallState Firewall { get; init; }
    public string? FirewallDetail { get; init; }

    public double RamGb => TotalRamBytes / (1024.0 * 1024 * 1024);
}

/// <summary>Reads facts about this PC that decide what the fastest settings are. Nothing here changes the system.</summary>
public static class SystemProbe
{
    public static Task<EnvironmentSnapshot> CaptureAsync(string downloadPath) => Task.Run(() =>
    {
        var (fw, fwDetail) = GetFirewallState(Environment.ProcessPath ?? "");
        return new EnvironmentSnapshot
        {
            TotalRamBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            CpuCores = Environment.ProcessorCount,
            DownloadPath = downloadPath,
            DownloadDisk = GetDiskKind(downloadPath),
            FreeBytes = GetFreeBytes(downloadPath),
            Adapter = GetInternetAdapter(),
            IsMetered = GetIsMetered(),
            Firewall = fw,
            FirewallDetail = fwDetail,
        };
    });

    // ---------------- Disk ----------------

    private static long? GetFreeBytes(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; }
        catch { return null; }
    }

    public static DiskKind GetDiskKind(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return DiskKind.Network;
            var drive = new DriveInfo(root);
            if (drive.DriveType == DriveType.Network) return DiskKind.Network;
            if (drive.DriveType == DriveType.Removable) return DiskKind.Removable;

            // Ask the storage driver whether the disk has a seek penalty (spinning platters). No admin rights needed.
            using var handle = CreateFile($@"\\.\{root.TrimEnd('\\')}", 0, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
            if (handle.IsInvalid) return DiskKind.Unknown;

            var query = new StoragePropertyQuery { PropertyId = 7 /* StorageDeviceSeekPenaltyProperty */, QueryType = 0 };
            var result = new DeviceSeekPenaltyDescriptor();
            if (!DeviceIoControl(handle, 0x2D1400 /* IOCTL_STORAGE_QUERY_PROPERTY */, ref query, Marshal.SizeOf(query),
                    ref result, Marshal.SizeOf(result), out _, IntPtr.Zero))
                return DiskKind.Unknown;
            return result.IncursSeekPenalty ? DiskKind.Hdd : DiskKind.Ssd;
        }
        catch
        {
            return DiskKind.Unknown;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StoragePropertyQuery
    {
        public uint PropertyId;
        public uint QueryType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 1)] public byte[] AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceSeekPenaltyDescriptor
    {
        public uint Version;
        public uint Size;
        [MarshalAs(UnmanagedType.U1)] public bool IncursSeekPenalty;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref StoragePropertyQuery input, int inputSize,
        ref DeviceSeekPenaltyDescriptor output, int outputSize, out uint returned, IntPtr overlapped);

    // ---------------- Network ----------------

    private static readonly Regex VpnPattern = new(
        @"vpn|wireguard|wintun|tap-|tap |openvpn|nordlynx|mullvad|proton|tailscale|zerotier|fortinet|anyconnect|cisco|pangp|globalprotect",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The adapter Windows would route internet traffic through.</summary>
    public static NetworkAdapterInfo? GetInternetAdapter()
    {
        try
        {
            // Connecting a UDP socket sends nothing; it only asks Windows which local address it would route through.
            IPAddress? local = null;
            try
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.Connect(new IPEndPoint(IPAddress.Parse("1.1.1.1"), 53));
                local = (s.LocalEndPoint as IPEndPoint)?.Address;
            }
            catch { }

            var nics = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .ToList();

            var nic = (local != null
                    ? nics.FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(local)))
                    : null)
                ?? nics.FirstOrDefault(n => n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any)));
            if (nic == null) return null;

            return new NetworkAdapterInfo
            {
                Name = nic.Name,
                Description = nic.Description,
                Type = nic.NetworkInterfaceType,
                LinkSpeedBitsPerSecond = nic.Speed,
                LooksLikeVpn = nic.NetworkInterfaceType is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel
                               || VpnPattern.IsMatch(nic.Description) || VpnPattern.IsMatch(nic.Name),
            };
        }
        catch
        {
            return null;
        }
    }

    private static bool? GetIsMetered()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            var cost = profile?.GetConnectionCost();
            if (cost == null) return null;
            return cost.NetworkCostType is not Windows.Networking.Connectivity.NetworkCostType.Unrestricted
                and not Windows.Networking.Connectivity.NetworkCostType.Unknown;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A free TCP+UDP port in the dynamic range, away from the 6881-6999 range some ISPs throttle.</summary>
    public static int PickFreePort(int avoid)
    {
        var props = IPGlobalProperties.GetIPGlobalProperties();
        var used = props.GetActiveTcpListeners().Select(e => e.Port)
            .Concat(props.GetActiveUdpListeners().Select(e => e.Port)).ToHashSet();
        var rng = new Random();
        for (int i = 0; i < 200; i++)
        {
            int p = rng.Next(49160, 65000);
            if (p != avoid && !used.Contains(p)) return p;
        }
        return 51413;
    }

    public static bool IsThrottledPort(int port) => port < 1024 || port is >= 6881 and <= 6999;

    // ---------------- Windows Firewall ----------------

    private const int NetFwRuleDirIn = 1;
    private const int NetFwActionBlock = 0;
    private const int NetFwActionAllow = 1;

    /// <summary>Reads (never changes) the firewall rules that apply to incoming connections for this exe.</summary>
    public static (FirewallState state, string? detail) GetFirewallState(string exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return (FirewallState.Unknown, null);
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type == null) return (FirewallState.Unknown, "Windows Firewall API not available");
            dynamic policy = Activator.CreateInstance(type)!;
            int profiles = policy.CurrentProfileTypes;

            bool anyEnabled = false;
            foreach (int p in new[] { 1, 2, 4 })
                if ((profiles & p) != 0 && (bool)policy.FirewallEnabled[p]) anyEnabled = true;
            if (!anyEnabled) return (FirewallState.Off, "Windows Firewall is off for this network");

            bool allowTcp = false, allowUdp = false, blocked = false;
            foreach (dynamic rule in policy.Rules)
            {
                string? app = rule.ApplicationName;
                if (!SamePath(app, exePath)) continue;
                if (!(bool)rule.Enabled || (int)rule.Direction != NetFwRuleDirIn || ((int)rule.Profiles & profiles) == 0) continue;

                int protocol = rule.Protocol; // 6 = TCP, 17 = UDP, 256 = any
                if ((int)rule.Action == NetFwActionBlock) blocked = true;
                else if ((int)rule.Action == NetFwActionAllow)
                {
                    if (protocol is 6 or 256) allowTcp = true;
                    if (protocol is 17 or 256) allowUdp = true;
                }
            }

            // Block rules win over allow rules in Windows Firewall.
            if (blocked) return (FirewallState.Blocked, "A firewall rule blocks incoming connections to MinTorrent");
            if (allowTcp && allowUdp) return (FirewallState.Allowed, "Incoming TCP and UDP are allowed");
            if (allowTcp || allowUdp) return (FirewallState.NoRule, $"Only {(allowTcp ? "TCP" : "UDP")} is allowed in");
            return (FirewallState.NoRule, "No rule lets peers connect to MinTorrent");
        }
        catch (Exception ex)
        {
            return (FirewallState.Unknown, ex.Message);
        }
    }

    private static bool SamePath(string? a, string b)
    {
        if (string.IsNullOrEmpty(a)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(Environment.ExpandEnvironmentVariables(a)), Path.GetFullPath(b),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Replaces this exe's inbound firewall rules with one allow rule. Needs admin, so Windows shows a UAC prompt.
    /// Returns false if the user declined the prompt.
    /// </summary>
    public static async Task<bool> AllowThroughFirewallAsync(string exePath)
    {
        string q(string s) => "\"" + s.Replace("\"", "") + "\"";
        var cmd = $"/c netsh advfirewall firewall delete rule name=all dir=in program={q(exePath)} & " +
                  $"netsh advfirewall firewall add rule name=\"MinTorrent\" dir=in action=allow program={q(exePath)} enable=yes profile=any";
        try
        {
            using var proc = Process.Start(new ProcessStartInfo("cmd.exe", cmd)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (proc == null) return false;
            await proc.WaitForExitAsync();
            return proc.ExitCode == 0; // exit code of the last command: adding the allow rule
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: UAC declined
        {
            return false;
        }
    }
}
