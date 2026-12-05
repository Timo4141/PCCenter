using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PCCenter
{
    /// <summary>
    /// Tiny local HTTP API for AI tools. Loopback only (127.0.0.1), bearer token required, browser requests rejected
    /// (Origin header / wrong Host header), small request bodies, throttled after repeated bad tokens.
    /// </summary>
    public class ApiServer
    {
        public delegate (int status, object body) Handler(string method, string path, NameValueCollection query, string body);

        HttpListener _l;
        string _token;
        Handler _h;
        volatile bool _run;
        int _port;
        readonly Queue<DateTime> _fails = new Queue<DateTime>();
        public long Requests;
        public DateTime LastRequest;
        public string LastPath = "";

        // ---- who is using the token (identified by the owning process of the loopback connection) ----
        public class ClientInfo { public int Pid; public string Name; public string Path; public DateTime First, Last; public long Count; public string LastRequest; }
        public readonly Dictionary<string, ClientInfo> Clients = new Dictionary<string, ClientInfo>();

        [System.Runtime.InteropServices.DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int cls, uint reserved);

        static int OwnerPid(int clientPort)
        {
            int size = 0; GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0);
            IntPtr buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buf, ref size, false, 2, 5, 0) != 0) return 0;
                int n = System.Runtime.InteropServices.Marshal.ReadInt32(buf);
                for (int i = 0; i < n; i++)
                {
                    IntPtr row = buf + 4 + i * 24;   // state, localAddr, localPort, remoteAddr, remotePort, pid (6 x uint)
                    int lp = ((System.Runtime.InteropServices.Marshal.ReadInt32(row, 8) & 0xFF) << 8) | ((System.Runtime.InteropServices.Marshal.ReadInt32(row, 8) >> 8) & 0xFF);
                    if (lp == clientPort) return System.Runtime.InteropServices.Marshal.ReadInt32(row, 20);
                }
            }
            catch { }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
            return 0;
        }

        void NoteClient(HttpListenerContext c)
        {
            try
            {
                int pid = OwnerPid(c.Request.RemoteEndPoint.Port);
                string name = "Unknown", path = "";
                if (pid > 0) try { var p = System.Diagnostics.Process.GetProcessById(pid); name = p.ProcessName; try { path = p.MainModule.FileName; } catch { } } catch { name = "Process " + pid + " (exited)"; }
                string key = pid > 0 ? name + "#" + pid : "unknown";
                lock (Clients)
                {
                    if (!Clients.TryGetValue(key, out var ci)) Clients[key] = ci = new ClientInfo { Pid = pid, Name = name, Path = path, First = DateTime.Now };
                    ci.Last = DateTime.Now; ci.Count++; ci.LastRequest = c.Request.HttpMethod + " " + c.Request.Url.AbsolutePath;
                }
            }
            catch { }
        }

        public bool Running { get { return _run; } }
        public string Url { get { return "http://127.0.0.1:" + _port; } }

        /// <summary>Starts listening. Returns null on success or an error text.</summary>
        public string Start(int port, string token, Handler h)
        {
            Stop();
            try
            {
                _port = port; _token = token; _h = h;
                _l = new HttpListener();
                _l.Prefixes.Add("http://127.0.0.1:" + port + "/");
                _l.Start();
                _run = true;
                Task.Run(Loop);
                return null;
            }
            catch (Exception ex) { _run = false; try { _l?.Close(); } catch { } return ex.Message; }
        }

        public void SetToken(string t) { _token = t; }

        public void Stop()
        {
            _run = false;
            try { _l?.Stop(); _l?.Close(); } catch { }
            _l = null;
        }

        async Task Loop()
        {
            while (_run)
            {
                HttpListenerContext ctx;
                try { ctx = await _l.GetContextAsync(); }
                catch { break; }
                _ = Task.Run(() => Serve(ctx));
            }
        }

        static bool Eq(string a, string b)
        {
            var x = Encoding.UTF8.GetBytes(a ?? ""); var y = Encoding.UTF8.GetBytes(b ?? "");
            return CryptographicOperations.FixedTimeEquals(x, y) && x.Length == y.Length;
        }

        void Reply(HttpListenerContext c, int status, object body)
        {
            try
            {
                bool text = body is string;
                var json = Encoding.UTF8.GetBytes(text ? (string)body : JsonSerializer.Serialize(body, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                c.Response.StatusCode = status;
                c.Response.ContentType = text ? "text/plain; version=0.0.4; charset=utf-8" : "application/json; charset=utf-8";
                c.Response.Headers["Cache-Control"] = "no-store";
                c.Response.ContentLength64 = json.Length;
                c.Response.OutputStream.Write(json, 0, json.Length);
            }
            catch { }
            finally { try { c.Response.Close(); } catch { } }
        }

        void Serve(HttpListenerContext c)
        {
            try
            {
                var req = c.Request;
                // keep browsers (and DNS-rebinding pages) out
                string host = req.Headers["Host"] ?? "";
                if (req.Headers["Origin"] != null || (host != "127.0.0.1:" + _port && host != "localhost:" + _port))
                { Reply(c, 403, new { error = "forbidden" }); return; }

                lock (_fails)
                {
                    while (_fails.Count > 0 && (DateTime.UtcNow - _fails.Peek()).TotalSeconds > 60) _fails.Dequeue();
                    if (_fails.Count >= 10) { Reply(c, 429, new { error = "too many bad tokens, wait a minute" }); return; }
                }
                string auth = req.Headers["Authorization"] ?? "";
                if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || !Eq(auth.Substring(7).Trim(), _token))
                {
                    lock (_fails) _fails.Enqueue(DateTime.UtcNow);
                    Reply(c, 401, new { error = "missing or wrong bearer token" });
                    return;
                }

                string body = "";
                if (req.HasEntityBody)
                {
                    if (req.ContentLength64 > 4096) { Reply(c, 413, new { error = "body too large" }); return; }
                    // ContentLength64 is -1 for chunked bodies: read at most 4096 chars regardless
                    var buf = new char[4097]; int got = 0, k;
                    using (var r = new StreamReader(req.InputStream, Encoding.UTF8))
                        while (got < buf.Length && (k = r.Read(buf, got, buf.Length - got)) > 0) got += k;
                    if (got > 4096) { Reply(c, 413, new { error = "body too large" }); return; }
                    body = new string(buf, 0, got);
                }
                NoteClient(c);
                Requests++; LastRequest = DateTime.Now; LastPath = req.HttpMethod + " " + req.Url.AbsolutePath;
                var res = _h(req.HttpMethod, req.Url.AbsolutePath.TrimEnd('/'), req.QueryString, body);
                Reply(c, res.status, res.body);
            }
            catch (Exception ex) { Reply(c, 500, new { error = ex.Message }); }
        }
    }
}
