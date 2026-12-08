using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace MinTorrent.Services;

public sealed record SpeedTestResult(double DownloadMbps, double UploadMbps);

/// <summary>
/// Measures the internet line against Cloudflare's public speed-test endpoints (speed.cloudflare.com).
/// Several parallel connections, with the first seconds of TCP ramp-up left out, like browser speed tests.
/// </summary>
public static class SpeedTestService
{
    private const string DownUrl = "https://speed.cloudflare.com/__down?bytes=50000000";
    private const string UpUrl = "https://speed.cloudflare.com/__up";
    private static readonly TimeSpan Warmup = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(7);

    public static HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        MaxConnectionsPerServer = 16,
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        AutomaticDecompression = DecompressionMethods.None,
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
        DefaultRequestVersion = HttpVersion.Version11, // separate TCP connections, not one multiplexed HTTP/2 stream
        DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
    };

    /// <param name="progress">Phase name, live Mbps and overall completion (0-1) while measuring.</param>
    public static async Task<SpeedTestResult> RunAsync(HttpClient http, IProgress<(string phase, double mbps, double done)>? progress, CancellationToken ct)
    {
        double down = await MeasureAsync("Download", 0, 8, Window, progress, ct, async (counter, token) =>
        {
            var buffer = new byte[81920];
            while (!token.IsCancellationRequested)
            {
                using var resp = await http.GetAsync(DownUrl, HttpCompletionOption.ResponseHeadersRead, token);
                resp.EnsureSuccessStatusCode();
                await using var stream = await resp.Content.ReadAsStreamAsync(token);
                int n;
                while ((n = await stream.ReadAsync(buffer, token)) > 0)
                    Interlocked.Add(ref counter.Bytes, n);
            }
        });

        double up = await MeasureAsync("Upload", 1, 4, Window, progress, ct, async (counter, token) =>
        {
            while (!token.IsCancellationRequested)
            {
                using var content = new CountingContent(25_000_000, counter);
                using var resp = await http.PostAsync(UpUrl, content, token);
            }
        });

        return new SpeedTestResult(Math.Round(down, 1), Math.Round(up, 1));
    }

    private sealed class Counter { public long Bytes; }

    private static async Task<double> MeasureAsync(string phase, int phaseIndex, int streams, TimeSpan window,
        IProgress<(string, double, double)>? progress, CancellationToken outer, Func<Counter, CancellationToken, Task> worker)
    {
        var counter = new Counter();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var workers = Enumerable.Range(0, streams).Select(_ => Task.Run(async () =>
        {
            try { await worker(counter, cts.Token); }
            catch (OperationCanceledException) { }
            catch (HttpRequestException) { }
            catch (IOException) { }
        })).ToArray();

        var sw = Stopwatch.StartNew();
        double phaseLength = (Warmup + window).TotalSeconds;
        progress?.Report((phase, 0, phaseIndex / 2.0));
        await Task.Delay(Warmup, outer);
        long startBytes = Interlocked.Read(ref counter.Bytes);
        var start = sw.Elapsed;

        double mbps = 0;
        while (sw.Elapsed - start < window)
        {
            await Task.Delay(250, outer);
            var secs = (sw.Elapsed - start).TotalSeconds;
            mbps = (Interlocked.Read(ref counter.Bytes) - startBytes) * 8 / secs / 1_000_000;
            double fraction = Math.Min(1, sw.Elapsed.TotalSeconds / phaseLength);
            progress?.Report((phase, mbps, (phaseIndex + fraction) / 2.0));
        }

        cts.Cancel();
        await Task.WhenAll(workers);
        outer.ThrowIfCancellationRequested();
        if (mbps <= 0) throw new InvalidOperationException($"{phase} test got no data. Check your connection or firewall.");
        return mbps;
    }

    /// <summary>Upload body that counts bytes as the socket accepts them.</summary>
    private sealed class CountingContent : HttpContent
    {
        private readonly long _length;
        private readonly Counter _counter;
        private static readonly byte[] Chunk = new byte[65536];

        public CountingContent(long length, Counter counter)
        {
            _length = length;
            _counter = counter;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            long sent = 0;
            while (sent < _length)
            {
                int n = (int)Math.Min(Chunk.Length, _length - sent);
                await stream.WriteAsync(Chunk.AsMemory(0, n), ct);
                sent += n;
                Interlocked.Add(ref _counter.Bytes, n);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }
}
