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

    private string BackupPath => _settingsFilePath + ".bak";

    public AppSettings Load()
    {
        AppSettings? loaded = TryRead(_settingsFilePath);
        if (loaded == null && File.Exists(_settingsFilePath))
        {
            // A corrupt file must not cost the torrent list: keep it for inspection and use the last good copy.
            try { File.Copy(_settingsFilePath, _settingsFilePath + ".corrupt", overwrite: true); } catch { }
            loaded = TryRead(BackupPath);
        }
        else if (loaded == null)
        {
            loaded = TryRead(BackupPath); // settings.json deleted, backup still there
        }

        var settings = loaded ?? new AppSettings();
        settings.SavedTorrents ??= new();
        settings.Sanitize();

        // Never fall back to %TEMP%: Storage Sense and cleanup tools delete files there.
        if (string.IsNullOrWhiteSpace(settings.DefaultDownloadPath) || !Path.IsPathFullyQualified(settings.DefaultDownloadPath))
            settings.DefaultDownloadPath = DefaultDownloadsFolder;
        return settings;
    }

    private static AppSettings? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions) : null;
        }
        catch
        {
            return null;
        }
    }

    private readonly object _saveLock = new();

    /// <summary>Why the last save failed, or null if it worked.</summary>
    public string? LastSaveError { get; private set; }

    public void Save()
    {
        try
        {
            lock (_saveLock)
            {
                var json = JsonSerializer.Serialize(Current, JsonOptions);
                // Write, flush to disk, then swap, so a crash or power cut mid-write can't leave a half-written
                // file. The previous good file becomes the backup Load() falls back to.
                var tmp = _settingsFilePath + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs))
                {
                    writer.Write(json);
                    writer.Flush();
                    fs.Flush(flushToDisk: true);
                }
                if (File.Exists(_settingsFilePath))
                    File.Replace(tmp, _settingsFilePath, BackupPath, ignoreMetadataErrors: true);
                else
                    File.Move(tmp, _settingsFilePath);
            }
        }
        catch (Exception ex)
        {
            // Never silent: a failing save loses the torrent list and every setting on the next start.
            LastSaveError = ex.Message;
            App.LogCrash(new InvalidOperationException($"Saving {_settingsFilePath} failed", ex));
            return;
        }
        LastSaveError = null;
    }
}
