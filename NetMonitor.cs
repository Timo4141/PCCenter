using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows.Media;

namespace PCCenter
{
    /// <summary>A saved device/address that the network monitor pings.</summary>
    public class MonTarget
    {
        public string Name { get; set; }
        public string Host { get; set; }
        public bool Alert { get; set; }
    }

    /// <summary>Live state of one monitored target (bound to the monitor list).</summary>
    public class MonState : INotifyPropertyChanged
    {
        public const int MaxSamples = 60;
        static readonly Brush Grey = Frozen(0x5A, 0x5D, 0x6A), Green = Frozen(0x4C, 0xC3, 0x8A),
                              Yellow = Frozen(0xE7, 0xB2, 0x4C), Red = Frozen(0xE5, 0x5B, 0x5B);

        static Brush Frozen(byte r, byte g, byte b) { var br = new SolidColorBrush(Color.FromRgb(r, g, b)); br.Freeze(); return br; }

        public MonTarget Target { get; }
        public readonly Queue<double> Samples = new Queue<double>();   // ms, or -1 for no reply
        public int Fails;
        public bool IsDown;

        public MonState(MonTarget t) { Target = t; }

        public string Name => Target.Name;
        public string Host => Target.Host;
        public bool Alert
        {
            get => Target.Alert;
            set { Target.Alert = value; Raise(nameof(Alert)); }
        }

        Brush _dot = Grey; public Brush Dot { get => _dot; private set { _dot = value; Raise(nameof(Dot)); } }
        string _lat = "--"; public string Lat { get => _lat; private set { _lat = value; Raise(nameof(Lat)); } }
        string _up = "--"; public string Up { get => _up; private set { _up = value; Raise(nameof(Up)); } }
        PointCollection _points = new PointCollection(); public PointCollection Points { get => _points; private set { _points = value; Raise(nameof(Points)); } }

        /// <summary>Adds one ping result and refreshes the dot, texts and sparkline.</summary>
        public void AddSample(double ms)
        {
            Samples.Enqueue(ms);
            while (Samples.Count > MaxSamples) Samples.Dequeue();
            Fails = ms < 0 ? Fails + 1 : 0;

            Lat = ms >= 0 ? ms.ToString("0") + " ms" : "No reply";
            double ok = Samples.Count(x => x >= 0);
            Up = (100 * ok / Samples.Count).ToString("0") + "%";

            Dot = Fails >= 1 ? Red
                : (ms > 150 || ok / Samples.Count < 0.9) ? Yellow
                : Green;

            var pc = new PointCollection();
            int n = Samples.Count, i = 0;
            foreach (var s in Samples)
            {
                double x = i * 140.0 / (MaxSamples - 1);
                double y = s < 0 ? 22 : 22 - Math.Min(s, 200) / 200.0 * 20;
                pc.Add(new System.Windows.Point(x, y));
                i++;
            }
            pc.Freeze();
            Points = pc;
        }

        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>Saves the monitored list as JSON in the user's profile (no secrets stored).</summary>
    public static class MonStore
    {
        static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter",
            App.Preview ? "monitor-preview.json" : "monitor.json");

        public static List<MonTarget> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var list = JsonSerializer.Deserialize<List<MonTarget>>(File.ReadAllText(FilePath));
                    if (list != null && list.Count > 0) return list;
                }
            }
            catch { }
            return Defaults();
        }

        public static void Save(IEnumerable<MonTarget> items)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonSerializer.Serialize(items.ToList(), new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        static List<MonTarget> Defaults()
        {
            var list = new List<MonTarget>();
            string gw = Gateway();
            if (gw != null) list.Add(new MonTarget { Name = "Router", Host = gw });
            list.Add(new MonTarget { Name = "Cloudflare DNS", Host = "1.1.1.1" });
            list.Add(new MonTarget { Name = "Google DNS", Host = "8.8.8.8" });
            return list;
        }

        static string Gateway()
        {
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var g in nic.GetIPProperties().GatewayAddresses)
                        if (g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && g.Address.ToString() != "0.0.0.0")
                            return g.Address.ToString();
                }
            }
            catch { }
            return null;
        }
    }
}
