using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PCCenter
{
    /// <summary>Helper-side (elevated) update commands. Inputs are strictly validated: GUIDs, KB numbers and winget ids only.</summary>
    public static partial class Elevation
    {
        static string Clean(string s) { return (s ?? "").Replace("|", " ").Replace("~", " ").Replace("^", " ").Replace("\r", " ").Replace("\n", " "); }

        // ---------- network: IP change with automatic revert ----------
        static NetCfg _netOld;
        static System.Threading.Timer _netTimer;
        static readonly object NetLock = new object();

        static string Netsh(string args)
        {
            var psi = new ProcessStartInfo(SysExe("netsh.exe"), args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } return "netsh did not respond"; }
                return p.ExitCode == 0 ? null : (string.IsNullOrWhiteSpace(o) ? "netsh failed (code " + p.ExitCode + ")" : o.Trim().Split('\n')[0].Trim());
            }
        }

        static string ApplyNet(NetCfg c)
        {
            string n = "name=\"" + c.Name + "\"";
            string e;
            if (c.Dhcp)
            {
                e = Netsh("interface ip set address " + n + " dhcp"); if (e != null) return e;
                return Netsh("interface ip set dnsservers " + n + " dhcp");
            }
            e = Netsh("interface ip set address " + n + " static " + c.Ip + " " + c.Mask + (c.Gateway != "" ? " " + c.Gateway : "")); if (e != null) return e;
            e = Netsh("interface ip set dnsservers " + n + " source=static address=" + (c.Dns1 == "" ? "none" : c.Dns1) + " register=primary validate=no"); if (e != null) return e;
            if (c.Dns2 != "") e = Netsh("interface ip add dnsservers " + n + " address=" + c.Dns2 + " index=2 validate=no");
            return e;
        }

        /// <summary>NETSET|base64(new)|base64(old)|seconds. Applies the change and reverts by itself unless NETCONFIRM arrives in time.</summary>
        static string NetSet(string newB64, string oldB64, string secs)
        {
            var nw = NetAdvanced.FromB64(newB64); var old = NetAdvanced.FromB64(oldB64);
            int s; if (!int.TryParse(secs, out s)) s = 60; s = Math.Max(15, Math.Min(300, s));
            string err = NetAdvanced.Validate(nw); if (err != null) return "ERR|" + err;
            if (!System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(n => n.Name == nw.Name)) return "ERR|Adapter not found";
            old.Name = nw.Name;
            if (NetAdvanced.Validate(old) != null) old = new NetCfg { Name = nw.Name, Dhcp = true };       // cannot describe the old state exactly: fall back to DHCP
            lock (NetLock) { if (_netOld != null) return "ERR|A change is already waiting for confirmation"; }
            string e = ApplyNet(nw);
            if (e != null) { ApplyNet(old); return "ERR|" + e; }
            lock (NetLock)
            {
                _netOld = old;
                _netTimer = new System.Threading.Timer(_ => NetRevert(), null, (s + 5) * 1000, System.Threading.Timeout.Infinite);
            }
            return "OK";
        }

        static string NetRevert()
        {
            NetCfg o;
            lock (NetLock) { o = _netOld; _netOld = null; _netTimer?.Dispose(); _netTimer = null; }
            if (o == null) return "OK|none";
            string e = ApplyNet(o);
            return e == null ? "OK|reverted" : "ERR|" + e;
        }

        static string NetConfirm()
        {
            lock (NetLock) { _netOld = null; _netTimer?.Dispose(); _netTimer = null; }
            return "OK";
        }

        /// <summary>REGDEL|base64("view|path" lines). Only orphaned Uninstall / App Paths subkeys under HKLM, re-verified here. Reply: OK|deleted|skipped.</summary>
        static string RegDel(string b64)
        {
            const string U = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", A = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
            int ok = 0, skip = 0;
            foreach (var ln in Encoding.UTF8.GetString(Convert.FromBase64String(b64)).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var f = ln.Split(new[] { '|' }, 2);
                if (f.Length != 2 || (f[0] != "64" && f[0] != "32")) { skip++; continue; }
                string path = f[1], parent = null;
                if (path.StartsWith(U + "\\", StringComparison.OrdinalIgnoreCase)) parent = U;
                else if (path.StartsWith(A + "\\", StringComparison.OrdinalIgnoreCase)) parent = A;
                if (parent == null) { skip++; continue; }
                string leaf = path.Substring(parent.Length + 1);
                if (leaf.Length == 0 || leaf.Contains("\\") || leaf.Contains("..")) { skip++; continue; }
                try
                {
                    using (var bk = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, f[0] == "64" ? Microsoft.Win32.RegistryView.Registry64 : Microsoft.Win32.RegistryView.Registry32))
                    using (var pk = bk.OpenSubKey(parent, true))
                    {
                        if (pk == null) { skip++; continue; }
                        bool orphan;
                        using (var s = pk.OpenSubKey(leaf))
                        {
                            if (s == null) { skip++; continue; }
                            string v = parent == U ? s.GetValue("UninstallString") as string : s.GetValue("") as string;
                            orphan = !string.IsNullOrEmpty(v) && MainWindow.SurelyMissing(v, StartupManager.ExtractExe(v));
                        }
                        if (!orphan) { skip++; continue; }
                        pk.DeleteSubKeyTree(leaf, false); ok++;
                    }
                }
                catch { skip++; }
            }
            return "OK|" + ok + "|" + skip;
        }

        /// <summary>WUINSTALL|base64(comma-separated update GUIDs). Reply: OK|reboot(0/1)|uid^resultCode^hresult^title~...</summary>
        static string WuInstall(string b64)
        {
            var ids = Encoding.UTF8.GetString(Convert.FromBase64String(b64)).Split(',')
                .Where(x => Regex.IsMatch(x, "^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$")).Select(x => x.ToLowerInvariant()).ToHashSet();
            if (ids.Count == 0) return "ERR|No valid updates selected";
            var t = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (t == null) return "ERR|Windows Update is not available";
            dynamic session = Activator.CreateInstance(t);
            dynamic searcher = session.CreateUpdateSearcher();
            dynamic res = searcher.Search("IsInstalled=0 and IsHidden=0");
            dynamic coll = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl"));
            var uids = new List<string>(); var titles = new List<string>();
            foreach (dynamic u in res.Updates)
            {
                string uid = ((string)u.Identity.UpdateID).ToLowerInvariant();
                if (!ids.Contains(uid)) continue;
                try { if (!(bool)u.EulaAccepted) u.AcceptEula(); } catch { }
                coll.Add(u); uids.Add(uid); titles.Add((string)u.Title);
            }
            if (uids.Count == 0) return "ERR|The updates were not found anymore (they may already be installed)";
            dynamic dl = session.CreateUpdateDownloader(); dl.Updates = coll;
            dynamic dres = dl.Download();
            if ((int)dres.ResultCode == 4 || (int)dres.ResultCode == 5) return "ERR|Download failed (code " + (int)dres.ResultCode + ")";
            dynamic inst = session.CreateUpdateInstaller(); inst.Updates = coll; inst.AllowSourcePrompts = false;
            dynamic ires = inst.Install();
            var rows = new List<string>();
            for (int i = 0; i < uids.Count; i++)
            {
                dynamic ur = ires.GetUpdateResult(i);
                rows.Add(uids[i] + "^" + (int)ur.ResultCode + "^" + (int)ur.HResult + "^" + Clean(titles[i]));
            }
            return "OK|" + ((bool)ires.RebootRequired ? 1 : 0) + "|" + string.Join("~", rows);
        }

        /// <summary>WUUNINSTALL|kb number. Reply: OK|reboot(0/1) or ERR|text.</summary>
        static string WuUninstall(string kb)
        {
            if (!Regex.IsMatch(kb, "^[0-9]{6,8}$")) return "ERR|Invalid KB number";
            var psi = new ProcessStartInfo(SysExe("wusa.exe"), "/uninstall /kb:" + kb + " /quiet /norestart") { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                if (!p.WaitForExit(900000)) { try { p.Kill(); } catch { } return "ERR|Uninstall did not finish in time"; }
                uint rc = (uint)p.ExitCode;
                if (rc == 0) return "OK|0";
                if (rc == 3010) return "OK|1";
                if (rc == 2359303) return "ERR|The update is no longer installed";
                if (rc == 2359302) return "ERR|The update is already installed or not applicable";
                if (rc == 5 || rc == 1) return "ERR|Windows does not allow removing this update (cumulative or system update). You can restore from a restore point.";
                return "ERR|Uninstall failed (code " + rc + "). You can restore from a restore point.";
            }
        }


        [System.Runtime.InteropServices.DllImport("msi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int MsiQueryProductState(string product);

        /// <summary>Windows Installer state of a product code: -1 unknown (not installed), 5 installed, other values = broken/advertised.</summary>
        public static int MsiState(string guid) { try { return MsiQueryProductState(guid); } catch { return 5; } }
        /// <summary>True when Windows Installer does not have the product installed: unknown (-1) or absent (2).</summary>
        public static bool MsiAbsent(string guid) { int s = MsiState(guid); return s == -1 || s == 2; }

        /// <summary>MSIORPHAN|guid|name|version. Removes ONE HKLM Uninstall key (64 or 32 bit view) that is a stale leftover: the key name is a product GUID,
        /// the name and version match, the uninstaller is msiexec, and Windows Installer says the product is not installed. Reply: OK|removed or ERR|reason.</summary>
        static string MsiOrphanDel(string guid, string name, string ver)
        {
            if (!Regex.IsMatch(guid, @"^\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}$")) return "ERR|Invalid product code";
            if (name.Length == 0 || ver.Length == 0) return "ERR|Missing name or version";
            if (!MsiAbsent(guid)) return "ERR|Windows Installer reports this product as installed";
            int removed = 0;
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
            {
                try
                {
                    using (var bk = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, view))
                    using (var pk = bk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", true))
                    {
                        if (pk == null) continue;
                        using (var s = pk.OpenSubKey(guid))
                        {
                            if (s == null) continue;
                            string dn = s.GetValue("DisplayName") as string ?? "", dv = s.GetValue("DisplayVersion") as string ?? "", us = s.GetValue("UninstallString") as string ?? "";
                            if (!dn.Equals(name, StringComparison.OrdinalIgnoreCase) || !dv.StartsWith(ver, StringComparison.OrdinalIgnoreCase) || !us.TrimStart().StartsWith("MsiExec", StringComparison.OrdinalIgnoreCase)) continue;
                        }
                        pk.DeleteSubKeyTree(guid, false); removed++;
                    }
                }
                catch { }
            }
            return removed > 0 ? "OK|" + removed : "ERR|No matching stale entry found";
        }

        /// <summary>APPUNINSTALL|winget id|version. Reply: OK|exitCode|tail.</summary>
        static string AppUninstall(string id, string ver)
        {
            var r = UpdateScan.UninstallApp(id, ver);
            return "OK|" + r.code + "|" + Clean(r.tail);
        }
        /// <summary>APPUPGRADE|winget id. Reply: OK|exitCode|tail.</summary>
        static string AppUpgrade(string id)
        {
            if (!Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9._+-]{0,127}$")) return "ERR|Invalid app ID";
            var psi = new ProcessStartInfo("winget", "upgrade --id " + id + " --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
            using (var p = Process.Start(psi))
            {
                var o = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(1800000)) { try { p.Kill(); } catch { } return "ERR|Installation did not finish in time"; }
                string txt = o.Result.Replace("\r", "\n");
                var last = txt.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 3 && !l.All(ch => "-\\|/ █▒".Contains(ch))).LastOrDefault() ?? "";
                return "OK|" + (uint)p.ExitCode + "|" + Clean(last.Length > 160 ? last.Substring(0, 160) : last);
            }
        }
    }
}
