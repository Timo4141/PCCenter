using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PCCenter
{
    public partial class MainWindow
    {
        DispatcherTimer _elevTimer;
        string _elevSuffix = "";

        void InitAdvanced()
        {
            _elevTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _elevTimer.Tick += async (s, e) =>
            {
                if (Elevation.Active && DateTime.Now >= Elevation.Expires)
                {
                    await Elevation.Stop();
                    ElevStatus.Text = "Elevated permissions expired and were closed automatically.";
                }
                UpdateElevUi();
                SensorsTimerTick();
            };
            Closed += async (s, e) => { await Elevation.Stop(); };
            UpdateElevUi();
        }

        int ElevMinutes()
        {
            int m;
            if (!int.TryParse(ElevMin.Text.Trim(), out m)) m = 60;
            return Math.Max(5, Math.Min(480, m));
        }

        async void OnElevate(object sender, RoutedEventArgs e)
        {
            if (Policy.DisableElevation) { ElevStatusLocked(); return; }
            var caps = new List<string>();
            if (CapStartup.IsChecked == true) caps.Add(Elevation.CapStartup);
            if (CapRestore.IsChecked == true) caps.Add(Elevation.CapRestore);
            if (CapWinTemp.IsChecked == true) caps.Add(Elevation.CapWinTemp);
            if (CapSensors.IsChecked == true) caps.Add(Elevation.CapSensors);
            if (CapUpdates.IsChecked == true) caps.Add(Elevation.CapUpdates);
            if (caps.Count == 0) { ElevStatus.Text = "Select at least one capability."; return; }
            await StartElevation(caps, false);
        }
        void ElevStatusLocked() { MessageBox.Show(this, Policy.LockedText + ": permission elevation is blocked by your organization.", "PC Center", MessageBoxButton.OK, MessageBoxImage.Information); }


        async void OnSuper(object sender, RoutedEventArgs e)
        {
            if (Policy.DisableElevation) { ElevStatusLocked(); return; }
            string msg = "SUPER POWER mode enables all capabilities at once for " + ElevMinutes() + " minutes, then closes by itself.\n\n" +
                         "During this time every action the app requests runs with administrator rights. The window will be marked with a red border.\n\nContinue? A Windows (UAC) approval prompt will appear.";
            if (MessageBox.Show(this, msg, "SUPER POWER", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            await StartElevation(Elevation.AllCaps.ToList(), true);
        }

        async System.Threading.Tasks.Task StartElevation(List<string> caps, bool super)
        {
            BtnElev.IsEnabled = false; BtnSuper.IsEnabled = false;
            ElevStatus.Text = "Waiting for approval in the UAC window...";
            string err = await Elevation.Start(caps, ElevMinutes(), super);
            ElevStatus.Text = err ?? (super ? "SUPER POWER active." : "Elevated permissions active.");
            _elevTimer.Start();
            UpdateElevUi();
            if (err == null && Elevation.Has(Elevation.CapRestore)) await LoadRestorePoints();
        }

        async void OnElevStop(object sender, RoutedEventArgs e)
        {
            await Elevation.Stop();
            ElevStatus.Text = "Elevated permissions were cancelled.";
            UpdateElevUi();
        }

        void OnPulseChanged(object sender, RoutedEventArgs e) { UpdateElevUi(); }

        void UpdateElevUi()
        {
            bool on = Elevation.Active, sup = on && Elevation.Super;
            BtnElev.IsEnabled = !on; BtnSuper.IsEnabled = !on; BtnElevStop.IsEnabled = on;
            ElevMin.IsEnabled = !on; CapStartup.IsEnabled = !on; CapRestore.IsEnabled = !on; CapWinTemp.IsEnabled = !on; CapSensors.IsEnabled = !on; CapUpdates.IsEnabled = !on;

            if (on)
            {
                var left = Elevation.Expires - DateTime.Now; if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                ElevBannerText.Text = (sup ? "⚡ SUPER POWER active" : "Elevated permissions active") + " · closes in " + (int)left.TotalMinutes + ":" + left.Seconds.ToString("00") + " min";
                ElevBanner.Visibility = Visibility.Visible;
                ElevBanner.Background = sup ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4A, 0x14, 0x17)) : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2A, 0x21, 0x13));
            }
            else ElevBanner.Visibility = Visibility.Collapsed;

            SuperFrame.Visibility = sup ? Visibility.Visible : Visibility.Collapsed;
            if (sup && SuperPulse.IsChecked == true)
                SuperFrame.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            else { SuperFrame.BeginAnimation(OpacityProperty, null); SuperFrame.Opacity = 1; }

            string suffix = sup ? " - ⚡ SUPER POWER" : on ? " - Elevated permissions" : "";
            if (suffix != _elevSuffix)
            {
                if (_elevSuffix != "" && Title.EndsWith(_elevSuffix)) Title = Title.Substring(0, Title.Length - _elevSuffix.Length);
                Title += suffix; _elevSuffix = suffix;
                App.TrayText?.Invoke(sup ? "PC Center - SUPER POWER" : on ? "PC Center - Elevated permissions" : "PC Center");
                App.TrayState?.Invoke(sup ? 2 : on ? 1 : 0);
            }
            if (!on) _elevTimer.Stop();
        }

        // ---------- actions that need the helper ----------

        async void OnRestorePoint(object sender, RoutedEventArgs e)
        {
            if (!Elevation.Has(Elevation.CapRestore)) { ActionStatus.Text = "Elevate permissions with 'Restore point' selected (or SUPER POWER)."; return; }
            if (MessageBox.Show(this, "Create a Windows restore point now?\nWindows usually allows only one point every 24 hours.", "Restore point", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ActionStatus.Text = "Creating restore point (may take a few minutes)...";
            var r = (await Elevation.Send("RESTORE")).Split('|');
            string why = r.Length > 1 ? r[1] : "";
            if (r[0] == "OK") ActionStatus.Text = r[1];
            else if (why == "THROTTLE")
            {
                await LoadRestorePoints();
                var last = (RpList.ItemsSource as List<RpItem>)?.FirstOrDefault();
                ActionStatus.Text = "No new point was created: Windows allows only one restore point every 24 hours, and one was already created" +
                    (last != null ? " (" + last.Desc + ", " + last.Date + ")" : "") + ". You can try again tomorrow, or use the existing point in the list.";
            }
            else if (why == "DISABLED")
                ActionStatus.Text = "System Protection is off on drive C:, so restore points cannot be created. You can enable it in Windows settings under 'System Protection'.";
            else ActionStatus.Text = "Windows did not create a restore point. Try again later.";
            if (r[0] == "OK") await LoadRestorePoints();
        }

        public class RpItem { public string Seq { get; set; } public string Date { get; set; } public string Desc { get; set; } }

        async void OnRpRefresh(object sender, RoutedEventArgs e)
        {
            if (!Elevation.Has(Elevation.CapRestore)) { ActionStatus.Text = "Elevate permissions with 'Restore point' selected (or SUPER POWER)."; return; }
            await LoadRestorePoints();
        }

        async System.Threading.Tasks.Task LoadRestorePoints()
        {
            var r = (await Elevation.Send("RPLIST")).Split('|');
            if (r[0] != "OK") { ActionStatus.Text = "Could not read restore points: " + (r.Length > 1 ? r[1] : ""); return; }
            var items = (r.Length > 1 ? r[1] : "").Split(new[] { '~' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Split('^')).Where(f => f.Length >= 3)
                .Select(f => new RpItem { Seq = f[0], Date = f[1], Desc = f[2] })
                .OrderByDescending(i => i.Date).ToList();
            RpList.ItemsSource = items;
            RpCount.Text = items.Count == 0 ? "No restore points." : items.Count == 1 ? "1 restore point" : items.Count + " restore points";
        }

        async void OnRpRestore(object sender, RoutedEventArgs e)
        {
            var it = ((System.Windows.Controls.Button)sender).Tag as RpItem;
            if (it == null || !Elevation.Has(Elevation.CapRestore)) return;
            string msg = "Restore the computer to this point:\n" + it.Desc + "  (" + it.Date + ")\n\n" +
                         "The computer will restart immediately, and changes to apps and settings made after the point will be lost. Personal files are not deleted.\n" +
                         "Save your work before continuing.\n\nContinue?";
            if (MessageBox.Show(this, msg, "System restore", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            ActionStatus.Text = "Starting restore...";
            var r = (await Elevation.Send("RPRESTORE|" + it.Seq)).Split('|');
            ActionStatus.Text = r[0] == "OK" ? r[1] : "Restore failed: " + (r.Length > 1 ? r[1] : "");
        }

        async void OnRpDelete(object sender, RoutedEventArgs e)
        {
            var it = ((System.Windows.Controls.Button)sender).Tag as RpItem;
            if (it == null || !Elevation.Has(Elevation.CapRestore)) return;
            string msg = "Delete this restore point?\n" + it.Desc + "  (" + it.Date + ")\n\nDeletion is permanent and you will not be able to return to this point. The computer and files will not change.";
            if (MessageBox.Show(this, msg, "Delete restore point", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var r = (await Elevation.Send("RPDELETE|" + it.Seq)).Split('|');
            ActionStatus.Text = r[0] == "OK" ? r[1] : "Deletion failed. Try again or delete it through 'Open Windows System Restore'.";
            await LoadRestorePoints();
        }

        void OnRestoreWizard(object sender, RoutedEventArgs e)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("rstrui.exe") { UseShellExecute = true }); }
            catch (Exception ex) { ActionStatus.Text = ex.Message; }
        }

        async void OnWinTempHelper(object sender, RoutedEventArgs e)
        {
            if (!Elevation.Has(Elevation.CapWinTemp)) { ActionStatus.Text = "Elevate permissions with 'Clean C:\\Windows\\Temp' selected (or SUPER POWER)."; return; }
            if (MessageBox.Show(this, "Permanently delete old temporary files (older than 1 hour) from C:\\Windows\\Temp?\nFiles in use will be skipped.", "Clean Windows Temp", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            ActionStatus.Text = "Cleaning...";
            var r = (await Elevation.Send("WINTEMP")).Split('|');
            ActionStatus.Text = r[0] == "OK" ? "Cleaned " + FmtSize(long.Parse(r[1])) + (r[2] != "0" ? ". " + r[2] + " files skipped." : ".") : "Failed: " + (r.Length > 1 ? r[1] : "");
        }
    }
}
