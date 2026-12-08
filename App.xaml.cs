using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using MinTorrent.Services;

namespace MinTorrent;

public partial class App : Application
{
    private MainWindow? m_window;

    public App()
    {
        this.InitializeComponent();
        // A bug in some button handler must not take running downloads down with it: log it and carry on.
        UnhandledException += (_, e) =>
        {
            LogCrash(e.Exception);
            e.Handled = true;
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogCrash(e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        try
        {
            m_window = new MainWindow();
            // Started at sign-in: stay in the tray and just get the downloads going.
            bool startHidden = Environment.GetCommandLineArgs().Skip(1)
                .Any(a => a.Equals(StartupService.TrayArgument, StringComparison.OrdinalIgnoreCase));
            if (!startHidden) m_window.Activate();

            // Opened by double-clicking a .torrent file or clicking a magnet link.
            var items = Program.ExtractItems(Environment.GetCommandLineArgs().Skip(1));
            if (items.Count > 0) m_window.OpenExternal(items);

            // A later launch (another link or file) is redirected here by Program.Main.
            AppInstance.GetCurrent().Activated += (_, e) =>
            {
                if (IsExitRequest(e))
                {
                    m_window.DispatcherQueue.TryEnqueue(m_window.ExitApp);
                    return;
                }
                var forwarded = ItemsFrom(e);
                m_window.DispatcherQueue.TryEnqueue(() =>
                {
                    m_window.BringToFront();
                    if (forwarded.Count > 0) m_window.OpenExternal(forwarded);
                });
            };

            FileAssociationService.RefreshIfRegistered();
            StartupService.RefreshIfEnabled();
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            throw;
        }
    }

    private static bool IsExitRequest(AppActivationArguments e)
    {
        try
        {
            return e.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs l
                   && Program.SplitCommandLine(l.Arguments).Any(a => a.Equals(Program.ExitArgument, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static List<string> ItemsFrom(AppActivationArguments e)
    {
        try
        {
            return e.Data switch
            {
                Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs p => Program.ExtractItems(new[] { p.Uri.OriginalString }),
                Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs l => Program.ExtractItems(Program.SplitCommandLine(l.Arguments)),
                _ => new List<string>(),
            };
        }
        catch
        {
            return new List<string>();
        }
    }

    /// <summary>Writes crashes to %LOCALAPPDATA%\MinTorrent\crash.log, since a WinUI crash otherwise leaves no message.</summary>
    public static void LogCrash(Exception ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinTorrent");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"[{DateTime.Now:u}] {ex}\n\n");
        }
        catch
        {
            // Nothing sensible left to do.
        }
    }
}
