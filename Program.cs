using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using MinTorrent.Services;

namespace MinTorrent;

/// <summary>
/// Replaces the XAML-generated Main so only one MinTorrent runs: opening a magnet link or a .torrent file
/// while it's already open hands that item to the running window instead of starting a second engine
/// (which couldn't bind the listening port anyway).
/// </summary>
public static class Program
{
    private const string InstanceKey = "MinTorrent.Main";
    /// <summary>`MinTorrent.exe --exit`: asks a running MinTorrent to stop its torrents cleanly and quit (used by install.ps1).</summary>
    public const string ExitArgument = "--exit";

    [STAThread]
    private static int Main(string[] args)
    {
        // `MinTorrent.exe --register`: set up magnet / .torrent opening (used by install.ps1), then exit.
        if (args.Any(a => a.Equals("--register", StringComparison.OrdinalIgnoreCase)))
        {
            try { FileAssociationService.Register(); return 0; }
            catch (Exception ex) { App.LogCrash(ex); return 1; }
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();

        bool exitRequest = args.Any(a => a.Equals(ExitArgument, StringComparison.OrdinalIgnoreCase));
        var mainInstance = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (!mainInstance.IsCurrent)
        {
            RedirectTo(mainInstance, takeFocus: !exitRequest);
            return 0;
        }
        if (exitRequest) return 0; // nothing running to stop

        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }

    /// <summary>The magnet links and .torrent paths in a command line.</summary>
    public static List<string> ExtractItems(IEnumerable<string> args) =>
        args.Select(a => a.Trim().Trim('"'))
            .Where(a => a.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)
                        || (a.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(a)))
            .ToList();

    /// <summary>Splits a command line the way Windows does.</summary>
    public static string[] SplitCommandLine(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return Array.Empty<string>();
        var argv = CommandLineToArgvW(commandLine, out int count);
        if (argv == IntPtr.Zero) return Array.Empty<string>();
        try
        {
            var result = new string[count];
            for (int i = 0; i < count; i++)
                result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
            return result;
        }
        finally
        {
            LocalFree(argv);
        }
    }

    private static void RedirectTo(AppInstance mainInstance, bool takeFocus)
    {
        // We were started by the user's click (or a browser), so we may hand focus to the running window.
        // Its window may be hidden in the tray, so it shows itself; we only grant it the right to come forward.
        if (takeFocus) try
        {
            AllowSetForegroundWindow((int)mainInstance.ProcessId);
            var hwnd = Process.GetProcessById((int)mainInstance.ProcessId).MainWindowHandle;
            if (hwnd != IntPtr.Zero)
            {
                if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
                SetForegroundWindow(hwnd);
            }
        }
        catch { }

        // Waiting on an STA thread must keep pumping COM, hence CoWaitForMultipleObjects rather than Task.Wait.
        var args = AppInstance.GetCurrent().GetActivatedEventArgs();
        var done = CreateEvent(IntPtr.Zero, true, false, null);
        Task.Run(() =>
        {
            try { mainInstance.RedirectActivationToAsync(args).AsTask().Wait(TimeSpan.FromSeconds(10)); }
            catch { }
            SetEvent(done);
        });
        CoWaitForMultipleObjects(0, 15000, 1, new[] { done }, out _);
        CloseHandle(done);
    }

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string cmdLine, out int numArgs);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateEvent(IntPtr attributes, bool manualReset, bool initialState, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool SetEvent(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ole32.dll")]
    private static extern uint CoWaitForMultipleObjects(uint flags, uint timeout, ulong count, IntPtr[] handles, out uint index);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int cmd);
}
