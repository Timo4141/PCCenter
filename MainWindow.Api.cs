using System.Security.Cryptography;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace PCCenter
{
    /// <summary>Local API for AI tools: read-only by default, optional small set of safe actions. Off until the user enables it.</summary>
    public partial class MainWindow
    {
        readonly ApiServer _api = new ApiServer();
        string _apiToken;
        DispatcherTimer _apiUi;
        static int ApiPort { get { return App.Preview ? 47832 : 47831; } }
        static string ApiTokenFile { get { return Path.Combine(DataDir, App.Preview ? "api-preview.dat" : "api.dat"); } }

        void InitApi()
        {
            _apiToken = LoadApiToken();
            if (_apiToken == null) { _apiToken = NewToken(); SaveApiToken(_apiToken); }
            _loadingAdv = true;
            ApiOn.IsChecked = _adv.ApiOn; ApiActions.IsChecked = _adv.ApiActions;
            _loadingAdv = false;
            _apiUi = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _apiUi.Tick += (s, e) => UpdateApiUi();
            _apiUi.Start();
            ApplyApi();
        }

        static string NewToken()
        {
            var b = new byte[32]; RandomNumberGenerator.Fill(b);
            return Convert.ToBase64String(b).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        static string LoadApiToken()
        {
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(ApiTokenFile), null, DataProtectionScope.CurrentUser)); }
            catch { return null; }
        }

        static void SaveApiToken(string t)
        {
            try { Directory.CreateDirectory(DataDir); File.WriteAllBytes(ApiTokenFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(t), null, DataProtectionScope.CurrentUser)); } catch { }
        }

        string _apiErr;

        void ApplyApi()
        {
            _apiErr = null;
            if (_adv.ApiOn && !Policy.DisableApi) _apiErr = _api.Start(ApiPort, _apiToken, HandleApi); else _api.Stop();
            UpdateApiUi();
        }

        void UpdateApiUi()
        {
            if (_apiErr != null) ApiStatus.Text = "לא הצלחתי להפעיל: " + _apiErr;
            else if (_api.Running)
                ApiStatus.Text = "פעיל ב-‎" + _api.Url + "  ·  בקשות: " + _api.Requests
                    + (_api.Requests > 0 ? "  ·  אחרונה: " + _api.LastRequest.ToString("HH:mm:ss") + " " + _api.LastPath : "")
                    + (_adv.ApiActions ? "  ·  פעולות מופעלות" : "  ·  קריאה בלבד");
            else ApiStatus.Text = "כבוי";
            ApiTokenText.Text = ApiShowToken.IsChecked == true ? _apiToken : new string('•', 24);
            ApiActions.IsEnabled = _adv.ApiOn && !Policy.ApiReadOnly;
            ApiOn.IsEnabled = !Policy.DisableApi;
            bool apiLive = _adv.ApiOn && !Policy.DisableApi;   // token controls only while the API is on
            if (!apiLive && ApiShowToken.IsChecked == true) ApiShowToken.IsChecked = false;
            ApiShowToken.IsEnabled = ApiBtnCopy.IsEnabled = ApiBtnClients.IsEnabled = ApiBtnNew.IsEnabled = ApiBtnOwn.IsEnabled = ApiBtnHelp.IsEnabled = apiLive;
            if (Policy.DisableApi) ApiStatus.Text = "כבוי. " + Policy.LockedText + ".";
            else if (Policy.ApiReadOnly && _api.Running) ApiStatus.Text += "  ·  " + Policy.LockedText + " (קריאה בלבד)";
            if (ApiShowToken.IsChecked == true && (DateTime.Now - _tokenShownAt).TotalSeconds > 60) { ApiShowToken.IsChecked = false; ApiTokenText.Text = new string((char)8226, 24); }
        }

        void OnApiOn(object sender, RoutedEventArgs e)
        {
            if (_loadingAdv) return;
            if (ApiOn.IsChecked == true)
            {
                var r = MessageBox.Show(this,
                    "ה-API מאפשר לתוכנה או לכלי AI שרצים במחשב הזה לקרוא מידע על המחשב: עומס, חומרה, רשימת הפעלה, שמות תהליכים, סיכום יומני ווינדוס ויעדי הניטור.\n\n" +
                    "הוא מאזין רק בכתובת 127.0.0.1 (לא נגיש מהרשת), וכל בקשה דורשת טוקן סודי. מי שמחזיק בטוקן יכול לקרוא את המידע הזה, לכן אל תשתף אותו ואל תדביק אותו בצ׳אט שלא סומכים עליו.\n\n" +
                    "לא נחשפים: סיסמאות, טוקן Home Assistant, תוכן קבצים, שורות פקודה.\n\nלהפעיל?",
                    "הפעלת API מקומי", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (r != MessageBoxResult.Yes) { _loadingAdv = true; ApiOn.IsChecked = false; _loadingAdv = false; return; }
            }
            _adv.ApiOn = ApiOn.IsChecked == true;
            if (!_adv.ApiOn) _adv.ApiActions = false;
            _loadingAdv = true; ApiActions.IsChecked = _adv.ApiActions; _loadingAdv = false;
            SaveAdv(); ApplyApi();
        }

        void OnApiActions(object sender, RoutedEventArgs e)
        {
            if (_loadingAdv) return;
            if (ApiActions.IsChecked == true)
            {
                var r = MessageBox.Show(this,
                    "פעולות מאפשרות למי שמחזיק בטוקן גם לשנות דברים קטנים: להחליף מצב מחשב (משחקים/צילום/רגיל, כולל התאורה דרך Home Assistant), לפתוח לשונית בתוכנה ולהציג או להסתיר את הווידג׳ט.\n\n" +
                    "אין פעולות של מחיקה, ניקוי, הרשאות מנהל, נקודות שחזור או שינוי הפעלה.\n\nלאפשר פעולות?",
                    "אישור פעולות ב-API", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (r != MessageBoxResult.Yes) { _loadingAdv = true; ApiActions.IsChecked = false; _loadingAdv = false; return; }
            }
            _adv.ApiActions = ApiActions.IsChecked == true;
            SaveAdv(); UpdateApiUi();
        }

        DateTime _verifiedAt = DateTime.MinValue, _tokenShownAt = DateTime.MinValue;

        /// <summary>Asks Windows to confirm that the person at the keyboard is allowed (UAC consent / admin credentials / Windows Hello).</summary>
        bool VerifyOwner()
        {
            if ((DateTime.Now - _verifiedAt).TotalSeconds < 60) return true;
            try
            {
                var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath, "--verify") { Verb = "runas", UseShellExecute = true });
                p.WaitForExit(120000);
                if (p.ExitCode == 0) { _verifiedAt = DateTime.Now; return true; }
            }
            catch { }
            ApiStatus.Text = "האימות בוטל. הטוקן לא הוצג.";
            return false;
        }

        void OnApiShow(object sender, RoutedEventArgs e)
        {
            if (ApiShowToken.IsChecked == true) { if (!VerifyOwner()) { ApiShowToken.IsChecked = false; return; } _tokenShownAt = DateTime.Now; }
            UpdateApiUi();
        }

        void OnApiCopyToken(object sender, RoutedEventArgs e) { if (!VerifyOwner()) return; try { Clipboard.SetText(_apiToken); ApiStatus.Text = "הטוקן הועתק ללוח. אל תשתף אותו."; } catch { } }

        void OnApiNewToken(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, "ליצור טוקן חדש? הטוקן הישן יפסיק לעבוד מיד, וכלי AI שהגדרת יצטרכו את החדש.", "טוקן חדש", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _apiToken = NewToken(); SaveApiToken(_apiToken); _api.SetToken(_apiToken); UpdateApiUi();
        }

        void OnApiClients(object sender, RoutedEventArgs e)
        {
            List<ApiServer.ClientInfo> list;
            lock (_api.Clients) list = _api.Clients.Values.OrderByDescending(x => x.Last).ToList();
            var sb = new StringBuilder();
            if (!_api.Running) sb.AppendLine("ה-API כבוי כרגע.\n");
            if (list.Count == 0) sb.AppendLine("אף תוכנה עוד לא פנתה ל-API עם הטוקן מאז שהתוכנה הופעלה.");
            foreach (var c in list)
            {
                bool live = (DateTime.Now - c.Last).TotalMinutes < 10;
                sb.AppendLine((live ? "● פעיל  " : "○ לא פעיל  ") + c.Name + (c.Pid > 0 ? "  (PID " + c.Pid + ")" : ""));
                if (!string.IsNullOrEmpty(c.Path)) sb.AppendLine("   " + c.Path);
                sb.AppendLine("   בקשות: " + c.Count + "  ·  ראשונה: " + c.First.ToString("HH:mm:ss") + "  ·  אחרונה: " + c.Last.ToString("HH:mm:ss") + "  " + c.LastRequest);
                sb.AppendLine();
            }
            sb.AppendLine("תוכנה פעילה = פנתה ב-10 הדקות האחרונות. אם מופיעה תוכנה שאינך מכיר, צור טוקן חדש. הרשימה מתאפסת כשסוגרים את PC Center.");
            MessageBox.Show(this, sb.ToString(), "תוכנות שמשתמשות בטוקן", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        void OnApiSetToken(object sender, RoutedEventArgs e)
        {
            var box = new System.Windows.Controls.PasswordBox { Margin = new Thickness(0, 6, 0, 0), FlowDirection = FlowDirection.LeftToRight };
            var msg = new System.Windows.Controls.TextBlock { TextWrapping = TextWrapping.Wrap, Text = "הדבק או הקלד טוקן משלך (לפחות 24 תווים: אותיות, ספרות, - _ . בלבד). הטוקן הישן יפסיק לעבוד מיד. עדיף טוקן אקראי וארוך." };
            var err = new System.Windows.Controls.TextBlock { Foreground = System.Windows.Media.Brushes.OrangeRed, Margin = new Thickness(0, 6, 0, 0) };
            var ok = new System.Windows.Controls.Button { Content = "שמור", Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 10, 8, 0), IsDefault = true };
            var cancel = new System.Windows.Controls.Button { Content = "בטל", Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 10, 0, 0), IsCancel = true };
            var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            row.Children.Add(ok); row.Children.Add(cancel);
            var sp = new System.Windows.Controls.StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(msg); sp.Children.Add(box); sp.Children.Add(err); sp.Children.Add(row);
            var w = new Window { Title = "טוקן משלי", Width = 440, SizeToContent = SizeToContent.Height, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, FlowDirection = FlowDirection.RightToLeft, Content = sp, Background = (System.Windows.Media.Brush)FindResource("Bg"), Foreground = (System.Windows.Media.Brush)FindResource("Fg") };
            ok.Click += (s2, e2) =>
            {
                string t = box.Password.Trim();
                if (t.Length < 24 || !System.Text.RegularExpressions.Regex.IsMatch(t, "^[A-Za-z0-9_.\\-]+$")) { err.Text = "הטוקן קצר מדי או מכיל תווים לא מותרים."; return; }
                _apiToken = t; SaveApiToken(t); _api.SetToken(t); w.DialogResult = true;
            };
            if (w.ShowDialog() == true) { UpdateApiUi(); ApiStatus.Text = "הטוקן הוחלף. הטוקן הקודם כבר לא תקף."; }
        }

        void OnApiCopyHelp(object sender, RoutedEventArgs e)
        {
            var sb = new StringBuilder();
            sb.AppendLine("PC Center local API (read " + (_adv.ApiActions ? "+ actions" : "only") + ")");
            sb.AppendLine("Base URL: " + "http://127.0.0.1:" + ApiPort);
            sb.AppendLine("Auth header: Authorization: Bearer <TOKEN>   (token was NOT copied here; copy it with the token button)");
            sb.AppendLine("Start with: GET /v1/capabilities   and   GET /v1/openapi.json");
            sb.AppendLine("Example: curl -H \"Authorization: Bearer <TOKEN>\" http://127.0.0.1:" + ApiPort + "/v1/status");
            try { Clipboard.SetText(sb.ToString()); ApiStatus.Text = "הוראות החיבור הועתקו (בלי הטוקן)."; } catch { }
        }

        // ---------------- request handling (runs on a thread-pool thread) ----------------

        T Ui<T>(Func<T> f) { return Dispatcher.Invoke(f); }

        (int, object) HandleApi(string method, string path, NameValueCollection q, string body)
        {
            if (method == "GET")
            {
                switch (path)
                {
                    case "/metrics":
                        if (!_cs.PromOn || Policy.DisableOutbound) return (404, new { error = "metrics endpoint is off" });
                        return (200, Ui(() => Prometheus()));
                    case "/v1/capabilities": return (200, Capabilities());
                    case "/v1/openapi.json": return (200, OpenApi());
                    case "/v1/status": return (200, Ui(() => Status()));
                    case "/v1/processes": return (200, Ui(() => ((ProcList.ItemsSource as IEnumerable<ProcRow>) ?? new ProcRow[0]).Select(r => new { name = r.Name, cpu = r.Cpu, memory = r.Mem }).ToList()));
                    case "/v1/monitor": return (200, Ui(() => _mon.Select(s => new { name = s.Name, host = s.Host, latency = s.Lat, uptime = s.Up, packet_loss_percent = LossPct(s), down = s.IsDown, recent_ms = s.Samples.ToArray() }).ToList()));
                    case "/v1/network": return (200, Network());
                    case "/v1/startup": return (200, StartupManager.List().Select(i => new { name = i.Name, source = i.Source, enabled = i.Enabled, missing = i.Missing, needs_admin = i.NeedsAdmin }).ToList());
                    case "/v1/events/summary":
                        int days = int.TryParse(q["days"], out var d) ? Math.Max(1, Math.Min(30, d)) : 7;
                        return (200, new { days, summary = DiagTools.Redact(EventSummary.Build(days, true)) });
                    case "/v1/sensors": return (200, Ui(() => Sensors()));
                    case "/v1/metrics/history": return (200, Ui(() => History(int.TryParse(q["hours"], out var h) ? Math.Max(1, Math.Min(168, h)) : 24)));
                }
                return (404, new { error = "unknown endpoint", see = "/v1/capabilities" });
            }
            if (method == "POST" && path.StartsWith("/v1/actions/"))
            {
                if (!_adv.ApiActions || Policy.ApiReadOnly) return (403, new { error = "actions are disabled (Advanced tab or organisation policy). Read endpoints still work." });
                JsonElement j; try { j = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body).RootElement; } catch { return (400, new { error = "invalid JSON" }); }
                switch (path)
                {
                    case "/v1/actions/mode":
                        string mode = j.TryGetProperty("mode", out var m) ? (m.GetString() ?? "").ToLowerInvariant() : "";
                        if (mode != "game" && mode != "photo" && mode != "normal") return (400, new { error = "mode must be game, photo or normal" });
                        if (App.Preview) return (409, new { error = "preview copy: mode buttons are disabled" });
                        Dispatcher.BeginInvoke(new Action(() => RunMode(mode)));
                        return (202, new { accepted = true, mode });
                    case "/v1/actions/open-tab":
                        string tab = j.TryGetProperty("tab", out var t) ? t.GetString() ?? "" : "";
                        var tabs = Ui(() => Tabs.Items.OfType<System.Windows.Controls.TabItem>().Select(x => x.Header as string).Where(x => x != null).ToList());
                        if (!tabs.Contains(tab)) return (400, new { error = "unknown tab", tabs });
                        Dispatcher.BeginInvoke(new Action(() => OpenTab(tab)));
                        return (200, new { opened = tab });
                    case "/v1/actions/widget":
                        bool on = j.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True;
                        Dispatcher.BeginInvoke(new Action(() => WidgetOn.IsChecked = on));
                        return (200, new { widget = on });
                }
                return (404, new { error = "unknown action", see = "/v1/capabilities" });
            }
            return (405, new { error = "method not allowed" });
        }

        static string LossPct(MonState s) { return Loss(s); }

        object Capabilities()
        {
            return new
            {
                app = "PC Center",
                version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3),
                preview = App.Preview,
                actions_enabled = _adv.ApiActions,
                read = new[] { "GET /v1/status", "GET /v1/metrics/history?hours=24 (1-168)", "GET /v1/processes", "GET /v1/monitor", "GET /v1/network", "GET /v1/startup", "GET /v1/events/summary?days=7 (1-30)", "GET /v1/sensors", "GET /v1/openapi.json" },
                actions = new[] { "POST /v1/actions/mode {\"mode\":\"game|photo|normal\"}", "POST /v1/actions/open-tab {\"tab\":\"<tab name>\"}", "POST /v1/actions/widget {\"on\":true|false}" },
                not_available = "no deletion, cleanup, elevation, restore points, startup changes, passwords or file contents"
            };
        }

        object OpenApi()
        {
            Func<string, object> get = s => new Dictionary<string, object> { ["get"] = new { summary = s, responses = new Dictionary<string, object> { ["200"] = new { description = "JSON" } } } };
            Func<string, object> post = s => new Dictionary<string, object> { ["post"] = new { summary = s, responses = new Dictionary<string, object> { ["200"] = new { description = "JSON" } } } };
            return new Dictionary<string, object>
            {
                ["openapi"] = "3.0.3",
                ["info"] = new { title = "PC Center local API", version = "1" },
                ["servers"] = new[] { new { url = "http://127.0.0.1:" + ApiPort } },
                ["components"] = new { securitySchemes = new { bearer = new { type = "http", scheme = "bearer" } } },
                ["security"] = new[] { new Dictionary<string, string[]> { ["bearer"] = new string[0] } },
                ["paths"] = new Dictionary<string, object>
                {
                    ["/v1/status"] = get("CPU, RAM, GPU, temperatures, disk, network, current PC mode, uptime"),
                    ["/v1/metrics/history"] = get("CPU/RAM/free-space history, query hours=1..168"),
                    ["/v1/processes"] = get("Top processes by CPU (names only)"),
                    ["/v1/monitor"] = get("Monitored targets: latency, packet loss"),
                    ["/v1/network"] = get("Adapters with link speed and byte counters"),
                    ["/v1/startup"] = get("Startup items (names, enabled)"),
                    ["/v1/events/summary"] = get("Windows event log summary, query days=1..30"),
                    ["/v1/sensors"] = get("Hardware sensors (only when the elevated helper is running)"),
                    ["/v1/actions/mode"] = post("Switch PC mode (needs actions enabled)"),
                    ["/v1/actions/open-tab"] = post("Open an app tab (needs actions enabled)"),
                    ["/v1/actions/widget"] = post("Show/hide widget (needs actions enabled)")
                }
            };
        }

        object Status()
        {
            var ms = new MEMORYSTATUSEX(); GlobalMemoryStatusEx(ms);
            double free = 0, tot = 0;
            try { var d = new DriveInfo("C"); free = d.AvailableFreeSpace / 1073741824.0; tot = d.TotalSize / 1073741824.0; } catch { }
            return new
            {
                app_version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3),
                time = DateTime.Now.ToString("s"),
                uptime_hours = Math.Round(Environment.TickCount64 / 3600000.0, 1),
                pc_mode = CurrentModeRaw(),
                cpu_percent = Math.Round(CpuBar.Value),
                ram_percent = (int)ms.dwMemoryLoad,
                ram_used_gb = Math.Round(ms.ullTotalPhys / 1073741824.0 - ms.ullAvailPhys / 1073741824.0, 1),
                ram_total_gb = Math.Round(ms.ullTotalPhys / 1073741824.0, 1),
                disk_activity_percent = Math.Round(DiskBar.Value),
                gpu_load = OvGpuText.Text,
                gpu_temperature = OvTempText.Text,
                c_drive_free_gb = Math.Round(free, 0),
                c_drive_total_gb = Math.Round(tot, 0),
                network = OvNet.Text,
                warnings = OvWarn.Text
            };
        }

        object Network()
        {
            var list = new List<object>();
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(IsListedNic))
                {
                    long rx = 0, tx = 0;
                    try { var s = n.GetIPv4Statistics(); rx = s.BytesReceived; tx = s.BytesSent; } catch { }
                    list.Add(new { name = n.Name, connected = n.OperationalStatus == OperationalStatus.Up, link_mbps = n.Speed > 0 ? n.Speed / 1000000 : 0, bytes_received = rx, bytes_sent = tx });
                }
            }
            catch { }
            return list;
        }

        object Sensors()
        {
            var src = SensorList.ItemsSource as System.Windows.Data.ListCollectionView;
            var rows = src?.SourceCollection as IEnumerable<SensorRow>;
            if (rows == null) return new { available = false, note = "Sensors need the elevated helper (Advanced tab, sensors capability)", sensors = new object[0] };
            return new { available = true, sensors = rows.Select(r => new { group = r.Group, name = r.Name, value = r.Value.Replace("‎", "") }).ToList() };
        }

        object History(int hours)
        {
            var from = DateTime.Now.AddHours(-hours);
            var pts = _hist.Where(x => x.T >= from).ToList();
            int step = Math.Max(1, pts.Count / 500);
            return new
            {
                hours,
                samples = pts.Count,
                interval_minutes = 1,
                points = pts.Where((x, i) => i % step == 0).Select(x => new { t = x.T.ToString("s"), cpu = Math.Round(x.Cpu, 1), ram = Math.Round(x.Ram, 1), c_free_gb = Math.Round(x.Free, 1) }).ToList()
            };
        }
    }
}

