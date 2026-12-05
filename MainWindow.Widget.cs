using System;
using System.Collections.Generic;
using System.Linq;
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
        }
        static readonly List<WItem> WItems = new List<WItem>
        {
            new WItem { Key = "cpu",  Group = "סקירה", Tab = "סקירה", Label = "מעבד",          Get = m => m.CpuText.Text, Num = m => m.CpuBar.Value, Color = 0x4CC38A },
            new WItem { Key = "ram",  Group = "סקירה", Tab = "סקירה", Label = "זיכרון",         Get = m => m.RamText.Text + "  " + m.RamSub.Text, Num = m => m.RamBar.Value, Color = 0x5AA9F0 },
            new WItem { Key = "disk", Group = "סקירה", Tab = "דיסקים", Label = "פעילות דיסק",   Get = m => m.DiskText.Text, Num = m => m.DiskBar.Value, Color = 0xE7B24C },
            new WItem { Key = "free", Group = "סקירה", Tab = "דיסקים", Label = "מקום פנוי ב-C:", Get = m => m.FreeText.Text, Num = m => m.FreeBar.Value, Color = 0xB58CF0 },
            new WItem { Key = "net",  Group = "סקירה", Tab = "רשת",    Label = "רשת",           Get = m => m.OvNet.Text },
            new WItem { Key = "procs",Group = "סקירה", Tab = "סקירה", Label = "תהליכים מובילים", Get = m => m.TopProcs() },
            new WItem { Key = "hist", Group = "סקירה", Tab = "סקירה", Label = "גרף עומס 24 שעות", Get = m => "" },
            new WItem { Key = "warn", Group = "סקירה", Tab = "לוגים", Label = "אזהרות והתראות", Get = m => m.OvWarn.Text },
            new WItem { Key = "gpu",  Group = "חומרה", Tab = "חומרה", Label = "עומס GPU",        Get = m => m.OvGpuText.Text, Num = m => m.OvGpuBar.Value, Color = 0x4CC38A },
            new WItem { Key = "gput", Group = "חומרה", Tab = "חומרה", Label = "טמפרטורת GPU",    Get = m => m.OvTempText.Text, Num = m => m.OvTempBar.Value, Color = 0xE5845B },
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
                if ((ti.Header as string) == header) { Tabs.SelectedItem = ti; break; }
        }

        void InitWidget()
        {
            WidgetItemsPanel.Children.Clear();
            foreach (var g in WItems.GroupBy(x => x.Group))
            {
                WidgetItemsPanel.Children.Add(new TextBlock { Text = "לשונית " + g.Key, Foreground = (Brush)FindResource("Dim"), FontSize = 12, Margin = new Thickness(0, 8, 0, 2) });
                foreach (var it in g)
                {
                    var cb = new CheckBox { Content = it.Label, Tag = it.Key, Foreground = (Brush)FindResource("Fg"), Margin = new Thickness(0, 2, 0, 0), IsChecked = _adv.WidgetItems.Contains(it.Key) };
                    cb.Checked += OnWidgetItem; cb.Unchecked += OnWidgetItem;
                    WidgetItemsPanel.Children.Add(cb);
                }
            }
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
            _adv.WidgetItems = WidgetItemsPanel.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
            SaveAdv();
            if (_widget != null) BuildWidgetRows();
        }

        void ShowWidget()
        {
            if (_widget != null) { BuildWidgetRows(); return; }
            _widgetRows = new StackPanel();
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x16, 0x19, 0x20)), CornerRadius = new CornerRadius(10),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x3A)), BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8), Child = _widgetRows
            };
            _widget = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                FlowDirection = FlowDirection.RightToLeft, Content = border, Foreground = (Brush)FindResource("Fg"), MinWidth = 200,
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
                    if (d is FrameworkElement fe && fe.Tag is string tg && tg.StartsWith("tab:")) { tab = tg.Substring(4); break; }
                double l0 = _widget.Left, t0 = _widget.Top;
                try { _widget.DragMove(); } catch { }
                bool moved = Math.Abs(_widget.Left - l0) > 3 || Math.Abs(_widget.Top - t0) > 3;
                if (moved) { _adv.WidgetLeft = _widget.Left; _adv.WidgetTop = _widget.Top; SaveAdv(); }
                else if (tab != null) OpenTab(tab);
            };
            var menu = new ContextMenu();
            var open = new MenuItem { Header = "פתח את PC Center" };
            open.Click += (s, e) => OpenTab("סקירה");
            var close = new MenuItem { Header = "הסתר ווידג׳ט" };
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
                var it = WItems.FirstOrDefault(x => x.Key == k); if (it == null) continue;
                var r = new WRow();
                if (!_wbuf.TryGetValue(k, out r.Buf)) { r.Buf = new List<double>(); _wbuf[k] = r.Buf; }
                var box = new StackPanel { Margin = new Thickness(0, 3, 0, 5), Background = Brushes.Transparent, Cursor = Cursors.Hand, Tag = "tab:" + it.Tab, ToolTip = "לחץ לפתיחה בלשונית " + it.Tab };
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
                else if (k == "hist") { r.Val.Text = "הפעל תצוגה מורחבת"; }
                _wrows[k] = r;
                _widgetRows.Children.Add(box);
            }
            UpdateWidget();
        }

        void UpdateWidget()
        {
            if (_widget == null) return;
            foreach (var kv in _wrows)
            {
                var it = WItems.FirstOrDefault(x => x.Key == kv.Key); if (it == null) continue;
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
                        r.Extra.Text = "3 דקות אחרונות: ממוצע ‎" + r.Buf.Average().ToString("0") + " · שיא ‎" + r.Buf.Max().ToString("0");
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
