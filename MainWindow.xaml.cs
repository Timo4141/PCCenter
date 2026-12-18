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


        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        PerformanceCounter _cpu, _disk;
        readonly Dictionary<int, TimeSpan> _prevCpu = new Dictionary<int, TimeSpan>();
        DateTime _prevTime = DateTime.UtcNow;
        bool _scanning;
        bool _loadingAutoStart;

        public MainWindow()
        {
            InitializeComponent();
            WindowTheme.Apply(this);

            VersionText.Text = "PC Center v" + Assembly.GetExecutingAssembly().GetName().Version.ToString(3)
                               + "  ·  Andrey Gergusevich";

            _loadingAutoStart = true;
            AutoStart.IsChecked = IsAutoStart();
            _loadingAutoStart = false;

            if (App.Preview)
            {
                Title = "PC Center (preview)";
                VersionText.Text = "Preview: " + VersionText.Text;
                AutoStart.IsEnabled = false;
            }

            _cpu = MakeCounter("Processor Information", "% Processor Utility", "_Total")
                   ?? MakeCounter("Processor", "% Processor Time", "_Total");
            _disk = MakeCounter("PhysicalDisk", "% Disk Time", "_Total");

            InitMonitor();
            InitTools();
            InitStartup();
            InitCleanup();
            InitAdvanced();
            InitMaintenance();
            InitHistory();
            InitSystemState();
            InitUpdates();
            InitNetAdv();
            InitWidget();
            InitApi();
            InitConnectors();
            InitBrief();
            ApplyPolicyLocks();
            RenderBig();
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
            DateText.Text = now.ToString("dddd, d MMMM yyyy", new System.Globalization.CultureInfo("en-US"));

            double cpuV = _cpu == null ? 0 : Math.Min(100, _cpu.NextValue());
            SetMeter(CpuText, CpuBar, cpuV, "%", 0x4CC38A);
            SetMeter(HwCpuText, HwCpuBar, cpuV, "%", 0x4CC38A);
            SetMeter(DiskText, DiskBar, _disk == null ? 0 : Math.Min(100, _disk.NextValue()), "%", 0xE7B24C);

            var ms = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(ms))
            {
                SetMeter(RamText, RamBar, ms.dwMemoryLoad, "%", 0x5AA9F0);
                double total = ms.ullTotalPhys / 1073741824.0, used = total - ms.ullAvailPhys / 1073741824.0;
                RamSub.Text = used.ToString("0.0") + " / " + total.ToString("0.0") + " GB";
                HwRamText.Text = used.ToString("0.0") + " / " + total.ToString("0") + " GB";
                HwRamBar.Value = ms.dwMemoryLoad;
                HwRamBar.Foreground = RamBar.Foreground;
                HwRamSub.Text = ms.dwMemoryLoad + "% in use";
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
                FreeSub.Text = "of " + tot.ToString("0") + " GB";
                OvFree.Text = free.ToString("0") + " GB of " + tot.ToString("0") + " GB";
                bool lowDisk = free / tot < 0.1, hotGpu = OvTempBar.Value >= 85;
                OvWarn.Text = (lowDisk || hotGpu)
                    ? string.Join(" · ", new[] { lowDisk ? "Low free space on C:" : null, hotGpu ? "GPU hot" : null }.Where(x => x != null))
                    : "None";
                OvWarn.Foreground = (lowDisk || hotGpu) ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE7, 0xB2, 0x4C))
                                                        : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4C, 0xC3, 0x8A));
            }
            catch { }
            try { OvNet.Text = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable() ? "Connected" : "No connection"; }
            catch { OvNet.Text = "--"; }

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

        void OnAbout(object sender, RoutedEventArgs e) { new AboutWindow { Owner = this }.ShowDialog(); }
        public void ShowAbout() { new AboutWindow { Owner = IsVisible ? this : null }.ShowDialog(); }


        async void OnExportLogs(object sender, RoutedEventArgs e)
        {
            var btn = (Button)sender;
            btn.IsEnabled = false;
            LogStatus.Text = "Collecting logs...";
            try
            {
                string zip = await Task.Run(() => LogTools.ExportBundle());
                LogStatus.Text = "Created: " + zip;
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + zip + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { LogStatus.Text = "Error: " + ex.Message; }
            finally { btn.IsEnabled = true; }
        }


        // ---------- autostart ----------

        static string AutoStartMarker => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter", "autostart.on");

        static bool IsAutoStart()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k?.GetValue(RunName) != null;
        }

        /// <summary>If auto-start is on but points to another location (moved or reinstalled copy), repoint it to this copy. Also keeps a short start log to diagnose "did not start after restart".</summary>
        internal static void HealAutoStartAndLog(string[] args)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    var v = k?.GetValue(RunName) as string;
                    string want = "\"" + Environment.ProcessPath + "\" --tray";
                    bool wanted = File.Exists(AutoStartMarker);      // the user ticked "Start with Windows" at some point and never unticked it
                    if (k != null && (v != null || wanted) && !string.Equals(v, want, StringComparison.OrdinalIgnoreCase)) k.SetValue(RunName, want);
                }
            }
            catch { }
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter");
                Directory.CreateDirectory(dir);
                string f = Path.Combine(dir, "startup.log");
                var lines = File.Exists(f) ? File.ReadAllLines(f).ToList() : new List<string>();
                double upMin = Environment.TickCount64 / 60000.0;
                lines.Add(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  started with [" + string.Join(" ", args) + "]  " + upMin.ToString("0") + " min after boot  autostart=" + IsAutoStart());
                File.WriteAllLines(f, lines.Skip(Math.Max(0, lines.Count - 50)));
            }
            catch { }
        }

        void OnAutoStartChanged(object sender, RoutedEventArgs e)
        {
            if (_loadingAutoStart) return;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(AutoStartMarker));
                    if (AutoStart.IsChecked == true)
                    {
                        k.SetValue(RunName, "\"" + Environment.ProcessPath + "\" --tray");
                        File.WriteAllText(AutoStartMarker, "on");
                    }
                    else
                    {
                        k.DeleteValue(RunName, false);
                        File.Delete(AutoStartMarker);
                    }
                }
            }
            catch (Exception ex) { MessageBox.Show(this, "Could not update auto-start: " + ex.Message, "PC Center"); }
        }

        // ---------- window ----------

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!App.Quitting && !App.Preview) { e.Cancel = true; Hide(); }   // close button = minimize to tray (preview just exits)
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
