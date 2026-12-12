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

    public static void Send(string title, string text, bool warn)
    {
        var s = AppSettingsStore.Current;
        if (!s.PhoneAlerts || AppEnv.Demo || !Valid(s.NtfyServer, s.NtfyTopic) || !RateOk(title + "|" + text, DateTime.Now)) return;
        _ = SendAsync(s.NtfyServer, s.NtfyTopic, title, text, warn);
    }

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
