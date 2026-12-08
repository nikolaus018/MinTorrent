using System;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MinTorrent.Services;

/// <summary>
/// Makes magnet links and .torrent files open in MinTorrent, for the current user only (no admin rights).
/// Windows never lets an app take over a default the user picked: if they chose another app in
/// Settings > Default apps, that choice still wins, and MinTorrent is listed there as an option.
/// </summary>
public static class FileAssociationService
{
    private const string AppKey = @"Software\MinTorrent";
    private const string TorrentProgId = "MinTorrent.Torrent";
    private const string MagnetProgId = "MinTorrent.Magnet";

    private static string ExePath => Environment.ProcessPath ?? throw new InvalidOperationException("Can't find MinTorrent.exe");
    private static string OpenCommand => $"\"{ExePath}\" \"%1\"";
    private static string IconRef => $"\"{ExePath}\",0";

    public static void Register()
    {
        using var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");

        // ProgIDs: what "open" does for each kind.
        WriteProgId(classes, TorrentProgId, "Torrent file", isUrl: false);
        WriteProgId(classes, MagnetProgId, "Magnet link", isUrl: true);

        // .torrent -> MinTorrent.Torrent, and MinTorrent appears under "Open with".
        using (var ext = classes.CreateSubKey(".torrent"))
        {
            ext.SetValue("", TorrentProgId);
            ext.SetValue("Content Type", "application/x-bittorrent");
            using var openWith = ext.CreateSubKey("OpenWithProgids");
            openWith.SetValue(TorrentProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }

        // magnet: is a URL scheme, so it's registered under its own name.
        WriteProgId(classes, "magnet", "URL:Magnet link", isUrl: true);

        // Capabilities: lists MinTorrent in Settings > Default apps.
        using (var caps = Registry.CurrentUser.CreateSubKey(AppKey + @"\Capabilities"))
        {
            caps.SetValue("ApplicationName", "MinTorrent");
            caps.SetValue("ApplicationDescription", "Minimal torrent client");
            caps.SetValue("ApplicationIcon", IconRef);
            using (var files = caps.CreateSubKey("FileAssociations")) files.SetValue(".torrent", TorrentProgId);
            using (var urls = caps.CreateSubKey("URLAssociations")) urls.SetValue("magnet", MagnetProgId);
        }
        using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue("MinTorrent", AppKey + @"\Capabilities");

        SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>True when magnet links currently open in this copy of MinTorrent.</summary>
    public static bool IsRegisteredHere()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\magnet\shell\open\command");
        return string.Equals(key?.GetValue("") as string, OpenCommand, StringComparison.OrdinalIgnoreCase)
               && !HasUserChoiceForOtherApp();
    }

    /// <summary>
    /// Re-points the registration at this exe if the registered one is gone (MinTorrent was moved). Never
    /// registers on its own, and never takes it from another copy that still exists (say, a dev build
    /// next to the installed one): that's the user's call, via install.ps1 or Settings.
    /// </summary>
    public static void RefreshIfRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + MagnetProgId + @"\shell\open\command");
            if (key?.GetValue("") is not string cmd || string.Equals(cmd, OpenCommand, StringComparison.OrdinalIgnoreCase)) return;
            var registeredExe = Program.SplitCommandLine(cmd).FirstOrDefault();
            if (string.IsNullOrEmpty(registeredExe) || !System.IO.File.Exists(registeredExe))
                Register();
        }
        catch
        {
            // Not worth bothering the user about.
        }
    }

    /// <summary>True when the user picked a different app for magnet links in Settings > Default apps.</summary>
    public static bool HasUserChoiceForOtherApp()
    {
        using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\magnet\UserChoice");
        var progId = choice?.GetValue("ProgId") as string;
        return progId != null && !progId.Equals(MagnetProgId, StringComparison.OrdinalIgnoreCase)
                              && !progId.Equals("magnet", StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteProgId(RegistryKey classes, string name, string description, bool isUrl)
    {
        using var key = classes.CreateSubKey(name);
        key.SetValue("", description);
        if (isUrl) key.SetValue("URL Protocol", "");
        using (var icon = key.CreateSubKey("DefaultIcon")) icon.SetValue("", IconRef);
        using (var command = key.CreateSubKey(@"shell\open\command")) command.SetValue("", OpenCommand);
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
