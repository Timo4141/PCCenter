using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PCCenter
{
    /// <summary>Removes an old copy of an app that an update left behind next to the newer version.</summary>
    public partial class MainWindow
    {
        async Task RemoveLeftover(UpdItem it, Button btn)
        {
            if (MessageBox.Show(this, "Uninstall the old version of " + it.Title + "?\n\nOld version: " + it.Current + "\nNewer version that stays installed: " + it.Available +
                    "\n\nOnly the old copy is removed. If Windows asks for permission, one UAC prompt may appear.",
                    "Remove old version", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            btn.IsEnabled = false; btn.Content = "Removing...";
            string ver = it.Current.Trim();
            try
            {
                // first as the normal user (no prompt); if that is not enough, through the elevated helper
                var (rc, tail) = await Task.Run(() => UpdateScan.UninstallApp(it.Id, ver));
                if (rc != 0)
                {
                    string err = await EnsureCaps(new[] { Elevation.CapUpdates }, 20, false);
                    if (err != null) { UpdStatus.Text = "Could not remove the old version: " + err; btn.IsEnabled = true; btn.Content = "Uninstall old version"; return; }
                    var hr = (await Elevation.Send("APPUNINSTALL|" + it.Id + "|" + ver)).Split(new[] { '|' }, 4);
                    rc = 1; tail = hr.Length > 1 ? hr[1] : "";
                    if (hr[0] == "OK" && hr.Length > 2 && uint.TryParse(hr[1], out var c)) { rc = c; tail = hr.Length > 3 ? hr[3] : ""; }
                }
                if (rc == 0) { UpdStatus.Text = it.Title + ": old version " + ver + " removed."; await RunUpdateScan(); return; }
                UpdStatus.Text = "Could not remove the old version of " + it.Title + " (code " + rc + "). " + tail;
            }
            catch (Exception ex) { UpdStatus.Text = "Could not remove the old version: " + ex.Message; }
            btn.IsEnabled = true; btn.Content = "Uninstall old version";
        }
    }
}
