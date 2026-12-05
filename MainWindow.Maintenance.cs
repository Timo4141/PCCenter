using System.Collections.Generic;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PCCenter
{
    public class AdvSettings
    {
        public bool WeeklyReminder { get; set; }
        public DateTime LastReminder { get; set; }
        public bool WeeklyUpdateCheck { get; set; }
        public DateTime LastUpdateCheck { get; set; }
        public bool WidgetOn { get; set; }
        public List<string> WidgetItems { get; set; } = new List<string>();
        public double WidgetLeft { get; set; } = -1;
        public double WidgetTop { get; set; } = -1;
        public bool WidgetWide { get; set; } = true;
        public bool ApiOn { get; set; }
        public bool ApiActions { get; set; }
    }

    public partial class MainWindow
    {
        const string UpdateRepo = "Timo4141/PCCenter";
        static readonly string[] BackupFiles = { "monitor.json", "connections.json", "adv.json" };   // never ha.dat (token)
        AdvSettings _adv = new AdvSettings();
        bool _loadingAdv;
        string _releaseUrl;

        static string DataDir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        static string AdvFile { get { return Path.Combine(DataDir, App.Preview ? "adv-preview.json" : "adv.json"); } }

        static Version CurrentVersion() { return Assembly.GetExecutingAssembly().GetName().Version; }

        void InitMaintenance()
        {
            try { if (File.Exists(AdvFile)) _adv = JsonSerializer.Deserialize<AdvSettings>(File.ReadAllText(AdvFile)) ?? new AdvSettings(); } catch { }
            _loadingAdv = true;
            WeeklyReminder.IsChecked = _adv.WeeklyReminder;
            WeeklyUpdate.IsChecked = _adv.WeeklyUpdateCheck;
            _loadingAdv = false;
            UpdateVersionText.Text = "Current version: " + CurrentVersion().ToString(3);

            var t = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
            t.Tick += (s, e) => PeriodicChecks();
            t.Start();
            Dispatcher.BeginInvoke(new Action(PeriodicChecks), DispatcherPriority.ApplicationIdle);
        }

        void SaveAdv() { try { File.WriteAllText(AdvFile, JsonSerializer.Serialize(_adv)); } catch { } }

        void OnAdvChanged(object sender, RoutedEventArgs e)
        {
            if (_loadingAdv) return;
            _adv.WeeklyReminder = WeeklyReminder.IsChecked == true;
            _adv.WeeklyUpdateCheck = WeeklyUpdate.IsChecked == true;
            if (_adv.WeeklyReminder && _adv.LastReminder == default(DateTime)) _adv.LastReminder = DateTime.Now;
            SaveAdv();
        }

        void PeriodicChecks()
        {
            if (App.Preview) return;      // the installed copy does the real reminders
            if (Policy.DisableUpdateCheck) return;
            if (_adv.WeeklyReminder && DateTime.Now - _adv.LastReminder > TimeSpan.FromDays(7))
            {
                _adv.LastReminder = DateTime.Now; SaveAdv();
                App.NotifyHook?.Invoke("PC Center", "Weekly maintenance reminder: consider running a cleanup scan, checking startup items and exporting logs.");
            }
            if (_adv.WeeklyUpdateCheck && DateTime.Now - _adv.LastUpdateCheck > TimeSpan.FromDays(7))
                OnCheckUpdate(null, null);
        }

        // ---------- updates ----------

        async void OnCheckUpdate(object sender, RoutedEventArgs e)
        {
            if (Policy.DisableUpdateCheck) { UpdateStatus.Text = Policy.LockedText + ": update check is blocked."; return; }
            UpdateStatus.Text = "Checking...";
            BtnOpenRelease.Visibility = Visibility.Collapsed;
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("PCCenter-UpdateCheck");
                    var resp = await http.GetAsync("https://api.github.com/repos/" + UpdateRepo + "/releases/latest");
                    _adv.LastUpdateCheck = DateTime.Now; SaveAdv();
                    if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                    { UpdateStatus.Text = "No public release found. The repository is still private or has no releases, so update checks will only work once one is published."; return; }
                    resp.EnsureSuccessStatusCode();
                    using (var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()))
                    {
                        string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                        _releaseUrl = doc.RootElement.GetProperty("html_url").GetString();
                        Version v;
                        if (!Version.TryParse(tag.TrimStart('v', 'V'), out v)) { UpdateStatus.Text = "Latest release: " + tag; return; }
                        if (v > CurrentVersion())
                        {
                            UpdateStatus.Text = "New version available: " + v.ToString(3) + ". Installing replaces only the app (no PC restart needed).";
                            BtnOpenRelease.Visibility = Visibility.Visible;
                            ReadReleaseAssets(doc.RootElement, v);
                            if (sender == null) App.NotifyHook?.Invoke("PC Center", "New version available: " + v.ToString(3));
                        }
                        else UpdateStatus.Text = "You are up to date (" + CurrentVersion().ToString(3) + ").";
                    }
                }
            }
            catch (Exception ex) { UpdateStatus.Text = "Check failed (no internet?): " + ex.Message; }
        }

        void OnOpenRelease(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_releaseUrl) && _releaseUrl.StartsWith("https://github.com/"))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_releaseUrl) { UseShellExecute = true });
        }

        // ---------- settings backup ----------

        void OnBackupExport(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog { Title = "Export settings", Filter = "ZIP|*.zip", FileName = "PCCenter-settings-" + DateTime.Now.ToString("yyyyMMdd") + ".zip" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                if (File.Exists(dlg.FileName)) File.Delete(dlg.FileName);
                int n = 0;
                using (var z = ZipFile.Open(dlg.FileName, ZipArchiveMode.Create))
                    foreach (var f in BackupFiles)
                    {
                        string src = Path.Combine(DataDir, f);
                        if (File.Exists(src)) { z.CreateEntryFromFile(src, f); n++; }
                    }
                BackupStatus.Text = "Exported " + n + " settings files. Tokens and passwords are not included.";
            }
            catch (Exception ex) { BackupStatus.Text = "Export failed: " + ex.Message; }
        }

        void OnBackupImport(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "Import settings", Filter = "ZIP|*.zip" };
            if (dlg.ShowDialog(this) != true) return;
            if (MessageBox.Show(this, "Import settings from the file?\nCurrent settings (network monitor, saved connections) will be replaced. The app must be reopened afterwards.", "Import settings", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                int n = 0;
                using (var z = ZipFile.OpenRead(dlg.FileName))
                    foreach (var en in z.Entries)
                    {
                        if (!BackupFiles.Contains(en.Name) || en.FullName != en.Name || en.Length > 5 * 1024 * 1024) continue;   // whitelist, no paths, size cap
                        string target = Path.Combine(DataDir, App.Preview && en.Name.EndsWith(".json") ? en.Name.Replace(".json", "-preview.json") : en.Name);
                        en.ExtractToFile(target, true); n++;
                    }
                try   // an imported file must never switch the API on by itself
                {
                    var a = JsonSerializer.Deserialize<AdvSettings>(File.ReadAllText(AdvFile));
                    if (a != null && (a.ApiOn || a.ApiActions)) { a.ApiOn = false; a.ApiActions = false; File.WriteAllText(AdvFile, JsonSerializer.Serialize(a)); }
                }
                catch { }
                BackupStatus.Text = n == 0 ? "No matching settings found in the file." : "Imported " + n + " files. Reopen the app for them to take effect.";
            }
            catch (Exception ex) { BackupStatus.Text = "Import failed: " + ex.Message; }
        }
    }
}
