using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FritzNetMonitor;

/// <summary>
/// Handy-Benachrichtigungen über ntfy (ntfy.sh oder eigener Server): Warnungen der App werden zusätzlich an ein Thema gesendet, das Sie in der ntfy-App abonnieren.
/// Opt-in. Wer das Thema kennt, kann mitlesen – deshalb ein zufälliges Thema nutzen oder einen eigenen Server.
/// </summary>
public static class PhoneAlert
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    static readonly List<DateTime> Sent = new();
    static string _lastKey = ""; static DateTime _lastAt;

    public static string RandomTopic()
    {
        const string abc = "abcdefghijkmnpqrstuvwxyz23456789";
        var b = RandomNumberGenerator.GetBytes(16);
        return "fnm-" + new string(b.Select(x => abc[x % abc.Length]).ToArray());
    }

    public static bool Valid(string server, string topic) =>
        Uri.TryCreate(server, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http") && topic.Length >= 8 && topic.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');

    public static string Payload(string topic, string title, string text, bool warn) =>
        JsonSerializer.Serialize(new { topic, title, message = text, priority = warn ? 4 : 3, tags = new[] { warn ? "warning" : "information_source" } });

    /// <summary>Schutz vor Flut: gleiche Meldung nicht innerhalb von 30 Sekunden doppelt, höchstens 20 pro Stunde.</summary>
    public static bool RateOk(string key, DateTime now)
    {
        Sent.RemoveAll(t => now - t > TimeSpan.FromHours(1));
        if (key == _lastKey && (now - _lastAt).TotalSeconds < 30) return false;
        if (Sent.Count >= 20) return false;
        _lastKey = key; _lastAt = now; Sent.Add(now); return true;
    }

    /// <summary>Server im Heimnetz (private Adresse, .local, fritz.box oder Name ohne Punkt)? Dann braucht das Senden kein Internet.</summary>
    public static bool IsLanServer(string server)
    {
        if (!Uri.TryCreate(server, UriKind.Absolute, out var u)) return false;
        var h = u.Host.ToLowerInvariant();
        if (h == "localhost" || h.EndsWith(".local") || h.EndsWith(".fritz.box") || h == "fritz.box" || !h.Contains('.')) return true;
        if (System.Net.IPAddress.TryParse(h, out var ip) && ip.GetAddressBytes() is { Length: 4 } b) return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        return false;
    }

    static readonly List<(DateTime T, string Title, string Text, bool Warn)> Pending = new();
    static bool _flushHooked;

    /// <summary>Bei Internetausfall werden Warnungen an einen Internet-Server zurückgehalten und nach der Rückkehr zusammengefasst gesendet (der Hinweis auf den Ausfall selbst kann sonst nie ankommen).</summary>
    static void Hook()
    {
        if (_flushHooked) return; _flushHooked = true;
        AppEnv.InternetChanged += up => { if (up) _ = FlushAsync(); };
    }

    static async Task FlushAsync()
    {
        List<(DateTime T, string Title, string Text, bool Warn)> list;
        lock (Pending) { list = Pending.ToList(); Pending.Clear(); }
        var s = AppSettingsStore.Current; if (list.Count == 0 || !s.PhoneAlerts || !Valid(s.NtfyServer, s.NtfyTopic)) return;
        await Task.Delay(3000);
        var text = (list.Count == 1 ? "" : $"{list.Count} Meldungen aus der Zeit ohne Internet:\n") + string.Join("\n", list.Select(x => $"{x.T:HH:mm} {x.Title}: {x.Text}"));
        await SendAsync(s.NtfyServer, s.NtfyTopic, "FritzNetMonitor (nachgesendet)", text.Length > 900 ? text[..900] + " …" : text, list.Any(x => x.Warn));
        AppEnv.Log($"Handy-Warnungen nach Internetausfall nachgesendet: {list.Count}");
    }

    public static void Send(string title, string text, bool warn)
    {
        var s = AppSettingsStore.Current;
        if (!s.PhoneAlerts || AppEnv.Demo || !Valid(s.NtfyServer, s.NtfyTopic) || !RateOk(title + "|" + text, DateTime.Now)) return;
        if (!AppEnv.InternetUp && !IsLanServer(s.NtfyServer))
        {
            Hook(); lock (Pending) { if (Pending.Count < 15) Pending.Add((DateTime.Now, title, text, warn)); }
            AppEnv.Log("Handy-Warnung zurückgehalten (kein Internet): " + title); return;
        }
        _ = SendAsync(s.NtfyServer, s.NtfyTopic, title, text, warn);
    }

    /// <summary>Prüft, ob der eingetragene Server erreichbar ist (ntfy meldet unter /v1/health seinen Zustand). Liefert einen Satz für den Anwender.</summary>
    public static async Task<string> CheckServerAsync(string server)
    {
        if (!Uri.TryCreate(server, UriKind.Absolute, out _)) return "Die Serveradresse ist ungültig (mit http:// oder https:// beginnen).";
        try
        {
            using var r = await Http.GetAsync(server.TrimEnd('/') + "/v1/health");
            var body = await r.Content.ReadAsStringAsync();
            if (!r.IsSuccessStatusCode || !body.Contains("\"healthy\":true")) return $"Der Server antwortet, meldet aber keinen guten Zustand (Antwort {(int)r.StatusCode}). Ist das wirklich ein ntfy-Server?";
            return IsLanServer(server) ? "Der Server im Heimnetz ist erreichbar und gesund. Warnungen kommen damit auch ohne Internet an – aber nur, solange das Handy im Heimnetz ist (oder per VPN verbunden)." : "Der Server ist erreichbar und gesund. Er liegt im Internet; bei einem Internetausfall werden Warnungen zurückgehalten und danach nachgesendet.";
        }
        catch (Exception ex) { return "Der Server ist nicht erreichbar: " + ex.Message; }
    }

    public const string OwnServerGuide = "Eigener ntfy-Server im Heimnetz (z. B. auf dem NAS)\n\nVorteil: Warnungen laufen über Ihr eigenes Netz, nichts geht über fremde Server, und Warnungen kommen auch bei einem Internetausfall an (solange Handy und Server im selben Heimnetz sind).\n\n1. ntfy herunterladen: https://github.com/binwiederhall/ntfy/releases – die Datei „ntfy_…_linux_amd64.tar.gz“ (NAS mit Intel/AMD) bzw. „…_arm64.tar.gz“.\n2. Auf dem NAS entpacken und starten:  ./ntfy serve --listen-http :8080 --base-url http://<NAS-Adresse>:8080\n   (dauerhaft: Aufgabenplaner „beim Systemstart“ oder systemd).\n3. Hier als ntfy-Server http://<NAS-Adresse>:8080 eintragen, ein Thema erzeugen und „Server prüfen“ drücken.\n4. In der ntfy-App auf dem Handy denselben Server eintragen (Einstellungen → Standardserver) und das Thema abonnieren.\n\nUnterwegs kommen Meldungen nur an, wenn das Handy per VPN (z. B. FRITZ!Box-WireGuard) mit dem Heimnetz verbunden ist. Wer auch unterwegs Meldungen will, nutzt zusätzlich ntfy.sh mit einem zufälligen Thema.\n\nEine ausführliche Anleitung liegt im NAS-Paket (NTFY-ANLEITUNG.txt).";

    public static async Task<string?> SendAsync(string server, string topic, string title, string text, bool warn)
    {
        try
        {
            using var r = await Http.PostAsync(server.TrimEnd('/'), new StringContent(Payload(topic, title, text, warn), Encoding.UTF8, "application/json"));
            return r.IsSuccessStatusCode ? null : $"Server antwortete {(int)r.StatusCode}";
        }
        catch (Exception ex) { AppEnv.Log("Handy-Benachrichtigung: " + ex.Message); return ex.Message; }
    }
}
