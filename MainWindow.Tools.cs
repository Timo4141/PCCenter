using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCCenter
{
    public partial class MainWindow
    {
        string _connType = "ssh";
        readonly ObservableCollection<ConnRow> _conns = new ObservableCollection<ConnRow>();
        static readonly Brush OkBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0xC3, 0x8A));
        static readonly Brush OffBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0x5D, 0x6A));

        void InitTools()
        {
            foreach (var c in ConnStore.Load()) _conns.Add(new ConnRow { Conn = c });
            ConnList.ItemsSource = _conns;
            RefreshConnBadges();
            SelectConnType("ssh");
        }

        // ---------- availability badges ----------

        void RefreshConnBadges()
        {
            string putty = ConnTools.Putty();
            SetBadge(SshDot, BtnTypeSsh, ConnTools.SshOk,
                "SSH זמין (" + (putty != null ? "PuTTY" : "ssh של ווינדוס") + ")",
                "SSH לא זמין. התקן PuTTY.");
            SetBadge(TelnetDot, BtnTypeTelnet, ConnTools.TelnetOk,
                "Telnet זמין (" + (putty != null ? "PuTTY" : "telnet של ווינדוס") + ")",
                "Telnet לא מותקן. אפשר להפעיל את תכונת Telnet של ווינדוס או להתקין PuTTY.");
            SetBadge(SerialDot, BtnTypeSerial, ConnTools.SerialOk,
                "Serial זמין (PuTTY)",
                "Serial דורש PuTTY. לחץ 'התקן PuTTY'.");
            BtnInstallPutty.Visibility = putty == null ? Visibility.Visible : Visibility.Collapsed;
            BtnEnableTelnet.Visibility = (ConnTools.Telnet() == null && putty == null) ? Visibility.Visible : Visibility.Collapsed;
            var ports = ConnTools.SerialPorts();
            ComHint.Text = ports.Length > 0 ? "פורטים שזוהו: " + string.Join(", ", ports) : "לא זוהו פורטי COM";
            if (string.IsNullOrWhiteSpace(ConnCom.Text) && ports.Length > 0) ConnCom.Text = ports[0];
        }

        static void SetBadge(System.Windows.Shapes.Ellipse dot, Button btn, bool ok, string okTip, string offTip)
        {
            dot.Fill = ok ? OkBrush : OffBrush;
            btn.Opacity = ok ? 1.0 : 0.55;
            btn.ToolTip = ok ? okTip : offTip;
            ToolTipService.SetInitialShowDelay(btn, 300);
            ToolTipService.SetShowOnDisabled(btn, true);
        }

        void OnConnType(object sender, RoutedEventArgs e) => SelectConnType((string)((Button)sender).Tag);

        void SelectConnType(string type)
        {
            _connType = type;
            var line = (Brush)FindResource("Line");
            var accent = OkBrush;
            BtnTypeSsh.BorderBrush = type == "ssh" ? accent : line;
            BtnTypeTelnet.BorderBrush = type == "telnet" ? accent : line;
            BtnTypeSerial.BorderBrush = type == "serial" ? accent : line;
            NetFields.Visibility = type == "serial" ? Visibility.Collapsed : Visibility.Visible;
            SerialFields.Visibility = type == "serial" ? Visibility.Visible : Visibility.Collapsed;
            UserBox.Visibility = type == "ssh" ? Visibility.Visible : Visibility.Collapsed;
            if (type == "ssh") ConnPort.Text = "22";
            else if (type == "telnet") ConnPort.Text = "23";
            UpdateConnPreview();
        }

        SavedConn CurrentConn()
        {
            int.TryParse((ConnPort.Text ?? "").Trim(), out int port);
            int.TryParse((ConnBaud.Text ?? "").Trim(), out int baud);
            return new SavedConn
            {
                Type = _connType,
                Host = _connType == "serial" ? (ConnCom.Text ?? "").Trim() : (ConnHost.Text ?? "").Trim(),
                User = _connType == "ssh" ? (ConnUser.Text ?? "").Trim() : "",
                Port = port,
                Baud = baud
            };
        }

        void OnConnFieldChanged(object sender, TextChangedEventArgs e) { UpdateConnPreview(); }

        void UpdateConnPreview()
        {
            if (ConnCmd == null) return;
            var c = CurrentConn();
            if (c.Type != "serial" && string.IsNullOrEmpty(c.Host)) { ConnCmd.Text = c.Type == "ssh" ? "ssh user@host" : "telnet host"; return; }
            ConnCmd.Text = ConnTools.Preview(c);
        }

        // ---------- connect / save ----------

        void OnConnect(object sender, RoutedEventArgs e)
        {
            var c = CurrentConn();
            string err = ConnTools.Launch(c);
            ConnStatus.Text = err ?? "נפתח חלון חיבור: " + ConnTools.Preview(c);
        }

        void OnConnSave(object sender, RoutedEventArgs e)
        {
            var c = CurrentConn();
            string err = ConnTools.Validate(c);
            if (err != null) { ConnStatus.Text = err; return; }
            string name = AskConnName(c);
            if (string.IsNullOrWhiteSpace(name)) return;
            c.Name = name.Trim();
            _conns.Add(new ConnRow { Conn = c });
            ConnStore.Save(_conns.Select(x => x.Conn));
            ConnStatus.Text = "נשמר: " + c.Name;
        }

        string AskConnName(SavedConn c)
        {
            var w = new Window
            {
                Title = "שמירת חיבור", Width = 400, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, FlowDirection = FlowDirection.RightToLeft,
                Background = (Brush)FindResource("Bg"), ShowInTaskbar = false
            };
            WindowTheme.Apply(w);
            var sp = new StackPanel { Margin = new Thickness(18) };
            sp.Children.Add(new TextBlock { Text = "שמירת חיבור", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });

            var box = new Border { Background = (Brush)FindResource("Card"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 12) };
            var grid = new StackPanel();
            void Row(string k, string v)
            {
                var d = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                d.Children.Add(new TextBlock { Text = k, Width = 70, Foreground = (Brush)FindResource("Dim") });
                d.Children.Add(new TextBlock { Text = v, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Left });
                grid.Children.Add(d);
            }
            Row("סוג", c.Type == "ssh" ? "SSH" : c.Type == "telnet" ? "Telnet" : "Serial");
            if (c.Type == "serial") { Row("פורט", c.Host.ToUpperInvariant()); Row("מהירות", c.Baud.ToString()); }
            else
            {
                Row("כתובת", c.Host);
                if (c.Type == "ssh") Row("משתמש", string.IsNullOrEmpty(c.User) ? "(לא הוגדר)" : c.User);
                Row("פורט", c.Port.ToString());
            }
            Row("פקודה", ConnTools.Preview(c));
            box.Child = grid;
            sp.Children.Add(box);

            sp.Children.Add(new TextBlock { Text = "שם לחיבור", Foreground = (Brush)FindResource("Dim"), Margin = new Thickness(0, 0, 0, 4) });
            var name = new TextBox { Height = 30, FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center, Text = c.Type == "serial" ? c.Host.ToUpperInvariant() : c.Host };
            sp.Children.Add(name);
            sp.Children.Add(new TextBlock { Text = "הסיסמה לא נשמרת.", Foreground = (Brush)FindResource("Dim"), FontSize = 12, Margin = new Thickness(0, 6, 0, 0) });

            var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            var ok = new Button { Content = "שמור", Padding = new Thickness(18, 5, 18, 5), BorderBrush = OkBrush, IsDefault = true };
            var cancel = new Button { Content = "בטל", Padding = new Thickness(18, 5, 18, 5), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            ok.Click += (s, e) => { w.DialogResult = true; };
            btns.Children.Add(ok); btns.Children.Add(cancel);
            sp.Children.Add(btns);
            w.Content = sp;
            w.Loaded += (s, e) => { name.Focus(); name.SelectAll(); };
            return w.ShowDialog() == true ? name.Text : null;
        }

        void OnConnRowConnect(object sender, RoutedEventArgs e)
        {
            if (((Button)sender).Tag is ConnRow r)
            {
                string err = ConnTools.Launch(r.Conn);
                ConnStatus.Text = err ?? "נפתח חלון חיבור: " + r.Name;
            }
        }

        void OnConnRowDelete(object sender, RoutedEventArgs e)
        {
            if (((Button)sender).Tag is ConnRow r)
            {
                if (MessageBox.Show(this, "להסיר את החיבור '" + r.Name + "' מהרשימה?", "PC Center", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                _conns.Remove(r);
                ConnStore.Save(_conns.Select(x => x.Conn));
            }
        }

        // ---------- installing missing tools (always after the user confirms) ----------

        async void OnInstallPutty(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this,
                "להתקין את PuTTY?\n\nמקור: winget, החבילה הרשמית PuTTY.PuTTY (הורדה קטנה של כמה MB).\nתיפתח חלון התקנה, ייתכן שתתבקש אישור UAC.",
                "התקנת PuTTY", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ConnStatus.Text = "מתקין PuTTY...";
            try
            {
                var psi = new ProcessStartInfo("winget", "install --id PuTTY.PuTTY -e --source winget --accept-package-agreements --accept-source-agreements") { UseShellExecute = true };
                await Task.Run(() => { using (var p = Process.Start(psi)) p?.WaitForExit(); });
            }
            catch (Exception ex) { ConnStatus.Text = "ההתקנה נכשלה: " + ex.Message; return; }
            RefreshConnBadges();
            ConnStatus.Text = ConnTools.Putty() != null ? "PuTTY הותקן." : "ההתקנה לא הסתיימה. נסה שוב.";
        }

        async void OnEnableTelnet(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this,
                "להפעיל את תכונת Telnet של ווינדוס?\n\nווינדוס מתקין אותה מהקבצים שלו (בלי הורדה מהאינטרנט). דרוש אישור UAC, ובדרך כלל אין צורך באתחול.",
                "הפעלת Telnet", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ConnStatus.Text = "מפעיל את Telnet...";
            try
            {
                var psi = new ProcessStartInfo("dism.exe", "/online /Enable-Feature /FeatureName:TelnetClient /NoRestart") { UseShellExecute = true, Verb = "runas" };
                await Task.Run(() => { using (var p = Process.Start(psi)) p?.WaitForExit(); });
            }
            catch (Win32Exception) { ConnStatus.Text = "בוטל (לא אושר ב-UAC)."; return; }
            catch (Exception ex) { ConnStatus.Text = "ההפעלה נכשלה: " + ex.Message; return; }
            RefreshConnBadges();
            ConnStatus.Text = ConnTools.Telnet() != null ? "Telnet הופעל." : "התכונה לא הופעלה.";
        }

        // ---------- one-off ping ----------

        async void OnPingOnce(object sender, RoutedEventArgs e)
        {
            string host = (PingHostBox.Text ?? "").Trim();
            if (!Regex.IsMatch(host, @"^[A-Za-z0-9._\-]{1,100}$")) { PingOut.Text = "הכנס כתובת תקינה, למשל 192.168.1.20 או google.com"; return; }
            BtnPingOnce.IsEnabled = false;
            PingOut.Text = "בודק " + host + "...";
            try
            {
                var times = new System.Collections.Generic.List<long>();
                int sent = 4;
                using (var p = new Ping())
                    for (int i = 0; i < sent; i++)
                    {
                        try { var r = await p.SendPingAsync(host, 1500); if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime); }
                        catch { }
                        await Task.Delay(250);
                    }
                PingOut.Text = times.Count == 0
                    ? host + ": אין מענה"
                    : host + ": ממוצע ‎" + times.Average().ToString("0") + " ms · מקסימום ‎" + times.Max() + " ms · אובדן ‎" + (100 * (sent - times.Count) / sent) + "%";
            }
            finally { BtnPingOnce.IsEnabled = true; }
        }
    }
}
