using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PCCenter
{
    public class NetCfg
    {
        public string Name { get; set; } = "";
        public bool Dhcp { get; set; } = true;
        public string Ip { get; set; } = "";
        public string Mask { get; set; } = "";
        public string Gateway { get; set; } = "";
        public string Dns1 { get; set; } = "";
        public string Dns2 { get; set; } = "";
    }

    public static class NetAdvanced
    {
        public static bool V4(string s) { return IPAddress.TryParse(s, out var a) && a.AddressFamily == AddressFamily.InterNetwork && s.Split('.').Length == 4; }

        static bool ValidMask(string s)
        {
            if (!V4(s)) return false;
            uint m = BitConverter.ToUInt32(IPAddress.Parse(s).GetAddressBytes().Reverse().ToArray(), 0);
            return m != 0 && ((~m + 1) & ~m) == 0;       // contiguous ones
        }

        /// <summary>Returns a Hebrew error or null.</summary>
        public static string Validate(NetCfg c)
        {
            if (string.IsNullOrEmpty(c.Name) || c.Name.Contains("\"")) return "Invalid adapter name";
            if (c.Dhcp) return null;
            if (!V4(c.Ip)) return "Invalid IP address (e.g. 192.168.1.50)";
            if (c.Ip.StartsWith("0.") || c.Ip.StartsWith("127.") || c.Ip.StartsWith("224.") || c.Ip.StartsWith("255.")) return "IP address not suitable for an adapter";
            if (!ValidMask(c.Mask)) return "Invalid subnet mask (e.g. 255.255.255.0)";
            if (c.Gateway != "" && !V4(c.Gateway)) return "Invalid gateway address";
            if (c.Dns1 != "" && !V4(c.Dns1)) return "Invalid DNS address";
            if (c.Dns2 != "" && !V4(c.Dns2)) return "Invalid secondary DNS address";
            if (c.Dns1 == "" && c.Dns2 != "") return "Enter a primary DNS before a secondary one";
            return null;
        }

        /// <summary>Current IPv4 configuration of an adapter, readable without admin.</summary>
        public static NetCfg Read(NetworkInterface n)
        {
            var c = new NetCfg { Name = n.Name };
            try
            {
                var p = n.GetIPProperties();
                var v4 = p.GetIPv4Properties();
                c.Dhcp = v4 != null && v4.IsDhcpEnabled;
                var u = p.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."));
                if (u != null) { c.Ip = u.Address.ToString(); try { c.Mask = u.IPv4Mask?.ToString() ?? ""; } catch { } }
                var g = p.GatewayAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (g != null) c.Gateway = g.Address.ToString();
                var d = p.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();
                if (d.Count > 0) c.Dns1 = d[0];
                if (d.Count > 1) c.Dns2 = d[1];
            }
            catch { }
            return c;
        }

        public static string ToB64(NetCfg c) { return Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(c))); }
        public static NetCfg FromB64(string s) { return JsonSerializer.Deserialize<NetCfg>(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(s))); }

        // ---------- TCP connections per process (no admin needed) ----------
        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int cls, int reserved);

        public class Conn { public int Pid; public string Remote; public int Port; }

        public static List<Conn> Connections()
        {
            var list = new List<Conn>();
            foreach (int af in new[] { 2, 23 })
            {
                int size = 0;
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, 5, 0);
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    if (GetExtendedTcpTable(buf, ref size, false, af, 5, 0) != 0) continue;
                    int n = Marshal.ReadInt32(buf);
                    int row = af == 2 ? 24 : 56;
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr r = buf + 4 + i * row;
                        if (af == 2)
                        {
                            int state = Marshal.ReadInt32(r, 0);
                            if (state != 5) continue;
                            var addr = new IPAddress((uint)Marshal.ReadInt32(r, 12));
                            int port = (ushort)System.Net.IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(r, 16));
                            int pid = Marshal.ReadInt32(r, 20);
                            if (IPAddress.IsLoopback(addr)) continue;
                            list.Add(new Conn { Pid = pid, Remote = addr.ToString(), Port = port });
                        }
                        else
                        {
                            int state = Marshal.ReadInt32(r, 48);
                            if (state != 5) continue;
                            var b = new byte[16]; Marshal.Copy(r + 24, b, 0, 16);
                            var addr = new IPAddress(b);
                            int port = (ushort)System.Net.IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(r, 44));
                            int pid = Marshal.ReadInt32(r, 52);
                            if (IPAddress.IsLoopback(addr)) continue;
                            list.Add(new Conn { Pid = pid, Remote = addr.ToString(), Port = port });
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return list;
        }
    }
}
