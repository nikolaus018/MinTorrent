using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MinTorrent.Models;

namespace MinTorrent.Services;

public class SettingsService
{
    private static readonly Lazy<SettingsService> _instance = new(() => new SettingsService());
    public static SettingsService Instance => _instance.Value;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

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

    public static string DefaultDownloadsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    public AppSettings Load()
    {
        AppSettings? loaded = null;
        try
        {
            if (File.Exists(_settingsFilePath))
                loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsFilePath), JsonOptions);
        }
        catch
        {
            // A corrupt file must not be silently overwritten: keep it so the torrent list can be recovered by hand.
            try { File.Copy(_settingsFilePath, _settingsFilePath + ".corrupt", overwrite: true); } catch { }
        }

        var settings = loaded ?? new AppSettings();
        settings.Sanitize();

        // Never fall back to %TEMP%: Storage Sense and cleanup tools delete files there.
        if (string.IsNullOrWhiteSpace(settings.DefaultDownloadPath) || !Path.IsPathFullyQualified(settings.DefaultDownloadPath))
            settings.DefaultDownloadPath = DefaultDownloadsFolder;
        return settings;
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            // Write then swap, so a crash mid-write can't leave a half-written file that loses every torrent.
            var tmp = _settingsFilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _settingsFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Saving settings failed: {ex.Message}");
        }
    }
}
