using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PCCenter
{
    public class DiskRow { public string Title { get; set; } public string Sub { get; set; } public double Percent { get; set; } public Brush Color { get; set; } }
    public class NetRow { public string Name { get; set; } public string Detail { get; set; } public string Down { get; set; } public string Up { get; set; } }

    /// <summary>Auto-detected hardware: GPU (nvidia-smi, or Windows GPU counters), all fixed disks, all active network cards.</summary>
    public partial class MainWindow
    {
        // ---------- GPU ----------
        class GpuData { public string Name; public double Util = -1, Temp = -1, Power = -1, PowerLimit = -1, MemUsed = -1, MemTotal = -1, Fan = -1, Clock = -1; }

        static readonly string NvidiaSmi = FindNvidiaSmi();
        List<PerformanceCounter> _gpuCounters;

        static string FindNvidiaSmi()
        {
            string p = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
            if (File.Exists(p)) return p;
            p = @"C:\Program Files\NVIDIA Corporation\NVSMI\nvidia-smi.exe";
            return File.Exists(p) ? p : null;
        }

        static double Num(string s)
        {
            double v; return double.TryParse((s ?? "").Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out v) ? v : -1;
        }

        GpuData ReadGpu()
        {
            if (NvidiaSmi != null)
            {
                try
                {
                    var psi = new ProcessStartInfo(NvidiaSmi,
                        "--query-gpu=name,utilization.gpu,temperature.gpu,power.draw,power.limit,memory.used,memory.total,fan.speed,clocks.gr --format=csv,noheader,nounits")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                    using (var p = Process.Start(psi))
                    {
                        string line = p.StandardOutput.ReadLine();
                        if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } }
                        var f = (line ?? "").Split(',');
                        if (f.Length >= 9)
                            return new GpuData { Name = f[0].Trim(), Util = Num(f[1]), Temp = Num(f[2]), Power = Num(f[3]), PowerLimit = Num(f[4]),
                                                 MemUsed = Num(f[5]), MemTotal = Num(f[6]), Fan = Num(f[7]), Clock = Num(f[8]) };
                    }
                }
                catch { }
            }

            // Generic fallback (AMD / Intel / no nvidia-smi): total 3D engine utilization from Windows counters.
            try
            {
                if (_gpuCounters == null)
                {
                    var cat = new PerformanceCounterCategory("GPU Engine");
                    _gpuCounters = cat.GetInstanceNames().Where(n => n.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase))
                        .Select(n => new PerformanceCounter("GPU Engine", "Utilization Percentage", n, true)).ToList();
                    foreach (var c in _gpuCounters) c.NextValue();
                    return new GpuData { Name = "GPU" };
                }
                double sum = 0;
                foreach (var c in _gpuCounters) { try { sum += c.NextValue(); } catch { } }
                return new GpuData { Name = "GPU", Util = Math.Min(100, sum) };
            }
            catch { return null; }
        }

        void ShowGpu(GpuData g)
        {
            if (g == null) { GpuTitle.Text = "Graphics card: not detected"; return; }
            GpuTitle.Text = g.Name;
            if (g.Util >= 0)
            {
                SetMeter(GpuText, GpuBar, g.Util, "%", 0x4CC38A);
                SetMeter(OvGpuText, OvGpuBar, g.Util, "%", 0x4CC38A);
            }
            GpuClock.Text = g.Clock >= 0 ? g.Clock.ToString("0") + " MHz" : "";
            if (g.Temp >= 0)
            {
                var tc = new SolidColorBrush(g.Temp >= 85 ? Color.FromRgb(0xE5, 0x5B, 0x5B)
                    : g.Temp >= 75 ? Color.FromRgb(0xE7, 0xB2, 0x4C) : Color.FromRgb(0x4C, 0xC3, 0x8A));
                GpuTemp.Text = g.Temp.ToString("0") + "°C";
                GpuTempBar.Value = Math.Min(100, g.Temp);
                GpuTempBar.Foreground = tc;
                OvTempText.Text = GpuTemp.Text;
                OvTempBar.Value = GpuTempBar.Value;
                OvTempBar.Foreground = tc;
            }
            GpuFan.Text = g.Fan >= 0 ? "Fan " + g.Fan.ToString("0") + "%" : "";
            if (g.Power >= 0)
            {
                GpuPower.Text = g.Power.ToString("0") + " W";
                GpuPowerBar.Value = g.PowerLimit > 0 ? 100 * g.Power / g.PowerLimit : 0;
                GpuPowerSub.Text = g.PowerLimit > 0 ? "of " + g.PowerLimit.ToString("0") + " W" : "";
            }
            if (g.MemTotal > 0 && g.MemUsed >= 0)
            {
                GpuMem.Text = (100 * g.MemUsed / g.MemTotal).ToString("0") + "%";
                GpuMemBar.Value = 100 * g.MemUsed / g.MemTotal;
                GpuMemSub.Text = (g.MemUsed / 1024).ToString("0.0") + " / " + (g.MemTotal / 1024).ToString("0.0") + " GB";
            }
        }

        // ---------- Disks ----------
        string _physDisksText;
        DateTime _physDisksAt = DateTime.MinValue;

        List<DiskRow> ReadDisks()
        {
            var rows = new List<DiskRow>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    if ((d.VolumeLabel ?? "").StartsWith("Google Drive", StringComparison.OrdinalIgnoreCase)) continue;   // cloud mount, not a real disk
                    double tot = d.TotalSize / 1073741824.0, free = d.AvailableFreeSpace / 1073741824.0;
                    double usedPct = 100 * (tot - free) / tot;
                    string label = string.IsNullOrEmpty(d.VolumeLabel) ? "" : "  " + d.VolumeLabel;
                    rows.Add(new DiskRow
                    {
                        Title = d.Name.TrimEnd('\\') + label,
                        Sub = free.ToString("0") + " GB free of " + tot.ToString("0") + " GB",
                        Percent = usedPct,
                        Color = new SolidColorBrush(free / tot < 0.1 ? Color.FromRgb(0xE5, 0x5B, 0x5B) : Color.FromRgb(0xB5, 0x8C, 0xF0))
                    });
                }
                catch { }
            }
            return rows;
        }

        /// <summary>Physical disks (model, type, bus, size, health) via PowerShell Get-PhysicalDisk; refreshed every 5 minutes.</summary>
        string ReadPhysicalDisks()
        {
            try
            {
                // Each physical disk with the drive letters (and labels) that live on it.
                const string script =
                    "Get-PhysicalDisk | Where-Object { $_.Size -gt 1GB -and $_.BusType -ne 'File Backed Virtual' } | ForEach-Object {" +
                    " $parts = @(Get-Partition -DiskNumber $_.DeviceId -ErrorAction SilentlyContinue | Where-Object DriveLetter);" +
                    " $dr = ($parts | ForEach-Object { $l = (Get-Volume -DriveLetter $_.DriveLetter -ErrorAction SilentlyContinue).FileSystemLabel;" +
                    " if ($l) { $_.DriveLetter + ': ' + $l } else { $_.DriveLetter + ':' } }) -join ', ';" +
                    " if (-not $dr) { $dr = '-' };" +
                    " '{0} | {1} {2} | {3} GB | {4} | {5}' -f $dr, $_.BusType, $_.MediaType, [int]($_.Size/1GB), $_.HealthStatus, $_.FriendlyName }";
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                    "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
                using (var p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(15000);
                    return o.Trim();
                }
            }
            catch { return ""; }
        }

        // ---------- Network ----------
        class NicPrev { public long Rx, Tx; public DateTime T; }
        readonly Dictionary<string, NicPrev> _nicPrev = new Dictionary<string, NicPrev>();

        static string Rate(double bytesPerSec)
        {
            double bits = bytesPerSec * 8;
            if (bits >= 1e9) return (bits / 1e9).ToString("0.00") + " Gbps";
            if (bits >= 1e6) return (bits / 1e6).ToString("0.0") + " Mbps";
            return (bits / 1e3).ToString("0") + " Kbps";
        }

        List<NetRow> ReadNics()
        {
            var rows = new List<NetRow>();
            var now = DateTime.UtcNow;
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (n.OperationalStatus != OperationalStatus.Up) continue;
                    if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    string desc = n.Description ?? "";
                    if (System.Text.RegularExpressions.Regex.IsMatch(desc + " " + n.Name, "Virtual|vEthernet|WFP|QoS|Filter|Miniport|Pseudo|Bluetooth", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;

                    var st = n.GetIPv4Statistics();
                    string down = "--", up = "--";
                    NicPrev pv;
                    if (_nicPrev.TryGetValue(n.Id, out pv))
                    {
                        double dt = Math.Max(0.1, (now - pv.T).TotalSeconds);
                        down = "↓ " + Rate((st.BytesReceived - pv.Rx) / dt);
                        up = "↑ " + Rate((st.BytesSent - pv.Tx) / dt);
                    }
                    _nicPrev[n.Id] = new NicPrev { Rx = st.BytesReceived, Tx = st.BytesSent, T = now };

                    var props = n.GetIPProperties();
                    string ip = props.UnicastAddresses.Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                                     .Select(a => a.Address.ToString()).FirstOrDefault() ?? "";
                    string gw = props.GatewayAddresses.Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                                     .Select(a => a.Address.ToString()).FirstOrDefault() ?? "";
                    string link = n.Speed > 0 ? (n.Speed >= 1000000000 ? (n.Speed / 1e9).ToString("0.#") + " Gbps" : (n.Speed / 1e6).ToString("0") + " Mbps") : "";
                    rows.Add(new NetRow
                    {
                        Name = n.Name + "  (" + desc + ")",
                        Detail = (link != "" ? "Link " + link + "   " : "") + (ip != "" ? "IP " + ip + "   " : "") + (gw != "" ? "GW " + gw : ""),
                        Down = down,
                        Up = up
                    });
                }
                catch { }
            }
            return rows;
        }

        static string FirstGateway()
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var g in n.GetIPProperties().GatewayAddresses)
                    if (g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && g.Address.ToString() != "0.0.0.0")
                        return g.Address.ToString();
            }
            return null;
        }

        public class PingRow
        {
            public string Label { get; set; } public string Host { get; set; }
            public string Avg { get; set; } public string Max { get; set; } public string Loss { get; set; }
            public Brush Dot { get; set; }
        }

        static readonly Brush Good = new SolidColorBrush(Color.FromRgb(0x4C, 0xC3, 0x8A));
        static readonly Brush Meh = new SolidColorBrush(Color.FromRgb(0xE7, 0xB2, 0x4C));
        static readonly Brush Bad = new SolidColorBrush(Color.FromRgb(0xE5, 0x5B, 0x5B));

        static async Task<PingRow> PingHost(string label, string host, int goodMs, int mehMs)
        {
            var row = new PingRow { Label = label, Host = host, Avg = "--", Max = "--", Loss = "--", Dot = Bad };
            try
            {
                using (var p = new Ping())
                {
                    var times = new List<long>(); int lost = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        var r = await p.SendPingAsync(host, 1500);
                        if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime); else lost++;
                    }
                    row.Loss = (100 * lost / 4) + "%";
                    if (times.Count > 0)
                    {
                        double avg = times.Average();
                        row.Avg = avg.ToString("0") + " ms";
                        row.Max = times.Max() + " ms";
                        row.Dot = (lost == 0 && avg <= goodMs) ? Good : (lost <= 1 && avg <= mehMs) ? Meh : Bad;
                    }
                }
            }
            catch { }
            return row;
        }

        async void OnPing(object sender, RoutedEventArgs e)
        {
            BtnPing.IsEnabled = false;
            PingNote.Text = "Checking connection...";
            PingList.ItemsSource = null;
            try
            {
                var rows = new List<PingRow>();
                string gw = FirstGateway();
                if (gw != null) rows.Add(await PingHost("Your router", gw, 5, 20));
                rows.Add(await PingHost("Cloudflare DNS", "1.1.1.1", 30, 80));
                rows.Add(await PingHost("Google DNS", "8.8.8.8", 30, 80));
                PingList.ItemsSource = rows;
                PingNote.Text = "Response time and packet loss (4 checks per target). Green = OK, yellow = slow, red = problem";
            }
            finally { BtnPing.IsEnabled = true; }
        }

        async void OnSpeed(object sender, RoutedEventArgs e)
        {
            BtnSpeed.IsEnabled = false;
            SpeedPanel.Visibility = Visibility.Visible;
            SpeedDown.Text = SpeedUp.Text = SpeedLat.Text = "--";
            try
            {
                SpeedNote.Text = "Checking response time...";
                double lat = await SpeedTest.Latency();
                SpeedLat.Text = lat.ToString("0");

                SpeedNote.Text = "Testing download (8 seconds)...";
                double down = await SpeedTest.Download(8, v => Dispatcher.BeginInvoke(new Action(() => SpeedDown.Text = v.ToString("0"))));
                SpeedDown.Text = down.ToString("0");

                SpeedNote.Text = "Testing upload (6 seconds)...";
                double up = await SpeedTest.Upload(6, v => Dispatcher.BeginInvoke(new Action(() => SpeedUp.Text = v.ToString("0"))));
                SpeedUp.Text = up.ToString("0");

                SpeedNote.Text = "Test finished at " + DateTime.Now.ToString("HH:mm") + " against a Cloudflare server";
            }
            catch (Exception ex) { SpeedNote.Text = "Test failed: " + ex.Message; }
            finally { BtnSpeed.IsEnabled = true; }
        }


        // ---------- called from the 2-second tick ----------
        bool _hwBusy;
        async Task UpdateHardware()
        {
            if (_hwBusy || !IsVisible) return;
            _hwBusy = true;
            try
            {
                var gpuTask = Task.Run(() => ReadGpu());
                var disks = ReadDisks();
                var nics = ReadNics();
                DiskList.ItemsSource = disks;
                NetList.ItemsSource = nics;
                ShowGpu(await gpuTask);

                if ((DateTime.UtcNow - _physDisksAt).TotalMinutes > 5)
                {
                    _physDisksAt = DateTime.UtcNow;
                    var t = await Task.Run(() => ReadPhysicalDisks());
                    if (!string.IsNullOrEmpty(t)) _physDisksText = t;
                    PhysDisks.Text = string.IsNullOrEmpty(_physDisksText) ? "Not available" : _physDisksText;
                }
            }
            finally { _hwBusy = false; }
        }
    }
}
