using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PCCenter
{
    /// <summary>A saved SSH / Telnet / Serial connection. No passwords are ever stored.</summary>
    public class SavedConn
    {
        public string Name { get; set; }
        public string Type { get; set; }   // ssh | telnet | serial
        public string Host { get; set; }   // address, or COM port for serial
        public string User { get; set; }
        public int Port { get; set; }
        public int Baud { get; set; }
    }

    public class ConnRow
    {
        public SavedConn Conn { get; set; }
        public string Name => Conn.Name;
        public string Cmd => ConnTools.Preview(Conn);
    }

    public static class ConnTools
    {
        // must not start with '-' or '.': the value is passed on the putty/ssh/telnet command line and could otherwise be read as an option
        static readonly Regex Safe = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._\-]{0,99}$");

        // ---------- what is installed ----------

        public static string Putty()
        {
            var cands = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PuTTY", "putty.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "PuTTY", "putty.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PuTTY", "putty.exe")
            };
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\putty.exe"))
                    if (k?.GetValue(null) is string p) cands.Add(p);
            }
            catch { }
            return cands.FirstOrDefault(File.Exists);
        }

        public static string Ssh()
        {
            string p = Path.Combine(Environment.SystemDirectory, @"OpenSSH\ssh.exe");
            return File.Exists(p) ? p : null;
        }

        public static string Telnet()
        {
            string p = Path.Combine(Environment.SystemDirectory, "telnet.exe");
            return File.Exists(p) ? p : null;
        }

        public static string[] SerialPorts()
        {
            var list = new List<string>();
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM"))
                    if (k != null)
                        foreach (var n in k.GetValueNames())
                            if (k.GetValue(n) is string port) list.Add(port);
            }
            catch { }
            return list.OrderBy(x => x.Length).ThenBy(x => x).ToArray();
        }

        public static bool SshOk => Ssh() != null || Putty() != null;
        public static bool TelnetOk => Telnet() != null || Putty() != null;
        public static bool SerialOk => Putty() != null;

        // ---------- command building ----------

        public static string Validate(SavedConn c)
        {
            if (c.Type == "serial")
            {
                if (!Regex.IsMatch(c.Host ?? "", @"^COM\d{1,3}$", RegexOptions.IgnoreCase)) return "Enter a valid port name, for example COM3";
                if (c.Baud < 300 || c.Baud > 4000000) return "Invalid baud rate";
                return null;
            }
            if (!Safe.IsMatch(c.Host ?? "")) return "Invalid address (letters, digits, dot and hyphen only)";
            if (!string.IsNullOrEmpty(c.User) && !Safe.IsMatch(c.User)) return "Invalid user name (letters, digits, dot and hyphen only)";
            if (c.Port < 1 || c.Port > 65535) return "Invalid port";
            return null;
        }

        public static string Preview(SavedConn c)
        {
            switch (c.Type)
            {
                case "ssh":
                    return "ssh " + (string.IsNullOrEmpty(c.User) ? "" : c.User + "@") + c.Host + (c.Port != 22 ? " -p " + c.Port : "");
                case "telnet":
                    return "telnet " + c.Host + (c.Port != 23 ? " " + c.Port : "");
                default:
                    return "putty -serial " + c.Host + " -sercfg " + c.Baud + ",8,n,1,N";
            }
        }

        /// <summary>Opens the connection in a separate window using what is installed. Returns an error text or null.</summary>
        public static string Launch(SavedConn c)
        {
            string err = Validate(c);
            if (err != null) return err;
            string putty = Putty();
            try
            {
                if (c.Type == "serial")
                {
                    if (putty == null) return "Serial requires PuTTY. Click 'Install PuTTY'.";
                    Process.Start(new ProcessStartInfo(putty, "-serial " + c.Host.ToUpperInvariant() + " -sercfg " + c.Baud + ",8,n,1,N") { UseShellExecute = false });
                }
                else if (c.Type == "ssh")
                {
                    string target = (string.IsNullOrEmpty(c.User) ? "" : c.User + "@") + c.Host;
                    if (putty != null)
                        Process.Start(new ProcessStartInfo(putty, "-ssh " + target + " -P " + c.Port) { UseShellExecute = false });
                    else if (Ssh() != null)
                        Process.Start(new ProcessStartInfo("cmd.exe", "/k ssh " + target + " -p " + c.Port) { UseShellExecute = true });
                    else return "SSH tool not found.";
                }
                else
                {
                    if (putty != null)
                        Process.Start(new ProcessStartInfo(putty, "-telnet " + c.Host + " -P " + c.Port) { UseShellExecute = false });
                    else if (Telnet() != null)
                        Process.Start(new ProcessStartInfo("cmd.exe", "/k telnet " + c.Host + " " + c.Port) { UseShellExecute = true });
                    else return "Telnet is not installed.";
                }
                return null;
            }
            catch (Exception ex) { return "Could not open the connection: " + ex.Message; }
        }
    }

    public static class ConnStore
    {
        static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter",
            App.Preview ? "connections-preview.json" : "connections.json");

        public static List<SavedConn> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<List<SavedConn>>(File.ReadAllText(FilePath)) ?? new List<SavedConn>();
            }
            catch { }
            return new List<SavedConn>();
        }

        public static void Save(IEnumerable<SavedConn> items)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonSerializer.Serialize(items.ToList(), new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}
