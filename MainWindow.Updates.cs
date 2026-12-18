using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PCCenter
{
    /// <summary>Updates tab: daily read-only scan (Windows Update + winget), plain-language recommendations, restart advisor.</summary>
    public partial class MainWindow
    {
        UpdSettings _upd = new UpdSettings();
        UpdResult _updRes;
        bool _updScanning, _updLoading, _restartPromptOpen;
        DateTime _updStart = DateTime.Now;
        const string LRM = "";

        void InitUpdates()
        {
            _updLoading = true;
            _upd = UpdateStore.LoadSettings();
            UpdScanOn.IsChecked = _upd.ScanOn;
            UpdTime.Text = _upd.ScanTime;
            RestartPrompt.IsChecked = _upd.RestartPromptOn;
            UpdRpFirst.IsChecked = _upd.RestorePointFirst;
            UpdOfferRollback.IsChecked = _upd.OfferRollback;
            var opts = new (string, int)[] { ("Automatic by PC type", 0), ("3 days", 3), ("5 days", 5), ("7 days", 7), ("14 days", 14), ("30 days", 30) };
            foreach (var o in opts) RestartDays.Items.Add(new ComboBoxItem { Content = o.Item1, Tag = o.Item2 });
            RestartDays.SelectedIndex = Math.Max(0, Array.FindIndex(opts, o => o.Item2 == _upd.RestartDays));
            _updLoading = false;

            _updRes = UpdateStore.LoadCache();
            RenderUpdates();
            RefreshRestartCard();
            InitInstall();

            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            t.Tick += async (s, e) => { await UpdateTick(); };
            t.Start();
        }

        async Task UpdateTick()
        {
            try
            {
                RefreshRestartCard();
                var now = DateTime.Now;
                if (_upd.ScanOn && !_updScanning && TryTime(_upd.ScanTime, out var tod) && now.TimeOfDay >= tod && _upd.LastScanDay.Date < now.Date)
                    await RunUpdateScan();
                await CheckScheduledInstall();
                await CheckPendingVerify();
                if ((now - _updStart).TotalSeconds > 90) MaybePromptRestart();
            }
            catch { }
        }

        static bool TryTime(string s, out TimeSpan t) { return TimeSpan.TryParseExact((s ?? "").Trim(), new[] { "h\\:mm", "hh\\:mm" }, null, out t) && t < TimeSpan.FromHours(24); }

        void OnUpdSettings(object sender, RoutedEventArgs e)
        {
            if (_updLoading) return;
            if (!TryTime(UpdTime.Text, out var _)) { UpdTime.Text = _upd.ScanTime; }
            _upd.ScanOn = UpdScanOn.IsChecked == true;
            _upd.ScanTime = UpdTime.Text.Trim();
            _upd.RestartPromptOn = RestartPrompt.IsChecked == true;
            _upd.RestorePointFirst = UpdRpFirst.IsChecked == true;
            _upd.OfferRollback = UpdOfferRollback.IsChecked == true;
            _upd.RestartDays = (RestartDays.SelectedItem as ComboBoxItem)?.Tag is int d ? d : 0;
            UpdateStore.SaveSettings(_upd);
            RefreshRestartCard();
        }

        async void OnUpdScan(object sender, RoutedEventArgs e) { await RunUpdateScan(); }

        async Task RunUpdateScan()
        {
            if (_updScanning) return;
            _updScanning = true; UpdScanBtn.IsEnabled = false;
            // The percentage is an estimate: each phase fills smoothly toward its ceiling and jumps ahead when the phase really ends.
            double pct = 0, ceil = 45; string step = "Starting";
            Action show = () => { UpdScanBtn.Content = "Scanning… " + (int)pct + "%"; UpdStatus.Text = step + "… " + (int)pct + "% (up to a minute)"; };
            show();
            var tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            tick.Tick += (s, e) => { if (pct < ceil - 0.5) pct += Math.Max(0.15, (ceil - 0.5 - pct) * 0.035); show(); };
            tick.Start();
            try
            {
                var r = await Task.Run(() => UpdateScan.Run((floor, top, name) => Dispatcher.BeginInvoke(new Action(() => { pct = Math.Max(pct, floor); ceil = top; step = name; show(); }))));
                tick.Stop(); pct = 100; show(); await Task.Delay(600);
                _updRes = r; UpdateStore.SaveCache(r);
                _upd.LastScanDay = DateTime.Now.Date; UpdateStore.SaveSettings(_upd);
                RenderUpdates();
            }
            catch (Exception ex) { UpdStatus.Text = "Scan failed: " + ex.Message; }
            finally { tick.Stop(); _updScanning = false; UpdScanBtn.IsEnabled = true; UpdScanBtn.Content = "Scan now"; }
        }

        void RenderUpdates()
        {
            UpdList.Children.Clear();
            if (_updRes == null) { UpdStatus.Text = "No scan yet. Click 'Scan now'."; return; }
            var r = _updRes;
            var vis = Vis;
            string when = r.When.Date == DateTime.Today ? "Today " + r.When.ToString("HH:mm") : r.When.ToString("dd/MM HH:mm");
            int imp = vis.Count(i => i.Importance == 0 && i.Kind != "leftover"); int nUpd = vis.Count(i => i.Kind != "leftover"), nOld = vis.Count - nUpd;
            UpdStatus.Text = "Last scan: " + when + " · " + (nUpd == 0 ? "Everything is up to date" : "Found " + nUpd + " updates" + (imp > 0 ? " (" + imp + " important)" : "")) + (nOld > 0 ? " · " + nOld + " old version" + (nOld == 1 ? "" : "s") + " to remove" : "");
            foreach (var err in new[] { r.WinError, r.AppError }.Where(x => !string.IsNullOrEmpty(x)))
                UpdList.Children.Add(new TextBlock { Text = "⚠ " + err, Foreground = new SolidColorBrush(Color.FromRgb(0xE7, 0xB2, 0x4C)), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
            if (vis.Count == 0 && string.IsNullOrEmpty(r.WinError) && string.IsNullOrEmpty(r.AppError))
                UpdList.Children.Add(new TextBlock { Text = "✓ No pending updates.", Foreground = (Brush)FindResource("Accent"), Margin = new Thickness(0, 4, 0, 4) });
            foreach (var it in vis) if (!_updSel.ContainsKey(UKey(it))) _updSel[UKey(it)] = it.Importance <= 1 && it.Kind != "driver";
            foreach (var it in vis.Take(_updShowAll ? int.MaxValue : 8)) UpdList.Children.Add(UpdRow(it));
            if (vis.Count > 8)
            {
                var b = new Button { Content = _updShowAll ? "Show fewer" : "Show all " + vis.Count + " updates", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
                b.Click += (s, e) => { _updShowAll = !_updShowAll; RenderUpdates(); };
                UpdList.Children.Add(b);
            }
            int hid = r.Items.Count - vis.Count;
            if (hid > 0)
            {
                var hb = new Button { Content = "Restore " + hid + " hidden to the list", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
                hb.Click += (s, e) => { foreach (var i in r.Items) { _upd.Hidden.Remove(UKey(i)); _upd.Quiet.Remove(UKey(i)); } UpdateStore.SaveSettings(_upd); RenderUpdates(); };
                UpdList.Children.Add(hb);
            }
            UpdateSelUi();
        }
        bool _updShowAll;
        List<UpdItem> Vis { get { return _updRes == null ? new List<UpdItem>() : _updRes.Items.Where(i => !_upd.Hidden.Contains(UKey(i)) && !(_upd.Quiet.TryGetValue(UKey(i), out var q) && q > DateTime.Now)).ToList(); } }

        /// <summary>Remembers how often PC Center failed on a row. After two failures the row is not offered again for 30 days (the "Restore hidden" button brings it back).</summary>
        void NoteResult(string key, bool ok, string note)
        {
            if (ok) { _upd.FailCount.Remove(key); _upd.FailNote.Remove(key); _upd.Quiet.Remove(key); }
            else
            {
                int n = (_upd.FailCount.TryGetValue(key, out var c) ? c : 0) + 1;
                _upd.FailCount[key] = n; _upd.FailNote[key] = note ?? "";
                if (n >= 2) _upd.Quiet[key] = DateTime.Now.AddDays(30);
            }
            UpdateStore.SaveSettings(_upd);
        }

        UIElement UpdRow(UpdItem it)
        {
            Color c = it.Importance == 0 ? Color.FromRgb(0xE5, 0x5B, 0x5B) : it.Importance == 1 ? Color.FromRgb(0xE7, 0xB2, 0x4C) : Color.FromRgb(0x8A, 0x90, 0xA0);
            string lab = it.Kind == "leftover" ? "Cleanup" : it.Importance == 0 ? "Important" : it.Importance == 1 ? "Recommended" : "Optional";
            string kind = it.Kind == "leftover" ? "Old version" : it.Kind == "app" ? "App" : it.Kind == "driver" ? "Driver" : "Windows";
            var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            string key = UKey(it);
            if (!_updSel.ContainsKey(key)) _updSel[key] = it.Importance <= 1 && it.Kind != "driver";
            var cb = new CheckBox { IsChecked = _updSel[key], VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 8, 0), Visibility = it.Kind == "leftover" ? Visibility.Hidden : Visibility.Visible };
            cb.Checked += (s, e) => { _updSel[key] = true; UpdateSelUi(); }; cb.Unchecked += (s, e) => { _updSel[key] = false; UpdateSelUi(); };
            g.Children.Add(cb);
            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x30, c.R, c.G, c.B)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, c.R, c.G, c.B)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 0, 0),
                Child = new TextBlock { Text = lab, FontSize = 12, Foreground = new SolidColorBrush(c) }
            };
            Grid.SetColumn(badge, 1);
            g.Children.Add(badge);
            var sp = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            Grid.SetColumn(sp, 2);
            sp.Children.Add(new TextBlock { Text = it.Title + (it.Kind == "app" || it.Kind == "leftover" ? "" : it.Kb != "" && !it.Title.Contains(it.Kb) ? "  (" + it.Kb + ")" : ""), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = kind + (it.Kind == "app" ? " · " + it.Current + " → " + it.Available : it.Kind == "leftover" ? " · " + it.Current + " (newer: " + it.Available + ")" : ""), Foreground = (Brush)FindResource("Dim"), FontSize = 11 });
            sp.Children.Add(new TextBlock { Text = it.Explain, Foreground = (Brush)FindResource("Dim"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            if (_upd.FailNote.TryGetValue(key, out var failNote) && it.Kind != "win" && it.Kind != "driver")
                sp.Children.Add(new TextBlock
                {
                    Text = "PC Center could not finish this (" + (_upd.FailCount.TryGetValue(key, out var fc) ? fc : 1) + (fc == 1 ? " try" : " tries") + ")" + (failNote != "" ? ": " + failNote : "") +
                           ". " + (fc >= 2 ? "It is hidden from this list for 30 days; 'Restore hidden' brings it back. " : "") + "Update it yourself, as described below.",
                    Foreground = new SolidColorBrush(Color.FromRgb(0xE7, 0xB2, 0x4C)), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
                });
            var acts = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            string hint = "";
            if (it.Kind == "app")
            {
                string cmd = "winget upgrade --id " + it.Id;
                var b = new Button { Content = "Copy update command", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Copies the winget command so you can run it yourself in a terminal if installing from here does not work." };
                b.Click += (s, e) => { try { Clipboard.SetText(cmd); b.Content = "Copied ✓"; } catch { } };
                acts.Children.Add(b);
                hint = "'Copy update command' copies the winget command (" + cmd + "). Paste it in a terminal to update this app yourself, for example when installing from here fails.";
                if (it.Store)
                {
                    var sb = new Button { Content = "Open Microsoft Store updates", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Opens the Store's Downloads page where you press 'Get updates'." };
                    sb.Click += (s, e) => { try { Process.Start(new ProcessStartInfo("ms-windows-store://downloadsandupdates") { UseShellExecute = true }); } catch { } };
                    acts.Children.Add(sb);
                }
            }
            if (it.Kind == "leftover")
            {
                var rm = new Button { Content = "Uninstall old version", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0), BorderBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0xC3, 0x8A)), ToolTip = "Removes only the old copy. The newer version stays installed." };
                rm.Click += async (s, e) => await RemoveLeftover(it, rm);
                acts.Children.Add(rm);
                hint = "'Uninstall old version' removes only the old copy (" + it.Current + "). The newer version (" + it.Available + ") stays installed, so nothing you use is lost.";
            }
            var hide = new Button { Content = "Hide from list", Padding = new Thickness(10, 3, 10, 3), ToolTip = "The update will no longer be shown or included in installation. You can restore it with the button at the bottom of the list." };
            hide.Click += (s, e) => { _upd.Hidden.Add(key); UpdateStore.SaveSettings(_upd); RenderUpdates(); };
            acts.Children.Add(hide);
            sp.Children.Add(acts);
            if (hint != "") sp.Children.Add(new TextBlock { Text = hint, Foreground = (Brush)FindResource("Dim"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            g.Children.Add(sp);
            return new Border { BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g };
        }

        void SetAllSel(bool on)
        {
            if (_updRes == null) return;
            foreach (var i in Vis) _updSel[UKey(i)] = on;
            RenderUpdates();
        }
        void OnUpdSelAll(object sender, RoutedEventArgs e) { SetAllSel(true); }
        void OnUpdSelNone(object sender, RoutedEventArgs e) { SetAllSel(false); }

        void OnOpenWinUpdate(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true }); } catch { }
        }

        // ---------- restore point jump ----------

        void OnJumpRestore(object sender, RoutedEventArgs e)
        {
            OpenTab("Advanced");
            Dispatcher.BeginInvoke(new Action(() =>
            {
                DependencyObject d = RpCard; while (d != null && !(d is ScrollViewer)) d = VisualTreeHelper.GetParent(d);
                if (d is ScrollViewer sv)
                {
                    sv.UpdateLayout();
                    try { sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset + RpCard.TransformToAncestor(sv).Transform(new Point(0, 0)).Y - 8)); } catch { RpCard.BringIntoView(); }
                }
                else RpCard.BringIntoView();
                var br = new SolidColorBrush(Color.FromRgb(0xE7, 0xB2, 0x4C));
                RpCard.BorderBrush = br; RpCard.BorderThickness = new Thickness(2);
                var an = new DoubleAnimation(1, 0.15, TimeSpan.FromMilliseconds(450)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(5) };
                an.Completed += (s, ev) => { RpCard.BorderThickness = new Thickness(0); };
                br.BeginAnimation(Brush.OpacityProperty, an);
                var ob = new SolidColorBrush(Color.FromRgb(0xE7, 0xB2, 0x4C));
                BtnRpCreate.BorderBrush = ob;
                var an2 = new DoubleAnimation(1, 0.2, TimeSpan.FromMilliseconds(450)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(5) };
                an2.Completed += (s, ev) => { BtnRpCreate.ClearValue(Button.BorderBrushProperty); };
                ob.BeginAnimation(Brush.OpacityProperty, an2);
            }), DispatcherPriority.Loaded);
        }

        // ---------- restart advisor ----------

        RestartAdvice _advice;

        bool _restartFallbackTried;

        static void Blink(UIElement e, bool on)
        {
            if (on) e.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, 0.2, TimeSpan.FromMilliseconds(700)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
            else { e.BeginAnimation(OpacityProperty, null); e.Opacity = 1; }
        }

        void ClearScheduledRestart() { _upd.RestartAt = DateTime.MinValue; _upd.RestartSetOn = DateTime.MinValue; _restartFallbackTried = false; UpdateStore.SaveSettings(_upd); }

        void RefreshRestartCard()
        {
            _advice = RestartAdvisor.Get(_upd);
            var now = DateTime.Now;
            string schedNote = "";
            bool scheduled = false;
            if (_upd.RestartAt > DateTime.MinValue)
            {
                if (_advice.BootTime > _upd.RestartSetOn) ClearScheduledRestart();                       // the PC restarted since it was scheduled: done
                else if (_upd.RestartAt > now) scheduled = true;
                else
                {
                    // the time has passed and the PC did not restart: Windows lost or blocked it. Try once more with a 60 second warning.
                    if (!_restartFallbackTried && now - _upd.RestartAt < TimeSpan.FromMinutes(30))
                    {
                        _restartFallbackTried = true;
                        string e2 = RunShutdown("/r /t 60 /c \"PC Center: the scheduled restart did not run, restarting now\"");
                        schedNote = e2 == null ? "The scheduled restart time arrived and the PC did not restart, so PC Center started it now (60 seconds)." : "";
                    }
                    else if (now - _upd.RestartAt >= TimeSpan.FromMinutes(30)) { schedNote = "The restart scheduled for " + _upd.RestartAt.ToString("dd/MM HH:mm") + " did not happen (an app may have blocked it). Restart now, or schedule it again."; }
                }
            }

            RestartHead.Text = scheduled ? "A restart is scheduled for " + _upd.RestartAt.ToString("dd/MM HH:mm") : _advice.Headline;
            RestartWhy.Text = (scheduled && _advice.Pending ? "The update that is waiting for a restart will be finished by that restart, so there is nothing else to do. " : "") + _advice.Why;
            RestartProfile.Text = _advice.Profile;
            if (scheduled) _advice.NeedsRestart = false;     // already handled: do not ask again

            int level = scheduled ? Math.Min(_advice.Level, 1) : _advice.Level;
            var col = level == 2 ? Color.FromRgb(0xE5, 0x5B, 0x5B) : level == 1 ? Color.FromRgb(0xE7, 0xB2, 0x4C) : Color.FromRgb(0x4C, 0xC3, 0x8A);
            var br = new SolidColorBrush(col);
            RestartDot.Foreground = br; OvRestartDot.Foreground = br;
            RestartHead.Foreground = level == 0 ? (Brush)FindResource("Fg") : br;
            Blink(RestartDot, level == 2); Blink(OvRestartDot, level == 2);
            string days = _advice.UptimeText;
            OvRestart.Text = scheduled ? days + " · restart scheduled " + _upd.RestartAt.ToString("dd/MM HH:mm")
                           : _advice.ThresholdDays > 0 ? days + " · recommended every " + _advice.ThresholdDays + " days" : days;

            RestartStatus.Text = schedNote != "" ? schedNote
                : _upd.SnoozeUntil > now && !scheduled ? "Next suggestion after " + _upd.SnoozeUntil.ToString("dd/MM HH:mm") + "." : "";
        }

        void MaybePromptRestart()
        {
            if (_restartPromptOpen || !_upd.RestartPromptOn || _advice == null || !_advice.NeedsRestart || _upd.SnoozeUntil > DateTime.Now) return;
            _restartPromptOpen = true;
            try { ShowRestartPrompt(); } finally { _restartPromptOpen = false; }
        }

        void Snooze(TimeSpan span) { _upd.SnoozeUntil = DateTime.Now + span; UpdateStore.SaveSettings(_upd); RefreshRestartCard(); }

        void ShowRestartPrompt()
        {
            var w = new Window
            {
                Title = "Restart recommended", Width = 460, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterScreen,
                FlowDirection = FlowDirection.RightToLeft, Background = (Brush)FindResource("Bg"), Foreground = (Brush)FindResource("Fg"), Topmost = true, ResizeMode = ResizeMode.NoResize
            };
            WindowTheme.Apply(w);
            var sp = new StackPanel { Margin = new Thickness(18) };
            sp.Children.Add(new TextBlock { Text = _advice.Headline, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = _advice.Why, Foreground = (Brush)FindResource("Dim"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
            sp.Children.Add(new TextBlock { Text = _advice.Profile, Foreground = (Brush)FindResource("Dim"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12) });
            var wp = new WrapPanel();
            Button B(string t, Action a) { var b = new Button { Content = t, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 6) }; b.Click += (s, e) => { w.Close(); a(); }; wp.Children.Add(b); return b; }
            B("Restart now", () => OnRestartNow(null, null)).BorderBrush = (Brush)FindResource("Accent");
            B("Snooze 1 hour", () => Snooze(TimeSpan.FromHours(1)));
            B("Snooze until...", () => OnRestartRemindAt(null, null));
            B("Not now", () => Snooze(TimeSpan.FromHours(24)));
            sp.Children.Add(wp);
            w.Content = sp;
            w.Closing += (s, e) => { if (_upd.SnoozeUntil <= DateTime.Now) Snooze(TimeSpan.FromHours(1)); };   // closing the window counts as "later"
            w.ShowDialog();
        }

        void OnRestartNow(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, "Restart the PC in 30 seconds?\nSave your work first. You can cancel with 'Cancel scheduled restart'.", "Restart", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            RestartStatus.Text = RunShutdown("/r /t 30 /c \"PC Center: restart\"") ?? "The PC will restart in 30 seconds.";
        }

        void OnRestartAt(object sender, RoutedEventArgs e)
        {
            if (!AskTime("Scheduled restart", "At what time to restart? (HH:mm; if the time has passed today, it will be tomorrow)", out var at)) return;
            int secs = (int)Math.Max(30, (at - DateTime.Now).TotalSeconds);
            string err = RunShutdown("/r /t " + secs + " /c \"PC Center: scheduled restart\"");
            if (err == null) { _upd.RestartAt = at; _upd.RestartSetOn = DateTime.Now; _restartFallbackTried = false; UpdateStore.SaveSettings(_upd); RefreshRestartCard(); }
            RestartStatus.Text = err ?? "The PC will restart at " + at.ToString("dd/MM HH:mm") + ". Windows will show a notice beforehand. You can cancel here.";
        }

        void OnRestartCancel(object sender, RoutedEventArgs e)
        {
            string err = RunShutdown("/a");
            ClearScheduledRestart(); RefreshRestartCard();
            RestartStatus.Text = err != null && err.Contains("1116") ? "No scheduled restart." : err ?? "The scheduled restart was cancelled.";
        }

        void OnRestartSnooze1h(object sender, RoutedEventArgs e) { Snooze(TimeSpan.FromHours(1)); }

        void OnRestartRemindAt(object sender, RoutedEventArgs e)
        {
            if (!AskTime("Restart reminder", "At what time to remind? (HH:mm; if the time has passed today, it will be tomorrow)", out var at)) return;
            Snooze(at - DateTime.Now);
        }

        static string RunShutdown(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("shutdown.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                using (var p = Process.Start(psi))
                {
                    string err = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
                    p.WaitForExit(10000);
                    if (p.ExitCode != 0) return p.ExitCode == 1116 ? "1116" : p.ExitCode == 1190 ? "A restart is already scheduled. Cancel it first." : "Operation failed: " + err.Trim();
                }
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        bool AskTime(string title, string text, out DateTime at)
        {
            at = DateTime.Now;
            var w = new Window
            {
                Title = title, Width = 380, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this,
                FlowDirection = FlowDirection.RightToLeft, Background = (Brush)FindResource("Bg"), Foreground = (Brush)FindResource("Fg"), ResizeMode = ResizeMode.NoResize
            };
            WindowTheme.Apply(w);
            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            var tb = new TextBox { Text = DateTime.Now.AddHours(1).ToString("HH:mm"), Width = 80, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 4), MaxLength = 5 };
            var err = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x5B, 0x5B)), FontSize = 12 };
            sp.Children.Add(tb); sp.Children.Add(err);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var ok = new Button { Content = "OK", Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var cancel = new Button { Content = "Cancel", Padding = new Thickness(16, 5, 16, 5), IsCancel = true };
            DateTime res = at; bool good = false;
            ok.Click += (s, e) =>
            {
                if (!TryTime(tb.Text, out var t)) { err.Text = "Invalid time. For example, write 22:30"; return; }
                res = DateTime.Today + t; if (res <= DateTime.Now.AddMinutes(1)) res = res.AddDays(1);
                good = true; w.Close();
            };
            row.Children.Add(ok); row.Children.Add(cancel); sp.Children.Add(row);
            w.Content = sp;
            w.ShowDialog();
            at = res;
            return good;
        }
    }
}
