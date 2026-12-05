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
            return (i < 2 ? v.ToString("0") : v.ToString("0.0")) + " " + u[i];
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
                new TempCat { Title = "User temporary files", Desc = "Your TEMP folder. Files created in the last hour are left alone.", Roots = new[] { Path.GetTempPath() } },
                new TempCat { Title = "Windows temporary files", Desc = "C:\\Windows\\Temp. Some files require administrator rights and will be skipped.", Roots = new[] { Path.Combine(win, "Temp") } },
                new TempCat { Title = "Thumbnail cache", Desc = "Windows rebuilds it as needed.", Roots = new[] { Path.Combine(local, "Microsoft", "Windows", "Explorer") }, Pattern = "thumbcache_*.db" },
                new TempCat { Title = "Internet cache (INetCache)", Desc = "Files saved by Windows components and legacy browsers.", Roots = new[] { Path.Combine(local, "Microsoft", "Windows", "INetCache") } },
                new TempCat { Title = "Crash reports", Desc = "Dumps and error reports. If you are troubleshooting right now, do not clean.", Roots = new[] { Path.Combine(local, "CrashDumps"), Path.Combine(local, "Microsoft", "Windows", "WER") } },
            };
            foreach (var c in _tempCats) c.SizeText = "Not scanned";
            TempList.ItemsSource = _tempCats;

        }

        // ---------- temp cleanup ----------

        async void OnTempScan(object sender, RoutedEventArgs e)
        {
            BtnTempScan.IsEnabled = false; BtnTempClean.IsEnabled = false;
            TempStatus.Text = "Scanning...";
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
                    c.SizeText = FmtSize(c.Size) + " · " + c.Files.Count + " files";
                    if (c.Files.Count == 0 && c.Roots.Length == 1 && c.Roots[0].EndsWith("\\Windows\\Temp", StringComparison.OrdinalIgnoreCase))
                    {
                        bool denied = false;
                        try { using (var en = Directory.EnumerateFileSystemEntries(c.Roots[0]).GetEnumerator()) en.MoveNext(); }
                        catch (UnauthorizedAccessException) { denied = true; }
                        catch { }
                        if (denied) c.SizeText = "Needs administrator rights to scan (Advanced tab)";
                    }
                }
            });
            TempList.ItemsSource = null; TempList.ItemsSource = _tempCats;
            long total = _tempCats.Sum(c => c.Size);
            TempStatus.Text = "Scan finished: up to " + FmtSize(total) + " can be freed. Nothing is selected. Check what to clean and click 'Clean selected'.";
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
            if (sel.Count == 0) { TempStatus.Text = "Nothing selected (or not scanned). Scan, select, then clean."; return; }
            long size = sel.Sum(c => c.Size);
            string list = string.Join("\n", sel.Select(c => " - " + c.Title + " (" + c.SizeText + ")"));
            string msg = "Permanently delete these files?\n\n" + list + "\n\nTotal about " + FmtSize(size) +
                         ".\nDeletion is permanent and does not go to the Recycle Bin. Files in use will be skipped.";
            if (MessageBox.Show(this, msg, "Clean temporary files", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            BtnTempScan.IsEnabled = false; BtnTempClean.IsEnabled = false;
            TempStatus.Text = "Cleaning...";
            long freed = 0; int fail = 0;
            await Task.Run(() =>
            {
                foreach (var c in sel)
                {
                    foreach (var f in c.Files)
                    {
                        try { var fi = new FileInfo(f); long l = fi.Length; fi.Delete(); freed += l; } catch { fail++; }
                    }
                    c.Files.Clear(); c.Size = 0; c.Scanned = false; c.Checked = false; c.SizeText = "Cleaned - scan again";
                }
            });
            TempList.ItemsSource = null; TempList.ItemsSource = _tempCats;
            TempStatus.Text = "Cleaned " + FmtSize(freed) + (fail > 0 ? ". " + fail + " files skipped (in use or no permission)." : ".");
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
            if (!long.TryParse(BigMin.Text.Trim(), out minMb) || minMb < 1) { BigStatus.Text = "The minimum size must be a number (MB), for example 200."; return; }
            long min = minMb * 1024 * 1024;
            _bigCts = new CancellationTokenSource();
            var ct = _bigCts.Token;
            BtnBigScan.Content = "Stop";
            BigStatus.Text = "Scanning all fixed drives... this can take a few minutes.";
            _big = new List<BigFile>(); RenderBig();
            var found = new List<BigFile>();
            var cur = new string[1];
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (s, a) => BigStatus.Text = "Scanning: " + cur[0] + "  (" + found.Count + " found)";
            timer.Start();
            try
            {
                await Task.Run(() =>
                {
                    foreach (var d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady))
                        ScanDir(d.RootDirectory.FullName, min, found, cur, ct);
                });
                BigStatus.Text = ct.IsCancellationRequested ? "Scan stopped. Showing " + found.Count + " files." : "Found " + found.Count + " files larger than " + minMb + " MB.";
            }
            catch (Exception ex) { BigStatus.Text = "Scan failed: " + ex.Message; }
            finally
            {
                timer.Stop();
                _big = found.OrderByDescending(b => b.Size).Take(300).ToList();
                RenderBig();
                _bigCts.Dispose(); _bigCts = null;
                BtnBigScan.Content = "Scan large files";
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
            BigCount.Text = _big.Count == 0 ? "" : v.Count + " files · " + FmtSize(v.Sum(b => b.Size));
        }

        void OnBigCat(object sender, RoutedEventArgs e) { _bigFilter = (string)((Button)sender).Tag; RenderBig(); }

        void OnBigOpen(object sender, RoutedEventArgs e)
        {
            var b = ((Button)sender).Tag as BigFile;
            if (b == null) return;
            try
            {
                if (File.Exists(b.FullPath)) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + b.FullPath + "\"");
                else BigStatus.Text = "The file no longer exists.";
            }
            catch (Exception ex) { BigStatus.Text = ex.Message; }
        }

        void OnBigDelete(object sender, RoutedEventArgs e)
        {
            var b = ((Button)sender).Tag as BigFile;
            if (b == null || b.ViewOnly) return;
            string msg = "Move to the Recycle Bin?\n\n" + b.FullPath + "\n(" + b.SizeText + ")\n\nYou can restore it from the Recycle Bin until it is emptied.";
            if (MessageBox.Show(this, msg, "Delete file", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                FileSystem.DeleteFile(b.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                _big.Remove(b); RenderBig();
                BigStatus.Text = "Moved to the Recycle Bin: " + b.Name;
            }
            catch (Exception ex) { BigStatus.Text = "Could not delete: " + ex.Message; }
        }
    }
}
