using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace PCCenter
{
    public class StartupItem
    {
        public string Name { get; set; }
        public string Command { get; set; }
        public string Source { get; set; }
        public string Target { get; set; }
        public bool Enabled { get; set; }
        public bool Missing { get; set; }
        // internals
        public bool IsFolder;
        public RegistryHive Hive;
        public string RunSubKey;      // registry Run key path (reg items)
        public string Approved;       // StartupApproved sub key name: Run / Run32 / StartupFolder
        public string ApprovedName;   // value name in the approved key
        public string FilePath;       // folder items

        public bool NeedsAdmin { get { return Hive == RegistryHive.LocalMachine; } }
        public Visibility MissingVis { get { return Missing ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility AdminVis { get { return NeedsAdmin ? Visibility.Visible : Visibility.Collapsed; } }
    }

    public static class StartupManager
    {
        const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Run32Path = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        public static string BackupDir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter", "backups");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static List<StartupItem> List()
        {
            var list = new List<StartupItem>();
            FromRun(list, RegistryHive.CurrentUser, RunPath, "Run", "User (Run)");
            FromRun(list, RegistryHive.LocalMachine, RunPath, "Run", "System (Run) - admin");
            FromRun(list, RegistryHive.LocalMachine, Run32Path, "Run32", "System 32-bit - admin");
            FromFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), RegistryHive.CurrentUser, "Startup folder (user)");
            FromFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), RegistryHive.LocalMachine, "Startup folder (all users) - admin");
            return list.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static void FromRun(List<StartupItem> list, RegistryHive hive, string sub, string approved, string label)
        {
            try
            {
                using (var bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (var k = bk.OpenSubKey(sub))
                {
                    if (k == null) return;
                    foreach (var n in k.GetValueNames())
                    {
                        if (string.IsNullOrEmpty(n)) continue;
                        var raw = k.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        if (raw == null) continue;
                        string target = ExtractExe(raw);
                        list.Add(new StartupItem
                        {
                            Name = n, Command = raw, Source = label, Target = target,
                            Enabled = IsApproved(bk, approved, n), Missing = IsMissing(target),
                            Hive = hive, RunSubKey = sub, Approved = approved, ApprovedName = n
                        });
                    }
                }
            }
            catch { }
        }

        static void FromFolder(List<StartupItem> list, string dir, RegistryHive hive, string label)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir))
                {
                    string fn = Path.GetFileName(f);
                    if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = f;
                    if (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) target = ResolveLnk(f) ?? f;
                    using (var bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                        list.Add(new StartupItem
                        {
                            Name = Path.GetFileNameWithoutExtension(f), Command = target, Source = label, Target = target,
                            Enabled = IsApproved(bk, "StartupFolder", fn), Missing = IsMissing(target),
                            IsFolder = true, Hive = hive, Approved = "StartupFolder", ApprovedName = fn, FilePath = f
                        });
                }
            }
            catch { }
        }

        static string ResolveLnk(string path)
        {
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                dynamic sh = Activator.CreateInstance(t);
                string tp = sh.CreateShortcut(path).TargetPath;
                return string.IsNullOrEmpty(tp) ? null : tp;
            }
            catch { return null; }
        }

        static bool IsApproved(RegistryKey bk, string approved, string name)
        {
            try
            {
                using (var a = bk.OpenSubKey(ApprovedPath + approved))
                {
                    var b = a?.GetValue(name) as byte[];
                    if (b == null || b.Length < 1) return true;
                    return (b[0] & 1) == 0;
                }
            }
            catch { return true; }
        }

        public static string ExtractExe(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return "";
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            if (cmd.StartsWith("\""))
            {
                int e = cmd.IndexOf('"', 1);
                return e > 1 ? cmd.Substring(1, e - 1) : cmd.Trim('"');
            }
            if (File.Exists(cmd)) return cmd;
            int i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (i >= 0) return cmd.Substring(0, i + 4);
            int sp = cmd.IndexOf(' ');
            return sp > 0 ? cmd.Substring(0, sp) : cmd;
        }

        public static bool IsMissing(string target)
        {
            try
            {
                if (string.IsNullOrEmpty(target) || !Path.IsPathRooted(target)) return false;   // e.g. rundll32 - resolved by PATH
                return !File.Exists(target) && !Directory.Exists(target);
            }
            catch { return false; }
        }

        // Throws UnauthorizedAccessException / SecurityException when admin rights are missing (HKLM).
        public static void SetEnabled(StartupItem it, bool enabled)
        {
            using (var bk = RegistryKey.OpenBaseKey(it.Hive, RegistryView.Registry64))
            using (var a = bk.CreateSubKey(ApprovedPath + it.Approved, true))
            {
                var b = new byte[12];
                if (enabled) b[0] = 2;
                else { b[0] = 3; BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(b, 4); }
                a.SetValue(it.ApprovedName, b, RegistryValueKind.Binary);
            }
        }

        // Backs the entry up (.reg file or copy of the file) and removes it. Returns the backup path.
        public static string Delete(StartupItem it)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string backup;
            if (it.IsFolder)
            {
                string dir = Path.Combine(BackupDir, "startup-" + stamp);
                Directory.CreateDirectory(dir);
                backup = Path.Combine(dir, Path.GetFileName(it.FilePath));
                File.Copy(it.FilePath, backup, true);
                File.Delete(it.FilePath);
            }
            else
            {
                backup = Path.Combine(BackupDir, "startup-" + stamp + ".reg");
                File.WriteAllText(backup, BuildReg(it), new UnicodeEncoding(false, true));   // reg.exe only imports UTF-16 LE (with BOM)
                using (var bk = RegistryKey.OpenBaseKey(it.Hive, RegistryView.Registry64))
                using (var k = bk.OpenSubKey(it.RunSubKey, true))
                    k.DeleteValue(it.Name, true);
            }
            try
            {
                using (var bk = RegistryKey.OpenBaseKey(it.Hive, RegistryView.Registry64))
                using (var a = bk.OpenSubKey(ApprovedPath + it.Approved, true))
                    a?.DeleteValue(it.ApprovedName, false);
            }
            catch { }
            return backup;
        }

        static string BuildReg(StartupItem it)
        {
            string root = it.Hive == RegistryHive.CurrentUser ? "HKEY_CURRENT_USER" : "HKEY_LOCAL_MACHINE";
            RegistryValueKind kind = RegistryValueKind.String;
            using (var bk = RegistryKey.OpenBaseKey(it.Hive, RegistryView.Registry64))
            using (var k = bk.OpenSubKey(it.RunSubKey))
                kind = k.GetValueKind(it.Name);
            var sb = new StringBuilder();
            sb.AppendLine("Windows Registry Editor Version 5.00").AppendLine();
            sb.AppendLine("[" + root + "\\" + it.RunSubKey + "]");
            string name = it.Name.Replace("\\", "\\\\").Replace("\"", "\\\"");
            if (kind == RegistryValueKind.ExpandString)
            {
                var bytes = Encoding.Unicode.GetBytes(it.Command + "\0");
                sb.AppendLine("\"" + name + "\"=hex(2):" + string.Join(",", bytes.Select(x => x.ToString("x2"))));
            }
            else
                sb.AppendLine("\"" + name + "\"=\"" + it.Command.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");
            return sb.ToString();
        }

        // Adds a program for the current user only (HKCU Run, or the user's Startup folder for shortcuts).
        public static string Add(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (!File.Exists(path)) throw new FileNotFoundException("File not found");
            if (ext == ".lnk")
            {
                string dest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Path.GetFileName(path));
                File.Copy(path, dest, true);
                return Path.GetFileNameWithoutExtension(path);
            }
            if (ext != ".exe" && ext != ".bat" && ext != ".cmd") throw new InvalidOperationException("Only exe, bat, cmd or shortcut (lnk) files can be added.");
            using (var bk = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
            using (var k = bk.CreateSubKey(RunPath, true))
            {
                string name = Path.GetFileNameWithoutExtension(path), n = name;
                int i = 2;
                while (k.GetValue(n) != null) n = name + " (" + (i++) + ")";
                k.SetValue(n, "\"" + path + "\"");
                try { using (var a = bk.OpenSubKey(ApprovedPath + "Run", true)) a?.DeleteValue(n, false); } catch { }
                return n;
            }
        }
    }
}
