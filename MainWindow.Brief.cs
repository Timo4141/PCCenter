using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PCCenter
{
    /// <summary>Morning Brief: every tab gets an "Add to Morning Brief" button; once a day at the chosen time one window summarizes the chosen tabs.</summary>
    public partial class MainWindow
    {
        class BriefLine { public string Key = "", Text = ""; public int Level; }   // Level: 0 ok, 1 attention, 2 problem, -1 info

        readonly Dictionary<string, Button> _briefBtns = new Dictionary<string, Button>();
        bool _briefLoading;
        Window _briefWin;

        void InitBrief()
        {
            // a button bar above the content of every tab
            foreach (var ti in Tabs.Items.OfType<TabItem>().ToList())
            {
                string key = ti.Header as string;
                if (key == null || !(ti.Content is UIElement content)) continue;
                ti.Content = null;
                var btn = new Button { Padding = new Thickness(10, 3, 10, 3), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 18, 0) };
                btn.Click += (s, e) => ToggleBrief(key);
                _briefBtns[key] = btn;
                var dock = new DockPanel();
                DockPanel.SetDock(btn, Dock.Top);
                dock.Children.Add(btn);
                dock.Children.Add(content);
                ti.Content = dock;
            }
            _briefLoading = true;
            BriefOnBox.IsChecked = _upd.BriefOn;
            BriefTimeBox.Text = _upd.BriefTime;
            _briefLoading = false;
            RefreshBriefUi();

            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            t.Tick += async (s, e) => await CheckBrief();
            t.Start();
            var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            first.Tick += async (s, e) => { first.Stop(); await CheckBrief(); };
            first.Start();
        }

        void ToggleBrief(string key)
        {
            if (!_upd.BriefItems.Remove(key)) _upd.BriefItems.Add(key);
            UpdateStore.SaveSettings(_upd);
            RefreshBriefUi();
        }

        void RefreshBriefUi()
        {
            foreach (var kv in _briefBtns)
            {
                bool on = _upd.BriefItems.Contains(kv.Key);
                kv.Value.Content = on ? "In Morning Brief ✓" : "Add to Morning Brief";
                kv.Value.ToolTip = on ? "This tab is in your daily brief. Click to remove it." : "Adds a short summary of this tab to your daily Morning Brief.";
            }
            BriefList.Children.Clear();
            if (_upd.BriefItems.Count == 0)
                BriefList.Children.Add(new TextBlock { Text = "Nothing yet. Use the 'Add to Morning Brief' button at the top of any tab.", Foreground = (Brush)FindResource("Dim"), FontSize = 12 });
            foreach (var k in OrderedBrief())
            {
                string key = k;
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var rm = new Button { Content = "Remove", Padding = new Thickness(10, 2, 10, 2) };
                rm.Click += (s, e) => ToggleBrief(key);
                DockPanel.SetDock(rm, Dock.Right);
                row.Children.Add(rm);
                row.Children.Add(new TextBlock { Text = key, VerticalAlignment = VerticalAlignment.Center });
                BriefList.Children.Add(row);
            }
        }

        List<string> OrderedBrief()
        {
            var order = Tabs.Items.OfType<TabItem>().Select(x => x.Header as string).ToList();
            return _upd.BriefItems.Where(k => order.Contains(k)).OrderBy(k => order.IndexOf(k)).ToList();
        }

        void OnBriefChanged(object sender, RoutedEventArgs e)
        {
            if (_briefLoading) return;
            _upd.BriefOn = BriefOnBox.IsChecked == true;
            UpdateStore.SaveSettings(_upd);
        }

        void OnBriefTime(object sender, RoutedEventArgs e)
        {
            string t = BriefTimeBox.Text.Trim();
            if (TimeSpan.TryParse(t, out var ts) && ts >= TimeSpan.Zero && ts < TimeSpan.FromHours(24))
            {
                _upd.BriefTime = ts.ToString(@"hh\:mm");
                // the chosen time has not passed yet today: allow today's brief again
                if (DateTime.Today + ts > DateTime.Now) _upd.BriefLastDay = DateTime.MinValue;
                UpdateStore.SaveSettings(_upd);
            }
            BriefTimeBox.Text = _upd.BriefTime;
        }

        void OnBriefNow(object sender, RoutedEventArgs e) { ShowBrief(null); }

        // ---------- when to show ----------

        async Task CheckBrief()
        {
            try
            {
                if (App.Preview || !_upd.BriefOn || _upd.BriefItems.Count == 0) return;
                if (!TimeSpan.TryParse(_upd.BriefTime, out var t)) return;
                var due = DateTime.Today + t;
                if (DateTime.Now < due || _upd.BriefLastDay.Date == DateTime.Today) return;
                _upd.BriefLastDay = DateTime.Today; UpdateStore.SaveSettings(_upd);

                string note = null;
                if (DateTime.Now - due > TimeSpan.FromMinutes(5)) note = LateReason(due);
                string label = due.ToString("HH:mm");
                if (IsVisible) { ShowBrief(note); return; }
                if (App.NotifyClick != null)
                    App.NotifyClick("PC Center · Morning Brief", note == null ? "Your Morning Brief is ready. Click to open it." : "Your Morning Brief is late. " + note + " Click to open it.", () => Dispatcher.Invoke(() => ShowBrief(note)));
                else ShowBrief(note);
                await Task.CompletedTask;
            }
            catch { }
        }

        /// <summary>Why the brief did not appear at the chosen time.</summary>
        string LateReason(DateTime due)
        {
            string at = due.ToString("HH:mm");
            DateTime boot = DateTime.Now, started = DateTime.Now;
            try { boot = RestartAdvisor.Get(_upd).BootTime; } catch { }
            try { started = Process.GetCurrentProcess().StartTime; } catch { }
            if (boot > due) return "The PC was off or asleep at " + at + " (it started at " + boot.ToString("HH:mm") + ").";
            if (started > due)
                return "PC Center was not running at " + at + " (it started at " + started.ToString("HH:mm") + ")." +
                       (IsAutoStart() ? " It was closed or had stopped." : " 'Start with Windows' is off, so it does not open by itself. You can turn it on in Settings.");
            return "The PC was asleep or busy at " + at + ".";
        }

        // ---------- the brief window ----------

        public async void ShowBrief(string note)
        {
            if (_briefWin != null) { try { _briefWin.Close(); } catch { } _briefWin = null; }
            var keys = OrderedBrief();
            var lines = new List<BriefLine>();
            if (keys.Count > 0) lines = await Task.Run(() => keys.Select(BuildBriefLine).ToList());

            var w = new Window
            {
                Title = "Morning Brief", Width = 560, SizeToContent = SizeToContent.Height, MaxHeight = 760, WindowStartupLocation = WindowStartupLocation.CenterScreen,
                FlowDirection = FlowDirection.LeftToRight, Background = (Brush)FindResource("Bg"), Foreground = (Brush)FindResource("Fg"), ResizeMode = ResizeMode.NoResize
            };
            WindowTheme.Apply(w);
            var sp = new StackPanel { Margin = new Thickness(18) };
            sp.Children.Add(new TextBlock { Text = "Good " + (DateTime.Now.Hour < 12 ? "morning" : DateTime.Now.Hour < 18 ? "afternoon" : "evening") + " · " + DateTime.Now.ToString("ddd d/M · HH:mm", new System.Globalization.CultureInfo("en-US")), FontSize = 16, FontWeight = FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(note))
                sp.Children.Add(new TextBlock { Text = "Late: " + note, Foreground = new SolidColorBrush(Color.FromRgb(0xE7, 0xB2, 0x4C)), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
            if (lines.Count == 0)
                sp.Children.Add(new TextBlock { Text = "Nothing in your brief yet. Use the 'Add to Morning Brief' button at the top of any tab.", Foreground = (Brush)FindResource("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) });
            var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var l in lines)
            {
                var c = l.Level == 2 ? Color.FromRgb(0xE5, 0x5B, 0x5B) : l.Level == 1 ? Color.FromRgb(0xE7, 0xB2, 0x4C) : l.Level == 0 ? Color.FromRgb(0x4C, 0xC3, 0x8A) : Color.FromRgb(0x8A, 0x90, 0xA0);
                string lab = l.Level == 2 ? "Problem" : l.Level == 1 ? "Attention" : l.Level == 0 ? "OK" : "Info";
                var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x30, c.R, c.G, c.B)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, c.R, c.G, c.B)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = new TextBlock { Text = lab, FontSize = 12, Foreground = new SolidColorBrush(c) } });
                var txt = new StackPanel();
                txt.Children.Add(new TextBlock { Text = l.Key, FontWeight = FontWeights.SemiBold });
                txt.Children.Add(new TextBlock { Text = l.Text, Foreground = (Brush)FindResource("Dim"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(txt, 1); g.Children.Add(txt);
                string key = l.Key;
                var open = new Button { Content = "Open", Padding = new Thickness(10, 2, 10, 2), VerticalAlignment = VerticalAlignment.Top };
                open.Click += (s, e) => { w.Close(); OpenTab(key); };
                Grid.SetColumn(open, 2); g.Children.Add(open);
                list.Children.Add(new Border { BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g });
            }
            sp.Children.Add(list);
            var close = new Button { Content = "Dismiss", Padding = new Thickness(14, 5, 14, 5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
            close.Click += (s, e) => w.Close();
            sp.Children.Add(close);
            w.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };
            w.Closed += (s, e) => { if (_briefWin == w) _briefWin = null; };
            _briefWin = w;
            w.Show(); w.Activate();
        }

        // ---------- one short summary per tab (runs off the UI thread; reads only cheap, read-only data) ----------

        BriefLine BuildBriefLine(string key)
        {
            var l = new BriefLine { Key = key, Level = -1 };
            try
            {
                switch (key)
                {
                    case "Overview":
                        {
                            var a = RestartAdvisor.Get(_upd);
                            l.Level = a.Level; l.Text = "Last restart: " + a.UptimeText + " ago" + (a.Level == 2 ? ", over the recommended limit." : a.Level == 1 ? ", close to the recommended limit." : ".");
                            break;
                        }
                    case "Hardware":
                        {
                            var ms = new MEMORYSTATUSEX();
                            if (GlobalMemoryStatusEx(ms))
                            {
                                double total = ms.ullTotalPhys / 1073741824.0, used = total - ms.ullAvailPhys / 1073741824.0;
                                l.Text = "RAM in use: " + ms.dwMemoryLoad + "% (" + used.ToString("0.0") + " of " + total.ToString("0") + " GB).";
                                l.Level = ms.dwMemoryLoad >= 90 ? 1 : 0;
                            }
                            else l.Text = "Open the tab for live CPU, RAM and temperatures.";
                            break;
                        }
                    case "Disks":
                        {
                            var parts = new List<string>(); int worst = 0;
                            foreach (var d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady))
                            {
                                double free = d.AvailableFreeSpace / 1073741824.0, tot = d.TotalSize / 1073741824.0, pct = free / tot;
                                parts.Add(d.Name.Substring(0, 2) + " " + free.ToString("0") + " GB free of " + tot.ToString("0"));
                                worst = Math.Max(worst, pct < 0.05 ? 2 : pct < 0.10 ? 1 : 0);
                            }
                            l.Text = string.Join(" · ", parts) + "."; l.Level = worst;
                            break;
                        }
                    case "Cleanup":
                        {
                            long bytes = 0; int files = 0;
                            try { foreach (var f in new DirectoryInfo(Path.GetTempPath()).EnumerateFiles("*", SearchOption.AllDirectories)) { bytes += f.Length; if (++files > 20000) break; } } catch { }
                            double mb = bytes / 1048576.0;
                            l.Text = "Your temp folder holds " + (mb >= 1024 ? (mb / 1024).ToString("0.0") + " GB" : mb.ToString("0") + " MB") + (files > 20000 ? " or more" : "") + ". Open the tab to scan and clean.";
                            l.Level = mb > 2048 ? 1 : 0;
                            break;
                        }
                    case "Startup":
                        {
                            var items = StartupManager.List();
                            int on = items.Count(i => i.Enabled), miss = items.Count(i => i.Missing);
                            l.Text = on + " startup items are enabled" + (miss > 0 ? ", " + miss + " point to missing files." : ".");
                            l.Level = miss > 0 ? 1 : 0;
                            break;
                        }
                    case "Network":
                        {
                            if (!NetworkInterface.GetIsNetworkAvailable()) { l.Text = "No network connection."; l.Level = 2; break; }
                            try
                            {
                                using (var p = new Ping())
                                {
                                    var r = p.Send("1.1.1.1", 2000);
                                    if (r.Status == IPStatus.Success) { l.Text = "Online, " + r.RoundtripTime + " ms to the internet."; l.Level = r.RoundtripTime > 150 ? 1 : 0; }
                                    else { l.Text = "Connected to the network, but the internet did not answer."; l.Level = 2; }
                                }
                            }
                            catch { l.Text = "Connected to the network, but the internet check failed."; l.Level = 1; }
                            break;
                        }
                    case "Updates":
                        {
                            var c = UpdateStore.LoadCache();
                            if (c == null) { l.Text = "No update scan yet. Open the tab and click 'Scan now'."; l.Level = 1; break; }
                            var vis = c.Items.Where(i => !_upd.Hidden.Contains(UKey(i)) && !(_upd.Quiet.TryGetValue(UKey(i), out var q) && q > DateTime.Now)).ToList();
                            int upd = vis.Count(i => i.Kind != "leftover"), old = vis.Count - upd, imp = vis.Count(i => i.Importance == 0 && i.Kind != "leftover");
                            double age = (DateTime.Now - c.When).TotalDays;
                            l.Text = (upd == 0 ? "Everything is up to date" : upd + (upd == 1 ? " update waiting" : " updates waiting") + (imp > 0 ? " (" + imp + " important)" : "")) + (old > 0 ? ", " + old + " old version" + (old == 1 ? "" : "s") + " to remove" : "") +
                                     ". Last scan " + c.When.ToString("dd/MM HH:mm") + ".";
                            l.Level = imp > 0 || age > 3 ? 1 : upd > 0 ? 1 : 0;
                            break;
                        }
                    case "Logs":
                        {
                            int n = 0;
                            try
                            {
                                using (var rd = new System.Diagnostics.Eventing.Reader.EventLogReader(new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, "*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= 86400000]]]")))
                                    while (rd.ReadEvent() != null && n < 500) n++;
                            }
                            catch { l.Text = "Open the tab to review system events."; break; }
                            l.Text = n == 0 ? "No system errors in the last 24 hours." : n + " system errors in the last 24 hours" + (n >= 500 ? " or more." : ".");
                            l.Level = n == 0 ? 0 : n > 20 ? 2 : 1;
                            break;
                        }
                    case "Settings":
                        l.Text = "Start with Windows is " + (IsAutoStart() ? "on." : "off."); l.Level = IsAutoStart() ? 0 : 1;
                        break;
                    case "Advanced":
                        l.Text = "Extended permissions are " + (Elevation.Active ? "active." : "off (normal)."); l.Level = -1;
                        break;
                    default:
                        l.Text = "Open the tab for details.";
                        break;
                }
            }
            catch (Exception ex) { l.Text = "Could not read this tab (" + ex.Message + ")."; l.Level = 1; }
            return l;
        }
    }
}
