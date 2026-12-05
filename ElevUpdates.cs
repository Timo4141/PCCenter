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

        /// <summary>WUINSTALL|base64(comma-separated update GUIDs). Reply: OK|reboot(0/1)|uid^resultCode^hresult^title~...</summary>
        static string WuInstall(string b64)
        {
            var ids = Encoding.UTF8.GetString(Convert.FromBase64String(b64)).Split(',')
                .Where(x => Regex.IsMatch(x, "^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$")).Select(x => x.ToLowerInvariant()).ToHashSet();
            if (ids.Count == 0) return "ERR|לא נבחרו עדכונים תקינים";
            var t = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (t == null) return "ERR|Windows Update לא זמין";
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
            if (uids.Count == 0) return "ERR|העדכונים לא נמצאו יותר (ייתכן שכבר הותקנו)";
            dynamic dl = session.CreateUpdateDownloader(); dl.Updates = coll;
            dynamic dres = dl.Download();
            if ((int)dres.ResultCode == 4 || (int)dres.ResultCode == 5) return "ERR|ההורדה נכשלה (קוד " + (int)dres.ResultCode + ")";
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
            if (!Regex.IsMatch(kb, "^[0-9]{6,8}$")) return "ERR|מספר KB לא תקין";
            var psi = new ProcessStartInfo("wusa.exe", "/uninstall /kb:" + kb + " /quiet /norestart") { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                if (!p.WaitForExit(900000)) { try { p.Kill(); } catch { } return "ERR|ההסרה לא הסתיימה בזמן"; }
                uint rc = (uint)p.ExitCode;
                if (rc == 0) return "OK|0";
                if (rc == 3010) return "OK|1";
                if (rc == 2359303) return "ERR|העדכון כבר לא מותקן";
                if (rc == 2359302) return "ERR|העדכון כבר מותקן או לא רלוונטי";
                if (rc == 5 || rc == 1) return "ERR|ווינדוס לא מאפשרת להסיר את העדכון הזה (עדכון מצטבר או מערכת). אפשר לשחזר מנקודת שחזור.";
                return "ERR|ההסרה נכשלה (קוד " + rc + "). אפשר לשחזר מנקודת שחזור.";
            }
        }

        /// <summary>APPUPGRADE|winget id. Reply: OK|exitCode|tail.</summary>
        static string AppUpgrade(string id)
        {
            if (!Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9._+-]{0,127}$")) return "ERR|מזהה תוכנה לא תקין";
            var psi = new ProcessStartInfo("winget", "upgrade --id " + id + " --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
            using (var p = Process.Start(psi))
            {
                var o = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(1800000)) { try { p.Kill(); } catch { } return "ERR|ההתקנה לא הסתיימה בזמן"; }
                string txt = o.Result.Replace("\r", "\n");
                var last = txt.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 3 && !l.All(ch => "-\\|/ █▒".Contains(ch))).LastOrDefault() ?? "";
                return "OK|" + (uint)p.ExitCode + "|" + Clean(last.Length > 160 ? last.Substring(0, 160) : last);
            }
        }
    }
}
