using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace MinTorrent.Services;

/// <summary>
/// Extra public trackers for public torrents. More trackers means more peers found sooner, which is the
/// single biggest speed win on poorly-seeded torrents. Never applied to private torrents.
/// </summary>
public static class PublicTrackerService
{
    // Community-maintained list of currently working trackers, refreshed daily upstream.
    public const string SourceUrl = "https://raw.githubusercontent.com/ngosang/trackerslist/master/trackers_best.txt";

    // Used when the list can't be downloaded. Long-lived trackers only.
    public static readonly IReadOnlyList<string> BuiltIn = new[]
    {
        "udp://tracker.opentrackr.org:1337/announce",
        "udp://open.demonii.com:1337/announce",
        "udp://open.stealth.si:80/announce",
        "udp://tracker.torrent.eu.org:451/announce",
        "udp://exodus.desync.com:6969/announce",
        "udp://explodie.org:6969/announce",
        "udp://tracker.theoks.net:6969/announce",
        "udp://opentracker.io:6969/announce",
    };

    public static async Task<List<string>> FetchAsync(HttpClient http, CancellationToken ct)
    {
        var text = await http.GetStringAsync(SourceUrl, ct);
        var list = Parse(text);
        if (list.Count == 0) throw new InvalidOperationException("The tracker list was empty.");
        return list;
    }

    public static List<string> Parse(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsValidTracker)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static bool IsValidTracker(string s) =>
        Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme is "udp" or "http" or "https";
}
