using System.Net.Http;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FritzNetMonitor;

/// <summary>
/// Neuestes Tapo-Verfahren „TPAP“ (aktuelle Firmware, z. B. P110 ab 2025): Anmeldung mit SPAKE2+ (RFC 9383, Kurve P-256) über das Kennwort des TP-Link-Kontos,
/// danach AES-128-CCM-verschlüsselte Aufrufe. Es gibt dafür keine Einstellung in der Tapo-App – das Gerät verlangt es einfach.
/// </summary>
public sealed class TapoTpap : ITapoClient
{
    readonly string _ip, _pass;
    readonly HttpClient _http = new(new SocketsHttpHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(8) };
    readonly SemaphoreSlim _gate = new(1, 1);
    byte[]? _key, _nonce; string _stok = ""; uint _seq; int _port = 80;

    public TapoTpap(string ip, string pass) { _ip = ip; _pass = pass; }
    public void Dispose() { _http.Dispose(); _gate.Dispose(); }

    // ---------- Kurve P-256 (Punktrechnung selbst, da .NET sie nicht anbietet) ----------
    static readonly BigInteger P = BigInteger.Parse("0FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF", System.Globalization.NumberStyles.HexNumber);
    static readonly BigInteger N = BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber);
    static readonly BigInteger B = BigInteger.Parse("05AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B", System.Globalization.NumberStyles.HexNumber);
    public readonly record struct Pt(BigInteger X, BigInteger Y, bool Inf = false);
    static readonly Pt G = new(BigInteger.Parse("06B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296", System.Globalization.NumberStyles.HexNumber),
                               BigInteger.Parse("04FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5", System.Globalization.NumberStyles.HexNumber));
    static readonly Pt Inf = new(0, 0, true);
    static BigInteger Mod(BigInteger a) { a %= P; return a < 0 ? a + P : a; }
    static BigInteger Inv(BigInteger a) => BigInteger.ModPow(Mod(a), P - 2, P);

    public static Pt Add(Pt a, Pt b)
    {
        if (a.Inf) return b; if (b.Inf) return a;
        BigInteger l;
        if (a.X == b.X)
        {
            if (Mod(a.Y + b.Y) == 0) return Inf;
            l = Mod(3 * (a.X * a.X - 1)) * Inv(2 * a.Y) % P;
        }
        else l = Mod(b.Y - a.Y) * Inv(b.X - a.X) % P;
        var x = Mod(l * l - a.X - b.X);
        return new Pt(x, Mod(l * (a.X - x) - a.Y));
    }
    public static Pt Neg(Pt a) => a.Inf ? a : new Pt(a.X, Mod(-a.Y));
    public static Pt Mul(Pt a, BigInteger k)
    {
        k %= N; if (k < 0) k += N;
        var r = Inf; var q = a;
        for (; k > 0; k >>= 1) { if (!k.IsEven) r = Add(r, q); q = Add(q, q); }
        return r;
    }
    public static bool OnCurve(Pt a) => !a.Inf && Mod(a.Y * a.Y) == Mod(a.X * a.X * a.X - 3 * a.X + B);
    public static byte[] Enc(Pt a) => Cat(new byte[] { 4 }, Fixed(a.X, 32), Fixed(a.Y, 32));
    public static Pt Dec(byte[] d)
    {
        if (d.Length == 65 && d[0] == 4) return new Pt(Big(d[1..33]), Big(d[33..65]));
        if (d.Length == 33 && (d[0] == 2 || d[0] == 3))
        {
            var x = Big(d[1..]); var y = BigInteger.ModPow(Mod(x * x * x - 3 * x + B), (P + 1) / 4, P);
            if ((y.IsEven ? 2 : 3) != d[0]) y = P - y;
            return new Pt(x, y);
        }
        throw new InvalidOperationException("Ungültiger Kurvenpunkt.");
    }
    static BigInteger Big(byte[] b) => new(b, isUnsigned: true, isBigEndian: true);
    static byte[] Fixed(BigInteger v, int n) { var b = v.ToByteArray(isUnsigned: true, isBigEndian: true); if (b.Length > n) throw new InvalidOperationException(); return Cat(new byte[n - b.Length], b); }
    static byte[] Cat(params byte[][] p) => p.SelectMany(x => x).ToArray();
    static byte[] Hmac(byte[] key, byte[] data) => HMACSHA256.HashData(key, data);

    // Festpunkte M und N aus RFC 9383 (P-256)
    static readonly Pt M = Dec(Convert.FromHexString("02886e2f97ace46e55ba9dd7242579f2993b64e16ef3dcab95afd497333d8fa12f"));
    static readonly Pt Np = Dec(Convert.FromHexString("03d8bbd6c639c62937b04d997f38c3770719c629d7014d49a24b4f98baa1292b49"));

    static byte[] Len8(byte[] d) => Cat(BitConverter.GetBytes((long)d.Length), d);   // 8 Byte Länge (little endian) + Daten

    /// <summary>Client-Seite von SPAKE2+: liefert X, die Bestätigung für das Gerät, die erwartete Gerätebestätigung und den gemeinsamen Schlüssel.</summary>
    public static (byte[] X, byte[] userConfirm, byte[] expectDevConfirm, byte[] shared) Spake(byte[] passcode, byte[] salt, int iter, byte[] userRandom, byte[] devRandom, byte[] devShare, BigInteger? fixedX = null)
    {
        var k = Rfc2898DeriveBytes.Pbkdf2(passcode, salt, iter, HashAlgorithmName.SHA256, 80);
        var w0 = Big(k[..40]) % N; var w1 = Big(k[40..]) % N;
        BigInteger x; do { x = fixedX ?? Big(RandomNumberGenerator.GetBytes(40)) % N; } while (x == 0);
        var Y = Dec(devShare); if (!OnCurve(Y)) throw new InvalidOperationException("Das Gerät hat einen ungültigen Kurvenpunkt gesendet.");
        var X = Add(Mul(G, x), Mul(M, w0));
        var un = Add(Y, Neg(Mul(Np, w0)));
        var Z = Mul(un, x); var V = Mul(un, w1);
        var ctx = SHA256.HashData(Cat(Encoding.ASCII.GetBytes("PAKE V1"), userRandom, devRandom));
        var tt = Cat(Len8(ctx), Len8(Array.Empty<byte>()), Len8(Array.Empty<byte>()), Len8(Enc(M)), Len8(Len(Enc(Np))), Len8(Enc(X)), Len8(Enc(Y)), Len8(Enc(Z)), Len8(Enc(V)), Len8(Fixed(w0, 32)));
        var ka = SHA256.HashData(tt);
        var zero = new byte[32];
        var kc = HKDF.DeriveKey(HashAlgorithmName.SHA256, ka, 64, zero, Encoding.ASCII.GetBytes("ConfirmationKeys"));
        var shared = HKDF.DeriveKey(HashAlgorithmName.SHA256, ka, 32, zero, Encoding.ASCII.GetBytes("SharedKey"));
        return (Enc(X), Hmac(kc[..32], Enc(Y)), Hmac(kc[32..], Enc(X)), shared);
    }
    static byte[] Len(byte[] d) => d;

    public static (byte[] key, byte[] nonce) Session(byte[] shared) => (
        HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 16, Encoding.ASCII.GetBytes("tp-kdf-salt-aes128-key"), Encoding.ASCII.GetBytes("tp-kdf-info-aes128-key")),
        HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 12, Encoding.ASCII.GetBytes("tp-kdf-salt-aes128-iv"), Encoding.ASCII.GetBytes("tp-kdf-info-aes128-iv")));

    public static byte[] Seal(byte[] key, byte[] baseNonce, uint seq, byte[] plain)
    {
        var s = new[] { (byte)(seq >> 24), (byte)(seq >> 16), (byte)(seq >> 8), (byte)seq };
        var nonce = Cat(baseNonce[..8], s); var (c, tag) = CcmEncrypt(key, nonce, plain);
        return Cat(s, c, tag);
    }
    public static byte[] Open(byte[] key, byte[] baseNonce, uint seq, byte[] body)
    {
        if (body.Length < 20) throw new CryptographicException("Antwort zu kurz.");
        var nonce = Cat(baseNonce[..8], body[..4]); var c = body[4..^16];
        var plain = CcmCrypt(key, nonce, c); var tag = CcmTag(key, nonce, plain);
        if (!CryptographicOperations.FixedTimeEquals(tag, body[^16..])) throw new CryptographicException("Prüfsumme der Antwort stimmt nicht.");
        return plain;
    }

    // AES-CCM (RFC 3610, 12 Byte Nonce, 16 Byte Tag, ohne Zusatzdaten) selbst gebaut auf AES-ECB: AesCcm gibt es unter Android nicht.
    static byte[] Ecb(byte[] key, byte[] block) { using var a = Aes.Create(); a.Key = key; return a.EncryptEcb(block, PaddingMode.None); }
    static byte[] CcmCrypt(byte[] key, byte[] nonce, byte[] data)
    {
        var res = new byte[data.Length];
        for (int i = 0, ctr = 1; i < data.Length; i += 16, ctr++)
        {
            var a = new byte[16]; a[0] = 2; nonce.CopyTo(a, 1); a[13] = (byte)(ctr >> 16); a[14] = (byte)(ctr >> 8); a[15] = (byte)ctr;
            var ks = Ecb(key, a);
            for (int j = 0; j < 16 && i + j < data.Length; j++) res[i + j] = (byte)(data[i + j] ^ ks[j]);
        }
        return res;
    }
    static byte[] CcmTag(byte[] key, byte[] nonce, byte[] plain)
    {
        var x = new byte[16]; x[0] = 0x3A; nonce.CopyTo(x, 1); x[13] = (byte)(plain.Length >> 16); x[14] = (byte)(plain.Length >> 8); x[15] = (byte)plain.Length;
        x = Ecb(key, x);
        for (int i = 0; i < plain.Length; i += 16)
        {
            for (int j = 0; j < 16; j++) x[j] ^= i + j < plain.Length ? plain[i + j] : (byte)0;
            x = Ecb(key, x);
        }
        var a0 = new byte[16]; a0[0] = 2; nonce.CopyTo(a0, 1);
        var s0 = Ecb(key, a0); var tag = new byte[16];
        for (int j = 0; j < 16; j++) tag[j] = (byte)(x[j] ^ s0[j]);
        return tag;
    }
    static (byte[] c, byte[] tag) CcmEncrypt(byte[] key, byte[] nonce, byte[] plain) => (CcmCrypt(key, nonce, plain), CcmTag(key, nonce, plain));
    /// <summary>Nur für den Selbsttest: gleicht die eigene CCM-Fassung mit der des Systems ab.</summary>
    public static bool CcmMatchesSystem()
    {
        var key = RandomNumberGenerator.GetBytes(16); var nonce = RandomNumberGenerator.GetBytes(12); var pt = RandomNumberGenerator.GetBytes(77);
        var (c, tag) = CcmEncrypt(key, nonce, pt); var c2 = new byte[pt.Length]; var t2 = new byte[16];
        using var ccm = new AesCcm(key); ccm.Encrypt(nonce, pt, c2, t2);
        return c.SequenceEqual(c2) && tag.SequenceEqual(t2);
    }

    // ---------- Netzwerk ----------
    static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    async Task<JsonElement> LoginPostAsync(object prms)
    {
        var json = JsonSerializer.Serialize(new { method = "login", @params = prms });
        using var resp = await _http.PostAsync($"http://{_ip}:{_port}/", new StringContent(json, Encoding.UTF8, "application/json"));
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    /// <summary>Fragt ohne Anmeldung ab, ob das Gerät TPAP spricht; liefert Anschluss, TLS-Stufe und Verfahren.</summary>
    public static async Task<(bool ok, int tls, int port, string pake)> DiscoverAsync(string ip)
    {
        try
        {
            using var h = new HttpClient(new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(1.5) }) { Timeout = TimeSpan.FromSeconds(2.5) };
            using var r = await h.PostAsync($"http://{ip}/", new StringContent("{\"method\":\"login\",\"params\":{\"sub_method\":\"discover\"}}", Encoding.UTF8, "application/json"));
            if (!r.IsSuccessStatusCode) return (false, 0, 80, "");
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            if (!d.RootElement.TryGetProperty("result", out var res) || !res.TryGetProperty("tpap", out var t)) return (false, 0, 80, "");
            return (true, t.TryGetProperty("tls", out var tl) ? tl.GetInt32() : 0, t.TryGetProperty("port", out var p) ? p.GetInt32() : 80, t.TryGetProperty("pake", out var pk) ? pk.GetRawText() : "");
        }
        catch { return (false, 0, 80, ""); }
    }
    public static async Task<bool> ProbeAsync(string ip) => (await DiscoverAsync(ip)).ok;

    static byte[] Passcode(JsonElement extra, string pass)
    {
        var type = extra.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
        int id = extra.TryGetProperty("params", out var pr) && pr.TryGetProperty("passwd_id", out var pi) && pi.ValueKind == JsonValueKind.Number ? pi.GetInt32() : -1;
        if (type == "password_shadow" && id == 2) return Encoding.UTF8.GetBytes(Hex(SHA1.HashData(Encoding.UTF8.GetBytes(pass))));
        throw new NotSupportedException($"Dieses Gerät verlangt ein Kennwortverfahren, das die App noch nicht kennt (type={type}, passwd_id={id}). Bitte melden.");
    }

    async Task LoginAsync()
    {
        _key = null;
        var disc = await DiscoverAsync(_ip);
        if (!disc.ok) throw new InvalidOperationException("Das Gerät antwortet nicht im TPAP-Verfahren.");
        if (disc.tls != 0) throw new NotSupportedException("Das Gerät verlangt eine verschlüsselte Verbindung (TLS) für TPAP – das unterstützt die App noch nicht.");
        _port = disc.port;
        var userRandom = RandomNumberGenerator.GetBytes(32);
        var reg = await LoginPostAsync(new { sub_method = "pake_register", username = Hex(MD5.HashData(Encoding.UTF8.GetBytes("admin"))), user_random = Convert.ToBase64String(userRandom), cipher_suites = new[] { 1 }, encryption = new[] { "aes_128_ccm" }, passcode_type = "userpw" });
        int ec = reg.TryGetProperty("error_code", out var e0) ? e0.GetInt32() : 0;
        if (ec == -2101) throw new UnauthorizedAccessException("Das Gerät hat die Anmeldung vorübergehend gesperrt (zu viele Fehlversuche). Bitte einige Minuten warten.");
        if (ec != 0 || !reg.TryGetProperty("result", out var r)) throw new InvalidOperationException($"Registrierung beim Gerät abgelehnt (Fehler {ec}).");
        var devRandom = Convert.FromBase64String(r.GetProperty("dev_random").GetString()!);
        var salt = Convert.FromBase64String(r.GetProperty("dev_salt").GetString()!);
        var devShare = Convert.FromBase64String(r.GetProperty("dev_share").GetString()!);
        int iter = r.GetProperty("iterations").GetInt32();
        if (iter < 1 || iter > 100000 || devRandom.Length != 32) throw new InvalidOperationException("Unplausible Angaben des Geräts.");
        var passcode = Passcode(r.GetProperty("extra_crypt"), _pass);
        var sp = await Task.Run(() => Spake(passcode, salt, iter, userRandom, devRandom, devShare));
        var sh = await LoginPostAsync(new { sub_method = "pake_share", user_share = Convert.ToBase64String(sp.X), user_confirm = Convert.ToBase64String(sp.userConfirm) });
        ec = sh.TryGetProperty("error_code", out var e1) ? e1.GetInt32() : 0;
        if (ec == -2203) throw new UnauthorizedAccessException("Anmeldung abgelehnt – das Kennwort des TP-Link-Kontos stimmt nicht (bei „Tapo“-Geräten gilt das Kennwort, nicht die E-Mail).");
        if (ec == -2101) throw new UnauthorizedAccessException("Das Gerät hat die Anmeldung vorübergehend gesperrt (zu viele Fehlversuche). Bitte einige Minuten warten.");
        if (ec != 0 || !sh.TryGetProperty("result", out var rs)) throw new InvalidOperationException($"Anmeldung abgelehnt (Fehler {ec}).");
        var devConfirm = Convert.FromBase64String(rs.GetProperty("dev_confirm").GetString()!);
        if (!CryptographicOperations.FixedTimeEquals(devConfirm, sp.expectDevConfirm)) throw new UnauthorizedAccessException("Das Gerät hat sich nicht ausgewiesen (Bestätigung stimmt nicht).");
        _stok = rs.TryGetProperty("stok", out var st) ? st.GetString() ?? "" : rs.TryGetProperty("sessionId", out var si) ? si.GetString() ?? "" : "";
        _seq = rs.TryGetProperty("start_seq", out var ss) && ss.ValueKind == JsonValueKind.Number ? ss.GetUInt32() : 1;
        (_key, _nonce) = Session(sp.shared);
    }

    public async Task<JsonElement?> CallAsync(string method, object? prms = null)
    {
        await _gate.WaitAsync();
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (_key == null) await LoginAsync();
                    var seq = _seq++;
                    var plain = JsonSerializer.SerializeToUtf8Bytes(prms == null ? new { method } : (object)new { method, @params = prms });
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{_ip}:{_port}/stok={_stok}/ds") { Content = new ByteArrayContent(Seal(_key!, _nonce!, seq, plain)) };
                    req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                    using var resp = await _http.SendAsync(req);
                    if ((int)resp.StatusCode is 401 or 403) { _key = null; if (attempt == 0) continue; throw new HttpRequestException("HTTP " + (int)resp.StatusCode); }
                    if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
                    byte[] dec;
                    try { dec = Open(_key!, _nonce!, seq, await resp.Content.ReadAsByteArrayAsync()); }
                    catch (CryptographicException) { _key = null; if (attempt == 0) continue; throw; }
                    using var d = JsonDocument.Parse(dec);
                    var root = d.RootElement;
                    int code = root.TryGetProperty("error_code", out var ec) ? ec.GetInt32() : 0;
                    if (code != 0) { if (attempt == 0 && code is -40401 or -40421 or 9999) { _key = null; continue; } return null; }
                    return root.TryGetProperty("result", out var rs) ? rs.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
                }
                catch (Exception e) when (e is UnauthorizedAccessException or NotSupportedException or TapoLocalDisabledException) { throw; }
                catch when (attempt == 0) { _key = null; }
            }
        }
        finally { _gate.Release(); }
    }
}
