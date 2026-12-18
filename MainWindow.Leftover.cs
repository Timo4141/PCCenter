using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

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
                bool stale = rc != 0 && tail.Contains("1605");       // 1605 = Windows Installer: "this product is not installed"
                if (rc != 0 && !stale)
                {
                    string err = await EnsureCaps(new[] { Elevation.CapUpdates }, 20, false);
                    if (err != null) { UpdStatus.Text = "Could not remove the old version: " + err; btn.IsEnabled = true; btn.Content = "Uninstall old version"; return; }
                    var hr = (await Elevation.Send("APPUNINSTALL|" + it.Id + "|" + ver)).Split(new[] { '|' }, 4);
                    rc = 1; tail = hr.Length > 1 ? hr[1] : "";
                    if (hr[0] == "OK" && hr.Length > 2 && uint.TryParse(hr[1], out var c)) { rc = c; tail = hr.Length > 3 ? hr[3] : ""; }
                    stale = rc != 0 && tail.Contains("1605");
                }
                if (rc == 0) { NoteResult(UKey(it), true, ""); UpdStatus.Text = it.Title + ": old version " + ver + " removed."; await RunUpdateScan(); return; }
                if (stale && await RemoveStaleEntry(it, ver)) { NoteResult(UKey(it), true, ""); await RunUpdateScan(); return; }
                NoteResult(UKey(it), false, stale ? "Windows says this version is not installed, but its entry is still listed" : "the uninstall failed (code " + rc + ")");
                UpdStatus.Text = "Could not remove the old version of " + it.Title + " (code " + rc + "). " + (stale ? "Windows says this version is not installed, but its entry is still listed. " : "") + tail;
            }
            catch (Exception ex) { UpdStatus.Text = "Could not remove the old version: " + ex.Message; }
            btn.IsEnabled = true; btn.Content = "Uninstall old version";
        }

        /// <summary>Product codes of Uninstall entries (HKLM, both views) that match the name and version but that Windows Installer does not know as installed.</summary>
        static List<(string guid, int view)> FindStaleMsiEntries(string name, string ver)
        {
            var res = new List<(string, int)>();
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var bk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var pk = bk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (pk == null) continue;
                        foreach (var leaf in pk.GetSubKeyNames().Where(n => Regex.IsMatch(n, @"^\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}$")))
                            using (var s = pk.OpenSubKey(leaf))
                            {
                                string dn = s?.GetValue("DisplayName") as string ?? "", dv = s?.GetValue("DisplayVersion") as string ?? "", us = s?.GetValue("UninstallString") as string ?? "";
                                if (dn.Equals(name, StringComparison.OrdinalIgnoreCase) && dv.StartsWith(ver, StringComparison.OrdinalIgnoreCase) && us.TrimStart().StartsWith("MsiExec", StringComparison.OrdinalIgnoreCase)
                                    && Elevation.MsiState(leaf) == -1)
                                    res.Add((leaf, view == RegistryView.Registry64 ? 64 : 32));
                            }
                    }
                }
                catch { }
            }
            return res;
        }

        /// <summary>The old version is only a stale registry entry (an earlier install or upgrade left it behind, Windows Installer no longer has the product).
        /// Offers to remove that entry, after saving a .reg backup of it. Returns true when it was removed.</summary>
        async Task<bool> RemoveStaleEntry(UpdItem it, string ver)
        {
            if (it.Title.Contains("|") || ver.Contains("|")) return false;
            var found = FindStaleMsiEntries(it.Title, ver);
            if (found.Count == 0) return false;
            string msg = "Windows says " + it.Title + " " + ver + " is not actually installed. Only a stale entry is left in the list of installed programs, so it cannot be uninstalled normally.\n\n" +
                         "Remove the stale entry (" + found.Count + ")? The newer version " + it.Available + " is not touched, and the entry is saved to a .reg backup first (Cleanup tab, 'Restore from backup...').\nOne UAC prompt may appear.";
            if (MessageBox.Show(this, msg, "Remove stale entry", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return false;

            string dir = Path.Combine(RegBackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-stale");
            Directory.CreateDirectory(dir);
            int n = 0;
            foreach (var (guid, view) in found)
            {
                n++;
                string key = @"HKLM\SOFTWARE\" + (view == 32 ? @"WOW6432Node\" : "") + @"Microsoft\Windows\CurrentVersion\Uninstall\" + guid;
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                psi.ArgumentList.Add("export"); psi.ArgumentList.Add(key); psi.ArgumentList.Add(Path.Combine(dir, n.ToString("000") + ".reg")); psi.ArgumentList.Add("/y");
                psi.ArgumentList.Add(view == 32 ? "/reg:32" : "/reg:64");
                bool ok = await Task.Run(() => { using (var p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(30000); return p.ExitCode == 0; } });
                if (!ok) { UpdStatus.Text = "Backup failed, nothing was removed."; return false; }
            }

            string err = await EnsureCaps(new[] { Elevation.CapUpdates }, 20, false);
            if (err != null) { UpdStatus.Text = "Could not remove the stale entry: " + err; return false; }
            int removed = 0;
            foreach (var (guid, view) in found.GroupBy(f => f.guid).Select(g => g.First()))
            {
                var r = (await Elevation.Send("MSIORPHAN|" + guid + "|" + it.Title + "|" + ver)).Split('|');
                if (r[0] == "OK") removed++;
            }
            UpdStatus.Text = removed > 0 ? it.Title + ": the stale entry for version " + ver + " was removed. Backup: " + dir : "The stale entry could not be removed (Windows may have changed it). Backup: " + dir;
            return removed > 0;
        }
    }
}
