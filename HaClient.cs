using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace PCCenter
{
    /// <summary>
    /// Minimal Home Assistant client. The URL and a long-lived access token are stored
    /// encrypted with Windows DPAPI (current user only) in %LOCALAPPDATA%\PCCenter\ha.dat.
    /// </summary>
    public static class HaClient
    {
        static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCCenter");
        static readonly string File_ = Path.Combine(Dir, "ha.dat");
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        public static string Url { get; private set; }
        static string _token;

        public static bool Configured => !string.IsNullOrEmpty(Url) && !string.IsNullOrEmpty(_token);

        static HaClient() { Load(); }

        static void Load()
        {
            try
            {
                if (!File.Exists(File_)) return;
                var raw = ProtectedData.Unprotect(File.ReadAllBytes(File_), null, DataProtectionScope.CurrentUser);
                var parts = Encoding.UTF8.GetString(raw).Split('\n');
                if (parts.Length >= 2) { Url = parts[0].Trim(); _token = parts[1].Trim(); }
            }
            catch { Url = null; _token = null; }
        }

        public static void Save(string url, string token)
        {
            url = (url ?? "").Trim().TrimEnd('/');
            token = (token ?? "").Trim();
            Directory.CreateDirectory(Dir);
            var raw = Encoding.UTF8.GetBytes(url + "\n" + token);
            File.WriteAllBytes(File_, ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser));
            Url = url; _token = token;
        }

        public static void Clear()
        {
            try { if (File.Exists(File_)) File.Delete(File_); } catch { }
            Url = null; _token = null;
        }

        static HttpRequestMessage Req(HttpMethod m, string path, string json = null, string url = null, string token = null)
        {
            var r = new HttpRequestMessage(m, (url ?? Url) + path);
            r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? _token);
            if (json != null) r.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return r;
        }

        /// <summary>Tests a URL + token without saving them.</summary>
        public static async Task<string> Test(string url, string token)
        {
            try
            {
                url = (url ?? "").Trim().TrimEnd('/');
                using (var resp = await Http.SendAsync(Req(HttpMethod.Get, "/api/", null, url, (token ?? "").Trim())))
                    return resp.IsSuccessStatusCode ? null : "HA ענה: " + (int)resp.StatusCode + " " + resp.ReasonPhrase;
            }
            catch (Exception ex) { return "אין חיבור: " + ex.Message; }
        }

        public static async Task SetBoolean(string entity, bool on)
        {
            string svc = on ? "turn_on" : "turn_off";
            using (var resp = await Http.SendAsync(Req(HttpMethod.Post, "/api/services/input_boolean/" + svc,
                "{\"entity_id\":\"" + entity + "\"}")))
                resp.EnsureSuccessStatusCode();
        }

        /// <summary>Same switches Alexa uses: input_boolean.game_mode / photo_mode. HA does lights + presses the PC button.</summary>
        public static async Task SetMode(string mode)
        {
            await SetBoolean("input_boolean.game_mode", mode == "Game");
            await SetBoolean("input_boolean.photo_mode", mode == "Photo");
        }
    }
}
