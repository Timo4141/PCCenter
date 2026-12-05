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
                    ElevStatus.Text = "ההרשאות המורחבות פגו ונסגרו אוטומטית.";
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
            if (caps.Count == 0) { ElevStatus.Text = "סמן לפחות יכולת אחת."; return; }
            await StartElevation(caps, false);
        }
        void ElevStatusLocked() { MessageBox.Show(this, Policy.LockedText + ": הרחבת הרשאות חסומה בארגון.", "PC Center", MessageBoxButton.OK, MessageBoxImage.Information); }


        async void OnSuper(object sender, RoutedEventArgs e)
        {
            if (Policy.DisableElevation) { ElevStatusLocked(); return; }
            string msg = "מצב SUPER POWER מפעיל את כל היכולות בבת אחת למשך " + ElevMinutes() + " דקות, ואחר כך נסגר לבד.\n\n" +
                         "בזמן הזה כל פעולה שהתוכנה מבקשת רצה עם הרשאות מנהל. החלון יסומן במסגרת אדומה.\n\nלהמשיך? יופיע חלון אישור של ווינדוס (UAC).";
            if (MessageBox.Show(this, msg, "SUPER POWER", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            await StartElevation(Elevation.AllCaps.ToList(), true);
        }

        async System.Threading.Tasks.Task StartElevation(List<string> caps, bool super)
        {
            BtnElev.IsEnabled = false; BtnSuper.IsEnabled = false;
            ElevStatus.Text = "ממתין לאישור בחלון UAC...";
            string err = await Elevation.Start(caps, ElevMinutes(), super);
            ElevStatus.Text = err ?? (super ? "SUPER POWER פעיל." : "הרשאות מורחבות פעילות.");
            _elevTimer.Start();
            UpdateElevUi();
            if (err == null && Elevation.Has(Elevation.CapRestore)) await LoadRestorePoints();
        }

        async void OnElevStop(object sender, RoutedEventArgs e)
        {
            await Elevation.Stop();
            ElevStatus.Text = "ההרשאות המורחבות בוטלו.";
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
                ElevBannerText.Text = (sup ? "⚡ SUPER POWER פעיל" : "הרשאות מורחבות פעילות") + " · נסגר בעוד \u200E" + (int)left.TotalMinutes + ":" + left.Seconds.ToString("00") + " דקות";
                ElevBanner.Visibility = Visibility.Visible;
                ElevBanner.Background = sup ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4A, 0x14, 0x17)) : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2A, 0x21, 0x13));
            }
            else ElevBanner.Visibility = Visibility.Collapsed;

            SuperFrame.Visibility = sup ? Visibility.Visible : Visibility.Collapsed;
            if (sup && SuperPulse.IsChecked == true)
                SuperFrame.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            else { SuperFrame.BeginAnimation(OpacityProperty, null); SuperFrame.Opacity = 1; }

            string suffix = sup ? " - ⚡ SUPER POWER" : on ? " - הרשאות מורחבות" : "";
            if (suffix != _elevSuffix)
            {
                if (_elevSuffix != "" && Title.EndsWith(_elevSuffix)) Title = Title.Substring(0, Title.Length - _elevSuffix.Length);
                Title += suffix; _elevSuffix = suffix;
                App.TrayText?.Invoke(sup ? "PC Center - SUPER POWER" : on ? "PC Center - הרשאות מורחבות" : "PC Center");
                App.TrayState?.Invoke(sup ? 2 : on ? 1 : 0);
            }
            if (!on) _elevTimer.Stop();
        }

        // ---------- actions that need the helper ----------

        async void OnRestorePoint(object sender, RoutedEventArgs e)
        {
            if (!Elevation.Has(Elevation.CapRestore)) { ActionStatus.Text = "צריך להרחיב הרשאות עם 'נקודת שחזור' מסומנת (או SUPER POWER)."; return; }
            if (MessageBox.Show(this, "ליצור נקודת שחזור של ווינדוס עכשיו?\nווינדוס מאפשרת בדרך כלל נקודה אחת ל-24 שעות.", "נקודת שחזור", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ActionStatus.Text = "יוצר נקודת שחזור (עד כמה דקות)...";
            var r = (await Elevation.Send("RESTORE")).Split('|');
            string why = r.Length > 1 ? r[1] : "";
            if (r[0] == "OK") ActionStatus.Text = r[1];
            else if (why == "THROTTLE")
            {
                await LoadRestorePoints();
                var last = (RpList.ItemsSource as List<RpItem>)?.FirstOrDefault();
                ActionStatus.Text = "לא נוצרה נקודה חדשה: ווינדוס מאפשרת רק נקודת שחזור אחת בכל 24 שעות, וכבר נוצרה אחת" +
                    (last != null ? " (" + last.Desc + ", " + last.Date + ")" : "") + ". אפשר לנסות שוב מחר, או להשתמש בנקודה הקיימת ברשימה.";
            }
            else if (why == "DISABLED")
                ActionStatus.Text = "הגנת המערכת כבויה בכונן C:, ולכן אי אפשר ליצור נקודות שחזור. אפשר להפעיל אותה בהגדרות ווינדוס תחת 'הגנת מערכת'.";
            else ActionStatus.Text = "ווינדוס לא יצרה נקודת שחזור. נסה שוב מאוחר יותר.";
            if (r[0] == "OK") await LoadRestorePoints();
        }

        public class RpItem { public string Seq { get; set; } public string Date { get; set; } public string Desc { get; set; } }

        async void OnRpRefresh(object sender, RoutedEventArgs e)
        {
            if (!Elevation.Has(Elevation.CapRestore)) { ActionStatus.Text = "צריך להרחיב הרשאות עם 'נקודת שחזור' מסומנת (או SUPER POWER)."; return; }
            await LoadRestorePoints();
        }

        async System.Threading.Tasks.Task LoadRestorePoints()
        {
            var r = (await Elevation.Send("RPLIST")).Split('|');
            if (r[0] != "OK") { ActionStatus.Text = "לא הצלחתי לקרוא נקודות שחזור: " + (r.Length > 1 ? r[1] : ""); return; }
            var items = (r.Length > 1 ? r[1] : "").Split(new[] { '~' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Split('^')).Where(f => f.Length >= 3)
                .Select(f => new RpItem { Seq = f[0], Date = "‎" + f[1], Desc = f[2] })
                .OrderByDescending(i => i.Date).ToList();
            RpList.ItemsSource = items;
            RpCount.Text = items.Count == 0 ? "אין נקודות שחזור." : items.Count == 1 ? "נקודת שחזור אחת" : "‎" + items.Count + " נקודות שחזור";
        }

        async void OnRpRestore(object sender, RoutedEventArgs e)
        {
            var it = ((System.Windows.Controls.Button)sender).Tag as RpItem;
            if (it == null || !Elevation.Has(Elevation.CapRestore)) return;
            string msg = "לשחזר את המחשב לנקודה:\n" + it.Desc + "  (" + it.Date + ")\n\n" +
                         "המחשב יופעל מחדש מיד, ושינויים בתוכנות ובהגדרות שנעשו אחרי הנקודה יאבדו. קבצים אישיים לא נמחקים.\n" +
                         "שמור את העבודה שלך לפני שממשיכים.\n\nלהמשיך?";
            if (MessageBox.Show(this, msg, "שחזור מערכת", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            ActionStatus.Text = "מתחיל שחזור...";
            var r = (await Elevation.Send("RPRESTORE|" + it.Seq)).Split('|');
            ActionStatus.Text = r[0] == "OK" ? r[1] : "השחזור נכשל: " + (r.Length > 1 ? r[1] : "");
        }

        async void OnRpDelete(object sender, RoutedEventArgs e)
        {
            var it = ((System.Windows.Controls.Button)sender).Tag as RpItem;
            if (it == null || !Elevation.Has(Elevation.CapRestore)) return;
            string msg = "למחוק את נקודת השחזור?\n" + it.Desc + "  (" + it.Date + ")\n\nהמחיקה סופית ואי אפשר יהיה לחזור לנקודה הזאת. המחשב והקבצים לא ישתנו.";
            if (MessageBox.Show(this, msg, "מחיקת נקודת שחזור", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var r = (await Elevation.Send("RPDELETE|" + it.Seq)).Split('|');
            ActionStatus.Text = r[0] == "OK" ? r[1] : "המחיקה נכשלה. נסה שוב או מחק דרך 'פתח שחזור מערכת של ווינדוס'.";
            await LoadRestorePoints();
        }

        void OnRestoreWizard(object sender, RoutedEventArgs e)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("rstrui.exe") { UseShellExecute = true }); }
            catch (Exception ex) { ActionStatus.Text = ex.Message; }
        }

        async void OnWinTempHelper(object sender, RoutedEventArgs e)
        {
            if (!Elevation.Has(Elevation.CapWinTemp)) { ActionStatus.Text = "צריך להרחיב הרשאות עם 'Windows Temp' מסומן (או SUPER POWER)."; return; }
            if (MessageBox.Show(this, "למחוק לצמיתות קבצים זמניים ישנים (מעל שעה) מ-C:\\Windows\\Temp?\nקבצים שבשימוש יידלגו.", "ניקוי Windows Temp", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            ActionStatus.Text = "מנקה...";
            var r = (await Elevation.Send("WINTEMP")).Split('|');
            ActionStatus.Text = r[0] == "OK" ? "נוקו " + FmtSize(long.Parse(r[1])) + (r[2] != "0" ? ". \u200E" + r[2] + " קבצים דולגו." : ".") : "נכשל: " + (r.Length > 1 ? r[1] : "");
        }
    }
}
