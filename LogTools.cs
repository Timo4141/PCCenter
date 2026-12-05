using System;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace PCCenter
{
    public static class LogTools
    {
        static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static string PcWatchLogs => Path.Combine(Local, "PCWatch", "logs");
        public static string ModeLog => Path.Combine(Local, "PCModes", "mode.log");
        public static string ExportDir => Path.Combine(Local, "PCCenter", "exports");

        public static void OpenFolder(string dir)
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }

        public static void OpenFile(string path)
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo("notepad.exe", "\"" + path + "\"") { UseShellExecute = true });
        }

        /// <summary>Zips PCWatch logs, the mode log and the last 14 days of crash / unexpected-reboot events.</summary>
        public static string ExportBundle()
        {
            Directory.CreateDirectory(ExportDir);
            string zipPath = Path.Combine(ExportDir, "logs-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                if (Directory.Exists(PcWatchLogs))
                    foreach (var f in Directory.GetFiles(PcWatchLogs))
                        AddShared(zip, f, "PCWatch/" + Path.GetFileName(f));
                if (File.Exists(ModeLog)) AddShared(zip, ModeLog, "mode.log");

                AddText(zip, "crash-events.txt",
                    Events("Application", "*[System[(EventID=1000 or EventID=1001 or EventID=1002) and TimeCreated[timediff(@SystemTime) <= 1209600000]]]", 60));
                AddText(zip, "unexpected-reboots.txt",
                    Events("System", "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41) and TimeCreated[timediff(@SystemTime) <= 1209600000]]]", 30));
                AddText(zip, "system-info.txt",
                    "Computer: " + Environment.MachineName + "\r\nOS: " + Environment.OSVersion + "\r\nExported: " + DateTime.Now + "\r\n");
            }
            return zipPath;
        }

        static void AddShared(ZipArchive zip, string path, string entryName)
        {
            try
            {
                var e = zip.CreateEntry(entryName);
                using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var dst = e.Open()) src.CopyTo(dst);
            }
            catch { }
        }

        static void AddText(ZipArchive zip, string name, string text)
        {
            var e = zip.CreateEntry(name);
            using (var w = new StreamWriter(e.Open(), new UTF8Encoding(true))) w.Write(text);
        }

        static string Events(string log, string xpath, int max)
        {
            var sb = new StringBuilder();
            try
            {
                using (var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true }))
                {
                    EventRecord r; int n = 0;
                    while (n < max && (r = reader.ReadEvent()) != null)
                    {
                        using (r)
                        {
                            string msg;
                            try { msg = DiagTools.Redact(r.FormatDescription() ?? ""); } catch { msg = ""; }
                            if (msg.Length > 900) msg = msg.Substring(0, 900) + "...";
                            sb.AppendLine("[" + r.TimeCreated + "] " + r.ProviderName + " (ID " + r.Id + ")");
                            sb.AppendLine(msg.Trim());
                            sb.AppendLine(new string('-', 60));
                            n++;
                        }
                    }
                    if (n == 0) sb.AppendLine("No events in the last 14 days.");
                }
            }
            catch (Exception ex) { sb.AppendLine("Could not read " + log + " log: " + ex.Message); }
            return sb.ToString();
        }
    }
}
