using System;
using Microsoft.Win32;

namespace MinTorrent.Services;

/// <summary>Starts MinTorrent in the tray when the user signs in, so downloads carry on after a restart.</summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MinTorrent";
    public const string TrayArgument = "--tray";

    private static string Command => $"\"{Environment.ProcessPath}\" {TrayArgument}";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>Keeps the entry pointing at this exe if MinTorrent was moved; never turns it on by itself.</summary>
    public static void RefreshIfEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            if (key?.GetValue(ValueName) is string cmd && !string.Equals(cmd, Command, StringComparison.OrdinalIgnoreCase))
            {
                var exe = Program.SplitCommandLine(cmd) is { Length: > 0 } parts ? parts[0] : "";
                if (!System.IO.File.Exists(exe)) SetEnabled(true);
            }
        }
        catch
        {
            // Not worth bothering the user about.
        }
    }
}
