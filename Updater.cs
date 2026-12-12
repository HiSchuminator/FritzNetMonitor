using System.Diagnostics;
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
}

/// <summary>Update-Prüfung: Quelle = Ordner/Netzfreigabe oder https-Adresse mit version.json. Installiert nur nach Rückfrage.</summary>
public static class Updater
{
    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task<(UpdateInfo? info, string source, string? error)> CheckAsync(string source)
    {
        source = source.Trim();
        if (source.Length == 0) return (null, source, "Keine Update-Quelle eingetragen.");
        try
        {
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
        try
        {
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
