using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PCCenter
{
    public class ProcRow
    {
        public string Name { get; set; }
        public string Cpu { get; set; }
        public string Mem { get; set; }
    }

    public partial class MainWindow : Window
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "PCCenter";

        static readonly string ModeScript = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "PCTools", "Set-PcMode.ps1");
        static readonly string ModeFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PCModes", "current_mode.txt");

        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        PerformanceCounter _cpu, _disk;
        readonly Dictionary<int, TimeSpan> _prevCpu = new Dictionary<int, TimeSpan>();
        DateTime _prevTime = DateTime.UtcNow;
        bool _scanning;
        bool _loadingAutoStart;
        bool _modeBusy;

        public MainWindow()
        {
            InitializeComponent();
            WindowTheme.Apply(this);

            VersionText.Text = "PC Center v" + Assembly.GetExecutingAssembly().GetName().Version.ToString(3)
                               + "  ·  Andrey Gergusevich";

            _loadingAutoStart = true;
            AutoStart.IsChecked = IsAutoStart();
            _loadingAutoStart = false;

            _cpu = MakeCounter("Processor Information", "% Processor Utility", "_Total")
                   ?? MakeCounter("Processor", "% Processor Time", "_Total");
            _disk = MakeCounter("PhysicalDisk", "% Disk Time", "_Total");

            RefreshMode();
            _timer.Tick += async (s, e) => await Tick();
            _timer.Start();
            _ = Tick();
        }

        static PerformanceCounter MakeCounter(string cat, string name, string inst)
        {
            try { var c = new PerformanceCounter(cat, name, inst, true); c.NextValue(); return c; }
            catch { return null; }
        }

        // ---------- live metrics ----------

        async Task Tick()
        {
            var now = DateTime.Now;
            ClockText.Text = now.ToString("HH:mm:ss");
            DateText.Text = now.ToString("dddd, d MMMM yyyy", new System.Globalization.CultureInfo("he-IL"));

            SetMeter(CpuText, CpuBar, _cpu == null ? 0 : Math.Min(100, _cpu.NextValue()), "%", 0x4CC38A);
            SetMeter(DiskText, DiskBar, _disk == null ? 0 : Math.Min(100, _disk.NextValue()), "%", 0xE7B24C);

            var ms = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(ms))
            {
                SetMeter(RamText, RamBar, ms.dwMemoryLoad, "%", 0x5AA9F0);
                double total = ms.ullTotalPhys / 1073741824.0, used = total - ms.ullAvailPhys / 1073741824.0;
                RamSub.Text = used.ToString("0.0") + " / " + total.ToString("0.0") + " GB";
            }

            try
            {
                var d = new DriveInfo("C");
                double free = d.AvailableFreeSpace / 1073741824.0, tot = d.TotalSize / 1073741824.0;
                FreeText.Text = free.ToString("0") + " GB";
                FreeBar.Value = 100 * (tot - free) / tot;
                FreeBar.Foreground = new System.Windows.Media.SolidColorBrush(
                    free / tot < 0.1 ? System.Windows.Media.Color.FromRgb(0xE5, 0x5B, 0x5B)
                                     : System.Windows.Media.Color.FromRgb(0xB5, 0x8C, 0xF0));
                FreeSub.Text = "מתוך " + tot.ToString("0") + " GB";
            }
            catch { }

            _ = UpdateHardware();

            if (IsVisible && !_scanning)
            {
                _scanning = true;
                try
                {
                    var rows = await Task.Run(() => ScanProcesses());
                    ProcList.ItemsSource = rows;
                }
                finally { _scanning = false; }
            }
        }

        static void SetMeter(TextBlock t, ProgressBar b, double v, string unit, int baseRgb)
        {
            t.Text = v.ToString("0") + unit;
            b.Value = v;
            var c = v >= 90 ? System.Windows.Media.Color.FromRgb(0xE5, 0x5B, 0x5B)
                  : v >= 75 ? System.Windows.Media.Color.FromRgb(0xE7, 0xB2, 0x4C)
                  : System.Windows.Media.Color.FromRgb((byte)(baseRgb >> 16), (byte)(baseRgb >> 8), (byte)baseRgb);
            b.Foreground = new System.Windows.Media.SolidColorBrush(c);
        }

        List<ProcRow> ScanProcesses()
        {
            var now = DateTime.UtcNow;
            double wall = Math.Max(0.1, (now - _prevTime).TotalSeconds);
            var cur = new Dictionary<int, TimeSpan>();
            var list = new List<(string name, double cpu, long mem)>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    var t = p.TotalProcessorTime;
                    cur[p.Id] = t;
                    double cpu = 0;
                    if (_prevCpu.TryGetValue(p.Id, out var pt))
                        cpu = 100 * (t - pt).TotalSeconds / wall / Environment.ProcessorCount;
                    list.Add((p.ProcessName, cpu, p.WorkingSet64));
                }
                catch { }
                finally { p.Dispose(); }
            }
            _prevCpu.Clear();
            foreach (var kv in cur) _prevCpu[kv.Key] = kv.Value;
            _prevTime = now;

            return list.GroupBy(x => x.name)
                       .Select(g => (name: g.Key, cpu: g.Sum(x => x.cpu), mem: g.Sum(x => x.mem)))
                       .OrderByDescending(x => x.cpu).ThenByDescending(x => x.mem)
                       .Take(7)
                       .Select(x => new ProcRow
                       {
                           Name = x.name,
                           Cpu = x.cpu.ToString("0.0") + "%",
                           Mem = (x.mem / 1048576.0).ToString("0") + " MB"
                       }).ToList();
        }

        // ---------- modes ----------

        void OnMode(object sender, RoutedEventArgs e) => RunMode((string)((Button)sender).Tag);

        public async void RunMode(string mode)
        {
            if (_modeBusy) return;
            _modeBusy = true;
            SetModeButtons(false);
            ModeStatus.Text = "מעביר למצב " + HebMode(mode) + "...";
            try
            {
                // Preferred path: flip the same HA switches Alexa uses. HA sets the lights
                // and presses the PC button, which runs Set-PcMode.ps1.
                if (HaClient.Configured)
                {
                    try
                    {
                        await HaClient.SetMode(mode);
                        ModeStatus.Text = "נשלח ל-Home Assistant. ממתין שהמחשב יתעדכן (עד כדקה)...";
                        for (int i = 0; i < 40; i++)
                        {
                            await Task.Delay(2000);
                            RefreshMode();
                            if (CurrentModeRaw() == mode)
                            {
                                ModeStatus.Text = "בוצע: מצב " + HebMode(mode) + " (מחשב + תאורה דרך HA)";
                                return;
                            }
                        }
                        ModeStatus.Text = "HA קיבל את הפקודה, אבל המחשב עדיין לא עבר למצב " + HebMode(mode)
                            + ". בדוק ב-HA את האוטומציה PC Modes.";
                        return;
                    }
                    catch (Exception ex)
                    {
                        ModeStatus.Text = "HA לא זמין (" + ex.Message + "), מריץ מקומית בלי תאורה...";
                    }
                }
                else
                {
                    ModeStatus.Text = "HA לא מחובר, מריץ מקומית בלי תאורה (כפתור 'חיבור HA' בתחתית)...";
                }

                if (!File.Exists(ModeScript))
                {
                    ModeStatus.Text = "סקריפט המצבים לא נמצא: " + ModeScript;
                    return;
                }
                int code = await Task.Run(() =>
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                        Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + ModeScript + "\" -Mode " + mode,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (var p = Process.Start(psi)) { p.WaitForExit(120000); return p.HasExited ? p.ExitCode : -1; }
                });
                ModeStatus.Text = code == 0 ? "בוצע מקומית: מצב " + HebMode(mode) + " (בלי שינוי תאורה)" : "הסקריפט הסתיים עם קוד " + code;
            }
            catch (Exception ex) { ModeStatus.Text = "שגיאה: " + ex.Message; }
            finally
            {
                _modeBusy = false;
                SetModeButtons(true);
                RefreshMode();
            }
        }

        static string CurrentModeRaw()
        {
            try { return File.Exists(ModeFile) ? File.ReadAllText(ModeFile).Trim() : ""; } catch { return ""; }
        }

        void OnAbout(object sender, RoutedEventArgs e) { new AboutWindow { Owner = this }.ShowDialog(); }
        public void ShowAbout() { new AboutWindow { Owner = IsVisible ? this : null }.ShowDialog(); }

        void OnHa(object sender, RoutedEventArgs e) { new HaSettingsWindow { Owner = this }.ShowDialog(); }

        void OnLogs(object sender, RoutedEventArgs e)
        {
            var m = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };
            void Add(string text, Action a)
            {
                var it = new MenuItem { Header = text };
                it.Click += (s, ev) => { try { a(); } catch (Exception ex) { ModeStatus.Text = "שגיאה: " + ex.Message; } };
                m.Items.Add(it);
            }
            Add("פתח תיקיית לוגים של PCWatch (קריסות, עומסים)", () => LogTools.OpenFolder(LogTools.PcWatchLogs));
            Add("פתח לוג החלפת מצבים", () => LogTools.OpenFile(LogTools.ModeLog));
            m.Items.Add(new Separator());
            Add("ייצא חבילת לוגים לקריסה (zip)", () =>
            {
                ModeStatus.Text = "אוסף לוגים...";
                string zip = LogTools.ExportBundle();
                ModeStatus.Text = "נוצר: " + zip;
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + zip + "\"") { UseShellExecute = true });
            });
            m.PlacementTarget = (UIElement)sender;
            m.IsOpen = true;
        }

        void SetModeButtons(bool on) { BtnGame.IsEnabled = BtnPhoto.IsEnabled = BtnNormal.IsEnabled = on; }

        void RefreshMode()
        {
            string m = "לא ידוע";
            try { if (File.Exists(ModeFile)) m = HebMode(File.ReadAllText(ModeFile).Trim()); } catch { }
            ModeCurrent.Text = "מצב נוכחי: " + m;
        }

        static string HebMode(string m)
        {
            switch ((m ?? "").ToLowerInvariant())
            {
                case "game": return "משחקים";
                case "photo": return "צילום";
                case "normal": return "רגיל";
                default: return string.IsNullOrEmpty(m) ? "לא ידוע" : m;
            }
        }

        // ---------- autostart ----------

        static bool IsAutoStart()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k?.GetValue(RunName) != null;
        }

        void OnAutoStartChanged(object sender, RoutedEventArgs e)
        {
            if (_loadingAutoStart) return;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (AutoStart.IsChecked == true)
                        k.SetValue(RunName, "\"" + Environment.ProcessPath + "\" --tray");
                    else
                        k.DeleteValue(RunName, false);
                }
            }
            catch (Exception ex) { ModeStatus.Text = "לא הצלחתי לעדכן הפעלה אוטומטית: " + ex.Message; }
        }

        // ---------- window ----------

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!App.Quitting) { e.Cancel = true; Hide(); }   // close button = minimize to tray
            base.OnClosing(e);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);
    }
}
