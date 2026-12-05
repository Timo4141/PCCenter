using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace PCCenter
{
    /// <summary>Outbound connectors (MQTT, webhook, syslog) and the Prometheus text endpoint. All off by default; blocked by policy DisableOutbound.</summary>
    public partial class MainWindow
    {
        ConnSettings _cs = new ConnSettings();
        ConnSecrets _csec = new ConnSecrets();
        DispatcherTimer _connTimer;
        DateTime _lastMqtt = DateTime.MinValue, _lastHook = DateTime.MinValue, _lastSyslog = DateTime.MinValue;
        bool _discoverySent;
        string _lastWarn = "";
        bool _connBusy, _connLoading;

        void InitConnectors()
        {
            _cs = ConnectorStore.Load(); _csec = ConnectorStore.LoadSecrets();
            _connLoading = true;
            MqttOn.IsChecked = _cs.MqttOn; MqttHost.Text = _cs.MqttHost; MqttPort.Text = _cs.MqttPort.ToString(); MqttUser.Text = _cs.MqttUser;
            MqttPrefix.Text = _cs.MqttPrefix; MqttTls.IsChecked = _cs.MqttTls; MqttPass.Password = _csec.MqttPass;
            WebhookOn.IsChecked = _cs.WebhookOn; WebhookUrl.Text = _cs.WebhookUrl; WebhookSecret.Password = _csec.WebhookSecret; WebhookMinutes.Text = _cs.WebhookMinutes.ToString();
            SyslogOn.IsChecked = _cs.SyslogOn; SyslogHost.Text = _cs.SyslogHost; SyslogPort.Text = _cs.SyslogPort.ToString(); SyslogTcp.IsChecked = _cs.SyslogTcp; SyslogMinutes.Text = _cs.SyslogMinutes.ToString();
            PromOn.IsChecked = _cs.PromOn;
            _connLoading = false;
            if (Policy.DisableOutbound)
            {
                OutPolicyNote.Text = Policy.LockedText + ": outbound connections are blocked."; OutPolicyNote.Visibility = Visibility.Visible;
                foreach (var c in new FrameworkElement[] { MqttOn, WebhookOn, SyslogOn, PromOn, MqttHost, MqttPort, MqttUser, MqttPass, MqttPrefix, MqttTls, WebhookUrl, WebhookSecret, WebhookMinutes, SyslogHost, SyslogPort, SyslogTcp, SyslogMinutes })
                    c.IsEnabled = false;
            }
            _connTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _connTimer.Tick += async (s, e) => await ConnTick();
            _connTimer.Start();
        }

        static int Num(string t, int def, int min, int max) { return int.TryParse((t ?? "").Trim(), out var v) ? Math.Max(min, Math.Min(max, v)) : def; }

        /// <summary>Reads the form into settings. Returns an error text or null.</summary>
        string ReadConn()
        {
            var s = new ConnSettings
            {
                MqttOn = MqttOn.IsChecked == true, MqttHost = MqttHost.Text.Trim(), MqttPort = Num(MqttPort.Text, 1883, 1, 65535), MqttUser = MqttUser.Text.Trim(),
                MqttPrefix = new string((MqttPrefix.Text.Trim().Length == 0 ? "pccenter" : MqttPrefix.Text.Trim()).Where(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-').ToArray()),
                MqttTls = MqttTls.IsChecked == true, MqttSeconds = 30,
                WebhookOn = WebhookOn.IsChecked == true, WebhookUrl = WebhookUrl.Text.Trim(), WebhookMinutes = Num(WebhookMinutes.Text, 5, 1, 1440),
                SyslogOn = SyslogOn.IsChecked == true, SyslogHost = SyslogHost.Text.Trim(), SyslogPort = Num(SyslogPort.Text, 514, 1, 65535),
                SyslogTcp = SyslogTcp.IsChecked == true, SyslogMinutes = Num(SyslogMinutes.Text, 5, 1, 1440), PromOn = PromOn.IsChecked == true
            };
            if (s.MqttOn && s.MqttHost.Length == 0) return "MQTT: broker address is missing.";
            if (s.WebhookOn) { var e = Webhook.ValidateUrl(s.WebhookUrl); if (e != null) return "Webhook: " + e + "."; }
            if (s.SyslogOn && s.SyslogHost.Length == 0) return "Syslog: server address is missing.";
            _cs = s; _csec = new ConnSecrets { MqttPass = MqttPass.Password, WebhookSecret = WebhookSecret.Password };
            _discoverySent = false;
            return null;
        }

        void OnOutChanged(object sender, RoutedEventArgs e)
        {
            if (_connLoading || Policy.DisableOutbound) return;
            var cb = sender as System.Windows.Controls.CheckBox;
            if (cb != null && cb.IsChecked == true && cb != PromOn)
            {
                string what = cb == MqttOn ? "to the MQTT broker you configured" : cb == WebhookOn ? "to the Webhook address you configured" : "to the Syslog server you configured";
                if (MessageBox.Show(this, "The metrics (load, memory, free space, GPU temperature and warnings) will be sent " + what + ". No passwords or file contents.\n\nEnable?", "Send outbound", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                { _connLoading = true; cb.IsChecked = false; _connLoading = false; }
            }
        }

        void OnOutSave(object sender, RoutedEventArgs e)
        {
            if (Policy.DisableOutbound) return;
            string err = ReadConn(); if (err != null) { OutStatus.Text = err; return; }
            ConnectorStore.Save(_cs); ConnectorStore.SaveSecrets(_csec);
            OutStatus.Text = "Saved.";
        }

        async void OnOutTest(object sender, RoutedEventArgs e)
        {
            if (Policy.DisableOutbound) return;
            string err = ReadConn(); if (err != null) { OutStatus.Text = err; return; }
            OutStatus.Text = "Sending...";
            var res = new List<string>();
            if (_cs.MqttOn) res.Add("MQTT: " + (await SendMqtt() ?? "Sent"));
            if (_cs.WebhookOn) res.Add("Webhook: " + (await SendHook() ?? "Sent"));
            if (_cs.SyslogOn) res.Add("Syslog: " + (await SendSyslog(false) ?? (_cs.SyslogTcp ? "Sent" : "Sent (UDP does not confirm delivery)")));
            OutStatus.Text = res.Count == 0 ? "No connection is selected." : string.Join("  ·  ", res) + "  (Not saved. Click Save to enable.)";
        }

        // ---- data ----

        Dictionary<string, (double v, string unit, string name)> Metrics()
        {
            double free = 0; try { free = new System.IO.DriveInfo("C").AvailableFreeSpace / 1073741824.0; } catch { }
            var ms = new MEMORYSTATUSEX(); GlobalMemoryStatusEx(ms);
            return new Dictionary<string, (double, string, string)>
            {
                ["cpu"] = (Math.Round(CpuBar.Value), "%", "CPU"),
                ["ram"] = (ms.dwMemoryLoad, "%", "RAM"),
                ["disk_activity"] = (Math.Round(DiskBar.Value), "%", "Disk activity"),
                ["c_free_gb"] = (Math.Round(free), "GB", "C: free space"),
                ["gpu_load"] = (Math.Round(OvGpuBar.Value), "%", "GPU load"),
                ["gpu_temp"] = (Math.Round(OvTempBar.Value), "°C", "GPU temperature"),
                ["uptime_hours"] = (Math.Round(Environment.TickCount64 / 3600000.0, 1), "h", "Uptime")
            };
        }

        string Snapshot()
        {
            var m = Metrics();
            var d = new Dictionary<string, object> { ["computer"] = Environment.MachineName, ["time_utc"] = DateTime.UtcNow.ToString("s") + "Z", ["warnings"] = OvWarn.Text };
            foreach (var kv in m) d[kv.Key] = kv.Value.v;
            return JsonSerializer.Serialize(d);
        }

        string Prometheus()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var kv in Metrics())
            {
                sb.AppendLine("# TYPE pccenter_" + kv.Key + " gauge");
                sb.AppendLine("pccenter_" + kv.Key + "{computer=\"" + Environment.MachineName + "\"} " + kv.Value.v.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        async Task<string> SendMqtt()
        {
            var cs = _cs; string id = (Environment.MachineName + "").ToLowerInvariant().Replace(' ', '_');
            string pre = cs.MqttPrefix + "/" + id + "/";
            var m = Dispatcher.Invoke(Metrics);
            var msgs = new List<(string, string)>();
            if (!_discoverySent)
                foreach (var kv in m)
                    msgs.Add(("homeassistant/sensor/pccenter_" + id + "/" + kv.Key + "/config", JsonSerializer.Serialize(new Dictionary<string, object>
                    {
                        ["name"] = kv.Value.name, ["unique_id"] = "pccenter_" + id + "_" + kv.Key, ["state_topic"] = pre + kv.Key,
                        ["unit_of_measurement"] = kv.Value.unit, ["expire_after"] = 300,
                        ["device"] = new Dictionary<string, object> { ["identifiers"] = new[] { "pccenter_" + id }, ["name"] = "PC Center " + Environment.MachineName, ["manufacturer"] = "PC Center" }
                    })));
            foreach (var kv in m) msgs.Add((pre + kv.Key, kv.Value.v.ToString(CultureInfo.InvariantCulture)));
            string err = await Mqtt.Publish(cs, _csec.MqttPass, msgs);
            if (err == null) _discoverySent = true;
            return err;
        }

        Task<string> SendHook() { return Webhook.Send(_cs.WebhookUrl, _csec.WebhookSecret, Dispatcher.Invoke(Snapshot)); }

        Task<string> SendSyslog(bool warning)
        {
            string line = Dispatcher.Invoke(() => "cpu=" + Math.Round(CpuBar.Value) + "% ram=" + Math.Round(RamBar.Value) + "% disk_activity=" + Math.Round(DiskBar.Value) + "% gpu_temp=" + Math.Round(OvTempBar.Value) + "C warnings=" + OvWarn.Text.Replace(' ', '_'));
            return Syslog.Send(_cs, line, warning);
        }

        async Task ConnTick()
        {
            if (Policy.DisableOutbound || _connBusy || !IsLoaded) return;
            _connBusy = true;
            try
            {
                var now = DateTime.Now; var st = new List<string>();
                if (_cs.MqttOn && (now - _lastMqtt).TotalSeconds >= _cs.MqttSeconds) { _lastMqtt = now; var e = await SendMqtt(); st.Add("MQTT: " + (e ?? "OK")); }
                if (_cs.WebhookOn && (now - _lastHook).TotalMinutes >= _cs.WebhookMinutes) { _lastHook = now; var e = await SendHook(); st.Add("Webhook: " + (e ?? "OK")); }
                string warn = OvWarn.Text;
                bool newWarn = warn != "None" && warn != _lastWarn && warn != "--";
                _lastWarn = warn;
                if (_cs.SyslogOn && ((now - _lastSyslog).TotalMinutes >= _cs.SyslogMinutes || newWarn)) { _lastSyslog = now; var e = await SendSyslog(warn != "None"); st.Add("Syslog: " + (e ?? "OK")); }
                if (st.Count > 0) OutStatus.Text = now.ToString("HH:mm:ss") + "  " + string.Join("  ·  ", st);
            }
            finally { _connBusy = false; }
        }
    }
}
