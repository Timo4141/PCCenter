using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PCCenter
{
    /// <summary>
    /// Read-only summary of the last N days of Windows events. Reads only the System and Application logs
    /// (never Security), no memory dumps, and keeps only short, trimmed message text.
    /// </summary>
    public static class EventSummary
    {
        static string Short(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = Regex.Replace(s.Replace("\r", " ").Replace("\n", " "), "\\s+", " ").Trim();
            return s.Length > n ? s.Substring(0, n) + "..." : s;
        }

        static string Query(int days) { return "*[System[TimeCreated[timediff(@SystemTime) <= " + (long)days * 86400000L + "]]]"; }

        public static string Build(int days, bool en = false)
        {
            var sb = new StringBuilder();
            int sysCrit = 0, sysErr = 0, sysWarn = 0, appErr = 0;
            var providers = new Dictionary<string, int>();
            var bsod = new List<string>(); var whea = new List<string>(); var kp41 = new List<string>();
            try
            {
                using (var rd = new EventLogReader(new EventLogQuery("System", PathType.LogName, Query(days))))
                {
                    EventRecord ev; int seen = 0;
                    while ((ev = rd.ReadEvent()) != null && seen++ < 50000)
                        using (ev)
                        {
                            int lvl = ev.Level ?? 4;
                            if (lvl == 1) sysCrit++; else if (lvl == 2) sysErr++; else if (lvl == 3) sysWarn++;
                            string prov = ev.ProviderName ?? "";
                            if (lvl <= 2) { int c; providers.TryGetValue(prov, out c); providers[prov] = c + 1; }
                            string when = ev.TimeCreated.HasValue ? ev.TimeCreated.Value.ToString("yyyy-MM-dd HH:mm") : "";
                            if (ev.Id == 1001 && prov.Contains("WER-SystemErrorReporting"))
                            {
                                var m = Regex.Match(ev.FormatDescription() ?? "", "0x[0-9a-fA-F]{8}");
                                bsod.Add(when + "  code " + (m.Success ? m.Value : "unknown"));
                            }
                            else if (prov.Contains("WHEA"))
                                whea.Add(when + "  " + Short(ev.FormatDescription(), 140));
                            else if (ev.Id == 41 && prov.Contains("Kernel-Power"))
                                kp41.Add(when);
                        }
                }
            }
            catch (Exception ex) { sb.AppendLine("Reading the System log failed: " + ex.Message); }

            var crashes = new Dictionary<string, int>();
            try
            {
                using (var rd = new EventLogReader(new EventLogQuery("Application", PathType.LogName, Query(days))))
                {
                    EventRecord ev; int seen = 0;
                    while ((ev = rd.ReadEvent()) != null && seen++ < 50000)
                        using (ev)
                        {
                            if ((ev.Level ?? 4) <= 2) appErr++;
                            if (ev.Id == 1000 && (ev.ProviderName ?? "") == "Application Error" && ev.Properties.Count > 0)
                            {
                                string app = Short(ev.Properties[0].Value as string, 60);
                                int c; crashes.TryGetValue(app, out c); crashes[app] = c + 1;
                            }
                        }
                }
            }
            catch (Exception ex) { sb.AppendLine("Reading the Application log failed: " + ex.Message); }

            if (en)
            {
                sb.AppendLine("Summary of the last " + days + " days");
                sb.AppendLine("System log: " + sysCrit + " critical, " + sysErr + " errors, " + sysWarn + " warnings");
                sb.AppendLine("Application errors: " + appErr);
                sb.AppendLine();
                sb.AppendLine("Blue screens (BSOD): " + (bsod.Count == 0 ? "none" : bsod.Count.ToString()));
                foreach (var b in bsod.Take(5)) sb.AppendLine("   " + b);
                sb.AppendLine("Unexpected shutdowns (Kernel-Power 41): " + (kp41.Count == 0 ? "none" : kp41.Count.ToString()));
                foreach (var k in kp41.Take(5)) sb.AppendLine("   " + k);
                sb.AppendLine("Hardware errors (WHEA): " + (whea.Count == 0 ? "none" : whea.Count.ToString()));
                foreach (var w in whea.Take(5)) sb.AppendLine("   " + w);
                if (crashes.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("Crashed programs:");
                    foreach (var c in crashes.OrderByDescending(x => x.Value).Take(8)) sb.AppendLine("   " + c.Key + " x" + c.Value);
                }
                if (providers.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("Top error sources in the System log:");
                    foreach (var p in providers.OrderByDescending(x => x.Value).Take(5)) sb.AppendLine("   " + p.Key + " x" + p.Value);
                }
                return sb.ToString().TrimEnd();
            }

            sb.AppendLine("Summary of the last " + days + " days");
            sb.AppendLine("System log: " + sysCrit + " critical, " + sysErr + " errors, " + sysWarn + " warnings");
            sb.AppendLine("Application errors: " + appErr);
            sb.AppendLine();
            sb.AppendLine("Blue screens (BSOD): " + (bsod.Count == 0 ? "none" : "" + bsod.Count));
            foreach (var b in bsod.Take(5)) sb.AppendLine("   " + b);
            sb.AppendLine("Unexpected shutdowns (Kernel-Power 41): " + (kp41.Count == 0 ? "none" : "" + kp41.Count));
            foreach (var k in kp41.Take(5)) sb.AppendLine("   " + k);
            sb.AppendLine("Hardware errors (WHEA): " + (whea.Count == 0 ? "none" : "" + whea.Count));
            foreach (var w in whea.Take(5)) sb.AppendLine("   " + w);
            if (crashes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Crashed programs:");
                foreach (var c in crashes.OrderByDescending(x => x.Value).Take(8)) sb.AppendLine("   " + c.Key + " x" + c.Value);
            }
            if (providers.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Most common error sources in the System log:");
                foreach (var p in providers.OrderByDescending(x => x.Value).Take(5)) sb.AppendLine("   " + p.Key + " x" + p.Value);
            }
            return sb.ToString().TrimEnd();
        }
    }
}