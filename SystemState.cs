using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PCCenter
{
    public class StateItem
    {
        public string Key;      // stable id for API/report
        public string Label;    // Hebrew label
        public string Value;    // Hebrew value
        public int Level;       // 0 good, 1 warning, 2 bad, 3 info
    }

    /// <summary>Security and platform state read without admin rights (registry, firmware APIs, TPM base services).</summary>
    public static class SystemState
    {
        [DllImport("kernel32.dll")] static extern bool GetFirmwareType(out int type);
        [DllImport("kernel32.dll")] static extern bool IsProcessorFeaturePresent(int feature);
        [StructLayout(LayoutKind.Sequential)] struct TBS_DEVICE_INFO { public uint StructVersion, TpmVersion, TpmInterfaceType, TpmImpRevision; }
        [DllImport("tbs.dll")] static extern uint Tbsi_GetDeviceInfo(uint size, ref TBS_DEVICE_INFO info);

        static object Reg(string path, string name)
        {
            try { using (var k = Registry.LocalMachine.OpenSubKey(path)) return k?.GetValue(name); } catch { return null; }
        }
        static int? RegInt(string path, string name) { var v = Reg(path, name); return v is int i ? i : (int?)null; }

        static StateItem I(string key, string label, string value, int level) { return new StateItem { Key = key, Label = label, Value = value, Level = level }; }

        public static List<StateItem> Get()
        {
            var l = new List<StateItem>();

            int fw = 0; try { GetFirmwareType(out fw); } catch { }
            bool uefi = fw == 2;
            l.Add(I("firmware", "סוג קושחה", uefi ? "UEFI" : fw == 1 ? "BIOS ישן (Legacy)" : "לא ידוע", uefi ? 0 : 1));

            var sb = RegInt(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
            l.Add(I("secure_boot", "Secure Boot", sb == 1 ? "פעיל" : sb == 0 ? "כבוי (אפשר להדליק ב-BIOS)" : uefi ? "לא ידוע" : "לא נתמך (BIOS ישן)", sb == 1 ? 0 : 2));

            try
            {
                var t = new TBS_DEVICE_INFO { StructVersion = 1 };
                uint rc = Tbsi_GetDeviceInfo((uint)Marshal.SizeOf(typeof(TBS_DEVICE_INFO)), ref t);
                if (rc == 0) l.Add(I("tpm", "TPM", t.TpmVersion == 2 ? "קיים, גרסה 2.0" : "קיים, גרסה 1.2", t.TpmVersion == 2 ? 0 : 1));
                else l.Add(I("tpm", "TPM", "לא נמצא או כבוי ב-BIOS", 2));
            }
            catch { l.Add(I("tpm", "TPM", "לא ידוע", 3)); }

            string bl = BitLocker();
            if (bl != null) l.Add(I("bitlocker", "הצפנת כונן C: (BitLocker)", bl == "on" ? "פעילה" : bl == "off" ? "כבויה" : "לא ידוע", bl == "on" ? 0 : bl == "off" ? 1 : 3));

            var vbs = RegInt(@"SYSTEM\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity");
            var hv = RegInt(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled");
            l.Add(I("memory_integrity", "שלמות זיכרון (Core isolation)", hv == 1 ? "פעילה" : "כבויה", hv == 1 ? 0 : 1));
            if (vbs == 1) l.Add(I("vbs", "אבטחה מבוססת וירטואליזציה (VBS)", "פעילה", 0));

            bool virt = vbs == 1; try { virt = virt || IsProcessorFeaturePresent(21); } catch { }
            l.Add(I("virtualization", "וירטואליזציה במעבד", virt ? "מופעלת" : "כבויה או לא נתמכת", virt ? 3 : 3));

            var uac = RegInt(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA");
            l.Add(I("uac", "בקרת חשבון משתמש (UAC)", uac == 0 ? "כבויה" : "פעילה", uac == 0 ? 2 : 0));

            string fwp = Firewall();
            l.Add(I("firewall", "חומת אש של ווינדוס", fwp, fwp == "פעילה בכל הפרופילים" ? 0 : fwp.StartsWith("כבויה") ? 2 : 1));

            bool def = false; try { def = System.Diagnostics.Process.GetProcessesByName("MsMpEng").Length > 0; } catch { }
            l.Add(I("defender", "Microsoft Defender", def ? "פועל" : "לא פועל (ייתכן שמותקן אנטי-וירוס אחר)", def ? 0 : 1));

            bool reboot = KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")
                          || KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            l.Add(I("pending_reboot", "הפעלה מחדש ממתינה", reboot ? "כן, ממתינה לעדכון" : "לא", reboot ? 1 : 0));

            string disp = Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion") as string;
            string build = Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild") as string;
            int? ubr = RegInt(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR");
            l.Add(I("windows", "גרסת ווינדוס", (disp ?? "") + " (build " + build + (ubr.HasValue ? "." + ubr : "") + ")", 3));

            return l;
        }

        static bool KeyExists(string path) { try { using (var k = Registry.LocalMachine.OpenSubKey(path)) return k != null; } catch { return false; } }

        static string Firewall()
        {
            try
            {
                int on = 0, total = 0;
                foreach (var p in new[] { "DomainProfile", "StandardProfile", "PublicProfile" })
                {
                    var v = RegInt(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\" + p, "EnableFirewall");
                    total++; if (v != 0) on++;
                }
                return on == total ? "פעילה בכל הפרופילים" : on == 0 ? "כבויה בכל הפרופילים" : "כבויה בחלק מהפרופילים";
            }
            catch { return "לא ידוע"; }
        }

        /// <summary>BitLocker protection of C: via the shell property (works without admin). "on", "off" or null.</summary>
        static string BitLocker()
        {
            try
            {
                var t = Type.GetTypeFromProgID("Shell.Application"); if (t == null) return null;
                object sh = Activator.CreateInstance(t);
                object ns = t.InvokeMember("NameSpace", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { "C:" });
                if (ns == null) return null;
                object self = ns.GetType().InvokeMember("Self", System.Reflection.BindingFlags.GetProperty, null, ns, null);
                object v = self.GetType().InvokeMember("ExtendedProperty", System.Reflection.BindingFlags.InvokeMethod, null, self, new object[] { "System.Volume.BitLockerProtection" });
                if (v is int i) return i == 1 ? "on" : (i == 0 || i == 2) ? "off" : null;
                return null;
            }
            catch { return null; }
        }
    }
}