namespace PCCenter
{
    public partial class MainWindow
    {
        /// <summary>Disables controls that an organisation policy has taken over.</summary>
        void ApplyPolicyLocks()
        {
            if (!Policy.Any) return;
            if (Policy.DisableSettingsExport) { BtnExport.IsEnabled = false; BtnImport.IsEnabled = false; BackupStatus.Text = Policy.LockedText + ": ייצוא וייבוא הגדרות חסומים."; }
            if (Policy.DisableWidget) { _loadingAdv = true; WidgetOn.IsChecked = false; WidgetOn.IsEnabled = false; _loadingAdv = false; CloseWidget(); WidgetOn.ToolTip = Policy.LockedText; }
            if (Policy.DisableElevation) { BtnElev.IsEnabled = false; BtnSuper.IsEnabled = false; BtnElev.ToolTip = BtnSuper.ToolTip = Policy.LockedText; }
            if (Policy.DisableUpdateCheck) { WeeklyUpdate.IsEnabled = false; }
            if (Policy.DisableApi) { _loadingAdv = true; ApiOn.IsChecked = false; ApiActions.IsChecked = false; _loadingAdv = false; }
            if (Policy.ApiReadOnly) { _loadingAdv = true; ApiActions.IsChecked = false; _loadingAdv = false; }
            UpdateApiUi();
        }
    }
}
