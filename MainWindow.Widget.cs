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
    /// <summary>Small always-on-top desktop widget showing user-selected live values, grouped by app tab.</summary>
    public partial class MainWindow
    {
        class WItem { public string Key, Label, Group; public Func<MainWindow, string> Get; }
        static readonly List<WItem> WItems = new List<WItem>
        {
            new WItem { Key = "cpu",  Group = "סקירה", Label = "מעבד",          Get = m => m.CpuText.Text },
            new WItem { Key = "ram",  Group = "סקירה", Label = "זיכרון",         Get = m => m.RamText.Text + "  " + m.RamSub.Text },
            new WItem { Key = "disk", Group = "סקירה", Label = "פעילות דיסק",    Get = m => m.DiskText.Text },
            new WItem { Key = "free", Group = "סקירה", Label = "מקום פנוי ב-C:", Get = m => m.FreeText.Text },
            new WItem { Key = "net",  Group = "סקירה", Label = "רשת",            Get = m => m.OvNet.Text },
            new WItem { Key = "warn", Group = "סקירה", Label = "אזהרות",         Get = m => m.OvWarn.Text },
            new WItem { Key = "gpu",  Group = "חומרה", Label = "עומס GPU",        Get = m => m.OvGpuText.Text },
            new WItem { Key = "gput", Group = "חומרה", Label = "טמפרטורת GPU",    Get = m => m.OvTempText.Text },
        };

        Window _widget;
        StackPanel _widgetRows;
        DispatcherTimer _widgetTimer;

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
            _loadingAdv = true; WidgetOn.IsChecked = _adv.WidgetOn; _loadingAdv = false;
            if (_adv.WidgetOn && _adv.WidgetItems.Count > 0) ShowWidget();
        }

        void OnWidgetOn(object sender, RoutedEventArgs e)
        {
            if (_loadingAdv) return;
            _adv.WidgetOn = WidgetOn.IsChecked == true;
            SaveAdv();
            if (_adv.WidgetOn)
            {
                if (_adv.WidgetItems.Count == 0)
                    foreach (var k in new[] { "cpu", "ram", "free" }) _adv.WidgetItems.Add(k);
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
                FlowDirection = FlowDirection.RightToLeft, Content = border, Foreground = (Brush)FindResource("Fg"), MinWidth = 150,
                WindowStartupLocation = WindowStartupLocation.Manual
            };
            double l = _adv.WidgetLeft, t = _adv.WidgetTop;
            if (l < 0 || t < 0 || l > SystemParameters.VirtualScreenWidth - 60 || t > SystemParameters.VirtualScreenHeight - 40)
            { l = SystemParameters.WorkArea.Right - 220; t = 60; }
            _widget.Left = l; _widget.Top = t;
            _widget.MouseLeftButtonDown += (s, e) => { try { _widget.DragMove(); _adv.WidgetLeft = _widget.Left; _adv.WidgetTop = _widget.Top; SaveAdv(); } catch { } };
            var menu = new ContextMenu();
            var close = new MenuItem { Header = "הסתר ווידג׳ט" };
            close.Click += (s, e) => { WidgetOn.IsChecked = false; };
            menu.Items.Add(close);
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
            _widgetRows.Children.Clear();
            foreach (var k in _adv.WidgetItems)
            {
                var it = WItems.FirstOrDefault(x => x.Key == k); if (it == null) continue;
                var dp = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = true, Tag = k };
                dp.Children.Add(new TextBlock { Text = it.Label + "  ", Foreground = (Brush)FindResource("Dim"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                dp.Children.Add(new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Left, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(12, 0, 0, 0) });
                _widgetRows.Children.Add(dp);
            }
            UpdateWidget();
        }

        void UpdateWidget()
        {
            if (_widget == null) return;
            foreach (DockPanel dp in _widgetRows.Children.OfType<DockPanel>())
            {
                var it = WItems.FirstOrDefault(x => x.Key == (string)dp.Tag); if (it == null) continue;
                ((TextBlock)dp.Children[1]).Text = it.Get(this);
            }
        }
    }
}
