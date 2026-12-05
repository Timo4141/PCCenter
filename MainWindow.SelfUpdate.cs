using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace PCCenter
{
    /// <summary>Self-update: download the release zip from this repository's GitHub release only, verify SHA-256 against the
    /// checksum file published with the release, then replace the installed files after the app exits and restart it.</summary>
    public partial class MainWindow
    {
        string _selfZipUrl, _selfShaUrl, _selfVersion;

        /// <summary>Called by the update check with the release JSON root. Shows the install button only when both assets are valid.</summary>
        void ReadReleaseAssets(JsonElement root, Version v)
        {
            _selfZipUrl = _selfShaUrl = null; _selfVersion = v.ToString(3);
            BtnSelfUpdate.Visibility = Visibility.Collapsed;
            try
            {
                string prefix = "https://github.com/" + UpdateRepo + "/releases/download/";
                foreach (var a in root.GetProperty("assets").EnumerateArray())
                {
                    string name = a.GetProperty("name").GetString() ?? "", url = a.GetProperty("browser_download_url").GetString() ?? "";
                    if (!url.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    if (name.StartsWith("PCCenter-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) _selfZipUrl = url;
                    else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) _selfShaUrl = url;
                }
            }
            catch { }
            if (_selfZipUrl != null && _selfShaUrl != null && !App.Preview) BtnSelfUpdate.Visibility = Visibility.Visible;
        }

        async void OnSelfUpdate(object sender, RoutedEventArgs e)
        {
            if (Policy.DisableUpdateCheck) return;
            if (_selfZipUrl == null || _selfShaUrl == null) return;
            string target = AppContext.BaseDirectory.TrimEnd('\\');
            if (MessageBox.Show(this, "להוריד ולהתקין את גרסה " + LRM + _selfVersion + "?\n\nההורדה מ-GitHub בלבד (המאגר " + UpdateRepo + "), עם בדיקת חתימת SHA-256 מול הקובץ שפורסם עם הגרסה.\nהתוכנה תיסגר ותיפתח מחדש לבד. ההגדרות לא נמחקות.",
                    "עדכון PC Center", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            BtnSelfUpdate.IsEnabled = false;
            string work = Path.Combine(Path.GetTempPath(), "PCCenter-update-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(work);
                string zip = Path.Combine(work, "update.zip");
                UpdateStatus.Text = "מוריד...";
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("PCCenter-Update");
                    string sums = await http.GetStringAsync(_selfShaUrl);
                    string zipName = Path.GetFileName(new Uri(_selfZipUrl).LocalPath);
                    string want = sums.Replace("\r", "").Split('\n')
                        .Select(l => l.Trim().Split(new[] { ' ', '*', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                        .Where(p => p.Length >= 2 && p[1].Equals(zipName, StringComparison.OrdinalIgnoreCase)).Select(p => p[0].ToLowerInvariant()).FirstOrDefault();
                    if (want == null || want.Length != 64) { UpdateStatus.Text = "אין חתימת SHA-256 תקינה לקובץ הזה, ולכן לא מתקין."; return; }

                    using (var resp = await http.GetAsync(_selfZipUrl, HttpCompletionOption.ResponseHeadersRead))
                    {
                        resp.EnsureSuccessStatusCode();
                        using (var fs = File.Create(zip)) await resp.Content.CopyToAsync(fs);
                    }
                    UpdateStatus.Text = "בודק חתימה...";
                    string got;
                    using (var sha = SHA256.Create()) using (var fs = File.OpenRead(zip)) got = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                    if (got != want) { UpdateStatus.Text = "בדיקת SHA-256 נכשלה: הקובץ שהורד לא תואם לחתימה שפורסמה. לא מתקין."; return; }
                }

                string stage = Path.Combine(work, "stage");
                ZipFile.ExtractToDirectory(zip, stage);
                string exe = Directory.GetFiles(stage, "PCCenter.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (exe == null) { UpdateStatus.Text = "בקובץ שהורד אין PCCenter.exe, לא מתקין."; return; }
                var fv = FileVersionInfo.GetVersionInfo(exe);
                if (!Version.TryParse(fv.FileVersion, out var nv) || nv.ToString(3) != _selfVersion) { UpdateStatus.Text = "גרסת הקובץ שהורד לא תואמת לגרסה שפורסמה, לא מתקין."; return; }

                string src = Path.GetDirectoryName(exe);
                string script = Path.Combine(work, "apply.ps1");
                File.WriteAllText(script,
                    "param($ProcId, $Src, $Dst, $Exe, $Work)\r\n" +
                    "try { Wait-Process -Id $ProcId -Timeout 60 -ErrorAction SilentlyContinue } catch {}\r\n" +
                    "Start-Sleep -Seconds 1\r\n" +
                    "$bak = Join-Path $Work 'backup'\r\n" +
                    "try {\r\n" +
                    "  New-Item -ItemType Directory -Force $bak | Out-Null\r\n" +
                    "  Copy-Item (Join-Path $Dst '*') $bak -Recurse -Force\r\n" +
                    "  Copy-Item (Join-Path $Src '*') $Dst -Recurse -Force\r\n" +
                    "} catch { Copy-Item (Join-Path $bak '*') $Dst -Recurse -Force -ErrorAction SilentlyContinue }\r\n" +
                    "Start-Process $Exe\r\n" +
                    "Start-Sleep -Seconds 5\r\n" +
                    "Remove-Item $Work -Recurse -Force -ErrorAction SilentlyContinue\r\n", new UTF8Encoding(true));

                var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                psi.ArgumentList.Add("-NoProfile"); psi.ArgumentList.Add("-ExecutionPolicy"); psi.ArgumentList.Add("Bypass"); psi.ArgumentList.Add("-File"); psi.ArgumentList.Add(script);
                psi.ArgumentList.Add(Process.GetCurrentProcess().Id.ToString()); psi.ArgumentList.Add(src); psi.ArgumentList.Add(target);
                psi.ArgumentList.Add(Path.Combine(target, "PCCenter.exe")); psi.ArgumentList.Add(work);
                Process.Start(psi);
                UpdateStatus.Text = "מתקין ופותח מחדש...";
                App.Quitting = true;
                Application.Current.Shutdown();
            }
            catch (Exception ex) { UpdateStatus.Text = "העדכון נכשל: " + ex.Message; try { Directory.Delete(work, true); } catch { } }
            finally { BtnSelfUpdate.IsEnabled = true; }
        }
    }
}
