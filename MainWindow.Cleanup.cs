using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace PCCenter
{
    public class TempCat
    {
        public string Title { get; set; }
        public string Desc { get; set; }
        public bool Checked { get; set; }
        public string SizeText { get; set; }
        public string[] Roots;
        public string Pattern = "*";
        public List<string> Files = new List<string>();
        public long Size;
        public bool Scanned;
    }

    public class BigFile
    {
        public string Name { get; set; }
        public string Dir { get; set; }
        public string FullPath { get; set; }
        public long Size { get; set; }
        public string SizeText { get; set; }
        public string Cat { get; set; }
        public bool ViewOnly { get; set; }
        public Visibility DelVis { get { return ViewOnly ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility ViewVis { get { return ViewOnly ? Visibility.Visible : Visibility.Collapsed; } }
    }

    public class RegRow
    {
        public string Kind { get; set; }
        public string Key { get; set; }
        public string Detail { get; set; }
    }

    public partial class MainWindow
    {
        List<TempCat> _tempCats;
        List<BigFile> _big = new List<BigFile>();
        string _bigFilter = "all";
        CancellationTokenSource _bigCts;

        static string FmtSize(long b)
        {
            double v = b; string[] u = { "B", "KB", "MB", "GB", "TB" }; int i = 0;
            while (v >= 1024 && i < 4) { v /= 1024; i++; }
            return "\u200E" + (i < 2 ? v.ToString("0") : v.ToString("0.0")) + " " + u[i];
        }

        static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        void InitCleanup()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            _tempCats = new List<TempCat>
            {
                new TempCat { Title = "קבצים זמניים של המשתמש", Desc = "תיקיית TEMP שלך. קבצים שנוצרו בשעה האחרונה לא ייגעו.", Roots = new[] { Path.GetTempPath() } },
                new TempCat { Title = "קבצים זמניים של ווינדוס", Desc = "C:\\Windows\\Temp. חלק מהקבצים דורשים הרשאות מנהל ויידלגו.", Roots = new[] { Path.Combine(win, "Temp") } },
                new TempCat { Title = "מטמון תמונות ממוזערות", Desc = "ווינדוס תבנה אותו מחדש לפי הצורך.", Roots = new[] { Path.Combine(local, "Microsoft", "Windows", "Explorer") }, Pattern = "thumbcache_*.db" },
                new TempCat { Title = "מטמון אינטרנט (INetCache)", Desc = "קבצים שנשמרו על ידי רכיבי ווינדוס ודפדפן ישן.", Roots = new[] { Path.Combine(local, "Microsoft", "Windows", "INetCache") } },
                new TempCat { Title = "דוחות קריסה", Desc = "דמפים ודוחות שגיאה. אם אתה עושה בדיקת תקלה עכשיו, אל תנקה.", Roots = new[] { Path.Combine(local, "CrashDumps"), Path.Combine(local, "Microsoft", "Windows", "WER") } },
            };
            foreach (var c in _tempCats) c.SizeText = "לא נסרק";
            TempList.ItemsSource = _tempCats;

            bool admin = IsAdmin();
            RegLocked.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;
            RegPanel.Visibility = admin ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------- temp cleanup ----------

        async void OnTempScan(object sender, RoutedEventArgs e)
        {
            BtnTempScan.IsEnabled = false; BtnTempClean.IsEnabled = false;
            TempStatus.Text = "סורק...";
            var cats = _tempCats.ToList();
            await Task.Run(() =>
            {
                var cutoff = DateTime.Now.AddHours(-1);
                foreach (var c in cats)
                {
                    c.Files.Clear(); c.Size = 0;
                    foreach (var root in c.Roots)
                        foreach (var fi in EnumFiles(root, c.Pattern))
                        {
                            try { if (fi.LastWriteTime > cutoff) continue; c.Files.Add(fi.FullName); c.Size += fi.Length; } catch { }
                        }
                    c.Scanned = true;
                    c.SizeText = FmtSize(c.Size) + " · " + "\u200E" + c.Files.Count + " קבצים";
                }
            });
            TempList.ItemsSource = null; TempList.ItemsSource = _tempCats;
            long total = _tempCats.Sum(c => c.Size);
            TempStatus.Text = "הסריקה הסתיימה: אפשר לפנות עד " + FmtSize(total) + ". לא נבחר כלום. סמן מה לנקות ולחץ 'נקה נבחרים'.";
            BtnTempScan.IsEnabled = true; BtnTempClean.IsEnabled = true;
        }

        static IEnumerable<FileInfo> EnumFiles(string root, string pattern)
        {
            if (!Directory.Exists(root)) return Enumerable.Empty<FileInfo>();
            var opts = new EnumerationOptions { RecurseSubdirectories = !pattern.Contains("thumbcache"), IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            try { return new DirectoryInfo(root).EnumerateFiles(pattern, opts); } catch { return Enumerable.Empty<FileInfo>(); }
        }

        async void OnTempClean(object sender, RoutedEventArgs e)
        {
            var sel = _tempCats.Where(c => c.Checked && c.Scanned && c.Files.Count > 0).ToList();
            if (sel.Count == 0) { TempStatus.Text = "לא נבחר כלום (או שלא נסרק). סרוק, סמן ואז נקה."; return; }
            long size = sel.Sum(c => c.Size);
            string list = string.Join("\n", sel.Select(c => " - " + c.Title + " (" + c.SizeText + ")"));
            string msg = "למחוק את הקבצים האלה לצמיתות?\n\n" + list + "\n\nסה\"כ בערך " + FmtSize(size) +
                         ".\nהמחיקה סופית ואינה עוברת לסל המחזור. קבצים שבשימוש יידלגו.";
            if (MessageBox.Show(this, msg, "ניקוי קבצים זמניים", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            BtnTempScan.IsEnabled = false; BtnTempClean.IsEnabled = false;
            TempStatus.Text = "מנקה...";
            long freed = 0; int fail = 0;
            await Task.Run(() =>
            {
                foreach (var c in sel)
                {
                    foreach (var f in c.Files)
                    {
                        try { var fi = new FileInfo(f); long l = fi.Length; fi.Delete(); freed += l; } catch { fail++; }
                    }
                    c.Files.Clear(); c.Size = 0; c.Scanned = false; c.Checked = false; c.SizeText = "נוקה - סרוק שוב";
                }
            });
            TempList.ItemsSource = null; TempList.ItemsSource = _tempCats;
            TempStatus.Text = "נוקו " + FmtSize(freed) + (fail > 0 ? ". \u200E" + fail + " קבצים דולגו (בשימוש או חסרי הרשאה)." : ".");
            BtnTempScan.IsEnabled = true; BtnTempClean.IsEnabled = true;
        }

        // ---------- large files ----------

        static readonly HashSet<string> VideoExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".ts", ".mpg", ".mpeg", ".m2ts" };
        static readonly HashSet<string> ImageExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".raw", ".cr2", ".nef", ".arw", ".dng", ".heic", ".webp", ".psd" };
        static readonly HashSet<string> OfficeExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".pdf", ".odt", ".ods", ".odp", ".pst", ".ost" };

        static bool IsSystemPath(string p)
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            foreach (var r in new[] { win, pf, pf86, pd })
                if (!string.IsNullOrEmpty(r) && p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            string name = Path.GetFileName(p).ToLowerInvariant();
            return name == "pagefile.sys" || name == "hiberfil.sys" || name == "swapfile.sys";
        }

        async void OnBigScan(object sender, RoutedEventArgs e)
        {
            if (_bigCts != null) { _bigCts.Cancel(); return; }          // button doubles as "stop"
            long minMb;
            if (!long.TryParse(BigMin.Text.Trim(), out minMb) || minMb < 1) { BigStatus.Text = "הגודל המינימלי חייב להיות מספר (MB), לדוגמה 200."; return; }
            long min = minMb * 1024 * 1024;
            _bigCts = new CancellationTokenSource();
            var ct = _bigCts.Token;
            BtnBigScan.Content = "עצור";
            BigStatus.Text = "סורק את כל הכוננים הקבועים... זה יכול לקחת כמה דקות.";
            _big = new List<BigFile>(); RenderBig();
            var found = new List<BigFile>();
            var cur = new string[1];
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (s, a) => BigStatus.Text = "סורק: " + cur[0] + "  (\u200E" + found.Count + " נמצאו)";
            timer.Start();
            try
            {
                await Task.Run(() =>
                {
                    foreach (var d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady))
                        ScanDir(d.RootDirectory.FullName, min, found, cur, ct);
                });
                BigStatus.Text = ct.IsCancellationRequested ? "הסריקה נעצרה. מוצגים " + found.Count + " קבצים." : "נמצאו " + found.Count + " קבצים גדולים מ-\u200E" + minMb + " MB.";
            }
            catch (Exception ex) { BigStatus.Text = "הסריקה נכשלה: " + ex.Message; }
            finally
            {
                timer.Stop();
                _big = found.OrderByDescending(b => b.Size).Take(300).ToList();
                RenderBig();
                _bigCts.Dispose(); _bigCts = null;
                BtnBigScan.Content = "סרוק קבצים גדולים";
            }
        }

        static void ScanDir(string root, long min, List<BigFile> found, string[] cur, CancellationToken ct)
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            cur[0] = root;
            try
            {
                foreach (var fi in new DirectoryInfo(root).EnumerateFiles("*", opts))
                {
                    if (ct.IsCancellationRequested) return;
                    try
                    {
                        if (fi.Length < min) continue;
                        string ext = fi.Extension;
                        bool sys = IsSystemPath(fi.FullName) || (fi.Attributes & FileAttributes.System) != 0;
                        string cat = sys ? "system" : VideoExt.Contains(ext) ? "video" : ImageExt.Contains(ext) ? "image" : OfficeExt.Contains(ext) ? "office" : "other";
                        lock (found) found.Add(new BigFile { Name = fi.Name, Dir = fi.DirectoryName, FullPath = fi.FullName, Size = fi.Length, SizeText = FmtSize(fi.Length), Cat = cat, ViewOnly = sys });
                        cur[0] = fi.DirectoryName;
                    }
                    catch { }
                }
            }
            catch { }
        }

        void RenderBig()
        {
            var v = _bigFilter == "all" ? _big : _big.Where(b => b.Cat == _bigFilter).ToList();
            BigList.ItemsSource = v;
            foreach (var b in new[] { CatAll, CatVideo, CatImage, CatOffice, CatSystem, CatOther })
                b.BorderBrush = (string)b.Tag == _bigFilter ? new SolidColorBrush(Color.FromRgb(0x4C, 0xC3, 0x8A)) : (Brush)FindResource("Line");
            BigCount.Text = _big.Count == 0 ? "" : "\u200E" + v.Count + " קבצים · " + FmtSize(v.Sum(b => b.Size));
        }

        void OnBigCat(object sender, RoutedEventArgs e) { _bigFilter = (string)((Button)sender).Tag; RenderBig(); }

        void OnBigOpen(object sender, RoutedEventArgs e)
        {
            var b = ((Button)sender).Tag as BigFile;
            if (b == null) return;
            try
            {
                if (File.Exists(b.FullPath)) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + b.FullPath + "\"");
                else BigStatus.Text = "הקובץ כבר לא קיים.";
            }
            catch (Exception ex) { BigStatus.Text = ex.Message; }
        }

        void OnBigDelete(object sender, RoutedEventArgs e)
        {
            var b = ((Button)sender).Tag as BigFile;
            if (b == null || b.ViewOnly) return;
            string msg = "להעביר לסל המחזור?\n\n" + b.FullPath + "\n(" + b.SizeText + ")\n\nאפשר לשחזר מסל המחזור כל עוד לא רוקן.";
            if (MessageBox.Show(this, msg, "מחיקת קובץ", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                FileSystem.DeleteFile(b.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                _big.Remove(b); RenderBig();
                BigStatus.Text = "הועבר לסל המחזור: " + b.Name;
            }
            catch (Exception ex) { BigStatus.Text = "לא הצלחתי למחוק: " + ex.Message; }
        }

        // ---------- registry (admin only, scan only for now) ----------

        async void OnRegScan(object sender, RoutedEventArgs e)
        {
            if (!IsAdmin()) { RegStatus.Text = "דורש הרשאות מנהל."; return; }
            BtnRegScan.IsEnabled = false; RegStatus.Text = "סורק...";
            var rows = await Task.Run(() => ScanRegistry());
            RegList.ItemsSource = rows;
            RegStatus.Text = rows.Count == 0 ? "לא נמצאו פריטים יתומים." : "נמצאו \u200E" + rows.Count + " פריטים. תצוגה בלבד: המחיקה תתאפשר כשיהיו גיבוי .reg ונקודת שחזור.";
            BtnRegScan.IsEnabled = true;
        }

        static List<RegRow> ScanRegistry()
        {
            var rows = new List<RegRow>();
            var uninstall = new[] {
                new Tuple<RegistryHive, RegistryView, string>(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                new Tuple<RegistryHive, RegistryView, string>(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                new Tuple<RegistryHive, RegistryView, string>(RegistryHive.CurrentUser, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall") };
            foreach (var u in uninstall)
            {
                try
                {
                    using (var bk = RegistryKey.OpenBaseKey(u.Item1, u.Item2))
                    using (var k = bk.OpenSubKey(u.Item3))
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
                                        rows.Add(new RegRow { Kind = "תוכנה שהוסרה", Key = u.Item3 + "\\" + sn, Detail = name + " - " + exe });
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
                using (var k = bk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"))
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
                                        rows.Add(new RegRow { Kind = "נתיב יישום", Key = @"App Paths\" + sn, Detail = exe });
                                }
                            }
                            catch { }
                }
            }
            catch { }
            return rows;
        }
    }
}
