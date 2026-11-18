using System;

namespace MinTorrent.Helpers;

public static class FormatHelper
{
    private static readonly string[] SizeSuffixes = { "B", "KB", "MB", "GB", "TB", "PB" };

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "0 B";
        if (bytes == 0) return "0 B";

        int place = Convert.ToInt32(Math.Floor(Math.Log(bytes, 1024)));
        if (place >= SizeSuffixes.Length)
            place = SizeSuffixes.Length - 1;

        double num = Math.Round(bytes / Math.Pow(1024, place), 1);
        return $"{num:F1} {SizeSuffixes[place]}";
    }

    public static string FormatSpeed(long bytesPerSecond)
    {
        if (bytesPerSecond <= 0) return "0 B/s";
        return $"{FormatBytes(bytesPerSecond)}/s";
    }

    public static string FormatEta(TimeSpan? remaining)
    {
        if (!remaining.HasValue || remaining.Value == TimeSpan.MaxValue || remaining.Value <= TimeSpan.Zero)
            return "—";

        var ts = remaining.Value;
        if (ts.TotalDays >= 7)
            return "> 1 week";
        if (ts.TotalDays >= 1)
            return $"{ts.Days}d {ts.Hours}h";
        if (ts.TotalHours >= 1)
            return $"{ts.Hours}h {ts.Minutes}m";
        if (ts.TotalMinutes >= 1)
            return $"{ts.Minutes}m {ts.Seconds}s";

        return $"{ts.Seconds}s";
    }
}
