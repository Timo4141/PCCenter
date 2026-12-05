using System;
using Microsoft.Win32;

namespace PCCenter
{
    /// <summary>
    /// Organisation policy, read from HKLM\SOFTWARE\Policies\PCCenter (set by GPO / Intune / JumpCloud, writable by admins only).
    /// A policy that is present always wins over the user's own setting and locks the matching control.
    /// </summary>
    public static class Policy
    {
        const string Key = @"SOFTWARE\Policies\PCCenter";

        static int? Dword(string name)
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(Key))
                {
                    var v = k?.GetValue(name);
                    if (v is int i) return i;
                }
            }
            catch { }
            return null;
        }

        static string Str(string name)
        {
            try { using (var k = Registry.LocalMachine.OpenSubKey(Key)) return k?.GetValue(name) as string; } catch { return null; }
        }

        /// <summary>1 = forced on/blocked, 0 = explicitly allowed, null = not configured.</summary>
        public static bool DisableApi => Dword("DisableApi") == 1;
        public static bool ApiReadOnly => Dword("ApiReadOnly") == 1;
        public static bool DisableWidget => Dword("DisableWidget") == 1;
        public static bool DisableUpdateCheck => Dword("DisableUpdateCheck") == 1;
        public static bool DisableOutbound => Dword("DisableOutbound") == 1;       // MQTT, webhook, syslog, Prometheus
        public static bool DisableElevation => Dword("DisableElevation") == 1;     // SUPER POWER / admin helper
        public static bool DisableSettingsExport => Dword("DisableSettingsExport") == 1;

        public static bool Any
        {
            get
            {
                try { using (var k = Registry.LocalMachine.OpenSubKey(Key)) return k != null && k.ValueCount > 0; } catch { return false; }
            }
        }

        public const string LockedText = "Locked by organization policy";
    }
}
