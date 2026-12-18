using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PCCenter
{
    /// <summary>
    /// Manual, temporary privilege extension. The normal app never runs elevated. One UAC prompt starts a
    /// restricted helper (this same exe with --helper) that only understands a few fixed commands over a
    /// named pipe, accepts only the parent app, and exits by itself at expiry or when the app closes.
    /// </summary>
    public static partial class Elevation
    {
        public const string CapStartup = "startup-hklm", CapRestore = "restore-point", CapWinTemp = "wintemp", CapSensors = "sensors", CapUpdates = "updates", CapRegistry = "registry-clean", CapNetwork = "network";
        public static readonly string[] AllCaps = { CapStartup, CapRestore, CapWinTemp, CapSensors, CapUpdates, CapRegistry, CapNetwork };

        public static bool Active, Super;
        public static DateTime Expires;
        public static HashSet<string> Caps = new HashSet<string>();

        static Process _proc;
        static NamedPipeClientStream _pipe;
        static StreamReader _r;
        static StreamWriter _w;
        static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

        public static bool Has(string cap) { return Active && Caps.Contains(cap); }

        public static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        // ---------------- client side (normal app) ----------------

        /// <summary>Returns null on success, otherwise a Hebrew error text.</summary>
        public static async Task<string> Start(IEnumerable<string> caps, int minutes, bool super)
        {
            if (Active) return "Elevated permissions are already active.";
            var list = caps.Where(c => AllCaps.Contains(c)).Distinct().ToList();
            if (list.Count == 0) return "No capability was selected.";
            string pipe = "PCCenter.h." + Guid.NewGuid().ToString("N");
            var exp = DateTime.UtcNow.AddMinutes(minutes);
            string sid = WindowsIdentity.GetCurrent().User.Value;
            var psi = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = "--helper " + pipe + " " + Process.GetCurrentProcess().Id + " " + sid + " " + exp.Ticks + " " + string.Join(",", list)
            };
            try { _proc = Process.Start(psi); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return "Cancelled: not approved in the UAC prompt."; }
            catch (Exception ex) { return "Could not start: " + ex.Message; }

            try
            {
                _pipe = new NamedPipeClientStream(".", pipe, PipeDirection.InOut);
                await Task.Run(() => _pipe.Connect(20000));
                // make sure we are talking to the helper we just started, not a process that squatted on the pipe name
                uint spid;
                if (_proc != null && (!GetNamedPipeServerProcessId(_pipe.SafePipeHandle.DangerousGetHandle(), out spid) || spid != (uint)_proc.Id))
                    throw new Exception("The pipe does not belong to the started helper");
                _r =new StreamReader(_pipe, Encoding.UTF8);
                _w = new StreamWriter(_pipe, new UTF8Encoding(false)) { AutoFlush = true };
                string resp = await Task.Run(() => { _w.WriteLine("PING"); return _r.ReadLine(); });
                if (resp != "OK") throw new Exception("Unexpected response");
            }
            catch (Exception ex) { Cleanup(); return "Connection to the elevated process failed: " + ex.Message; }

            Active = true; Super = super; Expires = exp.ToLocalTime(); Caps = new HashSet<string>(list);
            return null;
        }

        public static async Task<string> Send(string cmd)
        {
            if (!Active) return "ERR|Elevated permissions are not active.";
            await Gate.WaitAsync();
            try
            {
                return await Task.Run(() =>
                {
                    try { _w.WriteLine(cmd); return _r.ReadLine() ?? "ERR|The elevated process closed."; }
                    catch (Exception ex) { return "ERR|" + ex.Message; }
                });
            }
            finally { Gate.Release(); }
        }

        public static async Task Stop()
        {
            if (!Active) { Cleanup(); return; }
            try { await Send("QUIT"); } catch { }
            Cleanup();
        }

        static void Cleanup()
        {
            Active = false; Super = false; Caps = new HashSet<string>();
            try { _pipe?.Dispose(); } catch { }
            _pipe = null; _r = null; _w = null;
        }

        // ---------------- helper side (elevated) ----------------

        [DllImport("kernel32.dll")]
        static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientPid);
        [DllImport("kernel32.dll")]
        static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverPid);

        public static void RunHelper(string[] a)
        {
            try
            {
                if (a.Length < 6 || !IsAdmin()) return;
                string pipe = a[1];
                if (!Regex.IsMatch(pipe, "^PCCenter\\.h\\.[0-9a-f]{32}$")) return;
                int ppid = int.Parse(a[2]);
                var sid = new SecurityIdentifier(a[3]);
                var exp = new DateTime(long.Parse(a[4]), DateTimeKind.Utc);
                var caps = new HashSet<string>(a[5].Split(',').Where(c => AllCaps.Contains(c)));

                var sec = new PipeSecurity();
                // ReadWrite is what the client's GENERIC_READ|GENERIC_WRITE open needs; with maxInstances 1 it cannot add instances.
                // FirstPipeInstance makes creation fail if another process pre-created (squatted) the name.
                sec.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.ReadWrite, System.Security.AccessControl.AccessControlType.Allow));
                using (var server = NamedPipeServerStreamAcl.Create(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.FirstPipeInstance, 0, 0, sec))
                {
                    new Thread(() =>
                    {
                        while (true)
                        {
                            Thread.Sleep(1000);
                            bool gone;
                            try { gone = Process.GetProcessById(ppid).HasExited; } catch { gone = true; }
                            if (DateTime.UtcNow > exp || gone) Environment.Exit(0);
                        }
                    }) { IsBackground = true }.Start();

                    server.WaitForConnection();
                    uint cpid;
                    if (!GetNamedPipeClientProcessId(server.SafePipeHandle.DangerousGetHandle(), out cpid) || cpid != (uint)ppid) return;   // only the app that started us

                    using (var r = new StreamReader(server, Encoding.UTF8))
                    using (var w = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true })
                    {
                        string line;
                        while ((line = r.ReadLine()) != null)
                        {
                            if (line == "QUIT") { w.WriteLine("OK"); break; }
                            string resp;
                            try { resp = Handle(line, caps); } catch (Exception ex) { resp = "ERR|" + ex.Message; }
                            w.WriteLine(resp.Replace("\r", " ").Replace("\n", " "));
                        }
                    }
                }
            }
            catch { }
        }

        static string Handle(string line, HashSet<string> caps)
        {
            var p = line.Split('|');
            switch (p[0])
            {
                case "PING": return "OK";
                case "RESTORE": return caps.Contains(CapRestore) ? Restore() : "ERR|Capability not approved";
                case "SENSORS": return caps.Contains(CapSensors) ? Sensors() : "ERR|Capability not approved";
                case "RPLIST": return caps.Contains(CapRestore) ? RpList() : "ERR|Capability not approved";
                case "RPDELETE": return caps.Contains(CapRestore) && p.Length == 2 && Regex.IsMatch(p[1], "^[0-9]{1,9}$") ? RpDelete(p[1]) : "ERR|Capability not approved";
                case "RPRESTORE": return caps.Contains(CapRestore) && p.Length == 2 && Regex.IsMatch(p[1], "^[0-9]{1,9}$") ? RpRestore(p[1]) : "ERR|Capability not approved";
                case "WINTEMP": return caps.Contains(CapWinTemp) ? WinTemp() : "ERR|Capability not approved";
                case "STARTUP": return caps.Contains(CapStartup) && p.Length == 6 ? StartupOp(p) : "ERR|Capability not approved";
                case "NETSET": return caps.Contains(CapNetwork) && p.Length == 4 ? NetSet(p[1], p[2], p[3]) : "ERR|Capability not approved";
                case "NETREVERT": return caps.Contains(CapNetwork) ? NetRevert() : "ERR|Capability not approved";
                case "NETCONFIRM": return caps.Contains(CapNetwork) ? NetConfirm() : "ERR|Capability not approved";
                case "REGDEL": return caps.Contains(CapRegistry) && p.Length == 2 ? RegDel(p[1]) : "ERR|Capability not approved";
                case "WUINSTALL": return caps.Contains(CapUpdates) && p.Length == 2 ? WuInstall(p[1]) : "ERR|Capability not approved";
                case "WUUNINSTALL": return caps.Contains(CapUpdates) && p.Length == 2 ? WuUninstall(p[1]) : "ERR|Capability not approved";
                case "APPUPGRADE": return caps.Contains(CapUpdates) && p.Length == 2 ? AppUpgrade(p[1]) : "ERR|Capability not approved";
                case "MSIORPHAN": return caps.Contains(CapUpdates) && p.Length == 4 ? MsiOrphanDel(p[1], p[2], p[3]) : "ERR|Capability not approved";
                case "APPUNINSTALL": return caps.Contains(CapUpdates) && p.Length == 3 ? AppUninstall(p[1], p[2]) : "ERR|Capability not approved";
            }
            return "ERR|Unknown command";
        }

        /// <summary>Full System32 path: the elevated helper must never pick up a same-named exe from the app folder or the current directory.</summary>
        static string SysExe(string rel) { return Path.Combine(Environment.SystemDirectory, rel); }

        static LibreHardwareMonitor.Hardware.Computer _hw;

        // entries '~', fields '^': hardware^type^name^value
        static string Sensors()
        {
            if (_hw == null)
            {
                _hw = new LibreHardwareMonitor.Hardware.Computer { IsCpuEnabled = true, IsMotherboardEnabled = true, IsStorageEnabled = true, IsMemoryEnabled = true, IsControllerEnabled = true };
                _hw.Open();
            }
            var rows = new List<string>();
            foreach (var h in _hw.Hardware) CollectSensors(h, rows);
            return "OK|" + string.Join("~", rows);
        }

        static void CollectSensors(LibreHardwareMonitor.Hardware.IHardware h, List<string> rows)
        {
            h.Update();
            foreach (var s in h.Sensors)
            {
                if (!s.Value.HasValue) continue;
                string t = s.SensorType.ToString();
                if (t != "Temperature" && t != "Fan" && t != "Power") continue;
                rows.Add((h.Name + "^" + t + "^" + s.Name + "^" + s.Value.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)).Replace("|", " ").Replace("~", " "));
            }
            foreach (var sub in h.SubHardware) CollectSensors(sub, rows);
        }

        static string RunPs(string cmd, out string err)
        {
            var psi = new ProcessStartInfo
            {
                FileName = SysExe(@"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + cmd + "\"",
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            using (var pr = Process.Start(psi))
            {
                string o = pr.StandardOutput.ReadToEnd();
                err = pr.StandardError.ReadToEnd();
                pr.WaitForExit(180000);
                return o;
            }
        }

        // entries separated by '~', fields by '^': seq^date^description
        static string RpList()
        {
            string err;
            string o = RunPs("Get-ComputerRestorePoint | ForEach-Object { $_.SequenceNumber.ToString() + '^' + [Management.ManagementDateTimeConverter]::ToDateTime($_.CreationTime).ToString('yyyy-MM-dd HH:mm') + '^' + $_.Description }", out err);
            var rows = o.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(l => l.Replace("|", " ").Replace("~", " ")).Where(l => l.Split('^').Length >= 3);
            if (!rows.Any() && !string.IsNullOrWhiteSpace(err)) return "ERR|" + err.Trim().Split('\n')[0];
            return "OK|" + string.Join("~", rows);
        }

        [DllImport("srclient.dll")]
        static extern uint SRRemoveRestorePoint(uint rpNum);

        static string RpDelete(string seq)
        {
            string list = RpList();
            if (!list.StartsWith("OK|") || !list.Split('|')[1].Split('~').Any(r => r.StartsWith(seq + "^"))) return "ERR|Restore point not found";
            uint rc = SRRemoveRestorePoint(uint.Parse(seq));
            return rc == 0 ? "OK|Restore point deleted." : "ERR|Code " + rc;
        }

        static string RpRestore(string seq)
        {
            string err;
            string list = RpList();
            if (!list.Split('|')[1].Split('~').Any(r => r.StartsWith(seq + "^"))) return "ERR|Restore point not found";
            RunPs("Restore-Computer -RestorePoint " + seq + " -Confirm:$false", out err);
            return string.IsNullOrWhiteSpace(err) ? "OK|Restore started, the computer will restart." : "ERR|" + err.Trim().Split('\n')[0];
        }

        static string Restore()
        {
            var psi = new ProcessStartInfo
            {
                FileName = SysExe(@"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Checkpoint-Computer -Description 'PC Center' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop -WarningAction Stop\"",
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
            };
            using (var pr = Process.Start(psi))
            {
                string err = pr.StandardError.ReadToEnd();
                pr.WaitForExit(180000);
                if (pr.ExitCode == 0 && string.IsNullOrWhiteSpace(err)) return "OK|Restore point created.";
                string first = (err ?? "").Trim().Split('\n')[0];
                if (first.Contains("WarningPreference") || first.Contains("1440")) return "ERR|THROTTLE";
                if (first.IndexOf("disabled", StringComparison.OrdinalIgnoreCase) >= 0 || first.Contains("הושבת")) return "ERR|DISABLED";
                return "ERR|" + (string.IsNullOrWhiteSpace(first) ? "Failed" : first);
            }
        }

        static string WinTemp()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
            long freed = 0; int fail = 0;
            var cutoff = DateTime.Now.AddHours(-1);
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*", opts))
            {
                try { if (fi.LastWriteTime > cutoff) continue; long l = fi.Length; if (DeleteInside(fi.FullName, dir)) freed += l; else fail++; } catch { fail++; }
            }
            return "OK|" + freed + "|" + fail;
        }

        // Windows\Temp is writable by every local user, so a folder seen during enumeration can be swapped for a junction
        // before the delete (and the elevated delete would then follow it into System32). Delete through a handle instead:
        // open without following a final reparse point, check where the handle really points, then mark that handle for deletion.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle h, StringBuilder path, uint len, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, int cls, ref byte deleteFile, uint size);

        static bool DeleteInside(string path, string root)
        {
            const uint DELETE = 0x00010000, FILE_READ_ATTRIBUTES = 0x80, SHARE_ALL = 7, OPEN_EXISTING = 3, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
            using (var h = CreateFileW(@"\\?\" + path, DELETE | FILE_READ_ATTRIBUTES, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
            {
                if (h.IsInvalid) return false;
                var sb = new StringBuilder(1024);
                uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                if (n == 0 || n >= sb.Capacity) return false;
                string real = sb.ToString();
                if (real.StartsWith(@"\\?\", StringComparison.Ordinal)) real = real.Substring(4);
                if (!real.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return false;   // redirected outside Windows\Temp
                byte del = 1;
                return SetFileInformationByHandle(h, 4 /* FileDispositionInfo */, ref del, 1);
            }
        }

        static string StartupOp(string[] p)
        {
            // STARTUP|toggle/delete|enabled(0/1)|runKey|base64 name|isFolder(0/1)
            string name = Encoding.UTF8.GetString(Convert.FromBase64String(p[4]));
            bool folder = p[5] == "1";
            var it = StartupManager.List().FirstOrDefault(i => i.Hive == Microsoft.Win32.RegistryHive.LocalMachine && i.IsFolder == folder && i.Name == name && (folder || i.RunSubKey == p[3]));
            if (it == null) return "ERR|Item not found";
            if (p[1] == "toggle") { StartupManager.SetEnabled(it, p[2] == "1"); return "OK"; }
            if (p[1] == "delete") return "OK|" + StartupManager.Delete(it);
            return "ERR|Unknown command";
        }
    }
}
