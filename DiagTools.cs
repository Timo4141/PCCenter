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

namespace PCCenter
{
    /// <summary>
    /// Builds a small, human-readable diagnostic ZIP for one program. Collects only: program file info, whether it
    /// runs now (name/memory only), and System/Application events that mention it. It never reads the Security log,
    /// memory dumps, LSASS, process command lines or any file contents, and redacts secret-like text.
    /// </summary>
    public static class DiagTools
    {
        static readonly Regex Secret = new Regex(@"(?i)\b(pass(word|wd)?|pwd|secret|token|api[_-]?key|apikey|authorization|bearer|credential)s?\b\s*[:=]?\s*\S+", RegexOptions.Compiled);
        static readonly Regex LongBlob = new Regex(@"\b(?=[A-Za-z0-9+/_\-]*\d)(?=[A-Za-z0-9+/_\-]*[A-Za-z])[A-Za-z0-9+/_\-]{32,}={0,2}\b", RegexOptions.Compiled);
        static readonly Regex UserPath = new Regex(@"(?i)([A-Z]:\\Users\\)[^\\]+", RegexOptions.Compiled);

        public static string Redact(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = UserPath.Replace(s, "$1<USER>");
            s = Secret.Replace(s, "[REDACTED]");
            s = LongBlob.Replace(s, "[REDACTED]");
            return s;
        }

        static string Q(int days) { return "(EventID=1000 or EventID=1001 or EventID=1002 or EventID=1026) and TimeCreated[timediff(@SystemTime) <= " + (long)days * 86400000L + "]"; }

        /// <summary>Programs with Application Error / Hang events in the last N days (name, count).</summary>
        public static List<KeyValuePair<string, int>> CrashedApps(int days)
        {
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var rd = new EventLogReader(new EventLogQuery("Application", PathType.LogName, "*[System[(EventID=1000 or EventID=1002) and TimeCreated[timediff(@SystemTime) <= " + (long)days * 86400000L + "]]]")))
                {
                    EventRecord ev; int n = 0;
                    while ((ev = rd.ReadEvent()) != null && n++ < 5000)
                        using (ev)
                            if ((ev.ProviderName == "Application Error" || ev.ProviderName == "Application Hang") && ev.Properties.Count > 0 && ev.Properties[0].Value is string app && app.Length > 0 && app.Length < 100)
                            { int c; d.TryGetValue(app, out c); d[app] = c + 1; }
                }
            }
            catch { }
            return d.OrderByDescending(x => x.Value).ToList();
        }

        /// <summary>Creates the ZIP and returns its path. Throws on failure.</summary>
        public static string Build(string appName, string exePath, int days)
        {
            string baseName = Path.GetFileNameWithoutExtension(appName);
            string safe = Regex.Replace(baseName, @"[^A-Za-z0-9._-]", "_");
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter", "diagnostics");
            Directory.CreateDirectory(root);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string stage = Path.Combine(root, "stage-" + stamp);
            Directory.CreateDirectory(stage);
            string zip = Path.Combine(root, "PCCenter-diag-" + safe + "-" + stamp + ".zip");
            try
            {
                File.WriteAllText(Path.Combine(stage, "report.txt"), Report(appName, exePath), new UTF8Encoding(true));
                File.WriteAllText(Path.Combine(stage, "events.txt"), Events(appName, days), new UTF8Encoding(true));
                ZipFile.CreateFromDirectory(stage, zip);
            }
            finally { try { Directory.Delete(stage, true); } catch { } }
            return zip;
        }

        static string Report(string appName, string exePath)
        {
            var sb = new StringBuilder();
            sb.AppendLine("PC Center diagnostic report");
            sb.AppendLine("Created: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            sb.AppendLine("PC Center: " + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
            sb.AppendLine("OS: " + RuntimeInformation.OSDescription + " (" + RuntimeInformation.OSArchitecture + ")");
            sb.AppendLine("Uptime: " + TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"d\.hh\:mm"));
            sb.AppendLine();
            sb.AppendLine("Program: " + appName);
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(exePath);
                    sb.AppendLine("Path: " + Redact(exePath));
                    sb.AppendLine("Product: " + vi.ProductName + "  Version: " + vi.FileVersion + "  Company: " + vi.CompanyName);
                    var fi = new FileInfo(exePath);
                    sb.AppendLine("Size: " + (fi.Length / 1024) + " KB  Modified: " + fi.LastWriteTime.ToString("yyyy-MM-dd"));
                }
                catch { }
            }
            try
            {
                string pn = Path.GetFileNameWithoutExtension(appName);
                var procs = Process.GetProcessesByName(pn);
                sb.AppendLine("Running now: " + (procs.Length == 0 ? "no" : procs.Length + " process(es)"));
                foreach (var p in procs.Take(5))
                    try { sb.AppendLine("  memory " + (p.WorkingSet64 / 1048576) + " MB, responding: " + p.Responding); } catch { }
            }
            catch { }
            sb.AppendLine();
            sb.AppendLine("Not collected on purpose: passwords, memory dumps, LSASS, Security log, command lines, file contents.");
            return sb.ToString();
        }

        static string Events(string appName, int days)
        {
            var sb = new StringBuilder();
            string key = Path.GetFileNameWithoutExtension(appName);
            int found = 0;
            try
            {
                using (var rd = new EventLogReader(new EventLogQuery("Application", PathType.LogName, "*[System[" + Q(days) + "]]")))
                {
                    EventRecord ev; int scanned = 0;
                    while ((ev = rd.ReadEvent()) != null && scanned++ < 5000 && found < 30)
                        using (ev)
                        {
                            string msg = ev.FormatDescription() ?? "";
                            if (msg.IndexOf(key, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            found++;
                            sb.AppendLine("--- " + (ev.TimeCreated.HasValue ? ev.TimeCreated.Value.ToString("yyyy-MM-dd HH:mm:ss") : "") + "  id " + ev.Id + "  " + ev.ProviderName + "  " + ev.LevelDisplayName);
                            string m = Redact(Regex.Replace(msg.Replace("\r", ""), @"\n{2,}", "\n"));
                            sb.AppendLine(m.Length > 1500 ? m.Substring(0, 1500) + "..." : m);
                        }
                }
            }
            catch (Exception ex) { sb.AppendLine("Could not read Application log: " + ex.Message); }
            if (found == 0) sb.AppendLine("No Application events mention this program in the last " + days + " days.");
            sb.AppendLine();
            sb.AppendLine("=== System summary ===");
            sb.AppendLine(Redact(EventSummary.Build(days, true)));
            return sb.ToString();
        }
    }
}
