using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace PCCenter
{
    public partial class MainWindow
    {
        void InitStartup() { RefreshStartup(); }

        void RefreshStartup()
        {
            var items = StartupManager.List();
            StartupList.ItemsSource = items;
            int bad = items.Count(i => i.Missing);
            StartupCount.Text = "‎" + items.Count + " תוכנות מופעלות עם ווינדוס" + (bad > 0 ? " · ‎" + bad + " עם קובץ חסר" : "");
        }

        static string StartupCmd(string op, StartupItem it, bool enabled)
        {
            return "STARTUP|" + op + "|" + (enabled ? "1" : "0") + "|" + (it.IsFolder ? "" : it.RunSubKey) + "|" +
                   Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(it.Name)) + "|" + (it.IsFolder ? "1" : "0");
        }

        async void OnStartupToggle(object sender, RoutedEventArgs e)
        {
            var cb = (CheckBox)sender;
            var it = cb.DataContext as StartupItem;
            if (it == null) return;
            bool want = cb.IsChecked == true;
            try
            {
                if (it.NeedsAdmin && !Elevation.IsAdmin())
                {
                    if (!Elevation.Has(Elevation.CapStartup)) throw new UnauthorizedAccessException();
                    var r = (await Elevation.Send(StartupCmd("toggle", it, want))).Split('|');
                    if (r[0] != "OK") throw new Exception(r.Length > 1 ? r[1] : "נכשל");
                }
                else StartupManager.SetEnabled(it, want);
                it.Enabled = want;
                StartupStatus.Text = (want ? "הופעל: " : "כובה: ") + it.Name + " (ייכנס לתוקף בהפעלה הבאה של ווינדוס).";
            }
            catch (Exception ex)
            {
                cb.IsChecked = !want;
                StartupStatus.Text = it.NeedsAdmin
                    ? "שינוי של פריט מערכת דורש הרשאות מנהל. הרחב הרשאות בלשונית 'מתקדם' (יכולת ניהול הפעלה)."
                    : "לא הצלחתי לשנות: " + ex.Message;
            }
        }

        async void OnStartupDelete(object sender, RoutedEventArgs e)
        {
            var it = ((Button)sender).Tag as StartupItem;
            if (it == null) return;
            string msg = "למחוק את \"" + it.Name + "\" מההפעלה עם ווינדוס?\n\n" + it.Command +
                         "\n\nהתוכנה עצמה לא תימחק, רק ההפעלה האוטומטית שלה. נשמר גיבוי כדי שאפשר יהיה לשחזר.";
            if (MessageBox.Show(this, msg, "מחיקה מהפעלה", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                string backup;
                if (it.NeedsAdmin && !Elevation.IsAdmin())
                {
                    if (!Elevation.Has(Elevation.CapStartup)) throw new UnauthorizedAccessException();
                    var r = (await Elevation.Send(StartupCmd("delete", it, false))).Split('|');
                    if (r[0] != "OK") throw new Exception(r.Length > 1 ? r[1] : "נכשל");
                    backup = r.Length > 1 ? r[1] : "";
                }
                else backup = StartupManager.Delete(it);
                RefreshStartup();
                StartupStatus.Text = "נמחק: " + it.Name + ". גיבוי: " + backup;
            }
            catch (Exception ex)
            {
                StartupStatus.Text = it.NeedsAdmin
                    ? "מחיקה של פריט מערכת דורשת הרשאות מנהל. הרחב הרשאות בלשונית 'מתקדם'."
                    : "לא הצלחתי למחוק: " + ex.Message;
            }
        }

        void OnStartupOpenFolder(object sender, RoutedEventArgs e)
        {
            var it = ((Button)sender).Tag as StartupItem;
            if (it == null) return;
            try
            {
                string p = it.IsFolder ? it.FilePath : it.Target;
                if (File.Exists(p)) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + p + "\"");
                else StartupStatus.Text = "הקובץ לא נמצא: " + p;
            }
            catch (Exception ex) { StartupStatus.Text = ex.Message; }
        }

        void OnStartupBrowse(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "בחר תוכנה להפעלה עם ווינדוס", Filter = "תוכניות (exe, bat, cmd, lnk)|*.exe;*.bat;*.cmd;*.lnk|הכל|*.*" };
            if (dlg.ShowDialog(this) == true) AddStartup(dlg.FileName);
        }

        void OnStartupDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void OnStartupDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) AddStartup(files[0]);
        }

        void AddStartup(string path)
        {
            if (MessageBox.Show(this, "להוסיף להפעלה עם ווינדוס (למשתמש הנוכחי בלבד)?\n\n" + path, "הוספה להפעלה", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                string n = StartupManager.Add(path);
                RefreshStartup();
                StartupStatus.Text = "נוסף: " + n + ". אפשר לכבות או למחוק אותו ברשימה.";
            }
            catch (Exception ex) { StartupStatus.Text = "לא נוסף: " + ex.Message; }
        }
    }
}
