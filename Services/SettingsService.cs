using System;
using System.IO;
using System.Text.Json;
using MinTorrent.Models;

namespace MinTorrent.Services;

public class SettingsService
{
    private static readonly Lazy<SettingsService> _instance = new(() => new SettingsService());
    public static SettingsService Instance => _instance.Value;

    private readonly string _settingsFilePath;
    public AppSettings Current { get; private set; }

    public SettingsService()
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MinTorrent"
        );
        Directory.CreateDirectory(appData);
        _settingsFilePath = Path.Combine(appData, "settings.json");
        Current = Load();
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                var json = File.ReadAllText(_settingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.DefaultDownloadPath) || !Directory.Exists(loaded.DefaultDownloadPath))
                    {
                        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                        loaded.DefaultDownloadPath = Directory.Exists(downloads) ? downloads : Path.GetTempPath();
                    }
                    return loaded;
                }
            }
        }
        catch
        {
            // Fallback to default
        }

        var defaults = new AppSettings();
        if (!Directory.Exists(defaults.DefaultDownloadPath))
        {
            defaults.DefaultDownloadPath = Path.GetTempPath();
        }
        return defaults;
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsFilePath, json);
        }
        catch
        {
            // Best effort
        }
    }
}
