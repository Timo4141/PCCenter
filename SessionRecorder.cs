using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace PCCenter
{
    /// <summary>
    /// On-demand diagnostic session: records a light timeline (CPU, memory, biggest processes by name only) while the
    /// user works, then packs the System/Application warnings and errors from that period. Nothing is collected from
    /// the Security log, memory, command lines or file contents, and secret-like text is redacted.
    /// </summary>
    public class SessionRecorder
    {
        public DateTime Started { get; private set; }
        readonly List<string> _rows = new List<string>();
        readonly List<double> _cpu = new List<double>(), _ram = new List<double>();
        PerformanceCounter _cpuC, _availC;
        Timer _timer;
        double _totalMb;

        public void Begin()
        {
            Started = DateTime.Now;
            _totalMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1048576.0;
            try { _cpuC = new PerformanceCounter("Processor", "% Processor Time", "_Total", true); _cpuC.NextValue(); } catch { }
            try { _availC = new PerformanceCounter("Memory", "Available MBytes", null, true); _availC.NextValue(); } catch { }
            _rows.Add("time,cpu_percent,ram_percent,top_memory_processes");
            _timer = new Timer(_ => Sample(), null, 3000, 5000);
        }

        void Sample()
        {
            try
            {
                double cpu = _cpuC != null ? _cpuC.NextValue() : 0;
                double ram = (_availC != null && _totalMb > 0) ? 100.0 - _availC.NextValue() / _totalMb * 100.0 : 0;
                string top = "";
                try
                {
                    top = string.Join(" ", Process.GetProcesses().OrderByDescending(p => { try { return p.WorkingSet64; } catch { return 0L; } })
                        .Take(3).Select(p => p.ProcessName + "(" + (SafeMb(p)) + "MB)"));
                }
                catch { }
                lock (_rows)
                {
                    _cpu.Add(cpu); _ram.Add(ram);
                    _rows.Add(DateTime.Now.ToString("HH:mm:ss") + "," + cpu.ToString("0") + "," + ram.ToString("0") + "," + top);
                }
            }
            catch { }
        }

        static long SafeMb(Process p) { try { return p.WorkingSet64 / 1048576; } catch { return 0; } }

        /// <summary>Stops recording and writes the ZIP. Returns its path.</summary>
        public string End(string notes)
        {
            _timer?.Dispose();
            DateTime ended = DateTime.Now;
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter", "diagnostics");
            Directory.CreateDirectory(root);
            string stamp = Started.ToString("yyyyMMdd-HHmmss");
            string stage = Path.Combine(root, "stage-session-" + stamp);
            Directory.CreateDirectory(stage);
            string zip = Path.Combine(root, "PCCenter-session-" + stamp + ".zip");
            try
            {
                var enc = new UTF8Encoding(true);
                File.WriteAllText(Path.Combine(stage, "session-report.txt"), Report(ended), enc);
                lock (_rows) File.WriteAllLines(Path.Combine(stage, "timeline.csv"), _rows, enc);
                File.WriteAllText(Path.Combine(stage, "events.txt"), Events(Started, ended), enc);
                if (!string.IsNullOrWhiteSpace(notes))
                    File.WriteAllText(Path.Combine(stage, "notes.txt"), DiagTools.Redact(notes), enc);
                if (File.Exists(zip)) File.Delete(zip);
                ZipFile.CreateFromDirectory(stage, zip);
            }
            finally { try { Directory.Delete(stage, true); } catch { } }
            return zip;
        }

        string Report(DateTime ended)
        {
            var sb = new StringBuilder();
            sb.AppendLine("PC Center diagnostic session");
            sb.AppendLine("Started: " + Started.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("Ended:   " + ended.ToString("yyyy-MM-dd HH:mm:ss") + "  (" + (ended - Started).ToString(@"hh\:mm\:ss") + ")");
            sb.AppendLine("PC Center: " + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
            sb.AppendLine("OS: " + RuntimeInformation.OSDescription + " (" + RuntimeInformation.OSArchitecture + ")");
            sb.AppendLine("Uptime: " + TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"d\.hh\:mm"));
            lock (_rows)
                if (_cpu.Count > 0)
                {
                    sb.AppendLine("CPU: avg " + _cpu.Average().ToString("0") + "%, peak " + _cpu.Max().ToString("0") + "%  (" + _cpu.Count + " samples, every 5 s)");
                    sb.AppendLine("RAM: avg " + _ram.Average().ToString("0") + "%, peak " + _ram.Max().ToString("0") + "%");
                }
            sb.AppendLine();
            sb.AppendLine("Not collected on purpose: passwords, memory dumps, LSASS, Security log, command lines, file contents.");
            sb.AppendLine();
            sb.AppendLine("=== System summary (last 14 days) ===");
            sb.AppendLine(DiagTools.Redact(EventSummary.Build(14, true)));
            return sb.ToString();
        }

        static string Events(DateTime from, DateTime to)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Warnings and errors between " + from.ToString("HH:mm:ss") + " and " + to.ToString("HH:mm:ss"));
            string a = from.AddSeconds(-30).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.000Z");
            string b = to.AddSeconds(30).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.000Z");
            string q = "*[System[(Level=1 or Level=2 or Level=3) and TimeCreated[@SystemTime>='" + a + "' and @SystemTime<='" + b + "']]]";
            foreach (var log in new[] { "System", "Application" })
            {
                sb.AppendLine();
                sb.AppendLine("=== " + log + " ===");
                int n = 0;
                try
                {
                    using (var rd = new EventLogReader(new EventLogQuery(log, PathType.LogName, q)))
                    {
                        EventRecord ev;
                        while ((ev = rd.ReadEvent()) != null && n < 150)
                            using (ev)
                            {
                                n++;
                                string msg = DiagTools.Redact(Regex.Replace((ev.FormatDescription() ?? "").Replace("\r", " ").Replace("\n", " "), "\\s+", " ").Trim());
                                if (msg.Length > 400) msg = msg.Substring(0, 400) + "...";
                                sb.AppendLine((ev.TimeCreated.HasValue ? ev.TimeCreated.Value.ToString("HH:mm:ss") : "") + "  id " + ev.Id + "  " + ev.ProviderName + "  " + ev.LevelDisplayName + "  " + msg);
                            }
                    }
                }
                catch (Exception ex) { sb.AppendLine("Could not read " + log + " log: " + ex.Message); }
                if (n == 0) sb.AppendLine("(no warnings or errors in this period)");
            }
            return sb.ToString();
        }
    }
}
