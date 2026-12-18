using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace PCCenter
{
    public class UpdItem
    {
        public string Id { get; set; } = "";
        public string Uid { get; set; } = "";            // Windows Update identity (GUID), empty for apps
        public string Title { get; set; } = "";
        public string Kind { get; set; } = "win";        // win | driver | app
        public int Importance { get; set; } = 2;         // 0 important, 1 recommended, 2 optional
        public string Explain { get; set; } = "";
        public string Current { get; set; } = "";
        public string Available { get; set; } = "";
        public bool Reboot { get; set; }
        public string Kb { get; set; } = "";
        public long SizeMB { get; set; }
        public bool Store { get; set; }                  // Microsoft Store app: updated by the Store, not reliably by winget
    }

    public class UpdResult
    {
        public DateTime When { get; set; }
        public List<UpdItem> Items { get; set; } = new List<UpdItem>();
        public string WinError { get; set; } = "";
        public string AppError { get; set; } = "";
    }

    public class UpdSettings
    {
        public bool ScanOn { get; set; } = true;
        public string ScanTime { get; set; } = "12:00";
        public DateTime LastScanDay { get; set; } = DateTime.MinValue;
        public bool RestartPromptOn { get; set; } = true;
        public int RestartDays { get; set; } = 0;            // 0 = automatic by computer type
        public DateTime SnoozeUntil { get; set; } = DateTime.MinValue;
        public bool RestorePointFirst { get; set; } = true;
        public bool OfferRollback { get; set; } = true;
        public DateTime SchedAt { get; set; } = DateTime.MinValue;
        public List<string> SchedKeys { get; set; } = new List<string>();
        public HashSet<string> Hidden { get; set; } = new HashSet<string>();
        public DateTime RestartAt { get; set; } = DateTime.MinValue;       // restart scheduled from the app (kept so the app knows about it)
        public DateTime RestartSetOn { get; set; } = DateTime.MinValue;
        // rows PC Center could not finish: how many times, why, and "do not offer again until" (30 days after the second failure)
        public Dictionary<string, int> FailCount { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, string> FailNote { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, DateTime> Quiet { get; set; } = new Dictionary<string, DateTime>();
        // Morning Brief: one daily summary of the tabs the user added
        public bool BriefOn { get; set; } = true;
        public string BriefTime { get; set; } = "07:30";
        public List<string> BriefItems { get; set; } = new List<string>();
        public DateTime BriefLastDay { get; set; } = DateTime.MinValue;
    }

    public class InstItem { public string Key { get; set; } = ""; public string Title { get; set; } = ""; public string Kind { get; set; } = ""; public string Kb { get; set; } = ""; public int Code { get; set; } public bool Ok { get; set; } public string Note { get; set; } = ""; }

    /// <summary>One install run done by PC Center, kept for verification and for the one-week rollback list.</summary>
    public class InstRec
    {
        public DateTime When { get; set; }
        public List<InstItem> Items { get; set; } = new List<InstItem>();
        public bool Reboot { get; set; }
        public int Verified { get; set; } = -1;          // -1 not yet, 0 ok, 1 warning, 2 problem
        public string VerifyNote { get; set; } = "";
        public bool RpMade { get; set; }
    }

    public class WinHist { public string Title, Kb, Uid; public DateTime When; public bool Ok; }

    public static class InstallStore
    {
        static string F => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter", App.Preview ? "installs-preview.json" : "installs.json");
        public static List<InstRec> Load()
        {
            try { if (File.Exists(F)) return (JsonSerializer.Deserialize<List<InstRec>>(File.ReadAllText(F)) ?? new List<InstRec>()).Where(r => r.When > DateTime.Now.AddDays(-30)).ToList(); } catch { }
            return new List<InstRec>();
        }
        public static void Save(List<InstRec> l) { try { Directory.CreateDirectory(Path.GetDirectoryName(F)); File.WriteAllText(F, JsonSerializer.Serialize(l.OrderByDescending(r => r.When).Take(20).ToList())); } catch { } }
    }

    public static class UpdateStore
    {
        static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter");
        static string SetFile => Path.Combine(Dir, App.Preview ? "updates-preview.json" : "updates.json");
        static string CacheFile => Path.Combine(Dir, App.Preview ? "updates-cache-preview.json" : "updates-cache.json");

        public static UpdSettings LoadSettings()
        {
            try
            {
                if (File.Exists(SetFile))
                {
                    var s = JsonSerializer.Deserialize<UpdSettings>(File.ReadAllText(SetFile)) ?? new UpdSettings();
                    s.Hidden.RemoveWhere(k => k.IndexOf(' ') >= 0);   // junk keys left by an old parsing bug (winget footer text)
                    return s;
                }
            }
            catch { }
            return new UpdSettings();
        }
        public static void SaveSettings(UpdSettings s) { try { Directory.CreateDirectory(Dir); File.WriteAllText(SetFile, JsonSerializer.Serialize(s)); } catch { } }
        public static UpdResult LoadCache()
        {
            try { if (File.Exists(CacheFile)) { string t = File.ReadAllText(CacheFile); if (System.Text.RegularExpressions.Regex.IsMatch(t, "[֐-׿]")) return null; var c = JsonSerializer.Deserialize<UpdResult>(t); c?.Items.RemoveAll(i => i.Kind == "app" && (i.Id ?? "").IndexOf(' ') >= 0); return c; } } catch { }
            return null;
        }
        public static void SaveCache(UpdResult r) { try { Directory.CreateDirectory(Dir); File.WriteAllText(CacheFile, JsonSerializer.Serialize(r)); } catch { } }
    }

    /// <summary>Read-only scan: Windows Update (WUA search) and software updates (winget). Nothing is installed here.</summary>
    public static class UpdateScan
    {
        public static UpdResult Run(Action<int, int, string> progress = null)
        {
            var r = new UpdResult { When = DateTime.Now };
            progress?.Invoke(0, 45, "Checking Windows Update");
            try { r.Items.AddRange(ScanWindows()); } catch (Exception ex) { r.WinError = WinErr(ex); }
            progress?.Invoke(45, 75, "Checking app updates");
            try { string err; var apps = ScanWinget(out err); progress?.Invoke(75, 95, "Looking for old leftover versions"); if (err == null) MarkLeftovers(apps); r.Items.AddRange(apps); r.AppError = err ?? ""; } catch (Exception ex) { r.AppError = ex.Message; }
            progress?.Invoke(95, 99, "Sorting results");
            r.Items = r.Items.OrderBy(i => i.Importance).ThenBy(i => i.Kind == "app" ? 1 : 0).ThenBy(i => i.Title).ToList();
            return r;
        }

        static string WinErr(Exception ex)
        {
            var c = ex as COMException ?? ex.InnerException as COMException;
            if (c != null && (uint)c.ErrorCode == 0x80240437) return "The Windows Update service is off or blocked.";
            if (c != null && (uint)c.ErrorCode == 0x80072EE7) return "No connection to Microsoft update servers.";
            return "Could not check for Windows updates: " + ex.Message;
        }

        // ---------- Windows Update ----------
        static IEnumerable<UpdItem> ScanWindows()
        {
            var list = new List<UpdItem>();
            var t = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (t == null) throw new Exception("Windows Update component is not available");
            dynamic session = Activator.CreateInstance(t);
            dynamic searcher = session.CreateUpdateSearcher();
            dynamic res = searcher.Search("IsInstalled=0 and IsHidden=0");
            foreach (dynamic u in res.Updates)
            {
                try
                {
                    string title = (string)u.Title;
                    var cats = new List<string>();
                    try { foreach (dynamic c in u.Categories) cats.Add((string)c.Name); } catch { }
                    if (cats.Any(c => c.IndexOf("Definition", StringComparison.OrdinalIgnoreCase) >= 0)) continue; // Defender definitions update by themselves
                    string sev = ""; try { sev = (string)u.MsrcSeverity ?? ""; } catch { }
                    string kb = ""; try { foreach (dynamic k in u.KBArticleIDs) { kb = "KB" + (string)k; break; } } catch { }
                    bool reboot = false; try { reboot = (int)u.InstallationBehavior.RebootBehavior != 0; } catch { }
                    long mb = 0; try { mb = (long)(Convert.ToDecimal(u.MaxDownloadSize) / 1048576m); } catch { }
                    string desc = ""; try { desc = (string)u.Description ?? ""; } catch { }

                    bool driver = cats.Any(c => c.Equals("Drivers", StringComparison.OrdinalIgnoreCase));
                    bool security = cats.Any(c => c.IndexOf("Security", StringComparison.OrdinalIgnoreCase) >= 0 || c.IndexOf("Critical", StringComparison.OrdinalIgnoreCase) >= 0)
                                    || sev == "Critical" || sev == "Important" || title.IndexOf("Security", StringComparison.OrdinalIgnoreCase) >= 0 || title.IndexOf("Cumulative", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool feature = title.IndexOf("Feature update", StringComparison.OrdinalIgnoreCase) >= 0 || cats.Any(c => c.Equals("Upgrades", StringComparison.OrdinalIgnoreCase));

                    list.Add(new UpdItem
                    {
                        Id = kb != "" ? kb : title,
                        Uid = ((string)u.Identity.UpdateID).ToLowerInvariant(),
                        Title = title,
                        Kind = driver ? "driver" : "win",
                        Importance = driver ? 2 : security ? 0 : 1,
                        Explain = ExplainWindows(title, cats, sev, driver, feature, reboot, mb),
                        Kb = kb,
                        Reboot = reboot,
                        SizeMB = mb
                    });
                }
                catch { }
            }
            return list;
        }

        static bool Has(string s, string w) { return s.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0; }

        static string ExplainWindows(string title, List<string> cats, string sev, bool driver, bool feature, bool reboot, long mb)
        {
            string e;
            if (driver)
                e = "Driver update (the software that talks to a hardware component). Usually fixes a bug or improves compatibility. If everything works fine you can skip it; install only if you have a problem with this component.";
            else if (feature)
                e = "Major Windows version update: new features and many improvements. Installation is long and requires a restart; best done when you have free time and after a restore point.";
            else if (Has(title, "Cumulative"))
                e = "Monthly cumulative update: collects all Windows fixes. Closes security holes and fixes stability and performance bugs. The most important update to keep current.";
            else if (Has(title, ".NET"))
                e = "Update to .NET, a component many apps rely on. Fixes security and stability and changes nothing in daily use.";
            else if (Has(title, "Malicious Software Removal"))
                e = "Microsoft Malicious Software Removal Tool: scans monthly and removes common threats. Small and safe.";
            else if (Has(title, "Edge"))
                e = "Edge browser update: security fixes and speed improvements.";
            else if (Has(title, "Defender") || Has(title, "Platform"))
                e = "Microsoft Defender (Windows antivirus) update: improves threat detection and stability.";
            else if (Has(title, "Office"))
                e = "Office update: security and stability fixes for the Office apps.";
            else if (cats.Any(c => Has(c, "Security")) || sev == "Critical" || sev == "Important")
                e = "Security update: closes a hole that could be exploited to harm the PC. Install soon.";
            else
                e = "Windows update: bug fixes and stability improvements. Install when convenient.";
            if (sev == "Critical") e += " Severity: critical.";
            else if (sev == "Important") e += " Severity: important.";
            if (reboot) e += " Requires a restart.";
            if (mb > 0) e += " Size: " + (mb >= 1024 ? (mb / 1024.0).ToString("0.0") + " GB" : mb + " MB") + ".";
            return e;
        }

        // ---------- history (WUA, readable without admin) ----------
        public static List<WinHist> History(int days)
        {
            var list = new List<WinHist>();
            var t = Type.GetTypeFromProgID("Microsoft.Update.Session"); if (t == null) return list;
            dynamic s = Activator.CreateInstance(t); dynamic se = s.CreateUpdateSearcher();
            int total = (int)se.GetTotalHistoryCount(); if (total == 0) return list;
            dynamic h = se.QueryHistory(0, Math.Min(total, 300));
            var cutoff = DateTime.Now.AddDays(-days);
            var uninst = new Dictionary<string, DateTime>();
            var rows = new List<WinHist>();
            foreach (dynamic e in h)
            {
                try
                {
                    string title = (string)e.Title; if (string.IsNullOrEmpty(title)) continue;
                    DateTime d = ((DateTime)e.Date).ToLocalTime(); if (d < cutoff) continue;
                    if (Has(title, "Definition Update") || Has(title, "Security Intelligence")) continue;
                    int op = (int)e.Operation, rc = (int)e.ResultCode;
                    var m = System.Text.RegularExpressions.Regex.Match(title, @"\(KB(\d{6,8})\)");
                    string kb = m.Success ? m.Groups[1].Value : "";
                    string uid = ""; try { uid = ((string)e.UpdateIdentity.UpdateID).ToLowerInvariant(); } catch { }
                    if (op == 2) { if (kb != "" && rc == 2 && (!uninst.ContainsKey(kb) || uninst[kb] < d)) uninst[kb] = d; continue; }
                    if (op != 1) continue;
                    rows.Add(new WinHist { Title = title, Kb = kb, Uid = uid, When = d, Ok = rc == 2 || rc == 3 });
                }
                catch { }
            }
            foreach (var r in rows.OrderByDescending(x => x.When))
            {
                if (r.Kb != "" && uninst.TryGetValue(r.Kb, out var ud) && ud > r.When) continue;      // already removed
                if (list.Any(x => (r.Uid != "" && x.Uid == r.Uid) || (r.Kb != "" && x.Kb == r.Kb))) continue;
                list.Add(r);
            }
            return list;
        }

        public class VerifyResult { public int Level; public List<string> Lines = new List<string>(); public List<string> BadKbs = new List<string>(); }

        /// <summary>Health check after an install: install results, updates reverted at restart, and crashes (BugCheck / unexpected shutdown) since the install.</summary>
        public static VerifyResult Verify(InstRec rec)
        {
            var v = new VerifyResult();
            foreach (var it in rec.Items.Where(i => !i.Ok)) { v.Level = Math.Max(v.Level, 1); v.Lines.Add("Not installed: " + it.Title + (it.Note != "" ? " (" + it.Note + ")" : "")); }
            var good = rec.Items.Where(i => i.Ok && i.Kind != "app").ToList();
            try
            {
                var hist = History(31);
                foreach (var it in good)
                    if (hist.Any(h => !h.Ok && h.When > rec.When && ((it.Key != "" && h.Uid == it.Key) || (it.Kb != "" && h.Kb == it.Kb))))
                    { v.Level = Math.Max(v.Level, 1); v.Lines.Add("Windows rolled back the update during restart: " + it.Title); }
            }
            catch { }
            int crashes = 0; try { crashes = CountCrash(rec.When); } catch { }
            if (crashes > 0)
            {
                v.Level = 2;
                v.Lines.Add("" + crashes + " crashes or unexpected shutdowns recorded since the installation.");
                foreach (var it in good) if (it.Kb != "") v.BadKbs.Add(it.Kb);
            }
            if (v.Lines.Count == 0) v.Lines.Add("The updates were installed and no problem was found: no crashes and no rolled-back update.");
            return v;
        }

        static int CountCrash(DateTime since)
        {
            string ts = since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.000Z");
            var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName,
                "*[System[(EventID=41 or EventID=1001) and TimeCreated[@SystemTime>='" + ts + "']]]");
            int n = 0;
            using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
            {
                System.Diagnostics.Eventing.Reader.EventRecord e;
                while ((e = r.ReadEvent()) != null)
                    using (e)
                        if ((e.Id == 41 && e.ProviderName == "Microsoft-Windows-Kernel-Power") || (e.Id == 1001 && e.ProviderName == "Microsoft-Windows-WER-SystemErrorReporting")) n++;
            }
            return n;
        }

        /// <summary>Plain-language reason for a failed winget upgrade.</summary>
        public static string FriendlyWinget(uint rc, string tail)
        {
            if (rc == 0x8A15008E) return "winget cannot update this app over the existing one because the new version uses a different installer type. Uninstall it and install the new one manually (back up its settings first)";
            if (rc == 0x8A150010 || rc == 0x8A15010D) return "winget found no match for this update";
            if ((tail ?? "").IndexOf("80073d28", StringComparison.OrdinalIgnoreCase) >= 0) return "Windows says this package needs administrator privileges to install (it is a Microsoft Store package). Update it from the Microsoft Store: Library, then 'Get updates'";
            if (rc == 0x8A150052 || rc == 0x8A150003) return "the app's installer failed, usually because the app is running or Windows blocked it. Close the app and try again, or update it from inside the app";
            return "Code 0x" + rc.ToString("X8") + (string.IsNullOrEmpty(tail) ? "" : ": " + tail);
        }

        /// <summary>Specific manual steps for apps where winget updates are known to fail. Empty when there is nothing special to say.</summary>
        public static string ManualHint(string key)
        {
            string id = key.StartsWith("app:") ? key.Substring(4) : key;
            if (id.StartsWith("Git.Git", StringComparison.OrdinalIgnoreCase))
                return "Git: open a terminal and run  git update-git-for-windows  (Git updates itself; close other Git windows and editors first). Windows blocks the installer while Git programs are running.";
            if (id.IndexOf("PlatformTools", StringComparison.OrdinalIgnoreCase) >= 0)
                return "Android Platform-Tools: run  adb kill-server  first (adb keeps the files in use), then try again, or download the latest zip from developer.android.com/tools/releases/platform-tools and unzip it over the old folder.";
            if (id.StartsWith("Microsoft.Edge", StringComparison.OrdinalIgnoreCase))
                return "Microsoft Edge: winget cannot update it (installer type differs). Edge updates itself: open Edge, then Settings, About Microsoft Edge (edge://settings/help), and restart it when asked.";
            if (id.StartsWith("OpenAI.ChatGPT", StringComparison.OrdinalIgnoreCase))
                return "ChatGPT: open the Microsoft Store, then Library, then 'Get updates' (winget cannot install this package without administrator rights).";
            if (id.StartsWith("Logitech.GHUB", StringComparison.OrdinalIgnoreCase))
                return "Logitech G HUB: open G HUB and update from inside it (Settings, then Check for updates), or quit G HUB from the tray first and try again.";
            if (id.StartsWith("Cryptomator", StringComparison.OrdinalIgnoreCase))
                return "Cryptomator: lock and close your vaults and quit Cryptomator first, then try again, or use its own update notice.";
            return "";
        }

        /// <summary>Windows 11 "Administrator protection" (TypeOfAdminApproval = 2): some installers refuse to run elevated under it.</summary>
        public static bool AdminProtection()
        {
            try { using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Lsa")) return (k?.GetValue("TypeOfAdminApproval") as int?) == 2; } catch { return false; }
        }

        /// <summary>Process names that must be closed for the upgrade to replace the app's files (they restart on their own or on next use).</summary>
        public static string[] StopWhileUpgrading(string id)
        {
            if (id.Equals("Google.PlatformTools", StringComparison.OrdinalIgnoreCase)) return new[] { "adb" };
            return new string[0];
        }

        /// <summary>Apps that update themselves in the background; winget lists their new version before they have installed it and cannot upgrade them.</summary>
        public static bool SelfUpdating(string id)
        {
            return id.Equals("Microsoft.Edge", StringComparison.OrdinalIgnoreCase) || id.Equals("Microsoft.EdgeWebView2Runtime", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Runs winget upgrade for one package as the normal user. The installer asks for elevation itself only if it needs it.</summary>
        public static (uint code, string tail) UpgradeApp(string id)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9._+-]{0,127}$")) return (1, "Invalid app ID");
            var psi = new ProcessStartInfo("winget", "upgrade --id " + id + " --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
            // some apps keep background processes alive that lock their own files; keep those closed while winget replaces them
            var stopNames = StopWhileUpgrading(id);
            var cts = new System.Threading.CancellationTokenSource();
            if (stopNames.Length > 0)
                System.Threading.Tasks.Task.Run(() =>
                {
                    while (!cts.IsCancellationRequested)
                    {
                        foreach (var n in stopNames) foreach (var pr in Process.GetProcessesByName(n)) { try { pr.Kill(); } catch { } finally { pr.Dispose(); } }
                        try { System.Threading.Thread.Sleep(150); } catch { }
                    }
                });
            using (var p = Process.Start(psi))
            {
                var o = p.StandardOutput.ReadToEndAsync();
                bool fin = p.WaitForExit(1800000);
                cts.Cancel();
                if (!fin) { try { p.Kill(); } catch { } return (1, "Installation did not finish in time"); }
                var last = o.Result.Replace("\r", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 3 && !l.All(ch => "-\\|/ █▒".Contains(ch))).LastOrDefault() ?? "";
                return ((uint)p.ExitCode, last.Length > 160 ? last.Substring(0, 160) : last);
            }
        }

        public static (uint code, string tail) UninstallApp(string id, string version)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9._+-]{0,127}$")) return (1, "Invalid app ID");
            if (!System.Text.RegularExpressions.Regex.IsMatch(version, "^[A-Za-z0-9][A-Za-z0-9._+-]{0,39}$")) return (1, "Invalid version");
            var psi = new ProcessStartInfo("winget", "uninstall --id " + id + " --version " + version + " --exact --silent --accept-source-agreements --disable-interactivity")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
            using (var p = Process.Start(psi))
            {
                var o = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(900000)) { try { p.Kill(); } catch { } return (1, "Removal did not finish in time"); }
                var last = o.Result.Replace("\r", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 3 && !l.All(ch => "-\\|/ █▒".Contains(ch))).LastOrDefault() ?? "";
                return ((uint)p.ExitCode, last.Length > 160 ? last.Substring(0, 160) : last);
            }
        }

        // ---------- winget ----------
        static readonly string[] Internet = { "chrome", "firefox", "edge", "brave", "opera", "zoom", "teams", "java", "adobe", "acrobat", "reader", "thunderbird", "tor", "7-zip", "winrar", "putty", "openssl", "node", "python", "git" };

        static List<UpdItem> ScanWinget(out string error)
        {
            error = null;
            var list = new List<UpdItem>();
            string outp;
            try
            {
                var psi = new ProcessStartInfo("winget", "upgrade --accept-source-agreements --disable-interactivity")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    var o = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(120000)) { try { p.Kill(); } catch { } error = "winget did not respond in time."; return list; }
                    outp = o.Result;
                }
            }
            catch { error = "winget is not installed on this PC (app update check is skipped)."; return list; }

            var lines = outp.Replace("\r\n", "\n").Split('\n').Select(l => l.Contains('\r') ? l.Substring(l.LastIndexOf('\r') + 1) : l).ToList();
            int h = lines.FindIndex(l => l.Contains("Id") && l.Contains("Version") && l.Contains("Available"));
            if (h < 0) return list;               // "No installed package found" etc. means nothing to update
            string head = lines[h];
            int cId = head.IndexOf("Id"), cVer = head.IndexOf("Version"), cAv = head.IndexOf("Available"), cSrc = head.IndexOf("Source");
            if (cId < 0 || cVer < 0 || cAv < 0) return list;
            for (int i = h + 2; i < lines.Count; i++)
            {
                var l = lines[i];
                if (string.IsNullOrWhiteSpace(l)) break;
                if (l.Length <= cAv || l.StartsWith("-")) continue;
                if (Regex(l, @"^\d+ (upgrades?|packages?) available")) break;
                if (Regex(l, @"^\d+ package\(s\)") || l.IndexOf("--include-unknown", StringComparison.OrdinalIgnoreCase) >= 0) break;   // winget footer, not an app
                string name = Sub(l, 0, cId), id = Sub(l, cId, cVer), cur = Sub(l, cVer, cAv), av = Sub(l, cAv, cSrc > 0 ? cSrc : l.Length);
                if (id == "" || av == "") continue;
                if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9._+-]{0,127}$")) continue;   // real winget IDs never contain spaces
                if (SelfUpdating(id)) continue;
                string src = cSrc > 0 ? Sub(l, cSrc, l.Length) : "";
                bool store = src.Equals("msstore", StringComparison.OrdinalIgnoreCase) || System.Text.RegularExpressions.Regex.IsMatch(id, "^(9[A-Z0-9]{11}|XP[A-Z0-9]{10})$");
                list.Add(new UpdItem
                {
                    Id = id, Title = name == "" ? id : name, Kind = "app", Current = cur, Available = av, Store = store,
                    Importance = Internet.Any(k => Has(name + " " + id, k)) ? 1 : 2,
                    Explain = store ? "Microsoft Store app: the Store updates it. Open the Store, then Library, then 'Get updates'. Version goes from " + cur + " to " + av + "."
                                    : ExplainApp(name == "" ? id : name, id, cur, av)
                });
            }
            return list;
        }


        /// <summary>An upgrade that never finishes because the new version was installed next to the old one (e.g. Python Launcher).
        /// If the same winget ID is installed in a version that is already as new as the offered one, the old copy becomes a cleanup suggestion.</summary>
        static void MarkLeftovers(List<UpdItem> list)
        {
            try
            {
                var psi = new ProcessStartInfo("winget", "list --accept-source-agreements --disable-interactivity")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
                string outp;
                using (var p = Process.Start(psi))
                {
                    var o = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(120000)) { try { p.Kill(); } catch { } return; }
                    outp = o.Result;
                }
                var lines = outp.Replace("\r\n", "\n").Split('\n').Select(l => l.Contains('\r') ? l.Substring(l.LastIndexOf('\r') + 1) : l).ToList();
                int h = lines.FindIndex(l => l.Contains("Id") && l.Contains("Version"));
                if (h < 0) return;
                string head = lines[h];
                int cId = head.IndexOf("Id"), cVer = head.IndexOf("Version");
                int cNext = new[] { head.IndexOf("Available"), head.IndexOf("Source") }.Where(x => x > cVer).DefaultIfEmpty(-1).Min();
                int cSrc = head.IndexOf("Source");
                var rows = new List<Tuple<string, string, string>>();   // name, id, version (winget source only)
                for (int i = h + 2; i < lines.Count; i++)
                {
                    var l = lines[i];
                    if (string.IsNullOrWhiteSpace(l) || l.Length <= cVer) continue;
                    string name = Sub(l, 0, cId), id = Sub(l, cId, cVer), v = Sub(l, cVer, cNext > 0 ? cNext : l.Length);
                    string src = cSrc > 0 ? Sub(l, cSrc, l.Length) : "";
                    if (id == "" || v == "" || !src.Equals("winget", StringComparison.OrdinalIgnoreCase)) continue;
                    rows.Add(Tuple.Create(name, id, v));
                }
                foreach (var g in rows.GroupBy(r => r.Item2, StringComparer.OrdinalIgnoreCase))
                {
                    var all = g.ToList();
                    if (all.Select(r => r.Item3).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2) continue;
                    if (System.Text.RegularExpressions.Regex.IsMatch(g.Key + " " + all[0].Item1, "Runtime|VCRedist|VCLibs|UI.Xaml|DotNet|.NET|Redistributable|Framework|Visual C|WebView|SDK|JDK|JRE|Java|Python.Python|NVIDIA|Driver|Microsoft.Edge|Windows", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;   // libraries and runtimes are installed side by side on purpose; apps may depend on the old ones
                    var top = all.OrderByDescending(r => r.Item3, Comparer<string>.Create(VerCmp)).First();
                    foreach (var old in all.Where(r => VerCmp(r.Item3, top.Item3) < 0))
                    {
                        list.RemoveAll(x => x.Kind == "app" && x.Id.Equals(g.Key, StringComparison.OrdinalIgnoreCase) && x.Current.Equals(old.Item3, StringComparison.OrdinalIgnoreCase));
                        list.Add(new UpdItem
                        {
                            Id = g.Key, Title = old.Item1 == "" ? g.Key : old.Item1, Kind = "leftover", Current = old.Item3, Available = top.Item3, Importance = 2,
                            Explain = "A newer version (" + top.Item3 + ") is already installed next to this one. The old copy is no longer needed and is safe to remove."
                        });
                    }
                }
            }
            catch { }
        }

        static int VerCmp(string a, string b)
        {
            Func<string, int[]> parse = s => System.Text.RegularExpressions.Regex.Matches(s ?? "", @"\d+").Cast<System.Text.RegularExpressions.Match>().Take(5).Select(m => int.TryParse(m.Value, out var n) ? n : 0).ToArray();
            var x = parse(a); var y = parse(b);
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int xi = i < x.Length ? x[i] : 0, yi = i < y.Length ? y[i] : 0;
                if (xi != yi) return xi.CompareTo(yi);
            }
            return 0;
        }
        static bool Regex(string s, string p) { return System.Text.RegularExpressions.Regex.IsMatch(s, p); }
        static string Sub(string l, int a, int b) { if (a >= l.Length) return ""; b = Math.Min(b, l.Length); return b > a ? l.Substring(a, b - a).Trim() : ""; }

        static string ExplainApp(string name, string id, string cur, string av)
        {
            string n = name + " " + id;
            string what;
            if (Has(n, "chrome") || Has(n, "firefox") || Has(n, "edge") || Has(n, "brave") || Has(n, "opera"))
                what = "Browser: the app most exposed to the internet, so its updates almost always include important security fixes.";
            else if (Has(n, "zoom") || Has(n, "teams") || Has(n, "discord") || Has(n, "telegram") || Has(n, "whatsapp"))
                what = "Communication app: fixes security issues and bugs in calls and messages.";
            else if (Has(n, "java") || Has(n, "python") || Has(n, "node") || Has(n, "git") || Has(n, "runtime"))
                what = "A component other apps rely on: the update fixes security and stability.";
            else if (Has(n, "adobe") || Has(n, "acrobat") || Has(n, "reader"))
                what = "Document app: even PDF files can exploit vulnerabilities, so it is worth updating.";
            else if (Has(n, "vlc") || Has(n, "spotify") || Has(n, "steam") || Has(n, "notepad") || Has(n, "7-zip") || Has(n, "winrar"))
                what = "Everyday app: usually small bug fixes and sometimes better performance.";
            else
                what = "New version of the app: usually security fixes, bug fixes and sometimes new features.";
            return what + " Version goes from " + cur + " to " + av + ". Usually updates without a restart.";
        }
    }

    public class RestartAdvice
    {
        public double UptimeDays;
        public string Kind;            // laptop | desktop | server
        public bool Weak;
        public int RamGb, Cores;
        public int ThresholdDays;      // 0 = no automatic suggestion
        public bool Pending;
        public bool FastStartup;
        public bool NeedsRestart;
        public int Level;              // 0 green (fine), 1 orange (close to the recommended time, or an update waits), 2 red (past the recommended time)
        public DateTime BootTime;
        public string UptimeText = ""; public string Headline = "";
        public string Why = "";
        public string Profile = "";
    }

    /// <summary>Decides whether a restart is worth recommending, tailored to the computer type.</summary>
    public static class RestartAdvisor
    {
        [StructLayout(LayoutKind.Sequential)] struct SYSTEM_POWER_STATUS { public byte AC, Battery, Percent, Saver; public int Life, Full; }
        [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
        [StructLayout(LayoutKind.Sequential)] struct MEMSTAT { public uint Len, Load; public ulong Total, Avail, PTotal, PAvail, VTotal, VAvail, Ext; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMSTAT m);

        public static RestartAdvice Get(UpdSettings s)
        {
            var a = new RestartAdvice();
            a.UptimeDays = Environment.TickCount64 / 86400000.0;
            a.Cores = Environment.ProcessorCount;
            try { var m = new MEMSTAT { Len = (uint)Marshal.SizeOf(typeof(MEMSTAT)) }; if (GlobalMemoryStatusEx(ref m)) a.RamGb = (int)Math.Round(m.Total / 1073741824.0); } catch { }
            bool battery = false;
            try { SYSTEM_POWER_STATUS ps; if (GetSystemPowerStatus(out ps)) battery = ps.Battery != 128 && ps.Battery != 255; } catch { }
            string pt = ""; try { using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions")) pt = k?.GetValue("ProductType") as string ?? ""; } catch { }
            a.Kind = !pt.Equals("WinNT", StringComparison.OrdinalIgnoreCase) && pt != "" ? "server" : battery ? "laptop" : "desktop";
            a.Weak = (a.RamGb > 0 && a.RamGb <= 8) || a.Cores <= 4;
            try { using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power")) a.FastStartup = (k?.GetValue("HiberbootEnabled") as int?) == 1; } catch { }
            a.Pending = KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")
                        || KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");

            int auto = a.Kind == "server" ? 0 : (a.Kind == "laptop" || a.Weak) ? 5 : 14;
            a.ThresholdDays = s.RestartDays > 0 ? s.RestartDays : auto;
            var up = TimeSpan.FromDays(a.UptimeDays);
            a.UptimeText = a.UptimeDays >= 1 ? a.UptimeDays.ToString("0.#") + " days" : up.Hours > 0 ? up.Hours + " h " + up.Minutes + " min" : up.Minutes + " min";
            string days = a.UptimeText;

            a.Profile = "Detected: " + (a.Kind == "laptop" ? "laptop" : a.Kind == "server" ? "server" : "desktop PC") + " · " + a.RamGb + "GB RAM · " + a.Cores + " cores" +
                        (a.Weak && a.Kind != "server" ? " (modest PC, so restarting more often is recommended)" : "") + "\n" +
                        (a.Kind == "server" ? "No automatic restart is suggested on a server: only in a coordinated maintenance window."
                         : "Recommendation: restart at least every " + a.ThresholdDays + " days" + (a.Kind == "laptop" ? ". A laptop usually sleeps instead of shutting down, so uptime builds up unnoticed." : "."));

            bool over = a.ThresholdDays > 0 && a.UptimeDays >= a.ThresholdDays;
            a.NeedsRestart = (a.Pending || over) && a.Kind != "server";
            a.BootTime = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
            bool near = a.ThresholdDays > 0 && a.UptimeDays >= a.ThresholdDays * 0.7;
            a.Level = over && a.Kind != "server" ? 2 : (near || a.Pending) && a.Kind != "server" ? 1 : 0;
            if (a.Pending) a.Headline = "An update is waiting for a restart (PC on for " + days + ")";
            else if (over) a.Headline = "The PC has been on for " + days + " in a row; a restart is recommended";
            else a.Headline = "The PC has been on for " + days + ". No restart needed right now";

            a.Why = "A restart clears memory that apps did not release and removes slowdowns, completes security update installation (until then they are not active), and resets stuck drivers and services." +
                    (a.FastStartup ? " Note: with Fast Startup, a normal shutdown does not reset the PC; only 'Restart' truly does." : "");
            return a;
        }

        static bool KeyExists(string path) { try { using (var k = Registry.LocalMachine.OpenSubKey(path)) return k != null; } catch { return false; } }
    }
}
