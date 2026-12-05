using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCCenter
{
    /// <summary>Updates tab, phase 2: install now or at a chosen time (through the elevated helper), restore point first,
    /// post-install verification, and rollback of Windows updates from the last week.</summary>
    public partial class MainWindow
    {
        readonly Dictionary<string, bool> _updSel = new Dictionary<string, bool>();
        List<InstRec> _recs = new List<InstRec>();
        bool _installing, _verifying;
        List<WinHist> _winHist = new List<WinHist>();

        static string UKey(UpdItem i) { return i.Uid != "" ? i.Uid : "app:" + i.Id; }
        static readonly Color Amber = Color.FromRgb(0xE7, 0xB2, 0x4C), Red = Color.FromRgb(0xE5, 0x5B, 0x5B), Green = Color.FromRgb(0x4C, 0xC3, 0x8A);

        void InitInstall()
        {
            _recs = InstallStore.Load();
            UpdateSchedUi();
            RenderVerify();
            _ = LoadHist();
        }

        // ---------- progress panel ----------
        int _stepsDone, _stepsTotal = 1;

        void ProgStart(int total)
        {
            _stepsDone = 0; _stepsTotal = Math.Max(1, total);
            InstProgPanel.Visibility = Visibility.Visible; InstLog.Children.Clear(); ProgSet("מתחיל...", 0);
        }
        void ProgSet(string step, double fraction)
        {
            int pct = (int)Math.Round(100 * Math.Max(0, Math.Min(1, fraction)));
            InstStep.Text = step; InstBar.Value = pct; InstPct.Text = LRM + pct + "%";
        }
        void ProgDone(int n, string step) { _stepsDone += n; ProgSet(step, (double)_stepsDone / _stepsTotal); }
        void ProgLog(string text, Color c)
        {
            InstProgPanel.Visibility = Visibility.Visible;
            InstLog.Children.Add(new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(c), Margin = new Thickness(0, 1, 0, 1) });
        }

        void UpdateSelUi()
        {
            int n = Selected().Count, all = Vis.Count;
            bool every = all > 0 && n == all;
            BtnInstallNow.Content = n == 0 ? "התקן עכשיו (לא נבחר כלום)" : every ? "התקן הכל עכשיו" : "התקן " + LRM + n + " נבחרים עכשיו";
            BtnInstallAt.Content = "קבע זמן להתקנה" + (n == 0 ? "..." : every ? " (הכל)..." : " (" + LRM + n + ")...");
        }

        void UpdateSchedUi()
        {
            UpdateSelUi();
            BtnInstallCancel.IsEnabled = _upd.SchedAt > DateTime.MinValue;
            BtnInstallNow.IsEnabled = BtnInstallAt.IsEnabled = !_installing;
            if (!_installing && _upd.SchedAt > DateTime.MinValue)
                InstStatus.Text = "התקנה מתוזמנת ל-" + LRM + _upd.SchedAt.ToString("dd/MM HH:mm") + " (" + LRM + _upd.SchedKeys.Count + " עדכונים). PC Center חייב להישאר פתוח עד אז.";
        }

        List<UpdItem> Selected()
        {
            if (_updRes == null) return new List<UpdItem>();
            return Vis.Where(i => _updSel.TryGetValue(UKey(i), out var b) && b).ToList();
        }

        /// <summary>Makes sure the helper is running with the update and restore-point capabilities for at least this long. Returns null or a Hebrew error.</summary>
        Task<string> EnsureElev(int minutes, bool full = false) { return EnsureCaps(new[] { Elevation.CapUpdates, Elevation.CapRestore }, minutes, full); }

        async Task<string> EnsureCaps(string[] need, int minutes, bool full)
        {
            if (Policy.DisableElevation) return Policy.LockedText + ": הרחבת הרשאות חסומה בארגון.";
            // an already-active helper (for example SUPER POWER) is reused without a new UAC prompt while it has enough time left
            if (Elevation.Active && need.All(Elevation.Has) && Elevation.Expires > DateTime.Now.AddMinutes(full ? minutes : Math.Min(minutes, 20))) return null;
            var caps = new HashSet<string>(need); bool sup = false;
            if (Elevation.Active) { foreach (var c in Elevation.Caps) caps.Add(c); sup = Elevation.Super; await Elevation.Stop(); }
            InstStatus.Text = "ממתין לאישור בחלון UAC...";
            string err = await Elevation.Start(caps, minutes, sup);
            _elevTimer.Start(); UpdateElevUi();
            return err;
        }

        // ---------- install now / at a time ----------

        async void OnInstallNow(object sender, RoutedEventArgs e)
        {
            var items = Selected();
            if (items.Count == 0) { InstStatus.Text = _updRes == null ? "קודם צריך לסרוק." : "לא סומן אף עדכון."; return; }
            int win = items.Count(i => i.Kind != "app"), app = items.Count - win;
            string msg = "להתקין עכשיו " + LRM + items.Count + " עדכונים?\n" +
                         (win > 0 ? "• " + LRM + win + " של ווינדוס או דרייברים (ייתכן שיידרש הפעלה מחדש)\n" : "") +
                         (app > 0 ? "• " + LRM + app + " תוכנות (עשויות להיסגר בזמן העדכון)\n" : "") +
                         (_upd.RestorePointFirst ? "לפני כן תיווצר נקודת שחזור.\n" : "") +
                         "\nיופיע חלון אישור של ווינדוס (UAC).";
            if (MessageBox.Show(this, msg, "התקנת עדכונים", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            await RunInstall(items, false);
        }

        void OnInstallAt(object sender, RoutedEventArgs e)
        {
            var items = Selected();
            if (items.Count == 0) { InstStatus.Text = _updRes == null ? "קודם צריך לסרוק." : "לא סומן אף עדכון."; return; }
            if (!AskTime("התקנה מתוזמנת", "באיזו שעה להתקין את " + LRM + items.Count + " העדכונים שסומנו? (HH:mm, אם השעה עברה היום, זה יהיה מחר)", out var at)) return;
            string msg = "להתקין ב-" + LRM + at.ToString("dd/MM HH:mm") + "?\n\nיופיע עכשיו חלון UAC אחד, וההרשאה תישאר פעילה עד ההתקנה בלבד ואז תיסגר.\n" +
                         "כדי שזה יעבוד, PC Center חייב להישאר פתוח (אפשר במגש) והמחשב דלוק. אם תסגור את התוכנה, ההתקנה תחכה לאישור חדש בפעם הבאה.";
            if (MessageBox.Show(this, msg, "התקנה מתוזמנת", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ScheduleInstall(items, at);
        }

        async void ScheduleInstall(List<UpdItem> items, DateTime at)
        {
            string err = await EnsureElev((int)(at - DateTime.Now).TotalMinutes + 240, true);
            if (err != null) { InstStatus.Text = err; return; }
            _upd.SchedAt = at; _upd.SchedKeys = items.Select(UKey).ToList(); UpdateStore.SaveSettings(_upd);
            UpdateSchedUi();
        }

        void OnInstallCancel(object sender, RoutedEventArgs e)
        {
            _upd.SchedAt = DateTime.MinValue; _upd.SchedKeys = new List<string>(); UpdateStore.SaveSettings(_upd);
            InstStatus.Text = "ההתקנה המתוזמנת בוטלה. ההרשאה המורחבת תיסגר לבד בזמנה (אפשר לבטל אותה גם בלשונית 'מתקדם').";
            UpdateSchedUi();
        }

        async Task CheckScheduledInstall()
        {
            if (_installing || _upd.SchedAt == DateTime.MinValue || DateTime.Now < _upd.SchedAt) return;
            var keys = _upd.SchedKeys.ToList();
            _upd.SchedAt = DateTime.MinValue; _upd.SchedKeys = new List<string>(); UpdateStore.SaveSettings(_upd);
            var items = _updRes == null ? new List<UpdItem>() : _updRes.Items.Where(i => keys.Contains(UKey(i))).ToList();
            if (items.Count == 0) { InstStatus.Text = "הגיע זמן ההתקנה המתוזמנת, אבל העדכונים שנבחרו כבר לא ברשימה (אולי הותקנו)."; UpdateSchedUi(); return; }
            if (!(Elevation.Active && Elevation.Has(Elevation.CapUpdates)))
            {
                if (MessageBox.Show(this, "הגיע זמן ההתקנה המתוזמנת של " + LRM + items.Count + " עדכונים, אבל ההרשאה נסגרה. לאשר ולהתקין עכשיו? (UAC)", "התקנה מתוזמנת", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                { InstStatus.Text = "ההתקנה המתוזמנת דולגה."; UpdateSchedUi(); return; }
            }
            await RunInstall(items, true);
        }

        async Task RunInstall(List<UpdItem> items, bool scheduled)
        {
            if (_installing) return;
            _installing = true; UpdateSchedUi();
            bool hadElev = Elevation.Active && !scheduled;
            try
            {
                ProgStart((_upd.RestorePointFirst ? 1 : 0) + items.Count);
                ProgSet("ממתין לאישור הרשאות (UAC)...", 0);
                string err = await EnsureElev(240);
                if (err != null) { InstStatus.Text = err; ProgLog("✗ " + err, Red); return; }

                var rec = new InstRec { When = DateTime.Now };
                if (_upd.RestorePointFirst)
                {
                    InstStatus.Text = "יוצר נקודת שחזור לפני ההתקנה...";
                    ProgSet("יוצר נקודת שחזור...", 0);
                    var r = (await Elevation.Send("RESTORE")).Split('|');
                    string why = r.Length > 1 ? r[1] : "";
                    if (r[0] == "OK") { rec.RpMade = true; ProgDone(1, "נקודת שחזור נשמרה"); ProgLog("✓ נקודת שחזור נשמרה", Green); }
                    else if (why == "THROTTLE") { rec.RpMade = true; ProgDone(1, "נקודת שחזור קיימת"); ProgLog("✓ נקודת שחזור מהיממה האחרונה תשמש", Green); }     // Windows allows one per 24h
                    else
                    {
                        string txt = why == "DISABLED" ? "הגנת המערכת כבויה בכונן C:, ולכן אין אפשרות ליצור נקודת שחזור" : "לא הצלחתי ליצור נקודת שחזור";
                        if (scheduled) { InstStatus.Text = txt + ". ההתקנה המתוזמנת בוטלה כדי לא להתקין בלי רשת ביטחון."; return; }
                        if (MessageBox.Show(this, txt + ".\nלהמשיך להתקין בלי נקודת שחזור?", "נקודת שחזור", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                        { InstStatus.Text = "ההתקנה בוטלה."; ProgLog("ההתקנה בוטלה", Amber); return; }
                        ProgDone(1, "ממשיך בלי נקודת שחזור"); ProgLog("⚠ " + txt, Amber);
                    }
                }

                var wins = items.Where(i => i.Kind != "app" && i.Uid != "").ToList();
                if (wins.Count > 0)
                {
                    InstStatus.Text = "מוריד ומתקין " + LRM + wins.Count + " עדכוני ווינדוס (עשוי לקחת כמה דקות)...";
                    string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join(",", wins.Select(w => w.Uid))));
                    ProgSet("מוריד ומתקין " + LRM + wins.Count + " עדכוני ווינדוס (כמה דקות)...", (double)_stepsDone / _stepsTotal);
                    var r = (await Elevation.Send("WUINSTALL|" + b64)).Split(new[] { '|' }, 3);
                    if (r[0] != "OK")
                        foreach (var w in wins) rec.Items.Add(new InstItem { Key = w.Uid, Title = w.Title, Kind = w.Kind, Kb = w.Kb, Ok = false, Note = r.Length > 1 ? r[1] : "נכשל" });
                    else
                    {
                        rec.Reboot = r.Length > 1 && r[1] == "1";
                        var rows = (r.Length > 2 ? r[2] : "").Split(new[] { '~' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('^')).Where(f => f.Length >= 4).ToList();
                        foreach (var w in wins)
                        {
                            var f = rows.FirstOrDefault(x => x[0] == w.Uid);
                            int code = f != null && int.TryParse(f[1], out var c) ? c : 0;
                            bool ok = code == 2 || code == 3;
                            string note = ok ? "" : f == null ? "לא הוחזרה תוצאה" : "קוד " + code + " / 0x" + (int.TryParse(f[2], out var hr) ? hr.ToString("X8") : f[2]);
                            rec.Items.Add(new InstItem { Key = w.Uid, Title = w.Title, Kind = w.Kind, Kb = w.Kb, Code = code, Ok = ok, Note = note });
                        }
                    }
                }

                foreach (var it in rec.Items) ProgLog((it.Ok ? "✓ " : "✗ ") + it.Title + (it.Ok || it.Note == "" ? "" : " (" + it.Note + ")"), it.Ok ? Green : Red);
                if (wins.Count > 0) ProgDone(wins.Count, "עדכוני ווינדוס הסתיימו");

                var apps = items.Where(i => i.Kind == "app").ToList();
                for (int n = 0; n < apps.Count; n++)
                {
                    var a = apps[n];
                    InstStatus.Text = "מעדכן תוכנה " + LRM + (n + 1) + "/" + apps.Count + ": " + a.Title + "...";
                    ProgSet("מעדכן " + a.Title + " (" + LRM + (n + 1) + "/" + LRM + apps.Count + ")...", (double)_stepsDone / _stepsTotal);
                    // first through the already-approved helper (no extra prompt); if the installer refuses elevation
                    // (e.g. Administrator protection), retry as the normal user and let the installer ask for itself
                    var hr2 = (await Elevation.Send("APPUPGRADE|" + a.Id)).Split(new[] { '|' }, 4);
                    uint rc = 1; string tail = hr2.Length > 1 ? hr2[1] : "";
                    if (hr2[0] == "OK" && hr2.Length > 2 && uint.TryParse(hr2[1], out var c1)) { rc = c1; tail = hr2.Length > 3 ? hr2[3] : ""; }
                    if (!(rc == 0 || rc == 0x8A15002B || rc == 0x8A15008E))     // 0x8A15008E is permanent (different installer type), a retry would not help
                    {
                        ProgSet("מנסה שוב את " + a.Title + " בלי הגבהה...", (double)_stepsDone / _stepsTotal);
                        (rc, tail) = await Task.Run(() => UpdateScan.UpgradeApp(a.Id));
                    }
                    bool ok = rc == 0 || rc == 0x8A15002B;
                    string note = ok ? "" : UpdateScan.FriendlyWinget(rc, tail);
                    rec.Items.Add(new InstItem { Key = UKey(a), Title = a.Title, Kind = "app", Ok = ok, Note = note });
                    ProgDone(1, a.Title + (ok ? " עודכן" : " נכשל"));
                    ProgLog((ok ? "✓ " : "✗ ") + a.Title + (ok || note == "" ? "" : " (" + note + ")"), ok ? Green : Red);
                }
                ProgSet("הסתיים", 1);

                _recs.Insert(0, rec); InstallStore.Save(_recs);
                if (!hadElev) { await Elevation.Stop(); UpdateElevUi(); }

                int okCount = rec.Items.Count(i => i.Ok);
                var bad = rec.Items.Where(i => !i.Ok).ToList();
                InstStatus.Text = "הסתיים: " + LRM + okCount + " מתוך " + LRM + rec.Items.Count + " הותקנו" + (rec.RpMade ? " (נשמרה נקודת שחזור)" : "") + "." +
                                  (bad.Count > 0 ? "\nלא הותקנו: " + string.Join("; ", bad.Select(b => b.Title + (b.Note != "" ? " (" + b.Note + ")" : ""))) : "") +
                                  (bad.Any(b => b.Kind == "app") && UpdateScan.AdminProtection() ? "\nבמחשב מופעלת 'הגנת מנהל' (Administrator protection) של Windows 11, וחלק מהמתקינים לא תומכים בה. אפשר לעדכן אותם ידנית, או לכבות אותה בהגדרות Windows תחת פרטיות ואבטחה." : "");

                await RunUpdateScan();
                if (rec.Reboot)
                {
                    InstStatus.Text += "\nנדרשת הפעלה מחדש כדי לסיים. האימות יבוצע אוטומטית אחרי ההפעלה מחדש.";
                    _upd.SnoozeUntil = DateTime.MinValue; UpdateStore.SaveSettings(_upd); RefreshRestartCard();
                    RenderVerify();
                    MaybePromptRestart();
                }
                else await VerifyRec(rec);
                await LoadHist();
            }
            catch (Exception ex) { InstStatus.Text = "ההתקנה נכשלה: " + ex.Message; }
            finally { _installing = false; UpdateSchedUi(); }
        }

        // ---------- verification ----------

        async Task CheckPendingVerify()
        {
            if (_verifying || _installing) return;
            var boot = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
            var rec = _recs.FirstOrDefault(r => r.Verified == -1 && (!r.Reboot || boot > r.When) && DateTime.Now - boot > TimeSpan.FromMinutes(3));
            if (rec != null) await VerifyRec(rec);
        }

        async Task VerifyRec(InstRec rec)
        {
            if (_verifying) return;
            _verifying = true;
            try
            {
                var v = await Task.Run(() => UpdateScan.Verify(rec));
                rec.Verified = v.Level; rec.VerifyNote = string.Join(" ", v.Lines);
                InstallStore.Save(_recs);
                RenderVerify(); await LoadHist();
                if (v.Level == 2 && _upd.OfferRollback && v.BadKbs.Count > 0)
                {
                    string msg = "נמצאה בעיה אחרי העדכון:\n" + string.Join("\n", v.Lines) + "\n\nלהחזיר (להסיר) את העדכונים האלה: " + string.Join(", ", v.BadKbs.Select(k => "KB" + k)) + "?\nיופיע חלון UAC. אפשר גם לשחזר מנקודת שחזור.";
                    if (MessageBox.Show(this, msg, "בעיה אחרי עדכון", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) == MessageBoxResult.Yes)
                        await RollbackKbs(v.BadKbs);
                }
            }
            catch (Exception ex) { VerifyText.Text = "האימות נכשל: " + ex.Message; }
            finally { _verifying = false; }
        }

        void RenderVerify()
        {
            var rec = _recs.FirstOrDefault(r => r.Verified >= 0);
            var pending = _recs.FirstOrDefault(r => r.Verified == -1);
            if (pending != null) { VerifyText.Foreground = new SolidColorBrush(Amber); VerifyText.Text = "ממתין לאימות (" + LRM + pending.When.ToString("dd/MM HH:mm") + (pending.Reboot ? "): נדרשת הפעלה מחדש ואז הבדיקה תרוץ לבד." : ")."); return; }
            if (rec == null) { VerifyText.Foreground = (Brush)FindResource("Dim"); VerifyText.Text = "עדיין לא בוצעה התקנה דרך PC Center."; return; }
            var c = rec.Verified == 0 ? Green : rec.Verified == 1 ? Amber : Red;
            VerifyText.Foreground = new SolidColorBrush(c);
            VerifyText.Text = (rec.Verified == 0 ? "✓ " : "⚠ ") + "אימות אחרון (" + LRM + rec.When.ToString("dd/MM HH:mm") + "): " + rec.VerifyNote;
        }

        // ---------- last week + rollback ----------

        async void OnHistRefresh(object sender, RoutedEventArgs e) { await LoadHist(); }

        async Task LoadHist()
        {
            try { _winHist = await Task.Run(() => UpdateScan.History(7)); } catch { _winHist = new List<WinHist>(); }
            HistList.Children.Clear();
            if (_winHist.Count == 0) { HistList.Children.Add(new TextBlock { Text = "לא הותקנו עדכוני ווינדוס בשבוע האחרון.", Foreground = (Brush)FindResource("Dim"), FontSize = 12 }); return; }
            foreach (var h in _winHist)
            {
                bool verified = _recs.Any(r => r.Verified == 0 && r.Items.Any(i => i.Ok && ((h.Uid != "" && i.Key == h.Uid) || (h.Kb != "" && i.Kb == h.Kb))));
                var c = h.Ok ? Green : Red;
                var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = h.Title, TextWrapping = TextWrapping.Wrap });
                sp.Children.Add(new TextBlock { Text = "הותקן " + LRM + h.When.ToString("dd/MM HH:mm") + " · " + (h.Ok ? "הצליח" : "נכשל") + (verified ? " · אומת ✓" : ""), Foreground = new SolidColorBrush(c), FontSize = 11 });
                g.Children.Add(sp);
                if (h.Ok && h.Kb != "")
                {
                    var b = new Button { Content = "בטל עדכון", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    var hh = h; b.Click += async (s, e) => await ManualRollback(hh);
                    Grid.SetColumn(b, 1); g.Children.Add(b);
                }
                HistList.Children.Add(new Border { BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g });
            }
        }

        async Task ManualRollback(WinHist h)
        {
            string msg = "להסיר את העדכון?\n" + h.Title + "\n\nייתכן שיידרשו הפעלה מחדש, ושווינדוס תציע אותו שוב בהמשך. עדכונים מצטברים לעיתים לא ניתנים להסרה, ובמקרה כזה תוצג הודעה. יופיע חלון UAC.";
            if (MessageBox.Show(this, msg, "ביטול עדכון", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            await RollbackKbs(new List<string> { h.Kb });
        }

        async Task RollbackKbs(List<string> kbs)
        {
            if (_installing) return;
            _installing = true; UpdateSchedUi();
            bool hadElev = Elevation.Active;
            try
            {
                string err = await EnsureElev(60);
                if (err != null) { InstStatus.Text = err; return; }
                var lines = new List<string>(); bool reboot = false;
                foreach (var kb in kbs.Distinct())
                {
                    InstStatus.Text = "מסיר KB" + kb + "...";
                    var r = (await Elevation.Send("WUUNINSTALL|" + kb)).Split('|');
                    if (r[0] == "OK") { lines.Add("KB" + kb + ": הוסר"); if (r.Length > 1 && r[1] == "1") reboot = true; }
                    else lines.Add("KB" + kb + ": " + (r.Length > 1 ? r[1] : "נכשל"));
                }
                if (!hadElev) { await Elevation.Stop(); UpdateElevUi(); }
                InstStatus.Text = string.Join("\n", lines) + (reboot ? "\nנדרשת הפעלה מחדש לסיום ההסרה." : "");
                if (reboot) { _upd.SnoozeUntil = DateTime.MinValue; UpdateStore.SaveSettings(_upd); RefreshRestartCard(); }
                await LoadHist();
                await RunUpdateScan();
            }
            catch (Exception ex) { InstStatus.Text = "ההסרה נכשלה: " + ex.Message; }
            finally { _installing = false; UpdateSchedUi(); }
        }
    }
}
