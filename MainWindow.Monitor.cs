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
            if (!s.IsDown && s.Fails >= 3) { s.IsDown = true; MonEvent(s, "לא מגיב", true); }
            else if (s.IsDown && ms >= 0) { s.IsDown = false; MonEvent(s, "חזר לעבוד", false); }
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

        void UpdateMonCount() { MonCount.Text = "בדיקה כל 5 שניות · ‎" + _mon.Count + " במעקב"; }
        void SaveMon() { MonStore.Save(_mon.Select(x => x.Target)); }

        void OnMonAdd(object sender, RoutedEventArgs e)
        {
            string host = (MonHost.Text ?? "").Trim();
            if (host.Length == 0) { MonHint.Text = "הכנס כתובת (IP או שם), למשל 192.168.1.20 או google.com"; return; }
            if (host.Any(char.IsWhiteSpace) || host.Length > 100) { MonHint.Text = "הכתובת לא תקינה"; return; }
            if (_mon.Any(x => string.Equals(x.Host, host, StringComparison.OrdinalIgnoreCase))) { MonHint.Text = "הכתובת כבר ברשימה"; return; }
            string name = (MonName.Text ?? "").Trim();
            if (name.Length == 0) name = host;
            var st = new MonState(new MonTarget { Name = name, Host = host, Alert = true });
            _mon.Add(st);
            MonName.Text = MonHost.Text = "";
            MonHint.Text = "נוסף: " + name + ". התראה על ניתוק פעילה (אפשר לכבות בעמודה 'התראה').";
            UpdateMonCount(); SaveMon();
            _ = PingOne(st);
        }

        void OnMonDelete(object sender, RoutedEventArgs e)
        {
            if (((Button)sender).Tag is MonState st)
            {
                if (MessageBox.Show(this, "להסיר את '" + st.Name + "' מהמעקב?", "PC Center", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                _mon.Remove(st);
                UpdateMonCount(); SaveMon();
            }
        }

        void OnMonAlertClick(object sender, RoutedEventArgs e) { SaveMon(); }
        void OnMonBannerClose(object sender, RoutedEventArgs e) { MonBanner.Visibility = Visibility.Collapsed; }
    }
}
