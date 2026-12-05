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
            int on = items.Count(i => i.Enabled), off = items.Count - on;
            StartupCount.Text = on + (on == 1 ? " app starts" : " apps start") + " with Windows" + (off > 0 ? " (" + off + " disabled)" : "") + (bad > 0 ? " · " + bad + " with a missing file" : "");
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
                    if (r[0] != "OK") throw new Exception(r.Length > 1 ? r[1] : "Failed");
                }
                else StartupManager.SetEnabled(it, want);
                it.Enabled = want;
                StartupStatus.Text = (want ? "Enabled: " : "Disabled: ") + it.Name + " (takes effect at the next Windows startup).";
            }
            catch (Exception ex)
            {
                cb.IsChecked = !want;
                StartupStatus.Text = it.NeedsAdmin
                    ? "Changing a system item requires administrator rights. Elevate permissions in the 'Advanced' tab (startup management capability)."
                    : "Could not change: " + ex.Message;
            }
        }

        async void OnStartupDelete(object sender, RoutedEventArgs e)
        {
            var it = ((Button)sender).Tag as StartupItem;
            if (it == null) return;
            string msg = "Remove \"" + it.Name + "\" from Windows startup?\n\n" + it.Command +
                         "\n\nThe app itself will not be deleted, only its automatic startup. A backup is saved so it can be restored.";
            if (MessageBox.Show(this, msg, "Remove from startup", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                string backup;
                if (it.NeedsAdmin && !Elevation.IsAdmin())
                {
                    if (!Elevation.Has(Elevation.CapStartup)) throw new UnauthorizedAccessException();
                    var r = (await Elevation.Send(StartupCmd("delete", it, false))).Split('|');
                    if (r[0] != "OK") throw new Exception(r.Length > 1 ? r[1] : "Failed");
                    backup = r.Length > 1 ? r[1] : "";
                }
                else backup = StartupManager.Delete(it);
                RefreshStartup();
                StartupStatus.Text = "Removed: " + it.Name + ". Backup: " + backup;
            }
            catch (Exception ex)
            {
                StartupStatus.Text = it.NeedsAdmin
                    ? "Removing a system item requires administrator rights. Elevate permissions in the 'Advanced' tab."
                    : "Could not remove: " + ex.Message;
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
                else StartupStatus.Text = "File not found: " + p;
            }
            catch (Exception ex) { StartupStatus.Text = ex.Message; }
        }

        void OnStartupBrowse(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "Pick an app to start with Windows", Filter = "Programs (exe, bat, cmd, lnk)|*.exe;*.bat;*.cmd;*.lnk|All files|*.*" };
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
            if (MessageBox.Show(this, "Add to Windows startup (current user only)?\n\n" + path, "Add to startup", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                string n = StartupManager.Add(path);
                RefreshStartup();
                StartupStatus.Text = "Added: " + n + ". You can disable or remove it in the list.";
            }
            catch (Exception ex) { StartupStatus.Text = "Not added: " + ex.Message; }
        }
    }
}
