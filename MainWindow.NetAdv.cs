using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PCCenter
{
    /// <summary>Network tab, advanced sub-tab: IP change with automatic revert, and TCP connections per application.</summary>
    public partial class MainWindow
    {
        readonly Dictionary<string, string> _rdns = new Dictionary<string, string>();
        DispatcherTimer _netRevertTimer;
        int _netRevertLeft;
        bool _netHadElev, _netPending;
        NetCfg _netOldCfg;

        void InitNetAdv()
        {
            FillNetAdapters();
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            t.Tick += async (s, e) => { if (NetAppList.IsVisible) await RefreshNetApps(); };
            t.Start();
            NetAppList.IsVisibleChanged += async (s, e) => { if (NetAppList.IsVisible) { FillNetAdapters(); await RefreshNetApps(); } };
        }

        void FillNetAdapters()
        {
            if (_netPending) return;
            string keep = (NetAdvNic.SelectedItem as ComboBoxItem)?.Tag as string;
            NetAdvNic.Items.Clear();
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(IsRealNic))
                    NetAdvNic.Items.Add(new ComboBoxItem { Content = n.Name + " (" + (NetAdvanced.Read(n).Ip) + ")", Tag = n.Name });
            }
            catch { }
            int idx = 0; for (int i = 0; i < NetAdvNic.Items.Count; i++) if (((ComboBoxItem)NetAdvNic.Items[i]).Tag as string == keep) idx = i;
            if (NetAdvNic.Items.Count > 0) NetAdvNic.SelectedIndex = idx;
        }

        NetworkInterface SelectedNic()
        {
            string name = (NetAdvNic.SelectedItem as ComboBoxItem)?.Tag as string;
            return name == null ? null : NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == name);
        }

        void OnNetNicChanged(object sender, SelectionChangedEventArgs e)
        {
            var n = SelectedNic(); if (n == null) return;
            var c = NetAdvanced.Read(n);
            NetModeDhcp.IsChecked = c.Dhcp; NetModeStatic.IsChecked = !c.Dhcp;
            NetIp.Text = c.Ip; NetMask.Text = c.Mask; NetGw.Text = c.Gateway; NetDns1.Text = c.Dns1; NetDns2.Text = c.Dns2;
            OnNetMode(null, null);
        }

        void OnNetMode(object sender, RoutedEventArgs e)
        {
            if (NetIp == null) return;
            bool man = NetModeStatic.IsChecked == true;
            NetIp.IsEnabled = NetMask.IsEnabled = NetGw.IsEnabled = NetDns1.IsEnabled = NetDns2.IsEnabled = man;
        }

        async void OnNetApply(object sender, RoutedEventArgs e)
        {
            if (_netPending) return;
            var n = SelectedNic();
            if (n == null) { NetAdvStatus.Text = "לא נבחר כרטיס."; return; }
            var nw = new NetCfg { Name = n.Name, Dhcp = NetModeDhcp.IsChecked == true, Ip = NetIp.Text.Trim(), Mask = NetMask.Text.Trim(), Gateway = NetGw.Text.Trim(), Dns1 = NetDns1.Text.Trim(), Dns2 = NetDns2.Text.Trim() };
            string verr = NetAdvanced.Validate(nw);
            if (verr != null) { NetAdvStatus.Text = verr; return; }
            _netOldCfg = NetAdvanced.Read(n);
            string msg = "לשנות את הגדרות הכרטיס \"" + n.Name + "\"?\n\n" +
                         (nw.Dhcp ? "מעבר לכתובת אוטומטית (DHCP)." : "כתובת: " + nw.Ip + "\nמסכה: " + nw.Mask + "\nשער: " + (nw.Gateway == "" ? "ללא" : nw.Gateway) + "\nDNS: " + (nw.Dns1 == "" ? "ללא" : nw.Dns1 + (nw.Dns2 != "" ? ", " + nw.Dns2 : ""))) +
                         "\n\nאחרי ההחלה יהיו לך 60 שניות לאשר שהחיבור עובד. אם לא תאשר, ההגדרות הקודמות יחזרו לבד.\nיופיע חלון אישור של ווינדוס (UAC).";
            if (MessageBox.Show(this, msg, "שינוי הגדרות רשת", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            _netHadElev = Elevation.Active;
            BtnNetApply.IsEnabled = false;
            NetAdvStatus.Text = "ממתין לאישור הרשאות (UAC)...";
            string err = await EnsureCaps(new[] { Elevation.CapNetwork }, 10, false);
            if (err != null) { NetAdvStatus.Text = err; BtnNetApply.IsEnabled = true; return; }
            NetAdvStatus.Text = "מחיל...";
            var r = (await Elevation.Send("NETSET|" + NetAdvanced.ToB64(nw) + "|" + NetAdvanced.ToB64(_netOldCfg) + "|60")).Split('|');
            if (r[0] != "OK")
            {
                NetAdvStatus.Text = "השינוי נכשל: " + (r.Length > 1 ? r[1] : "") + ". ההגדרות הקודמות שוחזרו.";
                BtnNetApply.IsEnabled = true;
                if (!_netHadElev) { await Elevation.Stop(); UpdateElevUi(); }
                return;
            }
            _netPending = true; _netRevertLeft = 60;
            NetRevertPanel.Visibility = Visibility.Visible;
            UpdateRevertText();
            _netRevertTimer?.Stop();
            _netRevertTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _netRevertTimer.Tick += async (s, ev) =>
            {
                _netRevertLeft--;
                if (_netRevertLeft <= 0) { await FinishNetChange(false, true); return; }
                UpdateRevertText();
            };
            _netRevertTimer.Start();
        }

        void UpdateRevertText() { NetRevertText.Text = "הוחל. האם החיבור עובד? חוזרים להגדרות הקודמות בעוד " + LRM + _netRevertLeft + " שניות."; }

        async void OnNetKeep(object sender, RoutedEventArgs e) { await FinishNetChange(true, false); }
        async void OnNetRevertNow(object sender, RoutedEventArgs e) { await FinishNetChange(false, false); }

        async Task FinishNetChange(bool keep, bool timeout)
        {
            if (!_netPending) return;
            _netPending = false; _netRevertTimer?.Stop();
            NetRevertPanel.Visibility = Visibility.Collapsed;
            string res = (await Elevation.Send(keep ? "NETCONFIRM" : "NETREVERT")).Split('|')[0];
            NetAdvStatus.Text = keep ? (res == "OK" ? "ההגדרות החדשות נשמרו." : "לא הצלחתי לאשר מול תהליך ההרשאות.") :
                (res == "OK" ? (timeout ? "לא התקבל אישור בזמן, ולכן ההגדרות הקודמות שוחזרו." : "ההגדרות הקודמות שוחזרו.") : "השחזור נכשל, בדוק את הגדרות הכרטיס ידנית.");
            BtnNetApply.IsEnabled = true;
            if (!_netHadElev) { await Elevation.Stop(); UpdateElevUi(); }
            await Task.Delay(1500); FillNetAdapters();
        }

        // ---------- connections per application ----------

        async void OnNetAppsRefresh(object sender, RoutedEventArgs e) { await RefreshNetApps(); }

        async Task RefreshNetApps()
        {
            try
            {
                var conns = await Task.Run(() => NetAdvanced.Connections());
                var names = new Dictionary<int, string>();
                foreach (var pid in conns.Select(c => c.Pid).Distinct())
                    try { names[pid] = Process.GetProcessById(pid).ProcessName + ".exe"; } catch { names[pid] = pid == 4 ? "System" : "תהליך " + pid; }
                var groups = conns.GroupBy(c => names[c.Pid]).OrderByDescending(g => g.Count()).Take(30).ToList();

                var unknown = groups.SelectMany(g => g.Select(c => c.Remote)).Distinct().Where(ip => !_rdns.ContainsKey(ip)).Take(12).ToList();
                foreach (var ip in unknown) _rdns[ip] = ip;
                if (unknown.Count > 0) _ = ResolveHosts(unknown);

                NetAppList.Children.Clear();
                foreach (var g in groups)
                {
                    var hosts = g.GroupBy(c => c.Remote).OrderByDescending(x => x.Count()).Take(3).Select(x => _rdns.TryGetValue(x.Key, out var h) ? h : x.Key).ToList();
                    int more = g.Select(c => c.Remote).Distinct().Count() - hosts.Count;
                    var sp = new StackPanel { Margin = new Thickness(0, 5, 0, 5) };
                    sp.Children.Add(new TextBlock { FontSize = 13, Text = g.Key + "  ·  " + LRM + g.Count() + " חיבורים", FontWeight = FontWeights.SemiBold });
                    sp.Children.Add(new TextBlock { FontSize = 11, Foreground = (Brush)FindResource("Dim"), TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Left, Text = string.Join(", ", hosts) + (more > 0 ? "  +" + more : "") });
                    NetAppList.Children.Add(new Border { BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = sp });
                }
                NetAppsStatus.Text = groups.Count == 0 ? "אין חיבורי TCP פעילים החוצה." : "מציג " + LRM + conns.Count + " חיבורים פעילים ב-" + LRM + groups.Count + " תוכנות. מתעדכן כל 5 שניות.";
            }
            catch (Exception ex) { NetAppsStatus.Text = "לא הצלחתי לקרוא חיבורים: " + ex.Message; }
        }

        async Task ResolveHosts(List<string> ips)
        {
            foreach (var ip in ips)
            {
                try { var h = await Dns.GetHostEntryAsync(ip).WaitAsync(TimeSpan.FromMilliseconds(1500)); if (!string.IsNullOrEmpty(h.HostName)) _rdns[ip] = h.HostName; }
                catch { }
            }
        }
    }
}
