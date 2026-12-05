using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PCCenter
{
    public class ScanRow
    {
        public string Ip { get; set; }
        public string Name { get; set; }
        public string Mac { get; set; }
    }

    public partial class MainWindow
    {
        bool _scanBusy;

        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        static extern int SendARP(int destIp, int srcIp, byte[] mac, ref int len);

        static bool LocalNet(out IPAddress ip, out uint mask)
        {
            ip = null; mask = 0;
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var props = nic.GetIPProperties();
                    if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && g.Address.ToString() != "0.0.0.0")) continue;
                    foreach (var ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                        ip = ua.Address;
                        mask = ToUInt(ua.IPv4Mask);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        static uint ToUInt(IPAddress a) { var b = a.GetAddressBytes(); return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3]; }
        static IPAddress FromUInt(uint v) => new IPAddress(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });

        async void OnScan(object sender, RoutedEventArgs e)
        {
            if (_scanBusy) return;
            if (!LocalNet(out var myIp, out uint mask)) { ScanStatus.Text = "No active network connection found."; return; }

            // Keep it to one subnet of at most 254 addresses (a /24 around this PC when the real one is larger).
            uint prefixMask = mask;
            if (BitCount(mask) < 24) prefixMask = 0xFFFFFF00u;
            uint my = ToUInt(myIp), net = my & prefixMask, bcast = net | ~prefixMask;
            var targets = new List<uint>();
            for (uint a = net + 1; a < bcast; a++) targets.Add(a);

            _scanBusy = true;
            BtnScan.IsEnabled = false;
            ScanList.ItemsSource = null;
            ScanBar.Visibility = Visibility.Visible; ScanBar.Value = 0; ScanBar.Maximum = targets.Count;
            ScanStatus.Text = "Scanning " + FromUInt(net + 1) + " to " + FromUInt(bcast - 1) + " ...";

            var found = new List<ScanRow>();
            int done = 0;
            try
            {
                using (var gate = new SemaphoreSlim(64))
                {
                    await Task.WhenAll(targets.Select(async t =>
                    {
                        await gate.WaitAsync();
                        try
                        {
                            var ip = FromUInt(t);
                            var mac = await Task.Run(() => Arp(ip));
                            if (mac != null)
                                lock (found) found.Add(new ScanRow { Ip = ip.ToString(), Mac = mac, Name = t == my ? "(this PC)" : "" });
                        }
                        finally
                        {
                            gate.Release();
                            int d = Interlocked.Increment(ref done);
                            if (d % 8 == 0 || d == targets.Count) Dispatcher.Invoke(() => ScanBar.Value = d);
                        }
                    }));
                }

                // Names (best effort, short timeout each)
                ScanStatus.Text = "Found " + found.Count + " devices. Resolving names...";
                await Task.WhenAll(found.Where(r => r.Name == "").Select(async r =>
                {
                    try
                    {
                        var t = Dns.GetHostEntryAsync(r.Ip);
                        if (await Task.WhenAny(t, Task.Delay(1500)) == t) r.Name = t.Result.HostName;
                    }
                    catch { }
                    if (string.IsNullOrEmpty(r.Name)) r.Name = "(no name)";
                }));

                ScanList.ItemsSource = found.OrderBy(r => ToUInt(IPAddress.Parse(r.Ip))).ToList();
                ScanStatus.Text = "Found " + found.Count + " devices on network " + FromUInt(net) + ". The 'Add to monitor' button adds a device to monitoring.";
            }
            catch (Exception ex) { ScanStatus.Text = "Scan failed: " + ex.Message; }
            finally
            {
                ScanBar.Visibility = Visibility.Collapsed;
                BtnScan.IsEnabled = true;
                _scanBusy = false;
            }
        }

        static int BitCount(uint v) { int c = 0; while (v != 0) { c += (int)(v & 1); v >>= 1; } return c; }

        static string Arp(IPAddress ip)
        {
            try
            {
                var mac = new byte[6];
                int len = mac.Length;
                int dest = BitConverter.ToInt32(ip.GetAddressBytes(), 0);
                if (SendARP(dest, 0, mac, ref len) != 0 || len < 6) return null;
                return BitConverter.ToString(mac, 0, 6).Replace('-', ':');
            }
            catch { return null; }
        }

        void OnScanAdd(object sender, RoutedEventArgs e)
        {
            if (((Button)sender).Tag is ScanRow r)
            {
                if (_mon.Any(x => string.Equals(x.Host, r.Ip, StringComparison.OrdinalIgnoreCase))) { ScanStatus.Text = r.Ip + " is already monitored."; return; }
                string name = r.Name.StartsWith("(") ? r.Ip : r.Name;
                var st = new MonState(new MonTarget { Name = name, Host = r.Ip, Alert = true });
                _mon.Add(st);
                UpdateMonCount(); SaveMon();
                _ = PingOne(st);
                ScanStatus.Text = "Added to monitor: " + name + " (alert is on, can be turned off in the Monitor tab).";
            }
        }
    }
}
