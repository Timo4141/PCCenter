using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace PCCenter
{
    /// <summary>Non-secret connector settings (connectors.json). Passwords and secrets live in connectors.dat (DPAPI).</summary>
    public class ConnSettings
    {
        public bool MqttOn { get; set; }
        public string MqttHost { get; set; } = "";
        public int MqttPort { get; set; } = 1883;
        public bool MqttTls { get; set; }
        public string MqttUser { get; set; } = "";
        public string MqttPrefix { get; set; } = "pccenter";
        public int MqttSeconds { get; set; } = 30;

        public bool WebhookOn { get; set; }
        public string WebhookUrl { get; set; } = "";
        public int WebhookMinutes { get; set; } = 5;

        public bool SyslogOn { get; set; }
        public string SyslogHost { get; set; } = "";
        public int SyslogPort { get; set; } = 514;
        public bool SyslogTcp { get; set; }
        public int SyslogMinutes { get; set; } = 5;

        public bool PromOn { get; set; }
    }

    public class ConnSecrets { public string MqttPass { get; set; } = ""; public string WebhookSecret { get; set; } = ""; }

    public static class ConnectorStore
    {
        static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter");
        static string JsonFile => Path.Combine(Dir, App.Preview ? "connectors-preview.json" : "connectors.json");
        static string SecFile => Path.Combine(Dir, App.Preview ? "connectors-preview.dat" : "connectors.dat");

        public static ConnSettings Load()
        {
            try { if (File.Exists(JsonFile)) return JsonSerializer.Deserialize<ConnSettings>(File.ReadAllText(JsonFile)) ?? new ConnSettings(); } catch { }
            return new ConnSettings();
        }
        public static void Save(ConnSettings s) { try { Directory.CreateDirectory(Dir); File.WriteAllText(JsonFile, JsonSerializer.Serialize(s)); } catch { } }

        public static ConnSecrets LoadSecrets()
        {
            try { return JsonSerializer.Deserialize<ConnSecrets>(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(SecFile), null, DataProtectionScope.CurrentUser))) ?? new ConnSecrets(); }
            catch { return new ConnSecrets(); }
        }
        public static void SaveSecrets(ConnSecrets s)
        {
            try { Directory.CreateDirectory(Dir); File.WriteAllBytes(SecFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(s)), null, DataProtectionScope.CurrentUser)); } catch { }
        }
    }

    /// <summary>Minimal MQTT 3.1.1 publisher (QoS 0, retained). Connects, publishes a batch, disconnects. TLS uses normal certificate validation.</summary>
    public static class Mqtt
    {
        static void Str(List<byte> b, string s) { var d = Encoding.UTF8.GetBytes(s); b.Add((byte)(d.Length >> 8)); b.Add((byte)d.Length); b.AddRange(d); }
        static void Len(List<byte> b, int n) { do { int d = n % 128; n /= 128; if (n > 0) d |= 128; b.Add((byte)d); } while (n > 0); }

        public static async Task<string> Publish(ConnSettings s, string pass, IEnumerable<(string topic, string payload)> msgs)
        {
            try
            {
                using (var tcp = new TcpClient { SendTimeout = 8000, ReceiveTimeout = 8000 })
                {
                    await tcp.ConnectAsync(s.MqttHost, s.MqttPort).WaitAsync(TimeSpan.FromSeconds(8));
                    Stream st = tcp.GetStream();
                    if (s.MqttTls) { var ssl = new SslStream(st, false); await ssl.AuthenticateAsClientAsync(s.MqttHost); st = ssl; }

                    var vh = new List<byte>(); Str(vh, "MQTT"); vh.Add(4);
                    bool auth = !string.IsNullOrEmpty(s.MqttUser);
                    vh.Add((byte)(0x02 | (auth ? 0x80 | 0x40 : 0))); vh.Add(0); vh.Add(60);
                    Str(vh, "pccenter-" + Environment.MachineName);
                    if (auth) { Str(vh, s.MqttUser); Str(vh, pass ?? ""); }
                    var pkt = new List<byte> { 0x10 }; Len(pkt, vh.Count); pkt.AddRange(vh);
                    await st.WriteAsync(pkt.ToArray(), 0, pkt.Count);

                    var ack = new byte[4]; int got = 0;
                    while (got < 4) { int r = await st.ReadAsync(ack, got, 4 - got); if (r <= 0) return "Connection closed"; got += r; }
                    if (ack[0] != 0x20 || ack[3] != 0) return ack[3] == 4 || ack[3] == 5 ? "Wrong user name or password" : "The broker rejected the connection (code " + ack[3] + ")";

                    foreach (var m in msgs)
                    {
                        var body = new List<byte>(); Str(body, m.topic); body.AddRange(Encoding.UTF8.GetBytes(m.payload));
                        var p = new List<byte> { 0x31 }; Len(p, body.Count); p.AddRange(body);
                        await st.WriteAsync(p.ToArray(), 0, p.Count);
                    }
                    await st.WriteAsync(new byte[] { 0xE0, 0 }, 0, 2);
                    await st.FlushAsync();
                }
                return null;
            }
            catch (Exception ex) { return NetErr.Friendly(ex, s.MqttHost + ":" + s.MqttPort); }
        }
    }
    public static class NetErr
    {
        /// <summary>Plain-language reason for a failed connection attempt.</summary>
        public static string Friendly(Exception ex, string where)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is SocketException se)
                {
                    if (se.SocketErrorCode == SocketError.ConnectionRefused) return "Connection refused: nothing is listening on " + where + ". Check the address, port and that the server is running.";
                    if (se.SocketErrorCode == SocketError.HostNotFound || se.SocketErrorCode == SocketError.NoData) return "Address not found (" + where + ").";
                    if (se.SocketErrorCode == SocketError.TimedOut) return "No response from " + where + " (timed out). A firewall may be blocking it.";
                    if (se.SocketErrorCode == SocketError.NetworkUnreachable || se.SocketErrorCode == SocketError.HostUnreachable) return "Cannot reach " + where + " from the current network.";
                }
                if (e is System.Security.Authentication.AuthenticationException) return "TLS verification failed: the server certificate is invalid or untrusted.";
                if (e is TimeoutException || e is TaskCanceledException) return "No response from " + where + " (timed out).";
            }
            return ex.Message;
        }
    }


    public static class Webhook
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        /// <summary>HTTPS only, except plain HTTP to this machine or a private network address.</summary>
        public static string ValidateUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "Invalid address";
            if (u.Scheme == "https") return null;
            if (u.Scheme != "http") return "Only http or https";
            if (u.IsLoopback) return null;
            if (IPAddress.TryParse(u.Host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                if (b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)) return null;
            }
            return "An external address must use https";
        }

        public static async Task<string> Send(string url, string secret, string json)
        {
            string err = ValidateUrl(url); if (err != null) return err;
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                req.Headers.Add("User-Agent", "PCCenter");
                if (!string.IsNullOrEmpty(secret))
                    using (var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret)))
                        req.Headers.Add("X-PCCenter-Signature", "sha256=" + BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(json))).Replace("-", "").ToLowerInvariant());
                var r = await Http.SendAsync(req);
                return r.IsSuccessStatusCode ? null : "The server returned " + (int)r.StatusCode;
            }
            catch (Exception ex) { return NetErr.Friendly(ex, new Uri(url).Authority); }
        }
    }

    public static class Syslog
    {
        /// <summary>RFC 5424 message, facility user (1), severity informational/warning.</summary>
        public static async Task<string> Send(ConnSettings s, string msg, bool warning)
        {
            try
            {
                int pri = 1 * 8 + (warning ? 4 : 6);
                string line = "<" + pri + ">1 " + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ") + " " + Environment.MachineName + " PCCenter - - - " + msg;
                var data = Encoding.UTF8.GetBytes(line + (s.SyslogTcp ? "\n" : ""));
                if (s.SyslogTcp)
                    using (var t = new TcpClient())
                    {
                        await t.ConnectAsync(s.SyslogHost, s.SyslogPort).WaitAsync(TimeSpan.FromSeconds(8));
                        await t.GetStream().WriteAsync(data, 0, data.Length);
                    }
                else
                    using (var u = new UdpClient()) await u.SendAsync(data, data.Length, s.SyslogHost, s.SyslogPort);
                return null;
            }
            catch (Exception ex) { return NetErr.Friendly(ex, s.SyslogHost + ":" + s.SyslogPort); }
        }
    }
}
