using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;

namespace FritzNetMonitor;

public class UpdateInfo
{
    public string Version { get; set; } = "";
    public string Setup { get; set; } = "FritzNetMonitor-Setup.exe";   // Dateiname relativ zur Quelle, oder vollständige https-Adresse
    public string Notes { get; set; } = "";
    public string AssetApi { get; set; } = "";      // GitHub: API-Adresse der Setup-Datei
    public string PortableApi { get; set; } = "";   // GitHub: API-Adresse des Portable-ZIP (für das leise Update)
}

/// <summary>Update-Prüfung: Quelle = Ordner/Netzfreigabe oder https-Adresse mit version.json. Installiert nur nach Rückfrage.</summary>
public static class Updater
{
    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>Windows-Tresor-Eintrag für das GitHub-Zugriffstoken (nur für private Repositories nötig).</summary>
    public const string TokenTarget = "FritzNetMonitor:updatetoken";
    static string? Token
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("FNM_UPDATE_TOKEN"); if (!string.IsNullOrEmpty(env)) return env;
            try { return SecretStore.IsLocked ? null : SecretStore.Read(TokenTarget); } catch { return null; }
        }
    }

    static HttpRequestMessage Gh(string url, string accept, bool withToken = true)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, url);
        r.Headers.UserAgent.ParseAdd("FritzNetMonitor"); r.Headers.Accept.ParseAdd(accept);
        r.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        var t = withToken ? Token : null; if (!string.IsNullOrEmpty(t)) r.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", t);
        return r;
    }

    /// <summary>Sendet an GitHub; lehnt GitHub das gespeicherte Token ab (abgelaufen) oder braucht es nicht (öffentliches Repository), geht es ohne Token noch einmal.</summary>
    static async Task<HttpResponseMessage> GhSend(string url, string accept)
    {
        var resp = await Http.SendAsync(Gh(url, accept));
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound && !string.IsNullOrEmpty(Token)) { resp.Dispose(); resp = await Http.SendAsync(Gh(url, accept, false)); }
        return resp;
    }

    /// <summary>Neuestes Release eines GitHub-Repositories (Quelle "github:Besitzer/Repository").</summary>
    static async Task<UpdateInfo> GithubLatest(string repo)
    {
        using var resp = await GhSend($"https://api.github.com/repos/{repo}/releases/latest", "application/vnd.github+json");
        if (resp.StatusCode == HttpStatusCode.NotFound) throw new Exception("Repository oder Release nicht gefunden. Bei privaten Repositories ist ein Zugriffstoken mit Lesezugriff nötig.");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new Exception("Das Zugriffstoken ist ungültig oder abgelaufen.");
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        body = System.Text.RegularExpressions.Regex.Replace(body, @"[#*`]", "").Trim();
        var info = new UpdateInfo { Version = (root.GetProperty("tag_name").GetString() ?? "").TrimStart('v', 'V'), Notes = body.Length > 700 ? body[..700] + " …" : body };
        if (root.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? ""; var url = a.GetProperty("url").GetString() ?? "";
                if (name.Equals("FritzNetMonitor-Setup.exe", StringComparison.OrdinalIgnoreCase)) info.AssetApi = url;
                else if (name.Equals("FritzNetMonitor-Portable.zip", StringComparison.OrdinalIgnoreCase)) info.PortableApi = url;
            }
        return info;
    }

    /// <summary>Testhilfe (--update-test mit FNM_UPDATE_DL=1): lädt das Portable-ZIP des neuesten GitHub-Releases und meldet die Größe.</summary>
    public static async Task<string> SelfTestDownloadAsync(string source)
    {
        try
        {
            var info = await GithubLatest(Normalize(source).Substring(7).Trim().Trim('/'));
            var bytes = await GhDownload(info.PortableApi);
            return $"release={info.Version}; portable={bytes.Length} Bytes; zip={(bytes.Length > 4 && bytes[0] == 'P' && bytes[1] == 'K')}";
        }
        catch (Exception ex) { return "FEHLER " + ex.Message; }
    }

    static async Task<byte[]> GhDownload(string api)
    {
        using var resp = await GhSend(api, "application/octet-stream");
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync();
    }

    /// <summary>Eine Repository-Adresse wie https://github.com/Besitzer/Repository gilt als Quelle „github:Besitzer/Repository“.</summary>
    public static string Normalize(string source)
    {
        source = source.Trim();
        var m = System.Text.RegularExpressions.Regex.Match(source, @"^https?://(?:www\.)?github\.com/([^/\s]+)/([^/\s#?]+?)(?:\.git)?/?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? $"github:{m.Groups[1].Value}/{m.Groups[2].Value}" : source;
    }

    public static async Task<(UpdateInfo? info, string source, string? error)> CheckAsync(string source)
    {
        source = Normalize(source);
        if (source.Length == 0) return (null, source, "Keine Update-Quelle eingetragen.");
        if (!AppEnv.InternetUp && (source.StartsWith("github:", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return (null, source, "Kein Internet – die Prüfung auf Updates wird später nachgeholt.");
        try
        {
            if (source.StartsWith("github:", StringComparison.OrdinalIgnoreCase))
            {
                var gi = await GithubLatest(source.Substring(7).Trim().Trim('/'));
                if (!Version.TryParse(gi.Version, out var gv)) return (null, source, "Der Release-Tag ist keine Versionsnummer: " + gi.Version);
                return (gv > Current ? gi : null, source, null);
            }
            string json;
            if (source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                json = await Http.GetStringAsync(source.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? source : source.TrimEnd('/') + "/version.json");
            else
            {
                var f = Directory.Exists(source) ? Path.Combine(source, "version.json") : source;
                if (!File.Exists(f)) return (null, source, "version.json nicht gefunden: " + f);
                json = await File.ReadAllTextAsync(f);
                source = Path.GetDirectoryName(f)!;
            }
            var info = JsonSerializer.Deserialize<UpdateInfo>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (info == null || !Version.TryParse(info.Version, out var v)) return (null, source, "version.json ist ungültig.");
            return (v > Current ? info : null, source, null);
        }
        catch (Exception ex) { return (null, source, ex.Message); }
    }

    /// <summary>Setup beschaffen (kopieren/herunterladen) und starten. Rückgabe false bei Fehler.</summary>
    public static async Task<string?> FetchAndStartAsync(UpdateInfo info, string source)
    {
        source = Normalize(source);
        try
        {
            if (source.StartsWith("github:", StringComparison.OrdinalIgnoreCase))
            {
                var gdir = Path.Combine(Path.GetTempPath(), "FritzNetMonitor-Update");
                try { if (Directory.Exists(gdir)) Directory.Delete(gdir, true); } catch { }
                Directory.CreateDirectory(gdir);
                if (info.PortableApi.Length > 0 && !AppEnv.Portable)
                {
                    // leises Update: neue EXE entpacken und mit --setup --silent starten (ohne Assistent, Daten bleiben erhalten)
                    var zip = Path.Combine(gdir, "update.zip");
                    await File.WriteAllBytesAsync(zip, await GhDownload(info.PortableApi));
                    var nd = Path.Combine(gdir, "new"); ZipFile.ExtractToDirectory(zip, nd, true);
                    var exe = Path.Combine(nd, "FritzNetMonitor.exe");
                    if (File.Exists(exe)) { Process.Start(new ProcessStartInfo(exe, "--setup --silent") { UseShellExecute = false, WorkingDirectory = nd }); return null; }
                }
                if (info.AssetApi.Length == 0) return "Im Release fehlt die Datei FritzNetMonitor-Setup.exe.";
                var gs = Path.Combine(gdir, "FritzNetMonitor-Setup.exe");
                await File.WriteAllBytesAsync(gs, await GhDownload(info.AssetApi));
                Process.Start(new ProcessStartInfo(gs) { UseShellExecute = true });
                return null;
            }
            var dir = Path.Combine(Path.GetTempPath(), "FritzNetMonitor-Update"); Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, "FritzNetMonitor-Setup.exe");
            if (info.Setup.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var url = info.Setup.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? info.Setup : source.Substring(0, source.LastIndexOf('/') + 1).Replace("version.json", "") + info.Setup;
                if (!source.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !info.Setup.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) url = source.TrimEnd('/') + "/" + info.Setup;
                await File.WriteAllBytesAsync(target, await Http.GetByteArrayAsync(url));
            }
            else File.Copy(Path.IsPathRooted(info.Setup) ? info.Setup : Path.Combine(source, info.Setup), target, true);
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }
}

public partial class MainWindow
{
    /// <summary>Beim Start (höchstens alle 12 Stunden) leise prüfen; bei neuer Version nachfragen.</summary>
    async void AutoUpdateCheck()
    {
        var s = AppSettingsStore.Current;
        if (_demo || AppEnv.Portable || !s.UpdateCheck || s.UpdateSource.Length == 0 || DateTime.Now - s.LastUpdateCheck < TimeSpan.FromHours(12)) return;
        s.LastUpdateCheck = DateTime.Now; AppSettingsStore.Save();
        var (info, src, _) = await Updater.CheckAsync(s.UpdateSource);
        if (info != null) await OfferUpdate(info, src);
    }

    async Task OfferUpdate(UpdateInfo info, string src)
    {
        var msg = $"Eine neue Version ist verfügbar: {info.Version} (installiert: {Updater.Current.ToString(3)}).\n" + (info.Notes.Length > 0 ? "\n" + info.Notes + "\n" : "") + "\nJetzt installieren? Die App wird dafür beendet und danach neu gestartet.";
        if (MessageBox.Show(this, msg, "Update verfügbar", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
        var err = await Updater.FetchAndStartAsync(info, src);
        if (err != null) { MessageBox.Show(this, "Update fehlgeschlagen: " + err, "Update", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        Tray.Exiting = true; Application.Current.Shutdown();
    }

    public async void CheckUpdateNow()
    {
        var s = AppSettingsStore.Current;
        var (info, src, err) = await Updater.CheckAsync(s.UpdateSource);
        if (AppEnv.Portable && err == null && info != null) { MessageBox.Show(this, $"Neue Version {info.Version} verfügbar. Im portablen Modus bitte die Datei FritzNetMonitor.exe im Programmordner durch die neue ersetzen (Daten bleiben erhalten).", "Update", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (err != null) { MessageBox.Show(this, "Update-Prüfung nicht möglich: " + err, "Update", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (info == null) { MessageBox.Show(this, $"Sie haben die neueste Version ({Updater.Current.ToString(3)}).", "Update", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        await OfferUpdate(info, src);
    }
}
