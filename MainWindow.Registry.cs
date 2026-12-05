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
        public string Where { get { return Hklm ? "HKLM (משותף לכל המשתמשים)" : "HKCU (המשתמש שלך)"; } }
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
            BtnRegScan.IsEnabled = false; RegStatus.Text = "סורק...";
            _regRows = await Task.Run(() => ScanRegistry());
            RegList.ItemsSource = _regRows;
            RegStatus.Text = _regRows.Count == 0 ? "לא נמצאו פריטים יתומים." :
                "נמצאו ‎" + _regRows.Count + " פריטים. פריטים של המשתמש שלך מסומנים מראש, ופריטים משותפים (HKLM) צריך לסמן בעצמך.";
            BtnRegScan.IsEnabled = true;
        }

        void OnRegSelAll(object sender, RoutedEventArgs e) { foreach (var r in _regRows) r.Selected = true; RegList.ItemsSource = null; RegList.ItemsSource = _regRows; }
        void OnRegSelNone(object sender, RoutedEventArgs e) { foreach (var r in _regRows) r.Selected = false; RegList.ItemsSource = null; RegList.ItemsSource = _regRows; }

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
                                    if (StartupManager.IsMissing(exe))
                                    {
                                        bool hk = u.Item1 == RegistryHive.LocalMachine;
                                        rows.Add(new RegRow { Kind = "תוכנה שהוסרה", Key = RegUninstall + "\\" + sn, Detail = name + " - " + exe, Hklm = hk, View = u.Item3, Selected = !hk });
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
                                    if (StartupManager.IsMissing(exe))
                                        rows.Add(new RegRow { Kind = "נתיב יישום", Key = RegAppPaths + "\\" + sn, Detail = exe, Hklm = true, View = 64, Selected = false });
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
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "בחר קובץ גיבוי לשחזור", Filter = "Registry (*.reg)|*.reg", InitialDirectory = RegBackupRoot };
            if (dlg.ShowDialog(this) != true) return;
            if (MessageBox.Show(this, "לשחזר את המפתח מהקובץ?\n" + dlg.FileName + "\n\nיופיע חלון אישור של ווינדוס (UAC).", "שחזור רישום", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                var p = Process.Start(new ProcessStartInfo("reg.exe", "import \"" + dlg.FileName + "\"") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                p.WaitForExit(30000);
                RegStatus.Text = p.ExitCode == 0 ? "המפתח שוחזר מהגיבוי." : "השחזור נכשל (קוד " + p.ExitCode + ").";
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { RegStatus.Text = "בוטל: לא אושר בחלון ההרשאות."; }
            catch (Exception ex) { RegStatus.Text = "השחזור נכשל: " + ex.Message; }
        }

        async void OnRegDelete(object sender, RoutedEventArgs e)
        {
            var sel = _regRows.Where(r => r.Selected).ToList();
            if (sel.Count == 0) { RegStatus.Text = "לא סומן אף פריט."; return; }
            int hk = sel.Count(r => r.Hklm);
            string msg = "למחוק " + LRM + sel.Count + " פריטי רישום?\n\n1. כל מפתח יגובה לקובץ .reg בתיקיית הגיבויים\n" +
                         (hk > 0 ? "2. תיווצר נקודת שחזור (אם אפשר)\n3. יופיע חלון UAC אחד (" + LRM + hk + " פריטים משותפים)\n" : "") +
                         "\nרק אחרי שכל הגיבויים הצליחו, המחיקה תתבצע.";
            if (MessageBox.Show(this, msg, "ניקוי רישום", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            BtnRegScan.IsEnabled = false; BtnRegDelete.IsEnabled = false;
            bool hadElev = Elevation.Active;
            try
            {
                string dir = Path.Combine(RegBackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                RegStatus.Text = "מגבה...";
                string berr = await Task.Run(() => BackupKeys(sel, dir));
                if (berr != null) { RegStatus.Text = "הגיבוי נכשל, לא נמחק כלום: " + berr; return; }

                int done = 0, skipped = 0;
                foreach (var r in sel.Where(x => !x.Hklm))
                    try { using (var pk = Registry.CurrentUser.OpenSubKey(r.Key.Substring(0, r.Key.LastIndexOf('\\')), true)) { pk?.DeleteSubKeyTree(r.Key.Substring(r.Key.LastIndexOf('\\') + 1), false); done++; } }
                    catch { skipped++; }

                if (hk > 0)
                {
                    RegStatus.Text = "ממתין לאישור הרשאות (UAC)...";
                    string err = await EnsureCaps(new[] { Elevation.CapRegistry, Elevation.CapRestore }, 30, false);
                    if (err != null) { RegStatus.Text = "נמחקו " + LRM + done + " פריטים של המשתמש. הפריטים המשותפים לא נמחקו: " + err + "\nהגיבוי נשמר ב-" + dir; await AfterReg(done, skipped, dir); return; }
                    RegStatus.Text = "יוצר נקודת שחזור...";
                    var rp = (await Elevation.Send("RESTORE")).Split('|');
                    string rpNote = rp[0] == "OK" ? "נקודת שחזור נוצרה" : rp.Length > 1 && rp[1] == "THROTTLE" ? "נקודת שחזור מהיממה האחרונה תשמש" : "לא נוצרה נקודת שחזור";
                    string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\n", sel.Where(x => x.Hklm).Select(x => x.View + "|" + x.Key))));
                    var r2 = (await Elevation.Send("REGDEL|" + payload)).Split('|');
                    if (r2[0] == "OK" && r2.Length > 2) { done += int.Parse(r2[1]); skipped += int.Parse(r2[2]); RegStatus.Text = rpNote + ". "; }
                    else { RegStatus.Text = "המחיקה המשותפת נכשלה: " + (r2.Length > 1 ? r2[1] : "") + ". "; }
                    if (!hadElev) { await Elevation.Stop(); UpdateElevUi(); }
                }
                await AfterReg(done, skipped, dir);
            }
            catch (Exception ex) { RegStatus.Text = "הניקוי נכשל: " + ex.Message; }
            finally { BtnRegScan.IsEnabled = true; BtnRegDelete.IsEnabled = true; }
        }

        async Task AfterReg(int done, int skipped, string dir)
        {
            string head = RegStatus.Text.StartsWith("נמחקו") ? "" : RegStatus.Text;
            _regRows = await Task.Run(() => ScanRegistry());
            RegList.ItemsSource = _regRows;
            RegStatus.Text = head + "נמחקו " + LRM + done + " פריטים" + (skipped > 0 ? ", " + LRM + skipped + " דולגו (כבר לא יתומים או לא ניתן למחוק)" : "") + ". גיבוי: " + dir;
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
                    using (var p = Process.Start(psi)) { p.WaitForExit(20000); if (p.ExitCode != 0 || !File.Exists(file)) return "לא הצלחתי לגבות " + r.Key; }
                    index.AppendLine(n.ToString("000") + ".reg  " + full + "  (" + r.View + "-bit)");
                }
                File.WriteAllText(Path.Combine(dir, "index.txt"), index.ToString());
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
