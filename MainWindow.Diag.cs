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
            DiagStatus.Text = "Looking for apps that crashed in the last 14 days...";
            var list = await Task.Run(() => DiagTools.CrashedApps(14));
            CrashList.ItemsSource = list.Select(k => new CrashRow { Name = k.Key, CountText = k.Value + " crashes" }).ToList();
            DiagStatus.Text = list.Count == 0 ? "No app crashes found. You can pick an app manually with the file browser." : "Pick an app to check, or choose one manually.";
        }

        void OnDiagPick(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "Pick an app to check", Filter = "Programs (exe)|*.exe|All files|*.*" };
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
            DiagStatus.Text = "Collecting data on " + name + "...";
            try
            {
                string zip = await Task.Run(() => DiagTools.Build(name, path, 14));
                _diagZip = zip;
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("File to be created: " + Path.GetFileName(zip) + "  (" + (new FileInfo(zip).Length / 1024) + " KB)");
                sb.AppendLine("Package contents:");
                using (var z = ZipFile.OpenRead(zip))
                    foreach (var en in z.Entries) sb.AppendLine("   " + en.Name + "  (" + (en.Length / 1024.0).ToString("0.0") + " KB)");
                sb.AppendLine("Not collected: passwords, memory dumps, LSASS, security log, command lines. Text that looks like a password or key is masked.");
                DiagFiles.Text = sb.ToString().TrimEnd();
                DiagActions.Visibility = Visibility.Visible;
                DiagStatus.Text = "The package is ready. Nothing was sent. Choose where to export.";
            }
            catch (Exception ex) { DiagStatus.Text = "Creating the package failed: " + ex.Message; }
        }

        bool ConfirmDiag(string where)
        {
            string files;
            using (var z = ZipFile.OpenRead(_diagZip)) files = string.Join("\n", z.Entries.Select(x => " - " + x.Name));
            return MessageBox.Show(this, "Send this package to " + where + "?\n\n" + Path.GetFileName(_diagZip) + "\n" + files +
                "\n\nThe package is not sent automatically: it is only opened or copied, and you send it yourself.", "Export diagnostic package", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }

        void RevealZip()
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + _diagZip + "\"") { UseShellExecute = false }); DiagStatus.Text += "  (File selected in the folder: " + Path.GetFileName(_diagZip) + ")"; }
            catch (Exception ex) { DiagStatus.Text = "Could not open the folder: " + ex.Message; }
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
            _session.Cancelled += () => { _session = null; _recorder = null; DiagStatus.Text = "The test was cancelled, nothing was saved."; };
            DiagActions.Visibility = Visibility.Collapsed; DiagFiles.Text = "";
            DiagStatus.Text = "A manual test is running. Work as usual and when done click 'Finish' in the recording window.";
            _session.Show();
        }

        async void FinishSession(string notes)
        {
            var rec = _recorder; _session = null; _recorder = null;
            if (rec == null) return;
            Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate();
            DiagStatus.Text = "Processing the data and masking passwords...";
            try
            {
                string zip = await Task.Run(() => rec.End(notes));
                _diagZip = zip;
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("File created: " + Path.GetFileName(zip) + "  (" + (new FileInfo(zip).Length / 1024) + " KB)");
                sb.AppendLine("Package contents:");
                using (var z = ZipFile.OpenRead(zip))
                    foreach (var en in z.Entries) sb.AppendLine("   " + en.Name + "  (" + (en.Length / 1024.0).ToString("0.0") + " KB)");
                sb.AppendLine("Not collected: passwords, memory dumps, LSASS, security log, command lines. Text that looked like a password or key was masked.");
                DiagFiles.Text = sb.ToString().TrimEnd();
                DiagActions.Visibility = Visibility.Visible;
                DiagStatus.Text = "The test finished and the package was saved. Nothing was sent. Choose where to export.";
            }
            catch (Exception ex) { DiagStatus.Text = "Processing the test failed: " + ex.Message; }
        }

        void OnDiagClean(object sender, RoutedEventArgs e)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter", "diagnostics");
            if (!Directory.Exists(dir)) { DiagStatus.Text = "The folder is empty or does not exist."; return; }
            var files = Directory.GetFiles(dir);
            long size = files.Sum(f => new FileInfo(f).Length);
            if (files.Length == 0) { DiagStatus.Text = "The folder is already empty."; return; }
            string msg = "Delete all " + files.Length + " files in the diagnostic packages folder?\n" + dir + "\n\n" + string.Join("\n", files.Take(8).Select(f => " - " + Path.GetFileName(f))) +
                         (files.Length > 8 ? "\n ... and " + (files.Length - 8) : "") + "\n\nDeletion is permanent. Packages that were already sent are not affected.";
            if (MessageBox.Show(this, msg, "Clean packages folder", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            int ok = 0, fail = 0;
            foreach (var f in files) { try { File.Delete(f); ok++; } catch { fail++; } }
            foreach (var d in Directory.GetDirectories(dir)) { try { Directory.Delete(d, true); } catch { } }
            _diagZip = null; DiagActions.Visibility = Visibility.Collapsed; DiagFiles.Text = "";
            DiagStatus.Text = "Deleted " + ok + " files" + (fail > 0 ? ", " + fail + " not deleted (in use)." : ".");
        }

        bool ZipReady()
        {
            if (_diagZip != null && File.Exists(_diagZip)) return true;
            DiagStatus.Text = "The package file no longer exists (deleted or moved). Create a new package by clicking \"Check\".";
            DiagActions.Visibility = Visibility.Collapsed;
            return false;
        }

        void OnDiagClaude(object sender, RoutedEventArgs e)
        {
            if (!ZipReady() || !ConfirmDiag("Claude (or another AI)")) return;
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
                DiagStatus.Text = "The file was copied to the clipboard. In the AI window paste (Ctrl+V) to attach it. The folder was opened in case you need to drag it.";
            }
            catch (Exception ex) { DiagStatus.Text = "Export failed: " + ex.Message; }
        }

        void OnDiagOutlook(object sender, RoutedEventArgs e)
        {
            if (!ZipReady() || !ConfirmDiag("Outlook")) return;
            try
            {
                var t = Type.GetTypeFromProgID("Outlook.Application");
                if (t == null) { DiagStatus.Text = "Classic Outlook is not installed. Use Gmail or 'New Outlook / other'."; return; }
                dynamic app = Activator.CreateInstance(t);
                dynamic mail = app.CreateItem(0);
                mail.Subject = "PC Center diagnostic - " + Path.GetFileNameWithoutExtension(_diagZip);
                mail.Body = "Diagnostic bundle created by PC Center is attached.";
                mail.Attachments.Add(_diagZip);
                mail.Display();       // opens a draft only; the user sends it
                DiagStatus.Text = "A draft was opened in Outlook with the file attached. Enter a recipient and send it yourself.";
            }
            catch (Exception ex) { DiagStatus.Text = "Could not open Outlook: " + ex.Message; }
        }

        void OnDiagGmail(object sender, RoutedEventArgs e)
        {
            if (!ZipReady() || !ConfirmDiag("Gmail")) return;
            string su = Uri.EscapeDataString("PC Center diagnostic");
            string body = Uri.EscapeDataString(BundleText(3000));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://mail.google.com/mail/?view=cm&fs=1&su=" + su + "&body=" + body) { UseShellExecute = true });
            try { Clipboard.SetText(BundleText(100000)); } catch { }
            RevealZip();
            DiagStatus.Text = "A Gmail compose window was opened with the test summary in the body (the full text was copied to the clipboard, you can paste it). No need to attach a file. Send it yourself.";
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
            if (!ZipReady() || !ConfirmDiag("your email app")) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mailto:?subject=" + Uri.EscapeDataString("PC Center diagnostic") + "&body=" + Uri.EscapeDataString(BundleText(1800))) { UseShellExecute = true });
                try { Clipboard.SetText(BundleText(100000)); } catch { }
                RevealZip();
                DiagStatus.Text = "An email compose window was opened with the test summary in the body (the full text is on the clipboard). No need to attach a file. Send it yourself.";
            }
            catch (Exception ex) { DiagStatus.Text = "No email app found: " + ex.Message; }
        }
    }
}
