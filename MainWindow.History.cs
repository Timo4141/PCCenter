using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using System.Windows.Threading;

namespace PCCenter
{
    /// <summary>Local metrics history (CPU, RAM, free space on C:), one sample per minute, kept 7 days.</summary>
    public partial class MainWindow
    {
        struct HistPoint { public DateTime T; public double Cpu, Ram, Free; }
        readonly List<HistPoint> _hist = new List<HistPoint>();
        DispatcherTimer _histTimer;
        int _histHours = 24;
        static readonly string HistFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter",
            App.Preview ? "history-preview.csv" : "history.csv");

        void InitHistory()
        {
            LoadHistory();
            UpdateHistButtons();
            _histTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _histTimer.Tick += (s, e) => SampleHistory();
            _histTimer.Start();
            SampleHistory();
            HistCanvas.SizeChanged += (s, e) => DrawHistory();
        }

        void LoadHistory()
        {
            try
            {
                if (!File.Exists(HistFile)) return;
                var cut = DateTime.Now.AddDays(-7);
                foreach (var l in File.ReadAllLines(HistFile))
                {
                    var p = l.Split(',');
                    if (p.Length < 4 || !long.TryParse(p[0], out var tk)) continue;
                    var t = new DateTime(tk);
                    if (t < cut) continue;
                    var ci = System.Globalization.CultureInfo.InvariantCulture;
                    _hist.Add(new HistPoint { T = t, Cpu = double.Parse(p[1], ci), Ram = double.Parse(p[2], ci), Free = double.Parse(p[3], ci) });
                }
                File.WriteAllLines(HistFile, _hist.Select(Row));   // trims old rows
            }
            catch { }
        }

        static string Row(HistPoint h)
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            return h.T.Ticks + "," + h.Cpu.ToString("0.#", ci) + "," + h.Ram.ToString("0.#", ci) + "," + h.Free.ToString("0.#", ci);
        }

        void SampleHistory()
        {
            try
            {
                double cpu = _cpu == null ? 0 : Math.Min(100, _cpu.NextValue());
                var ms = new MEMORYSTATUSEX(); GlobalMemoryStatusEx(ms);
                var d = new DriveInfo("C");
                var h = new HistPoint { T = DateTime.Now, Cpu = cpu, Ram = ms.dwMemoryLoad, Free = d.AvailableFreeSpace / 1073741824.0 };
                _hist.Add(h);
                var cut = DateTime.Now.AddDays(-7);
                _hist.RemoveAll(x => x.T < cut);
                Directory.CreateDirectory(Path.GetDirectoryName(HistFile));
                File.AppendAllText(HistFile, Row(h) + Environment.NewLine);
                DrawHistory();
            }
            catch { }
        }

        void OnHistRange(object sender, RoutedEventArgs e)
        {
            _histHours = int.Parse((string)((Button)sender).Tag);
            UpdateHistButtons();
            DrawHistory();
        }

        void UpdateHistButtons()
        {
            var on = new SolidColorBrush(Color.FromRgb(0x4C, 0xC3, 0x8A));
            if (HistBtn24 != null) { HistBtn24.BorderBrush = _histHours == 24 ? on : null; HistBtn24.BorderThickness = new Thickness(_histHours == 24 ? 2 : 1); }
            if (HistBtn168 != null) { HistBtn168.BorderBrush = _histHours == 168 ? on : null; HistBtn168.BorderThickness = new Thickness(_histHours == 168 ? 2 : 1); }
        }

        void DrawHistory()
        {
            if (HistCanvas == null) return;
            HistCanvas.Children.Clear();
            double w = HistCanvas.ActualWidth, hgt = HistCanvas.ActualHeight;
            if (w < 50 || hgt < 30) return;
            var from = DateTime.Now.AddHours(-_histHours);
            var pts = _hist.Where(x => x.T >= from).ToList();
            HistInfo.Text = pts.Count < 2 ? "Not enough data yet. Data is collected every minute while the app is running."
                : "CPU average " + pts.Average(x => x.Cpu).ToString("0") + "% · peak " + pts.Max(x => x.Cpu).ToString("0")
                  + "% · RAM average " + pts.Average(x => x.Ram).ToString("0") + "% · peak " + pts.Max(x => x.Ram).ToString("0") + "% · " + pts.Count + " samples";
            foreach (var y in new[] { 0.25, 0.5, 0.75 })
                HistCanvas.Children.Add(new System.Windows.Shapes.Line { X1 = 0, X2 = w, Y1 = hgt * y, Y2 = hgt * y, Stroke = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), StrokeThickness = 1 });
            if (pts.Count < 2) return;
            double span = (DateTime.Now - from).TotalSeconds;
            System.Windows.Shapes.Polyline Make(Func<HistPoint, double> sel, Color c)
            {
                var pl = new System.Windows.Shapes.Polyline { Stroke = new SolidColorBrush(c), StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
                foreach (var p in pts)
                    pl.Points.Add(new Point(w * (p.T - from).TotalSeconds / span, hgt - hgt * Math.Max(0, Math.Min(100, sel(p))) / 100.0));
                return pl;
            }
            HistCanvas.Children.Add(Make(p => p.Cpu, Color.FromRgb(0x4C, 0xC3, 0x8A)));
            HistCanvas.Children.Add(Make(p => p.Ram, Color.FromRgb(0x5A, 0xA9, 0xF0)));
        }
    }
}
