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
            InstProgPanel.Visibility = Visibility.Visible; InstLog.Children.Clear(); ProgSet("Starting...", 0);
        }
        void ProgSet(string step, double fraction)
        {
            int pct = (int)Math.Round(100 * Math.Max(0, Math.Min(1, fraction)));
            InstStep.Text = step; InstBar.Value = pct; InstPct.Text = pct + "%";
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
            BtnInstallNow.Content = n == 0 ? "Install now (nothing selected)" : every ? "Install all now" : "Install " + n + " selected now";
            BtnInstallAt.Content = "Schedule installation" + (n == 0 ? "..." : every ? " (all)..." : " (" + n + ")...");
        }

        void UpdateSchedUi()
        {
            UpdateSelUi();
            BtnInstallCancel.IsEnabled = _upd.SchedAt > DateTime.MinValue;
            BtnInstallNow.IsEnabled = BtnInstallAt.IsEnabled = !_installing;
            if (!_installing && _upd.SchedAt > DateTime.MinValue)
                InstStatus.Text = "Installation scheduled for " + _upd.SchedAt.ToString("dd/MM HH:mm") + " (" + _upd.SchedKeys.Count + " updates). PC Center must stay open until then.";
        }

        List<UpdItem> Selected()
        {
            if (_updRes == null) return new List<UpdItem>();
            return Vis.Where(i => i.Kind != "leftover" && _updSel.TryGetValue(UKey(i), out var b) && b).ToList();
        }

        /// <summary>Makes sure the helper is running with the update and restore-point capabilities for at least this long. Returns null or a Hebrew error.</summary>
        Task<string> EnsureElev(int minutes, bool full = false) { return EnsureCaps(new[] { Elevation.CapUpdates, Elevation.CapRestore }, minutes, full); }

        async Task<string> EnsureCaps(string[] need, int minutes, bool full)
        {
            if (Policy.DisableElevation) return Policy.LockedText + ": privilege elevation is blocked by your organization.";
            // an already-active helper (for example SUPER POWER) is reused without a new UAC prompt while it has enough time left
            if (Elevation.Active && need.All(Elevation.Has) && Elevation.Expires > DateTime.Now.AddMinutes(full ? minutes : Math.Min(minutes, 20))) return null;
            var caps = new HashSet<string>(need); bool sup = false;
            if (Elevation.Active) { foreach (var c in Elevation.Caps) caps.Add(c); sup = Elevation.Super; await Elevation.Stop(); }
            InstStatus.Text = "Waiting for approval in the UAC prompt...";
            string err = await Elevation.Start(caps, minutes, sup);
            _elevTimer.Start(); UpdateElevUi();
            return err;
        }

        // ---------- install now / at a time ----------

        async void OnInstallNow(object sender, RoutedEventArgs e)
        {
            var items = Selected();
            if (items.Count == 0) { InstStatus.Text = _updRes == null ? "Scan first." : "No update selected."; return; }
            int win = items.Count(i => i.Kind != "app"), app = items.Count - win;
            string msg = "Install " + items.Count + " updates now?\n" +
                         (win > 0 ? "• " + win + " Windows or driver updates (a restart may be required)\n" : "") +
                         (app > 0 ? "• " + app + " apps (may close during the update)\n" : "") +
                         (_upd.RestorePointFirst ? "A restore point will be created first.\n" : "") +
                         "\nA Windows confirmation prompt (UAC) will appear.";
            if (MessageBox.Show(this, msg, "Install updates", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            await RunInstall(items, false);
        }

        void OnInstallAt(object sender, RoutedEventArgs e)
        {
            var items = Selected();
            if (items.Count == 0) { InstStatus.Text = _updRes == null ? "Scan first." : "No update selected."; return; }
            if (!AskTime("Scheduled installation", "At what time to install the " + items.Count + " selected updates? (HH:mm; if the time has passed today, it will be tomorrow)", out var at)) return;
            string msg = "Install at " + at.ToString("dd/MM HH:mm") + "?\n\nOne UAC prompt will appear now, and the permission stays active only until the installation, then closes.\n" +
                         "For this to work, PC Center must stay open (the tray is fine) and the PC must be on. If you close the app, the installation will wait for a new approval next time.";
            if (MessageBox.Show(this, msg, "Scheduled installation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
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
            InstStatus.Text = "The scheduled installation was cancelled. The elevated permission will close by itself on time (you can also cancel it in the 'Advanced' tab).";
            UpdateSchedUi();
        }

        async Task CheckScheduledInstall()
        {
            if (_installing || _upd.SchedAt == DateTime.MinValue || DateTime.Now < _upd.SchedAt) return;
            var keys = _upd.SchedKeys.ToList();
            _upd.SchedAt = DateTime.MinValue; _upd.SchedKeys = new List<string>(); UpdateStore.SaveSettings(_upd);
            var items = _updRes == null ? new List<UpdItem>() : _updRes.Items.Where(i => keys.Contains(UKey(i))).ToList();
            if (items.Count == 0) { InstStatus.Text = "The scheduled installation time has come, but the selected updates are no longer in the list (maybe already installed)."; UpdateSchedUi(); return; }
            if (!(Elevation.Active && Elevation.Has(Elevation.CapUpdates)))
            {
                if (MessageBox.Show(this, "The scheduled installation time for " + items.Count + " updates has come, but the permission was closed. Approve and install now? (UAC)", "Scheduled installation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                { InstStatus.Text = "The scheduled installation was skipped."; UpdateSchedUi(); return; }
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
                ProgSet("Waiting for permission approval (UAC)...", 0);
                string err = await EnsureElev(240);
                if (err != null) { InstStatus.Text = err; ProgLog("✗ " + err, Red); return; }

                var rec = new InstRec { When = DateTime.Now };
                if (_upd.RestorePointFirst)
                {
                    InstStatus.Text = "Creating a restore point before installation...";
                    ProgSet("Creating restore point...", 0);
                    var r = (await Elevation.Send("RESTORE")).Split('|');
                    string why = r.Length > 1 ? r[1] : "";
                    if (r[0] == "OK") { rec.RpMade = true; ProgDone(1, "Restore point saved"); ProgLog("✓ Restore point saved", Green); }
                    else if (why == "THROTTLE") { rec.RpMade = true; ProgDone(1, "Restore point exists"); ProgLog("✓ Restore point from the last 24 hours will be used", Green); }     // Windows allows one per 24h
                    else
                    {
                        string txt = why == "DISABLED" ? "System Protection is off on drive C:, so a restore point cannot be created" : "Could not create a restore point";
                        if (scheduled) { InstStatus.Text = txt + ". The scheduled installation was cancelled so as not to install without a safety net."; return; }
                        if (MessageBox.Show(this, txt + ".\nContinue installing without a restore point?", "Restore point", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                        { InstStatus.Text = "Installation cancelled."; ProgLog("Installation cancelled", Amber); return; }
                        ProgDone(1, "Continuing without a restore point"); ProgLog("⚠ " + txt, Amber);
                    }
                }

                var wins = items.Where(i => i.Kind != "app" && i.Uid != "").ToList();
                if (wins.Count > 0)
                {
                    InstStatus.Text = "Downloading and installing " + wins.Count + " Windows updates (may take a few minutes)...";
                    string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join(",", wins.Select(w => w.Uid))));
                    ProgSet("Downloading and installing " + wins.Count + " Windows updates (a few minutes)...", (double)_stepsDone / _stepsTotal);
                    var r = (await Elevation.Send("WUINSTALL|" + b64)).Split(new[] { '|' }, 3);
                    if (r[0] != "OK")
                        foreach (var w in wins) rec.Items.Add(new InstItem { Key = w.Uid, Title = w.Title, Kind = w.Kind, Kb = w.Kb, Ok = false, Note = r.Length > 1 ? r[1] : "Failed" });
                    else
                    {
                        rec.Reboot = r.Length > 1 && r[1] == "1";
                        var rows = (r.Length > 2 ? r[2] : "").Split(new[] { '~' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('^')).Where(f => f.Length >= 4).ToList();
                        foreach (var w in wins)
                        {
                            var f = rows.FirstOrDefault(x => x[0] == w.Uid);
                            int code = f != null && int.TryParse(f[1], out var c) ? c : 0;
                            bool ok = code == 2 || code == 3;
                            string note = ok ? "" : f == null ? "No result returned" : "code " + code + " / 0x" + (int.TryParse(f[2], out var hr) ? hr.ToString("X8") : f[2]);
                            rec.Items.Add(new InstItem { Key = w.Uid, Title = w.Title, Kind = w.Kind, Kb = w.Kb, Code = code, Ok = ok, Note = note });
                        }
                    }
                }

                foreach (var it in rec.Items) ProgLog((it.Ok ? "✓ " : "✗ ") + it.Title + (it.Ok || it.Note == "" ? "" : " (" + it.Note + ")"), it.Ok ? Green : Red);
                if (wins.Count > 0) ProgDone(wins.Count, "Windows updates finished");

                var apps = items.Where(i => i.Kind == "app").ToList();
                for (int n = 0; n < apps.Count; n++)
                {
                    var a = apps[n];
                    InstStatus.Text = "Updating app " + (n + 1) + "/" + apps.Count + ": " + a.Title + "...";
                    ProgSet("Updating " + a.Title + " (" + (n + 1) + "/" + apps.Count + ")...", (double)_stepsDone / _stepsTotal);
                    // first through the already-approved helper (no extra prompt); if the installer refuses elevation
                    // (e.g. Administrator protection), retry as the normal user and let the installer ask for itself
                    var hr2 = (await Elevation.Send("APPUPGRADE|" + a.Id)).Split(new[] { '|' }, 4);
                    uint rc = 1; string tail = hr2.Length > 1 ? hr2[1] : "";
                    if (hr2[0] == "OK" && hr2.Length > 2 && uint.TryParse(hr2[1], out var c1)) { rc = c1; tail = hr2.Length > 3 ? hr2[3] : ""; }
                    if (!(rc == 0 || rc == 0x8A15002B || rc == 0x8A15008E))     // 0x8A15008E is permanent (different installer type), a retry would not help
                    {
                        ProgSet("Retrying " + a.Title + " without elevation...", (double)_stepsDone / _stepsTotal);
                        (rc, tail) = await Task.Run(() => UpdateScan.UpgradeApp(a.Id));
                    }
                    bool ok = rc == 0 || rc == 0x8A15002B;
                    string note = ok ? "" : UpdateScan.FriendlyWinget(rc, tail);
                    rec.Items.Add(new InstItem { Key = UKey(a), Title = a.Title, Kind = "app", Ok = ok, Note = note });
                    NoteResult(UKey(a), ok, ok ? "" : note + (UpdateScan.ManualHint(UKey(a)) != "" ? " " + UpdateScan.ManualHint(UKey(a)) : ""));
                    ProgDone(1, a.Title + (ok ? " updated" : " failed"));
                    ProgLog((ok ? "✓ " : "✗ ") + a.Title + (ok || note == "" ? "" : " (" + note + ")"), ok ? Green : Red);
                }
                ProgSet("Finished", 1);

                _recs.Insert(0, rec); InstallStore.Save(_recs);
                if (!hadElev) { await Elevation.Stop(); UpdateElevUi(); }

                int okCount = rec.Items.Count(i => i.Ok);
                var bad = rec.Items.Where(i => !i.Ok).ToList();
                InstStatus.Text = "Finished: " + okCount + " of " + rec.Items.Count + " installed" + (rec.RpMade ? " (restore point saved)" : "") + "." +
                                  (bad.Count > 0 ? "\nNot installed: " + string.Join("; ", bad.Select(b => b.Title + (b.Note != "" ? " (" + b.Note + ")" : ""))) : "") +
                                  string.Concat(bad.Where(b => b.Kind == "app").Select(b => UpdateScan.ManualHint(b.Key)).Where(h => h != "").Select(h => "\n" + h)) +
                                  (bad.Any(b => b.Kind == "app") ? "\nTo update " + string.Join(", ", bad.Where(b => b.Kind == "app").Select(b => b.Title)) + ": open the app itself and update from inside it (usually Help, About, or Settings, then 'Check for updates'), or download the latest version from the vendor's website." : "") +
                                  (bad.Any(b => b.Kind == "app") && UpdateScan.AdminProtection() ? "\nAdministrator protection of Windows 11 is on, and some installers do not support it. You can update them manually, or turn it off in Windows Settings under Privacy & security." : "");

                await RunUpdateScan();
                if (rec.Reboot)
                {
                    InstStatus.Text += "\nA restart is required to finish. Verification will run automatically after the restart.";
                    _upd.SnoozeUntil = DateTime.MinValue; UpdateStore.SaveSettings(_upd); RefreshRestartCard();
                    RenderVerify();
                    MaybePromptRestart();
                }
                else await VerifyRec(rec);
                await LoadHist();
            }
            catch (Exception ex) { InstStatus.Text = "Installation failed: " + ex.Message; }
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
                    string msg = "A problem was found after the update:\n" + string.Join("\n", v.Lines) + "\n\nRoll back (remove) these updates: " + string.Join(", ", v.BadKbs.Select(k => "KB" + k)) + "?\nA UAC prompt will appear. You can also restore from a restore point.";
                    if (MessageBox.Show(this, msg, "Problem after update", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) == MessageBoxResult.Yes)
                        await RollbackKbs(v.BadKbs);
                }
            }
            catch (Exception ex) { VerifyText.Text = "Verification failed: " + ex.Message; }
            finally { _verifying = false; }
        }

        void RenderVerify()
        {
            var rec = _recs.FirstOrDefault(r => r.Verified >= 0);
            var pending = _recs.FirstOrDefault(r => r.Verified == -1);
            if (pending != null) { VerifyText.Foreground = new SolidColorBrush(Amber); VerifyText.Text = "Waiting for verification (" + pending.When.ToString("dd MMM yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture) + (pending.Reboot ? "): a restart is required, then the check will run by itself." : ")."); return; }
            if (rec == null) { VerifyText.Foreground = (Brush)FindResource("Dim"); VerifyText.Text = "No installation has been done through PC Center yet."; return; }
            var c = rec.Verified == 0 ? Green : rec.Verified == 1 ? Amber : Red;
            VerifyText.Foreground = new SolidColorBrush(c);
            VerifyText.Text = (rec.Verified == 0 ? "✓ " : "⚠ ") + "Last verification (" + rec.When.ToString("dd MMM yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture) + "): " + rec.VerifyNote;
        }

        // ---------- last week + rollback ----------

        static string NiceHistTitle(string t)
        {
            var m = System.Text.RegularExpressions.Regex.Match(t ?? "", @"^[0-9A-Z]{12}-(?<n>[A-Za-z][A-Za-z0-9]*(\.[A-Za-z0-9_]+)+)$");
            return m.Success ? m.Groups["n"].Value : t;
        }

        async void OnHistRefresh(object sender, RoutedEventArgs e) { await LoadHist(); }

        async Task LoadHist()
        {
            try { _winHist = await Task.Run(() => UpdateScan.History(7)); } catch { _winHist = new List<WinHist>(); }
            HistList.Children.Clear();
            if (_winHist.Count == 0) { HistList.Children.Add(new TextBlock { Text = "No Windows updates were installed in the last week.", Foreground = (Brush)FindResource("Dim"), FontSize = 12 }); return; }
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var groups = _winHist.GroupBy(x => new { T = NiceHistTitle(x.Title), M = x.When.ToString("yyyyMMddHHmm"), x.Ok, x.Kb }).ToList();
            foreach (var grp in groups)
            {
                var h = grp.First(); int cnt = grp.Count();
                bool verified = _recs.Any(r => r.Verified == 0 && r.Items.Any(i => i.Ok && ((h.Uid != "" && i.Key == h.Uid) || (h.Kb != "" && i.Kb == h.Kb))));
                var c = h.Ok ? Green : Red;
                var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = grp.Key.T + (cnt > 1 ? "  ×" + cnt : ""), TextWrapping = TextWrapping.Wrap, ToolTip = h.Title });
                sp.Children.Add(new TextBlock { Text = "Installed " + h.When.ToString("dd MMM yyyy HH:mm", inv) + " · " + (h.Ok ? "Succeeded" : "Failed") + (verified ? " · Verified ✓" : ""), Foreground = new SolidColorBrush(c), FontSize = 11 });
                g.Children.Add(sp);
                if (h.Ok && h.Kb != "")
                {
                    var b = new Button { Content = "Uninstall update", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    var hh = h; b.Click += async (s, e) => await ManualRollback(hh);
                    Grid.SetColumn(b, 1); g.Children.Add(b);
                }
                HistList.Children.Add(new Border { BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g });
            }
        }

        async Task ManualRollback(WinHist h)
        {
            string msg = "Remove the update?\n" + h.Title + "\n\nA restart may be required, and Windows may offer it again later. Cumulative updates sometimes cannot be removed, in which case a message will be shown. A UAC prompt will appear.";
            if (MessageBox.Show(this, msg, "Uninstall update", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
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
                    InstStatus.Text = "Removing KB" + kb + "...";
                    var r = (await Elevation.Send("WUUNINSTALL|" + kb)).Split('|');
                    if (r[0] == "OK") { lines.Add("KB" + kb + ": removed"); if (r.Length > 1 && r[1] == "1") reboot = true; }
                    else lines.Add("KB" + kb + ": " + (r.Length > 1 ? r[1] : "Failed"));
                }
                if (!hadElev) { await Elevation.Stop(); UpdateElevUi(); }
                InstStatus.Text = string.Join("\n", lines) + (reboot ? "\nA restart is required to finish the removal." : "");
                if (reboot) { _upd.SnoozeUntil = DateTime.MinValue; UpdateStore.SaveSettings(_upd); RefreshRestartCard(); }
                await LoadHist();
                await RunUpdateScan();
            }
            catch (Exception ex) { InstStatus.Text = "Uninstall failed: " + ex.Message; }
            finally { _installing = false; UpdateSchedUi(); }
        }
    }
}
