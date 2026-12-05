using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PCCenter
{
    public partial class MainWindow
    {
        readonly ObservableCollection<MonState> _mon = new ObservableCollection<MonState>();
        readonly DispatcherTimer _monTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        bool _monBusy;

        void InitMonitor()
        {
            foreach (var t in MonStore.Load()) _mon.Add(new MonState(t));
            MonList.ItemsSource = _mon;
            UpdateMonCount();
            _monTimer.Tick += async (s, e) => await MonTick();
            _monTimer.Start();
            _ = MonTick();
        }

        async Task MonTick()
        {
            if (_monBusy || _mon.Count == 0) return;
            _monBusy = true;
            try { await Task.WhenAll(_mon.ToList().Select(PingOne)); }
            finally { _monBusy = false; }
        }

        async Task PingOne(MonState s)
        {
            double ms = -1;
            try
            {
                using (var p = new Ping())
                {
                    var r = await p.SendPingAsync(s.Host, 1500);
                    if (r.Status == IPStatus.Success) ms = Math.Max(1, r.RoundtripTime);
                }
            }
            catch { }
            if (!_mon.Contains(s)) return;   // removed while pinging

            s.AddSample(ms);
            if (!s.IsDown && s.Fails >= 3) { s.IsDown = true; MonEvent(s, "Not responding", true); }
            else if (s.IsDown && ms >= 0) { s.IsDown = false; MonEvent(s, "Back online", false); }
        }

        void MonEvent(MonState s, string what, bool bad)
        {
            if (!s.Alert) return;
            string text = DateTime.Now.ToString("HH:mm") + " · " + s.Name + " " + what;
            MonBannerText.Text = text;
            MonBannerText.Foreground = new SolidColorBrush(bad ? Color.FromRgb(0xE8, 0x68, 0x5F) : Color.FromRgb(0x4C, 0xC3, 0x8A));
            MonBanner.Background = new SolidColorBrush(bad ? Color.FromRgb(0x2A, 0x15, 0x15) : Color.FromRgb(0x12, 0x26, 0x1C));
            MonBanner.BorderBrush = new SolidColorBrush(bad ? Color.FromRgb(0x5A, 0x23, 0x23) : Color.FromRgb(0x1F, 0x5A, 0x3A));
            MonBanner.Visibility = Visibility.Visible;
            App.NotifyHook?.Invoke("PC Center", s.Name + " " + what);
        }

        void UpdateMonCount() { MonCount.Text = "Checked every 5 seconds · " + _mon.Count + " monitored"; }
        void SaveMon() { MonStore.Save(_mon.Select(x => x.Target)); }

        void OnMonAdd(object sender, RoutedEventArgs e)
        {
            string host = (MonHost.Text ?? "").Trim();
            if (host.Length == 0) { MonHint.Text = "Enter an address (IP or name), for example 192.168.1.20 or google.com"; return; }
            if (host.Any(char.IsWhiteSpace) || host.Length > 100) { MonHint.Text = "Invalid address"; return; }
            if (_mon.Any(x => string.Equals(x.Host, host, StringComparison.OrdinalIgnoreCase))) { MonHint.Text = "The address is already in the list"; return; }
            string name = (MonName.Text ?? "").Trim();
            if (name.Length == 0) name = host;
            var st = new MonState(new MonTarget { Name = name, Host = host, Alert = true });
            _mon.Add(st);
            MonName.Text = MonHost.Text = "";
            MonHint.Text = "Added: " + name + ". Disconnect alert is on (can be turned off in the 'Alert' column).";
            UpdateMonCount(); SaveMon();
            _ = PingOne(st);
        }

        void OnMonDelete(object sender, RoutedEventArgs e)
        {
            if (((Button)sender).Tag is MonState st)
            {
                if (MessageBox.Show(this, "Remove '" + st.Name + "' from monitoring?", "PC Center", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                _mon.Remove(st);
                UpdateMonCount(); SaveMon();
            }
        }

        void OnMonAlertClick(object sender, RoutedEventArgs e) { SaveMon(); }
        void OnMonBannerClose(object sender, RoutedEventArgs e) { MonBanner.Visibility = Visibility.Collapsed; }
    }
}
