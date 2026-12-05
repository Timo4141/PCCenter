using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PCCenter
{
    /// <summary>Small always-on-top desktop widget: user-selected live values with optional graphs; click a row to open its tab.</summary>
    public partial class MainWindow
    {
        class WItem
        {
            public string Key, Label, Group, Tab; public Func<MainWindow, string> Get;
            public Func<MainWindow, double> Num;     // 0-100 value for the live graph (null = text only)
            public uint Color = 0x4CC38A;
            public Func<MainWindow, string> Extra;   // overrides the default average/peak line
        }
        static readonly List<WItem> WItems = new List<WItem>
        {
            new WItem { Key = "cpu",  Group = "Overview", Tab = "Overview", Label = "CPU",          Get = m => m.CpuText.Text, Num = m => m.CpuBar.Value, Color = 0x4CC38A },
            new WItem { Key = "ram",  Group = "Overview", Tab = "Overview", Label = "Memory",         Get = m => m.RamText.Text + "  " + m.RamSub.Text, Num = m => m.RamBar.Value, Color = 0x5AA9F0 },
            new WItem { Key = "disk", Group = "Overview", Tab = "Disks", Label = "Disk activity",   Get = m => m.DiskText.Text, Num = m => m.DiskBar.Value, Color = 0xE7B24C },
            new WItem { Key = "free", Group = "Overview", Tab = "Disks", Label = "Free space on C:", Get = m => m.FreeText.Text, Num = m => m.FreeBar.Value, Color = 0xB58CF0 },
            new WItem { Key = "net",  Group = "Overview", Tab = "Network", Label = "Network",           Get = m => m.OvNet.Text },
            new WItem { Key = "procs",Group = "Overview", Tab = "Overview", Label = "Top processes", Get = m => m.TopProcs() },
            new WItem { Key = "hist", Group = "Overview", Tab = "Overview", Label = "24-hour load graph", Get = m => "" },
            new WItem { Key = "warn", Group = "Overview", Tab = "Logs", Label = "Warnings and alerts", Get = m => m.OvWarn.Text },
            new WItem { Key = "gpu",  Group = "Hardware", Tab = "Hardware", Label = "GPU load",        Get = m => m.OvGpuText.Text, Num = m => m.OvGpuBar.Value, Color = 0x4CC38A },
            new WItem { Key = "gput", Group = "Hardware", Tab = "Hardware", Label = "GPU temperature",    Get = m => m.OvTempText.Text, Num = m => m.OvTempBar.Value, Color = 0xE5845B },
        };

        class WRow { public TextBlock Val, Extra; public Canvas Graph; public List<double> Buf = new List<double>(); }

        Window _widget;
        StackPanel _widgetRows;
        DispatcherTimer _widgetTimer;
        readonly Dictionary<string, WRow> _wrows = new Dictionary<string, WRow>();
        readonly Dictionary<string, List<double>> _wbuf = new Dictionary<string, List<double>>();
        const int WBuf = 90;     // 90 samples x 2 s = 3 minutes

        string TopProcs()
        {
            var rows = ProcList.ItemsSource as IEnumerable<ProcRow>;
            if (rows == null) return "";
            return string.Join("\n", rows.Take(3).Select(r => r.Name + "  " + r.Cpu + "  " + r.Mem));
        }

        /// <summary>Brings the main window forward on the given tab (header text).</summary>
        public void OpenTab(string header)
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            foreach (TabItem ti in Tabs.Items.OfType<TabItem>())
                if (string.Equals(ti.Header as string, header, StringComparison.OrdinalIgnoreCase)) { Tabs.SelectedItem = ti; break; }
        }

        // ---- network items (dynamic): one per active adapter, one per monitored target ----
        static bool IsRealNic(NetworkInterface n)
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback
                || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) return false;
            // skip Windows filter-driver bindings that show up as extra adapters
            string nm = n.Name ?? "";
            if (nm.Contains("-WFP") || nm.Contains("-QoS") || nm.Contains("-Virtual Filtering") || nm.Contains("-Hyper-V") || nm.Contains("Filter-")) return false;
            try { return n.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254.")); }
            catch { return false; }
        }

        /// <summary>Adapters worth listing in the picker: real adapters, connected or not (filter-driver bindings and Wi-Fi Direct are hidden).</summary>
        static bool IsListedNic(NetworkInterface n)
        {
            if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) return false;
            string nm = n.Name ?? "";
            if (nm.Contains("-WFP") || nm.Contains("-QoS") || nm.Contains("-Virtual Filtering") || nm.Contains("-Hyper-V") || nm.Contains("Filter-") || nm.StartsWith("Local Area Connection*") || nm.Contains("Filter") || nm.Contains("Kernel Debugger")) return false;
            return n.OperationalStatus != OperationalStatus.Up || IsRealNic(n);
        }

        static bool KeepNicKey(string key)
        {
            if (!key.StartsWith("nic:")) return false;
            try
            {
                var n = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => x.Id == key.Substring(4));
                return n != null && n.OperationalStatus != OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel && !(n.Name ?? "").Contains("-");
            }
            catch { return false; }
        }

        readonly Dictionary<string, (long rx, long tx, DateTime t)> _wNicPrev = new Dictionary<string, (long, long, DateTime)>();
        readonly Dictionary<string, (double down, double up)> _nicRate = new Dictionary<string, (double, double)>();   // Mbit/s

        void SampleNics()
        {
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(IsRealNic))
                {
                    var s = n.GetIPv4Statistics(); var now = DateTime.UtcNow;
                    if (_wNicPrev.TryGetValue(n.Id, out var p))
                    {
                        double dt = Math.Max(0.5, (now - p.t).TotalSeconds);
                        _nicRate[n.Id] = ((s.BytesReceived - p.rx) * 8 / 1e6 / dt, (s.BytesSent - p.tx) * 8 / 1e6 / dt);
                    }
                    _wNicPrev[n.Id] = (s.BytesReceived, s.BytesSent, now);
                }
            }
            catch { }
        }

        WItem FindWItem(string key)
        {
            var it = WItems.FirstOrDefault(x => x.Key == key);
            if (it != null) return it;
            if (key.StartsWith("nic:"))
            {
                string id = key.Substring(4);
                var ni = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Id == id);
                string name = ni != null ? ni.Name : "Adapter not connected";
                double speed = ni != null && ni.Speed > 0 ? ni.Speed / 1e6 : 1000;
                return new WItem
                {
                    Key = key, Tab = "Network", Label = "Adapter: " + (name.Length > 26 ? name.Substring(0, 26) + "…" : name), Color = 0x5AA9F0,
                    Get = m => m._nicRate.TryGetValue(id, out var r) && ni != null && IsRealNic(ni) ? "↓" + r.down.ToString("0.0") + "  ↑" + r.up.ToString("0.0") + " Mbps" : (ni != null && IsRealNic(ni) ? "Measuring..." : "Not connected"),
                    Num = m => m._nicRate.TryGetValue(id, out var r) ? Math.Min(100, Math.Max(r.down, r.up) / speed * 100 * 4) : 0,   // x4 so light traffic is visible
                    Extra = m => "Link speed " + speed.ToString("0") + " Mbps · peak " + (m._wbuf.TryGetValue(key, out var b) && b.Count > 0 ? (b.Max() / 4 / 100 * speed).ToString("0.0") : "0") + " Mbps"
                };
            }
            if (key.StartsWith("mon:") || key.StartsWith("lat:") || key.StartsWith("loss:"))
            {
                bool isLoss = key.StartsWith("loss:");
                string host = key.Substring(key.IndexOf(':') + 1);
                string nm = _mon.FirstOrDefault(x => x.Host == host)?.Name ?? host;
                if (isLoss)
                    return new WItem
                    {
                        Key = key, Tab = "Network", Label = "Packet loss: " + nm, Color = 0xE5845B,
                        Get = m => { var s = m._mon.FirstOrDefault(x => x.Host == host); return s == null ? "Not monitored" : Loss(s) + "%"; },
                        Num = m => { var s = m._mon.FirstOrDefault(x => x.Host == host); return s == null || s.Samples.Count == 0 ? 0 : double.Parse(Loss(s)); },
                        Extra = m => { var s = m._mon.FirstOrDefault(x => x.Host == host); return s == null ? "" : "Packet loss over the last " + s.Samples.Count + " checks (one check every 5 seconds)"; }
                    };
                return new WItem
                {
                    Key = key, Tab = "Network", Label = "Latency: " + nm, Color = 0xE7B24C,
                    Get = m => { var s = m._mon.FirstOrDefault(x => x.Host == host); return s == null ? "Not monitored" : s.Lat; },
                    Num = m => { var s = m._mon.FirstOrDefault(x => x.Host == host); if (s == null || s.Samples.Count == 0) return 0; double v = s.Samples.Last(); return v < 0 ? 100 : Math.Min(100, v / 2.0); },   // 200 ms = full height
                    Extra = m =>
                    {
                        var s = m._mon.FirstOrDefault(x => x.Host == host); if (s == null) return "";
                        var ok = s.Samples.Where(x => x >= 0).ToList();
                        return "Latency: avg " + (ok.Count > 0 ? ok.Average().ToString("0") : "-") + " ms · peak " + (ok.Count > 0 ? ok.Max().ToString("0") : "-") + " ms";
                    }
                };
            }
            return null;
        }

        static string Loss(MonState s)
        {
            if (s.Samples.Count == 0) return "0";
            return (100.0 * s.Samples.Count(x => x < 0) / s.Samples.Count).ToString("0");
        }

        void BuildWidgetPanel()
        {
            WidgetItemsPanel.Children.Clear();
            Action<WItem> add = it =>
            {
                var cb = new CheckBox { Content = new TextBlock { Text = it.Label, TextWrapping = TextWrapping.Wrap }, Tag = it.Key, Foreground = (Brush)FindResource("Fg"), Margin = new Thickness(0, 2, 0, 0), IsChecked = _adv.WidgetItems.Contains(it.Key) };
                cb.Checked += OnWidgetItem; cb.Unchecked += OnWidgetItem;
                WidgetItemsPanel.Children.Add(cb);
            };
            Action<string> head = t => WidgetItemsPanel.Children.Add(new TextBlock { Text = t, Foreground = (Brush)FindResource("Dim"), FontSize = 12, Margin = new Thickness(0, 8, 0, 2) });
            foreach (var g in WItems.GroupBy(x => x.Group)) { head(g.Key + " tab"); foreach (var it in g) add(it); }
            head("Network tab: adapters, download and upload speed (gray = not connected)");
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(IsListedNic).OrderBy(x => x.OperationalStatus != OperationalStatus.Up))
                {
                    add(FindWItem("nic:" + n.Id)); { var ncb = (CheckBox)WidgetItemsPanel.Children[WidgetItemsPanel.Children.Count - 1]; ((TextBlock)ncb.Content).Text = "Adapter: " + n.Name; ncb.ToolTip = "Adapter: " + n.Name; }
                    if (!IsRealNic(n)) { var cb = (CheckBox)WidgetItemsPanel.Children[WidgetItemsPanel.Children.Count - 1]; cb.Foreground = (Brush)FindResource("Dim"); cb.Opacity = 0.55; cb.ToolTip = "Not connected"; }
                }
            }
            catch { }
            head("Network tab: monitoring targets. For each target you can choose Latency and Packet loss");
            if (_mon.Count == 0) WidgetItemsPanel.Children.Add(new TextBlock { Text = "No targets are monitored. Add them in the Network tab, Monitoring.", Foreground = (Brush)FindResource("Dim"), FontSize = 12 });
            foreach (var s in _mon) { add(FindWItem("lat:" + s.Host)); add(FindWItem("loss:" + s.Host)); }
        }

        void InitWidget()
        {
            _adv.WidgetItems.RemoveAll(k => k.StartsWith("nic:") && !NetworkInterface.GetAllNetworkInterfaces().Any(n => "nic:" + n.Id == k && IsListedNic(n)));   // drop stale adapter keys
            for (int i = 0; i < _adv.WidgetItems.Count; i++) if (_adv.WidgetItems[i].StartsWith("mon:")) _adv.WidgetItems[i] = "lat:" + _adv.WidgetItems[i].Substring(4);
            BuildWidgetPanel();
            Tabs.SelectionChanged += (s, e) => { if (e.OriginalSource == Tabs && Tabs.SelectedItem is TabItem ti && ((ti.Header as string) == "Advanced" || (ti.Header as string) == "מתקדם")) { _loadingAdv = true; BuildWidgetPanel(); _loadingAdv = false; } };
            _loadingAdv = true; WidgetOn.IsChecked = _adv.WidgetOn; WidgetWide.IsChecked = _adv.WidgetWide; _loadingAdv = false;
            if (_adv.WidgetOn && _adv.WidgetItems.Count > 0) ShowWidget();
        }

        void OnWidgetWide(object sender, RoutedEventArgs e)
        {
            if (_loadingAdv) return;
            _adv.WidgetWide = WidgetWide.IsChecked == true;
            SaveAdv();
            if (_widget != null) BuildWidgetRows();
        }

        void OnWidgetOn(object sender, RoutedEventArgs e)
        {
            if (_loadingAdv) return;
            _adv.WidgetOn = WidgetOn.IsChecked == true;
            SaveAdv();
            if (_adv.WidgetOn)
            {
                if (_adv.WidgetItems.Count == 0)
                    foreach (var k in new[] { "cpu", "ram", "free", "warn" }) _adv.WidgetItems.Add(k);
                _loadingAdv = true;
                foreach (CheckBox cb in WidgetItemsPanel.Children.OfType<CheckBox>()) cb.IsChecked = _adv.WidgetItems.Contains((string)cb.Tag);
                _loadingAdv = false;
                SaveAdv(); ShowWidget();
            }
            else CloseWidget();
        }

        void OnWidgetItem(object sender, RoutedEventArgs e)
        {
            if (_loadingAdv) return;
            var shown = new HashSet<string>(WidgetItemsPanel.Children.OfType<CheckBox>().Select(c => (string)c.Tag));
            var keep = _adv.WidgetItems.Where(k => !shown.Contains(k) && (k.StartsWith("lat:") || k.StartsWith("loss:") || KeepNicKey(k)));   // e.g. an adapter that is unplugged right now
            _adv.WidgetItems = keep.Concat(WidgetItemsPanel.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag)).ToList();
            SaveAdv();
            if (_widget != null) BuildWidgetRows();
        }

        void ShowWidget()
        {
            if (_widget != null) { BuildWidgetRows(); return; }
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 2), LastChildFill = true };
            Func<string, string, string, TextBlock> hbtn = (txt, tag, tip) => new TextBlock { Text = txt, Tag = tag, ToolTip = tip, Cursor = Cursors.Hand, FontSize = 14, Foreground = (Brush)FindResource("Dim"), Padding = new Thickness(6, 0, 6, 2), Background = Brushes.Transparent };
            var bClose = hbtn("✕", "act:close", "Close widget"); DockPanel.SetDock(bClose, Dock.Left);
            var bOpen = hbtn("↗", "act:open", "Open PC Center"); DockPanel.SetDock(bOpen, Dock.Left);
            bClose.MouseEnter += (s, e) => bClose.Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x5B, 0x5B));
            bClose.MouseLeave += (s, e) => bClose.Foreground = (Brush)FindResource("Dim");
            hdr.Children.Add(bClose); hdr.Children.Add(bOpen);
            hdr.Children.Add(new TextBlock { Text = "PC Center", Foreground = (Brush)FindResource("Dim"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
            _widgetRows = new StackPanel();
            var wroot = new StackPanel(); wroot.Children.Add(hdr); wroot.Children.Add(_widgetRows);
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x16, 0x19, 0x20)), CornerRadius = new CornerRadius(10),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x3A)), BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8), Child = wroot
            };
            _widget = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                FlowDirection = FlowDirection.LeftToRight, Content = border, Foreground = (Brush)FindResource("Fg"), MinWidth = 200,
                WindowStartupLocation = WindowStartupLocation.Manual
            };
            double l = _adv.WidgetLeft, t = _adv.WidgetTop;
            if (l < 0 || t < 0 || l > SystemParameters.VirtualScreenWidth - 60 || t > SystemParameters.VirtualScreenHeight - 40)
            { l = SystemParameters.WorkArea.Right - 260; t = 60; }
            _widget.Left = l; _widget.Top = t;
            // drag the window; a click without movement opens the app on the row's tab
            _widget.PreviewMouseLeftButtonDown += (s, e) =>
            {
                var start = _widget.PointToScreen(e.GetPosition(_widget));
                string tab = null;
                for (DependencyObject d = e.OriginalSource as DependencyObject; d != null; d = (d as FrameworkElement)?.Parent ?? System.Windows.Media.VisualTreeHelper.GetParent(d))
                    if (d is FrameworkElement fe && fe.Tag is string tg && (tg.StartsWith("tab:") || tg.StartsWith("act:"))) { tab = tg; break; }
                double l0 = _widget.Left, t0 = _widget.Top;
                try { _widget.DragMove(); } catch { }
                bool moved = Math.Abs(_widget.Left - l0) > 3 || Math.Abs(_widget.Top - t0) > 3;
                if (moved) { _adv.WidgetLeft = _widget.Left; _adv.WidgetTop = _widget.Top; SaveAdv(); }
                else if (tab == "act:close") WidgetOn.IsChecked = false;
                else if (tab == "act:open") OpenTab("Overview");
                else if (tab != null) OpenTab(tab.Substring(4));
            };
            var menu = new ContextMenu();
            var open = new MenuItem { Header = "Open PC Center" };
            open.Click += (s, e) => OpenTab("Overview");
            var close = new MenuItem { Header = "Hide widget" };
            close.Click += (s, e) => { WidgetOn.IsChecked = false; };
            menu.Items.Add(open); menu.Items.Add(close);
            _widget.ContextMenu = menu;
            _widget.Show();
            BuildWidgetRows();
            _widgetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _widgetTimer.Tick += (s, e) => UpdateWidget();
            _widgetTimer.Start();
        }

        void CloseWidget()
        {
            _widgetTimer?.Stop(); _widgetTimer = null;
            if (_widget != null) { var w = _widget; _widget = null; w.Close(); }
        }

        void BuildWidgetRows()
        {
            _widgetRows.Children.Clear(); _wrows.Clear();
            bool wide = _adv.WidgetWide;
            foreach (var k in _adv.WidgetItems)
            {
                var it = FindWItem(k); if (it == null) continue;
                var r = new WRow();
                if (!_wbuf.TryGetValue(k, out r.Buf)) { r.Buf = new List<double>(); _wbuf[k] = r.Buf; }
                var box = new StackPanel { Margin = new Thickness(0, 3, 0, 5), Background = Brushes.Transparent, Cursor = Cursors.Hand, Tag = "tab:" + it.Tab, ToolTip = "Click to open the " + it.Tab + " tab" };
                var dp = new DockPanel { LastChildFill = true };
                dp.Children.Add(new TextBlock { Text = it.Label + "  ", Foreground = (Brush)FindResource("Dim"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                r.Val = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Left, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(12, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
                dp.Children.Add(r.Val);
                box.Children.Add(dp);
                if (k == "procs" || (wide && it.Num != null) || (wide && k == "hist"))
                {
                    if (k == "procs") { r.Extra = null; r.Val.Visibility = Visibility.Collapsed; var procTxt = new TextBlock { FontSize = 12, Foreground = (Brush)FindResource("Fg"), FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) }; r.Extra = procTxt; box.Children.Add(procTxt); }
                    else
                    {
                        r.Graph = new Canvas { Height = k == "hist" ? 60 : 30, Width = 220, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 3, 0, 0), Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)) };
                        box.Children.Add(r.Graph);
                        if (k != "hist") { r.Extra = new TextBlock { FontSize = 11, Foreground = (Brush)FindResource("Dim"), Margin = new Thickness(0, 2, 0, 0) }; box.Children.Add(r.Extra); }
                    }
                }
                else if (k == "hist") { r.Val.Text = "Enable expanded view"; }
                _wrows[k] = r;
                _widgetRows.Children.Add(box);
            }
            UpdateWidget();
        }

        void UpdateWidget()
        {
            if (_widget == null) return;
            SampleNics();
            foreach (var kv in _wrows)
            {
                var it = FindWItem(kv.Key); if (it == null) continue;
                var r = kv.Value;
                if (kv.Key == "procs") { if (r.Extra != null) r.Extra.Text = it.Get(this); continue; }
                if (kv.Key == "hist") { if (r.Graph != null) DrawWidgetHistory(r.Graph); continue; }
                r.Val.Text = it.Get(this);
                if (it.Num != null)
                {
                    r.Buf.Add(it.Num(this)); if (r.Buf.Count > WBuf) r.Buf.RemoveAt(0);
                    if (r.Graph != null)
                    {
                        DrawSpark(r.Graph, r.Buf, it.Color);
                        r.Extra.Text = it.Extra != null ? it.Extra(this) : "Last 3 minutes: avg " + r.Buf.Average().ToString("0") + " · peak " + r.Buf.Max().ToString("0");
                    }
                }
            }
        }

        static void DrawSpark(Canvas c, List<double> buf, uint rgb)
        {
            c.Children.Clear();
            if (buf.Count < 2) return;
            var col = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            var pl = new System.Windows.Shapes.Polyline { Stroke = new SolidColorBrush(col), StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
            for (int i = 0; i < buf.Count; i++)
                pl.Points.Add(new Point(c.Width * i / (WBuf - 1.0), c.Height - 2 - (c.Height - 4) * Math.Max(0, Math.Min(100, buf[i])) / 100.0));
            c.Children.Add(pl);
        }

        void DrawWidgetHistory(Canvas c)
        {
            c.Children.Clear();
            var from = DateTime.Now.AddHours(-24);
            var pts = _hist.Where(x => x.T >= from).ToList();
            if (pts.Count < 2) return;
            double span = (DateTime.Now - from).TotalSeconds;
            foreach (var (sel, col) in new (Func<HistPoint, double>, Color)[] { (p => p.Cpu, Color.FromRgb(0x4C, 0xC3, 0x8A)), (p => p.Ram, Color.FromRgb(0x5A, 0xA9, 0xF0)) })
            {
                var pl = new System.Windows.Shapes.Polyline { Stroke = new SolidColorBrush(col), StrokeThickness = 1.3 };
                foreach (var p in pts) pl.Points.Add(new Point(c.Width * (p.T - from).TotalSeconds / span, c.Height - 2 - (c.Height - 4) * Math.Max(0, Math.Min(100, sel(p))) / 100.0));
                c.Children.Add(pl);
            }
        }
    }
}
