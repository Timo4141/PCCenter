using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace PCCenter
{
    /// <summary>
    /// Command-line inventory/health report for management tools (Intune scripts, JumpCloud commands, GPO startup scripts):
    ///   PCCenter.exe --report            prints JSON to the console
    ///   PCCenter.exe --report out.json   also writes it to a file
    /// No window, no tray, no secrets (no tokens, no passwords, no command lines).
    /// </summary>
    public static class Report
    {
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

        public static int Run(string[] args)
        {
            AttachConsole(-1);
            string path = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : null;
            string json = JsonSerializer.Serialize(Build(), new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
            Console.WriteLine(json);
            if (path != null) { try { File.WriteAllText(path, json, new UTF8Encoding(false)); } catch (Exception ex) { Console.Error.WriteLine("could not write file: " + ex.Message); return 2; } }
            return 0;
        }

        public static object Build()
        {
            double free = 0, total = 0;
            try { var d = new DriveInfo("C"); free = d.AvailableFreeSpace / 1073741824.0; total = d.TotalSize / 1073741824.0; } catch { }
            int startup = 0, startupOff = 0;
            try { var l = StartupManager.List(); startup = l.Count(x => x.Enabled); startupOff = l.Count(x => !x.Enabled); } catch { }
            string events = "";
            try { events = DiagTools.Redact(EventSummary.Build(7, true)); } catch { }
            return new
            {
                schema = 1,
                app = "PC Center",
                version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3),
                time_utc = DateTime.UtcNow.ToString("s") + "Z",
                computer = Environment.MachineName,
                os = RuntimeInformation.OSDescription,
                uptime_hours = Math.Round(Environment.TickCount64 / 3600000.0, 1),
                c_drive_free_gb = Math.Round(free), c_drive_total_gb = Math.Round(total),
                startup_items_enabled = startup, startup_items_disabled = startupOff,
                policy_active = Policy.Any,
                policy = new { Policy.DisableApi, Policy.ApiReadOnly, Policy.DisableWidget, Policy.DisableUpdateCheck, Policy.DisableOutbound, Policy.DisableElevation, Policy.DisableSettingsExport },
                security = SystemState.Get().Select(i => new { key = i.Key, value = i.Value, level = i.Level == 0 ? "ok" : i.Level == 1 ? "warning" : i.Level == 2 ? "bad" : "info" }).ToList(),
                events_summary_7d = events
            };
        }
    }
}
