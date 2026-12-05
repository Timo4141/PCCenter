using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace PCCenter
{
    /// <summary>Internet speed test against Cloudflare's public speed endpoints (no personal data is sent, only test bytes).</summary>
    public static class SpeedTest
    {
        const string Host = "https://speed.cloudflare.com";
        const int Streams = 4;
        static string _err;

        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        public static async Task<double> Latency()
        {
            var t = new List<double>();
            for (int i = 0; i < 6; i++)
            {
                var sw = Stopwatch.StartNew();
                using (var r = await Http.GetAsync(Host + "/__down?bytes=0", HttpCompletionOption.ResponseContentRead))
                    r.EnsureSuccessStatusCode();
                sw.Stop();
                if (i > 0) t.Add(sw.Elapsed.TotalMilliseconds);   // first one includes TLS setup
            }
            t.Sort();
            return t[t.Count / 2];
        }

        public static async Task<double> Download(int seconds, Action<double> progress)
        {
            long total = 0;
            var sw = Stopwatch.StartNew();
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds)))
            {
                var tasks = Enumerable.Range(0, Streams).Select(async _ =>
                {
                    var buf = new byte[64 * 1024];
                    try
                    {
                        while (!cts.IsCancellationRequested)
                        {
                            using (var resp = await Http.GetAsync(Host + "/__down?bytes=50000000", HttpCompletionOption.ResponseHeadersRead, cts.Token))
                            {
                                resp.EnsureSuccessStatusCode();   // e.g. 429 = Cloudflare rate limit after repeated tests
                            using (var s = await resp.Content.ReadAsStreamAsync())
                            {
                                int n;
                                while ((n = await s.ReadAsync(buf, 0, buf.Length, cts.Token)) > 0)
                                {
                                    Interlocked.Add(ref total, n);
                                    progress?.Invoke(Interlocked.Read(ref total) * 8 / 1e6 / Math.Max(0.2, sw.Elapsed.TotalSeconds));
                                }
                            }
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (System.IO.IOException) { }
                    catch (HttpRequestException ex) { Interlocked.CompareExchange(ref _err, ex.Message, null); }
                }).ToArray();
                await Task.WhenAll(tasks);
            }
            sw.Stop();
            if (Interlocked.Read(ref total) < 100000)
                throw new InvalidOperationException("The download did not start" + (_err != null ? " (" + _err + ")" : "") + ". The server may be rate-limiting repeated tests, try again in a minute.");
            return Interlocked.Read(ref total) * 8 / 1e6 / sw.Elapsed.TotalSeconds;
        }

        public static async Task<double> Upload(int seconds, Action<double> progress)
        {
            long total = 0;
            var sw = Stopwatch.StartNew();
            var chunk = new byte[2 * 1024 * 1024];
            new Random(1).NextBytes(chunk);
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds)))
            {
                var tasks = Enumerable.Range(0, Streams).Select(async _ =>
                {
                    try
                    {
                        while (!cts.IsCancellationRequested)
                        {
                            using (var content = new ByteArrayContent(chunk))
                            using (var resp = await Http.PostAsync(Host + "/__up", content, cts.Token))
                            {
                                if (!resp.IsSuccessStatusCode) break;
                                Interlocked.Add(ref total, chunk.Length);
                                progress?.Invoke(Interlocked.Read(ref total) * 8 / 1e6 / Math.Max(0.2, sw.Elapsed.TotalSeconds));
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (HttpRequestException ex) { Interlocked.CompareExchange(ref _err, ex.Message, null); }
                }).ToArray();
                await Task.WhenAll(tasks);
            }
            sw.Stop();
            return Interlocked.Read(ref total) * 8 / 1e6 / sw.Elapsed.TotalSeconds;
        }
    }
}
