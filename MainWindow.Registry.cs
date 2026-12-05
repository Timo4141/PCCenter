using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace PCCenter
{
    public class RegRow
    {
        public string Kind { get; set; }
        public string Key { get; set; }          // full path under the hive
        public string Detail { get; set; }
        public bool Hklm { get; set; }
        public int View { get; set; } = 64;
        public bool Selected { get; set; }
        public string Where { get { return Hklm ? "HKLM (shared by all users)" : "HKCU (your user)"; } }
        public override string ToString() { return Detail ?? Key ?? Kind; }
    }

    /// <summary>Registry cleanup: orphaned uninstall entries and broken App Paths. Backup (.reg) first, then a restore point, then delete.</summary>
    public partial class MainWindow
    {
        public const string RegUninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        public const string RegAppPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
        List<RegRow> _regRows = new List<RegRow>();
        static string RegBackupRoot { get { return Path.Combine(DataDir, App.Preview ? "reg-backups-preview" : "reg-backups"); } }

        async void OnRegScan(object sender, RoutedEventArgs e)
        {
            BtnRegScan.IsEnabled = false; RegStatus.Text = "Scanning...";
            _regRows = await Task.Run(() => ScanRegistry());
            RegList.ItemsSource = _regRows;
            RegStatus.Text = _regRows.Count == 0 ? "No orphaned items found." :
                "Found " + _regRows.Count + " items. Items of your user are pre-selected; shared items (HKLM) you must select yourself.";
            BtnRegScan.IsEnabled = true;
        }

        void OnRegSelAll(object sender, RoutedEventArgs e) { foreach (var r in _regRows) r.Selected = true; RegList.ItemsSource = null; RegList.ItemsSource = _regRows; }
        void OnRegSelNone(object sender, RoutedEventArgs e) { foreach (var r in _regRows) r.Selected = false; RegList.ItemsSource = null; RegList.ItemsSource = _regRows; }

        /// <summary>True when the entry is surely orphaned. Guards against false positives: unquoted paths with spaces, protected system folders.</summary>
        internal static bool SurelyMissing(string raw, string exe)
        {
            try
            {
                string whole = (raw ?? "").Trim().Trim('"');
                if (whole.Length > 0 && (File.Exists(whole) || Directory.Exists(whole))) return false;   // e.g. an unquoted path that contains spaces
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                foreach (var guard in new[] { Path.Combine(win, "SystemApps"), Path.Combine(pf, "WindowsApps"), Path.Combine(win, "System32"), Path.Combine(win, "SysWOW64") })
                    if ((exe ?? "").StartsWith(guard, StringComparison.OrdinalIgnoreCase) || whole.StartsWith(guard, StringComparison.OrdinalIgnoreCase)) return false;   // protected, cannot be judged from user mode
                return StartupManager.IsMissing(exe);
            }
            catch { return false; }
        }

        static List<RegRow> ScanRegistry()
        {
            var rows = new List<RegRow>();
            var uninstall = new[] {
                Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry64, 64),
                Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry32, 32),
                Tuple.Create(RegistryHive.CurrentUser, RegistryView.Registry64, 64) };
            foreach (var u in uninstall)
            {
                try
                {
                    using (var bk = RegistryKey.OpenBaseKey(u.Item1, u.Item2))
                    using (var k = bk.OpenSubKey(RegUninstall))
                    {
                        if (k == null) continue;
                        foreach (var sn in k.GetSubKeyNames())
                        {
                            try
                            {
                                using (var s = k.OpenSubKey(sn))
                                {
                                    string un = s.GetValue("UninstallString") as string;
                                    string name = s.GetValue("DisplayName") as string;
                                    if (string.IsNullOrEmpty(un) || string.IsNullOrEmpty(name)) continue;
                                    string exe = StartupManager.ExtractExe(un);
                                    if (SurelyMissing(un, exe))
                                    {
                                        bool hk = u.Item1 == RegistryHive.LocalMachine;
                                        rows.Add(new RegRow { Kind = "Uninstalled app", Key = RegUninstall + "\\" + sn, Detail = name + " - " + exe, Hklm = hk, View = u.Item3, Selected = !hk });
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }
            try
            {
                using (var bk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = bk.OpenSubKey(RegAppPaths))
                {
                    if (k != null)
                        foreach (var sn in k.GetSubKeyNames())
                            try
                            {
                                using (var s = k.OpenSubKey(sn))
                                {
                                    string p = s.GetValue("") as string;
                                    if (string.IsNullOrEmpty(p)) continue;
                                    string exe = StartupManager.ExtractExe(p);
                                    if (SurelyMissing(p, exe))
                                        rows.Add(new RegRow { Kind = "App path", Key = RegAppPaths + "\\" + sn, Detail = sn + " -> " + p, Hklm = true, View = 64, Selected = false });
                                }
                            }
                            catch { }
                }
            }
            catch { }
            return rows;
        }

        void OnRegOpenBackups(object sender, RoutedEventArgs e)
        {
            try { Directory.CreateDirectory(RegBackupRoot); Process.Start(new ProcessStartInfo("explorer.exe", "\"" + RegBackupRoot + "\"") { UseShellExecute = true }); } catch { }
        }

        void OnRegRestore(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(RegBackupRoot);
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a backup file to restore", Filter = "Registry (*.reg)|*.reg", InitialDirectory = RegBackupRoot };
            if (dlg.ShowDialog(this) != true) return;
            string full = Path.GetFullPath(dlg.FileName);
            if (!full.StartsWith(Path.GetFullPath(RegBackupRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !full.EndsWith(".reg", StringComparison.OrdinalIgnoreCase))
            { RegStatus.Text = "Only backups created by PC Center (in the backups folder) can be restored."; return; }
            // HKCU keys must be restored as the normal user: an elevated process may be a different admin account with its own HKCU hive.
            bool userOnly = true;
            try
            {
                foreach (var line in File.ReadLines(full))
                    if (line.StartsWith("[", StringComparison.Ordinal) && !line.StartsWith("[HKEY_CURRENT_USER\\", StringComparison.OrdinalIgnoreCase) && !line.StartsWith("[-HKEY_CURRENT_USER\\", StringComparison.OrdinalIgnoreCase)) { userOnly = false; break; }
            }
            catch { userOnly = false; }
            if (MessageBox.Show(this, "Restore the key from the file?\n" + full + (userOnly ? "" : "\n\nA Windows confirmation prompt (UAC) will appear."), "Restore registry", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                var psi = new ProcessStartInfo("reg.exe", "import \"" + full + "\"") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                if (!userOnly) psi.Verb = "runas";
                var p = Process.Start(psi);
                p.WaitForExit(30000);
                RegStatus.Text = p.ExitCode == 0 ? "The key was restored from the backup." : "Restore failed (code " + p.ExitCode + ").";
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { RegStatus.Text = "Cancelled: not approved in the permission prompt."; }
            catch (Exception ex) { RegStatus.Text = "Restore failed: " + ex.Message; }
        }

        async void OnRegDelete(object sender, RoutedEventArgs e)
        {
            var sel = _regRows.Where(r => r.Selected).ToList();
            if (sel.Count == 0) { RegStatus.Text = "No item selected."; return; }
            int hk = sel.Count(r => r.Hklm);
            string msg = "Delete " + sel.Count + " registry items?\n\n1. Each key will be backed up to a .reg file in the backups folder\n" +
                         (hk > 0 ? "2. A restore point will be created (if possible)\n3. One UAC prompt will appear (" + hk + " shared items)\n" : "") +
                         "\nDeletion happens only after all backups succeed.";
            if (MessageBox.Show(this, msg, "Registry cleanup", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            BtnRegScan.IsEnabled = false; BtnRegDelete.IsEnabled = false;
            bool hadElev = Elevation.Active;
            try
            {
                string dir = Path.Combine(RegBackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                RegStatus.Text = "Backing up...";
                string berr = await Task.Run(() => BackupKeys(sel, dir));
                if (berr != null) { RegStatus.Text = "Backup failed, nothing was deleted: " + berr; return; }

                int done = 0, skipped = 0;
                foreach (var r in sel.Where(x => !x.Hklm))
                    try { using (var pk = Registry.CurrentUser.OpenSubKey(r.Key.Substring(0, r.Key.LastIndexOf('\\')), true)) { pk?.DeleteSubKeyTree(r.Key.Substring(r.Key.LastIndexOf('\\') + 1), false); done++; } }
                    catch { skipped++; }

                if (hk > 0)
                {
                    RegStatus.Text = "Waiting for permission approval (UAC)...";
                    string err = await EnsureCaps(new[] { Elevation.CapRegistry, Elevation.CapRestore }, 30, false);
                    if (err != null) { RegStatus.Text = "Deleted " + done + " user items. Shared items were not deleted: " + err + "\nBackup saved in " + dir; await AfterReg(done, skipped, dir); return; }
                    RegStatus.Text = "Creating restore point...";
                    var rp = (await Elevation.Send("RESTORE")).Split('|');
                    string rpNote = rp[0] == "OK" ? "Restore point created" : rp.Length > 1 && rp[1] == "THROTTLE" ? "Restore point from the last 24 hours will be used" : "No restore point created";
                    string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\n", sel.Where(x => x.Hklm).Select(x => x.View + "|" + x.Key))));
                    var r2 = (await Elevation.Send("REGDEL|" + payload)).Split('|');
                    if (r2[0] == "OK" && r2.Length > 2) { done += int.Parse(r2[1]); skipped += int.Parse(r2[2]); RegStatus.Text = rpNote + ". "; }
                    else { RegStatus.Text = "Shared deletion failed: " + (r2.Length > 1 ? r2[1] : "") + ". "; }
                    if (!hadElev) { await Elevation.Stop(); UpdateElevUi(); }
                }
                await AfterReg(done, skipped, dir);
            }
            catch (Exception ex) { RegStatus.Text = "Cleanup failed: " + ex.Message; }
            finally { BtnRegScan.IsEnabled = true; BtnRegDelete.IsEnabled = true; }
        }

        async Task AfterReg(int done, int skipped, string dir)
        {
            string head = RegStatus.Text.StartsWith("Deleted") ? "" : RegStatus.Text;
            _regRows = await Task.Run(() => ScanRegistry());
            RegList.ItemsSource = _regRows;
            RegStatus.Text = head + "Deleted " + done + " items" + (skipped > 0 ? ", " + skipped + " skipped (no longer orphaned or cannot be deleted)" : "") + ". Backup: " + dir;
        }

        static string BackupKeys(List<RegRow> rows, string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var index = new StringBuilder();
                int n = 0;
                foreach (var r in rows)
                {
                    n++;
                    string file = Path.Combine(dir, n.ToString("000") + ".reg");
                    string full = (r.Hklm ? "HKLM\\" : "HKCU\\") + r.Key;
                    var psi = new ProcessStartInfo("reg.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                    psi.ArgumentList.Add("export"); psi.ArgumentList.Add(full); psi.ArgumentList.Add(file); psi.ArgumentList.Add("/y");
                    if (r.View == 32) psi.ArgumentList.Add("/reg:32"); else psi.ArgumentList.Add("/reg:64");
                    using (var p = Process.Start(psi)) { p.WaitForExit(20000); if (p.ExitCode != 0 || !File.Exists(file)) return "Could not back up " + r.Key; }
                    index.AppendLine(n.ToString("000") + ".reg  " + full + "  (" + r.View + "-bit)");
                }
                File.WriteAllText(Path.Combine(dir, "index.txt"), index.ToString());
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
