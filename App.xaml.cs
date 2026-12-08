using System;
using System.IO;
using Microsoft.UI.Xaml;

namespace MinTorrent;

public partial class App : Application
{
    private Window? m_window;

    public App()
    {
        this.InitializeComponent();
        UnhandledException += (_, e) => LogCrash(e.Exception);
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        try
        {
            m_window = new MainWindow();
            m_window.Activate();
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            throw;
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
