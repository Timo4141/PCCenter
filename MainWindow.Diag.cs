using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace PCCenter
{
    public class CrashRow
    {
        public string Name { get; set; }
        public string CountText { get; set; }
    }

    public partial class MainWindow
    {
        string _diagZip;

        async void OnDiagLoad(object sender, RoutedEventArgs e)
        {
            DiagStatus.Text = "מחפש תוכנות שקרסו ב-14 הימים האחרונים...";
            var list = await Task.Run(() => DiagTools.CrashedApps(14));
            CrashList.ItemsSource = list.Select(k => new CrashRow { Name = k.Key, CountText = "‎" + k.Value + " קריסות" }).ToList();
            DiagStatus.Text = list.Count == 0 ? "לא נמצאו קריסות של תוכנות. אפשר לבחור תוכנה ידנית דרך סייר הקבצים." : "בחר תוכנה לבדיקה, או בחר ידנית.";
        }

        void OnDiagPick(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "בחר תוכנה לבדיקה", Filter = "תוכניות (exe)|*.exe|הכל|*.*" };
            if (dlg.ShowDialog(this) == true) BuildDiag(Path.GetFileName(dlg.FileName), dlg.FileName);
        }

        void OnDiagCheck(object sender, RoutedEventArgs e)
        {
            var name = ((System.Windows.Controls.Button)sender).Tag as string;
            if (!string.IsNullOrEmpty(name)) BuildDiag(name, null);
        }

        async void BuildDiag(string name, string path)
        {
            DiagActions.Visibility = Visibility.Collapsed; DiagFiles.Text = "";
            DiagStatus.Text = "אוסף נתונים על " + name + "...";
            try
            {
                string zip = await Task.Run(() => DiagTools.Build(name, path, 14));
                _diagZip = zip;
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("הקובץ שייווצר: " + Path.GetFileName(zip) + "  (‎" + (new FileInfo(zip).Length / 1024) + " KB)");
                sb.AppendLine("תוכן החבילה:");
                using (var z = ZipFile.OpenRead(zip))
                    foreach (var en in z.Entries) sb.AppendLine("   " + en.Name + "  (‎" + (en.Length / 1024.0).ToString("0.0") + " KB)");
                sb.AppendLine("לא נאספו: סיסמאות, דמפים של זיכרון, LSASS, יומן אבטחה, שורות פקודה. טקסט שנראה כמו סיסמה או מפתח מוסתר.");
                DiagFiles.Text = sb.ToString().TrimEnd();
                DiagActions.Visibility = Visibility.Visible;
                DiagStatus.Text = "החבילה מוכנה. שום דבר לא נשלח. בחר לאן לייצא.";
            }
            catch (Exception ex) { DiagStatus.Text = "יצירת החבילה נכשלה: " + ex.Message; }
        }

        bool ConfirmDiag(string where)
        {
            string files;
            using (var z = ZipFile.OpenRead(_diagZip)) files = string.Join("\n", z.Entries.Select(x => " - " + x.Name));
            return MessageBox.Show(this, "לשלוח ל-" + where + " את החבילה הזאת?\n\n" + Path.GetFileName(_diagZip) + "\n" + files +
                "\n\nהחבילה לא נשלחת אוטומטית: היא רק נפתחת או מועתקת, ואתה שולח בעצמך.", "ייצוא חבילת בדיקה", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }

        void RevealZip()
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + _diagZip + "\"") { UseShellExecute = false }); DiagStatus.Text += "  (הקובץ המסומן בתיקייה: " + Path.GetFileName(_diagZip) + ")"; }
            catch (Exception ex) { DiagStatus.Text = "לא הצלחתי לפתוח את התיקייה: " + ex.Message; }
        }

        void OnDiagFolder(object sender, RoutedEventArgs e) { if (ZipReady()) RevealZip(); }

        SessionWindow _session;
        SessionRecorder _recorder;

        void OnSessionStart(object sender, RoutedEventArgs e)
        {
            if (_session != null) { _session.Activate(); return; }
            _recorder = new SessionRecorder();
            _recorder.Begin();
            _session = new SessionWindow();
            _session.Finished += notes => FinishSession(notes);
            _session.Cancelled += () => { _session = null; _recorder = null; DiagStatus.Text = "הבדיקה בוטלה, לא נשמר כלום."; };
            DiagActions.Visibility = Visibility.Collapsed; DiagFiles.Text = "";
            DiagStatus.Text = "בדיקה יזומה פועלת. עבוד כרגיל וכשתסיים לחץ 'סיים ועבד' בחלון ההקלטה.";
            _session.Show();
        }

        async void FinishSession(string notes)
        {
            var rec = _recorder; _session = null; _recorder = null;
            if (rec == null) return;
            Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate();
            DiagStatus.Text = "מעבד את הנתונים ומסתיר סיסמאות...";
            try
            {
                string zip = await Task.Run(() => rec.End(notes));
                _diagZip = zip;
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("הקובץ שנוצר: " + Path.GetFileName(zip) + "  (‎" + (new FileInfo(zip).Length / 1024) + " KB)");
                sb.AppendLine("תוכן החבילה:");
                using (var z = ZipFile.OpenRead(zip))
                    foreach (var en in z.Entries) sb.AppendLine("   " + en.Name + "  (‎" + (en.Length / 1024.0).ToString("0.0") + " KB)");
                sb.AppendLine("לא נאספו: סיסמאות, דמפים של זיכרון, LSASS, יומן אבטחה, שורות פקודה. טקסט שנראה כמו סיסמה או מפתח הוסתר.");
                DiagFiles.Text = sb.ToString().TrimEnd();
                DiagActions.Visibility = Visibility.Visible;
                DiagStatus.Text = "הבדיקה הסתיימה והחבילה נשמרה. שום דבר לא נשלח. בחר לאן לייצא.";
            }
            catch (Exception ex) { DiagStatus.Text = "עיבוד הבדיקה נכשל: " + ex.Message; }
        }

        void OnDiagClean(object sender, RoutedEventArgs e)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter", "diagnostics");
            if (!Directory.Exists(dir)) { DiagStatus.Text = "התיקייה ריקה או לא קיימת."; return; }
            var files = Directory.GetFiles(dir);
            long size = files.Sum(f => new FileInfo(f).Length);
            if (files.Length == 0) { DiagStatus.Text = "התיקייה כבר ריקה."; return; }
            string msg = "למחוק את כל ‎" + files.Length + " הקבצים בתיקיית חבילות הבדיקה?\n" + dir + "\n\n" + string.Join("\n", files.Take(8).Select(f => " - " + Path.GetFileName(f))) +
                         (files.Length > 8 ? "\n ... ועוד " + (files.Length - 8) : "") + "\n\nהמחיקה סופית. חבילות שכבר נשלחו לא מושפעות.";
            if (MessageBox.Show(this, msg, "ניקוי תיקיית חבילות", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            int ok = 0, fail = 0;
            foreach (var f in files) { try { File.Delete(f); ok++; } catch { fail++; } }
            foreach (var d in Directory.GetDirectories(dir)) { try { Directory.Delete(d, true); } catch { } }
            _diagZip = null; DiagActions.Visibility = Visibility.Collapsed; DiagFiles.Text = "";
            DiagStatus.Text = "נמחקו ‎" + ok + " קבצים" + (fail > 0 ? ", ‎" + fail + " לא נמחקו (בשימוש)." : ".");
        }

        bool ZipReady()
        {
            if (_diagZip != null && File.Exists(_diagZip)) return true;
            DiagStatus.Text = "קובץ החבילה כבר לא קיים (נמחק או הועבר). צור חבילה חדשה בלחיצה על \"בדוק\".";
            DiagActions.Visibility = Visibility.Collapsed;
            return false;
        }

        void OnDiagClaude(object sender, RoutedEventArgs e)
        {
            if (!ZipReady() || !ConfirmDiag("Claude (או AI אחר)")) return;
            try
            {
                var c = new StringCollection(); c.Add(_diagZip);
                Clipboard.SetFileDropList(c);
                bool opened = false;
                try
                {
                    using (var k = Registry.ClassesRoot.OpenSubKey("claude"))
                        if (k != null) { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("claude://") { UseShellExecute = true }); opened = true; }
                }
                catch { }
                if (!opened) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://claude.ai/new") { UseShellExecute = true });
                RevealZip();
                DiagStatus.Text = "הקובץ הועתק ללוח. בחלון ה-AI הדבק (Ctrl+V) כדי לצרף אותו. התיקייה נפתחה למקרה שצריך לגרור.";
            }
            catch (Exception ex) { DiagStatus.Text = "הייצוא נכשל: " + ex.Message; }
        }

        void OnDiagOutlook(object sender, RoutedEventArgs e)
        {
            if (!ZipReady() || !ConfirmDiag("Outlook")) return;
            try
            {
                var t = Type.GetTypeFromProgID("Outlook.Application");
                if (t == null) { DiagStatus.Text = "Outlook הקלאסי לא מותקן. השתמש ב-Gmail או ב'Outlook חדש / אחר'."; return; }
                dynamic app = Activator.CreateInstance(t);
                dynamic mail = app.CreateItem(0);
                mail.Subject = "PC Center diagnostic - " + Path.GetFileNameWithoutExtension(_diagZip);
                mail.Body = "Diagnostic bundle created by PC Center is attached.";
                mail.Attachments.Add(_diagZip);
                mail.Display();       // opens a draft only; the user sends it
                DiagStatus.Text = "נפתחה טיוטה ב-Outlook עם הקובץ מצורף. כתוב נמען ושלח בעצמך.";
            }
            catch (Exception ex) { DiagStatus.Text = "לא הצלחתי לפתוח את Outlook: " + ex.Message; }
        }

        void OnDiagGmail(object sender, RoutedEventArgs e)
        {
            if (!ZipReady() || !ConfirmDiag("Gmail")) return;
            string su = Uri.EscapeDataString("PC Center diagnostic");
            string body = Uri.EscapeDataString(BundleText(3000));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://mail.google.com/mail/?view=cm&fs=1&su=" + su + "&body=" + body) { UseShellExecute = true });
            try { Clipboard.SetText(BundleText(100000)); } catch { }
            RevealZip();
            DiagStatus.Text = "נפתחה כתיבת מייל ב-Gmail עם תקציר הבדיקה בגוף ההודעה (הטקסט המלא הועתק ללוח, אפשר להדביק). אין צורך לצרף קובץ. שלח בעצמך.";
        }

        // Report text as plain mail body: works without any attachment (attaching by drag fails in some browsers).
        string BundleText(int max)
        {
            var sb = new System.Text.StringBuilder();
            using (var z = ZipFile.OpenRead(_diagZip))
                foreach (var en in z.Entries)
                    using (var r = new StreamReader(en.Open())) { sb.AppendLine("== " + en.Name + " =="); sb.AppendLine(r.ReadToEnd()); }
            string s = sb.ToString();
            if (s.Length <= max) return s;
            int cut = s.LastIndexOf('\n', max);
            return s.Substring(0, cut > 0 ? cut : max) + "\n[truncated - full text is in the ZIP]";
        }

        void OnDiagMailto(object sender, RoutedEventArgs e)
        {
            if (!ZipReady() || !ConfirmDiag("תוכנת המייל")) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mailto:?subject=" + Uri.EscapeDataString("PC Center diagnostic") + "&body=" + Uri.EscapeDataString(BundleText(1800))) { UseShellExecute = true });
                try { Clipboard.SetText(BundleText(100000)); } catch { }
                RevealZip();
                DiagStatus.Text = "נפתחה כתיבת מייל עם תקציר הבדיקה בגוף ההודעה (הטקסט המלא בלוח). אין צורך לצרף קובץ. שלח בעצמך.";
            }
            catch (Exception ex) { DiagStatus.Text = "לא נמצאה תוכנת מייל: " + ex.Message; }
        }
    }
}
