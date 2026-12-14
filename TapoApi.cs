using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FritzNetMonitor;

/// <summary>Lokale Steuerung von TP-Link-Tapo-Kameras über deren eigene HTTPS-Schnittstelle (Port 443, ohne Cloud) – derzeit für den Privacy Mode (Objektivabdeckung).
/// Das Verfahren entspricht dem der Open-Source-Bibliothek pytapo: Anmeldung mit dem Kamerakonto, bei neuerer Firmware mit verschlüsselter Sitzung (AES-128-CBC).
/// Nicht unterstützt: Kameras mit der neuesten Anmeldung (KLAP/SPAKE2+); dort meldet die App das verständlich.</summary>
public static class TapoApi
{
    // Die Kamera hat ein selbst signiertes Zertifikat; die Prüfung wird nur für diese direkte Verbindung im Heimnetz abgeschaltet.
    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(5),
        SslOptions = new System.Net.Security.SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true }
    }) { Timeout = TimeSpan.FromSeconds(15) };

    // ---------- Bausteine (öffentlich für Tests) ----------
    public static string Sha256Up(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    public static string Md5Up(string s) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s)));

    public static string NewNonce()
    {
        const string abc = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"; var b = RandomNumberGenerator.GetBytes(8);
        return new string(b.Select(x => abc[x % abc.Length]).ToArray());
    }

    /// <summary>Schlüssel und Startvektor der Sitzung (je 16 Byte) aus cnonce, Kennwort-Hash und nonce der Kamera.</summary>
    public static (byte[] Key, byte[] Iv) DeriveKeys(string cnonce, string hashedPassword, string nonce)
    {
        var k = Sha256Up(cnonce + hashedPassword + nonce);
        byte[] H(string tag) => SHA256.HashData(Encoding.UTF8.GetBytes(tag + cnonce + nonce + k)).Take(16).ToArray();
        return (H("lsk"), H("ivb"));
    }

    public static byte[] AesEnc(byte[] plain, byte[] key, byte[] iv) { using var a = Aes.Create(); a.Key = key; a.IV = iv; a.Mode = CipherMode.CBC; a.Padding = PaddingMode.PKCS7; return a.CreateEncryptor().TransformFinalBlock(plain, 0, plain.Length); }
    public static byte[] AesDec(byte[] ct, byte[] key, byte[] iv) { using var a = Aes.Create(); a.Key = key; a.IV = iv; a.Mode = CipherMode.CBC; a.Padding = PaddingMode.PKCS7; return a.CreateDecryptor().TransformFinalBlock(ct, 0, ct.Length); }

    public static string PrivacyBody(bool enabled) =>
        JsonSerializer.Serialize(new { method = "multipleRequest", @params = new { requests = new object[] { new { method = "setLensMaskConfig", @params = new { lens_mask = new { lens_mask_info = new { enabled = enabled ? "on" : "off" } } } } } } });

    public static string PrivacyQueryBody() =>
        JsonSerializer.Serialize(new { method = "multipleRequest", @params = new { requests = new object[] { new { method = "getLensMaskConfig", @params = new { lens_mask = new { name = new[] { "lens_mask_info" } } } } } } });

    // ---------- Sitzung ----------
    sealed class Session
    {
        public string Url = "", Host = "", Stok = "", Hpwd = "", Cnonce = "";
        public bool Secure; public long Seq; public byte[] Key = Array.Empty<byte>(), Iv = Array.Empty<byte>();
    }

    static async Task<JsonNode> Post(string url, string body, Session? s = null, string? seq = null, string? tag = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, new UTF8Encoding(false), "application/json") };
        req.Headers.TryAddWithoutValidation("requestByApp", "true");
        req.Headers.TryAddWithoutValidation("User-Agent", "Tapo CameraClient Android");
        if (seq != null) req.Headers.TryAddWithoutValidation("Seq", seq);
        if (tag != null) req.Headers.TryAddWithoutValidation("Tapo_tag", tag);
        using var resp = await Http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        try { return JsonNode.Parse(text) ?? throw new Exception(); } catch { throw new Exception("Unerwartete Antwort der Kamera (HTTP " + (int)resp.StatusCode + ")"); }
    }

    static int Err(JsonNode n) => (int?)n["error_code"] ?? 0;

    static async Task<Session> LoginAsync(string host, int port, string user, string pw)
    {
        var s = new Session { Host = host, Url = $"https://{host}:{port}" };
        var md5 = Md5Up(pw); var sha = Sha256Up(pw);
        s.Cnonce = NewNonce();
        var probe = await Post(s.Url, JsonSerializer.Serialize(new { method = "login", @params = new { cnonce = s.Cnonce, encrypt_type = "3", username = user } }));
        var data = probe["result"]?["data"];
        bool secure = Err(probe) == -40413 && data?["encrypt_type"]?.ToString().Contains('3') == true;
        if (!secure)
        {
            // ältere Firmware: einfache Anmeldung mit MD5-Kennwort
            var r = await Post(s.Url, JsonSerializer.Serialize(new { method = "login", @params = new { hashed = true, password = md5, username = user } }));
            var stok = r["result"]?["stok"]?.ToString();
            if (Err(r) == 0 && !string.IsNullOrEmpty(stok)) { s.Stok = stok; return s; }
            if (Err(r) == -40401 || Err(r) == -40411) throw new Exception("Anmeldung abgelehnt – Benutzername/Kennwort des Kamerakontos prüfen");
            throw new Exception("Diese Kamera nutzt ein neueres Anmeldeverfahren, das die App (noch) nicht beherrscht (Fehler " + Err(r) + ").");
        }
        s.Secure = true;
        var nonce = data!["nonce"]?.ToString() ?? ""; var dc = data["device_confirm"]?.ToString() ?? "";
        var a = Sha256Up(s.Cnonce + sha + nonce); var b = Sha256Up(s.Cnonce + md5 + nonce);
        if (dc == a + nonce + s.Cnonce) s.Hpwd = sha; else if (dc == b + nonce + s.Cnonce) s.Hpwd = md5;
        else throw new Exception("Die Kamera hat sich nicht bestätigt – Kennwort des Kamerakontos prüfen (oder neue Firmware mit anderem Verfahren).");
        var digest = Sha256Up(s.Hpwd + s.Cnonce + nonce);
        var r2 = await Post(s.Url, JsonSerializer.Serialize(new { method = "login", @params = new { cnonce = s.Cnonce, encrypt_type = "3", digest_passwd = digest + s.Cnonce + nonce, username = user } }));
        if (Err(r2) != 0) throw new Exception("Anmeldung abgelehnt – Benutzername/Kennwort des Kamerakontos prüfen (Fehler " + Err(r2) + ")");
        var res = r2["result"];
        if (res?["user_group"] is { } g && g.ToString() != "root") throw new Exception("Dieses Konto darf die Kamera nicht steuern (kein Hauptkonto).");
        s.Stok = res?["stok"]?.ToString() ?? ""; s.Seq = (long?)res?["start_seq"] ?? 0;
        (s.Key, s.Iv) = DeriveKeys(s.Cnonce, s.Hpwd, nonce);
        return s;
    }

    static async Task<JsonNode> SendAsync(Session s, string json)
    {
        var url = $"{s.Url}/stok={s.Stok}/ds";
        if (!s.Secure) return await Post(url, json);
        var wrapper = JsonSerializer.Serialize(new { method = "securePassthrough", @params = new { request = Convert.ToBase64String(AesEnc(Encoding.UTF8.GetBytes(json), s.Key, s.Iv)) } });
        var t1 = Sha256Up(s.Hpwd + s.Cnonce); var tag = Sha256Up(t1 + wrapper + s.Seq);
        var seq = s.Seq.ToString(); s.Seq++;
        var r = await Post(url, wrapper, s, seq, tag);
        if (Err(r) != 0) throw new Exception("Die Kamera hat den Befehl abgelehnt (Fehler " + Err(r) + ")");
        var enc = r["result"]?["response"]?.ToString();
        if (string.IsNullOrEmpty(enc)) return r;
        return JsonNode.Parse(Encoding.UTF8.GetString(AesDec(Convert.FromBase64String(enc), s.Key, s.Iv))) ?? r;
    }

    static string FirstResult(JsonNode n, out int code)
    {
        var first = n["result"]?["responses"]?[0];
        code = first == null ? Err(n) : Err(first);
        return first?["result"]?.ToJsonString() ?? "";
    }

    // ---------- Privacy Mode ----------
    /// <summary>Schaltet den Privacy Mode (Objektiv abgedeckt) ein oder aus.</summary>
    public static async Task SetPrivacyAsync(string host, string user, string pw, bool on, int port = 443)
    {
        var s = await LoginAsync(host, port, user, pw);
        var r = await SendAsync(s, PrivacyBody(on));
        FirstResult(r, out var code);
        if (code != 0) throw new Exception("Die Kamera hat den Privacy Mode nicht umgeschaltet (Fehler " + code + ")");
    }

    /// <summary>Liest den Privacy Mode: true = an (Objektiv abgedeckt), false = aus, null = unbekannt.</summary>
    public static async Task<bool?> GetPrivacyAsync(string host, string user, string pw, int port = 443)
    {
        var s = await LoginAsync(host, port, user, pw);
        var r = await SendAsync(s, PrivacyQueryBody());
        var res = FirstResult(r, out var code);
        if (code != 0 || res.Length == 0) return null;
        var e = JsonNode.Parse(res)?["lens_mask"]?["lens_mask_info"]?["enabled"]?.ToString();
        return e == "on" ? true : e == "off" ? false : null;
    }
}
