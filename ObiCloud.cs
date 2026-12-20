using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace FritzNetMonitor;

/// <summary>
/// Inoffizieller, nur lesender Zugriff auf das OBI-Konto (heyOBI) des Energy Trackers: Anmeldung mit E-Mail und Kennwort des OBI-Kontos, danach Abfrage der Geräte und der Zählerverläufe.
/// OBI veröffentlicht diese Schnittstelle nicht; sie wurde von Dritten erforscht (github.com/atc1441/OBI_Energy_Tracker_Local_Cloud) und kann sich jederzeit ändern.
/// Die Zugangsdaten gehen ausschließlich an obi.de und die OBI-Server, nie an Dritte.
/// </summary>
public static class ObiCloud
{
    const string Login = "https://www.obi.de/regi/auth/api/public/login";
    const string Backend = "https://energy-tracking-backend.prod-eks.dbs.obi.solutions";
    static string Media(string res) => $"application/vnd.obi.companion.energy-tracking.{res}.v1+json";

    static HttpClient NewHttp() { var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) }; h.DefaultRequestHeaders.UserAgent.ParseAdd("heyOBI/1.0 (FritzNetMonitor)"); return h; }

    public static async Task<string> LoginAsync(HttpClient h, string email, string password)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Login) { Content = new StringContent(JsonSerializer.Serialize(new { email, password, country = "DE" }), Encoding.UTF8, "application/json") };
        req.Headers.TryAddWithoutValidation("x-app-type", "b2c"); req.Headers.TryAddWithoutValidation("x-obi-locale", "de-DE");
        using var r = await h.SendAsync(req);
        var body = await r.Content.ReadAsStringAsync();
        if ((int)r.StatusCode is 400 or 401 or 403) throw new UnauthorizedAccessException("Anmeldung beim OBI-Konto abgelehnt – E-Mail oder Kennwort stimmen nicht.");
        if (!r.IsSuccessStatusCode) throw new HttpRequestException($"OBI-Anmeldung: HTTP {(int)r.StatusCode}");
        using var d = JsonDocument.Parse(body);
        return d.RootElement.TryGetProperty("token", out var t) && t.GetString() is { Length: > 0 } tk ? tk : throw new InvalidOperationException("OBI hat kein Anmelde-Token geliefert.");
    }

    public static async Task<string> GetAsync(HttpClient h, string token, string path, string resource)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Backend + path);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token); req.Headers.TryAddWithoutValidation("Accept", Media(resource));
        using var r = await h.SendAsync(req);
        var body = await r.Content.ReadAsStringAsync();
        return r.IsSuccessStatusCode ? body : $"(HTTP {(int)r.StatusCode}) {Trim(body, 200)}";
    }
    static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + " …";

    /// <summary>Für „Verbindung testen“: meldet an und zeigt gekürzt, was OBI zu Brücken und Sensoren liefert (für die Weiterentwicklung der Auswertung). Das Anmelde-Token wird nie angezeigt.</summary>
    public static async Task<string> TestAsync(string email, string password)
    {
        if (email.Trim().Length == 0 || password.Length == 0) return "Bitte zuerst E-Mail und Kennwort des OBI-Kontos eintragen.";
        try
        {
            using var h = NewHttp();
            var token = await LoginAsync(h, email.Trim(), password);
            var sb = new StringBuilder("✔ Anmeldung beim OBI-Konto hat geklappt.\n\n");
            var bridges = await GetAsync(h, token, "/bridges", "bridge");
            sb.AppendLine("Brücken (gekürzt):\n" + Trim(bridges, 900));
            try
            {
                using var d = JsonDocument.Parse(bridges);
                var arr = d.RootElement.ValueKind == JsonValueKind.Array ? d.RootElement : d.RootElement.TryGetProperty("items", out var it) ? it : d.RootElement.TryGetProperty("data", out var da) ? da : default;
                if (arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0)
                {
                    var b0 = arr[0]; string id = b0.TryGetProperty("id", out var i) ? i.ToString() : b0.TryGetProperty("uuid", out var u) ? u.ToString() : "";
                    if (id.Length > 0)
                    {
                        var one = await GetAsync(h, token, "/bridges/" + Uri.EscapeDataString(id), "bridge");
                        sb.AppendLine("\nBrücke im Detail (gekürzt):\n" + Trim(one, 900));
                    }
                }
            }
            catch { }
            return sb.ToString();
        }
        catch (UnauthorizedAccessException ex) { return ex.Message; }
        catch (Exception ex) { return "OBI-Konto nicht erreichbar: " + ex.Message; }
    }
}
