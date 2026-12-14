using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace FritzNetMonitor;

/// <summary>Sicherung und Wiederherstellung der Daten (Einstellungen, Namen/Räume, Raumpläne, optional Verlauf) als ZIP.
/// Kennwörter liegen im Windows-Tresor und sind nicht enthalten.</summary>
public static class Backup
{
    static readonly string[] Core = { "settings.json", "appsettings.json", "meta.json", "plan.json", "vendors.json" };
    static readonly string[] HistoryFiles = { "history.jsonl", "events.jsonl", "speed.jsonl", "daily.jsonl" };

    static bool Allowed(string rel)
    {
        rel = rel.Replace('\\', '/');
        if (rel.Contains("..") || Path.IsPathRooted(rel) || rel.StartsWith("/")) return false;
        if (rel == "backup.json") return true;
        if (Core.Contains(rel) || HistoryFiles.Contains(rel)) return true;
        if (rel.StartsWith("plans/") && rel.Length > 6) return true;
        if (rel.StartsWith("plan-sicherung/") && rel.Length > 15) return true;
        return AppEnv.Profile.Length == 0 && rel == "profiles.json";
    }

    public static void Export(string zipPath, bool withHistory)
    {
        var dir = AppEnv.Dir;
        if (File.Exists(zipPath)) File.Delete(zipPath);
        using var z = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var manifest = JsonSerializer.Serialize(new { app = "FritzNetMonitor", version = Updater.Current.ToString(3), created = DateTime.Now, profile = AppEnv.Profile, withHistory });
        var me = z.CreateEntry("backup.json"); using (var w = new StreamWriter(me.Open())) w.Write(manifest);
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(dir, f).Replace('\\', '/');
            if (rel.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || !Allowed(rel) || rel == "backup.json") continue;
            if (!withHistory && HistoryFiles.Contains(rel)) continue;
            z.CreateEntryFromFile(f, rel, CompressionLevel.Optimal);
        }
    }

    /// <summary>Spielt eine Sicherung ein; vorher wird der aktuelle Stand als ZIP im Datenordner abgelegt. Rückgabe: Anzahl Dateien.</summary>
    public static int Import(string zipPath)
    {
        using var z = ZipFile.OpenRead(zipPath);
        if (z.GetEntry("backup.json") == null && z.GetEntry("settings.json") == null && z.GetEntry("appsettings.json") == null)
            throw new InvalidDataException("Das ist keine FritzNetMonitor-Sicherung.");
        var dir = AppEnv.Dir;
        try { Export(Path.Combine(dir, $"Sicherung-vor-Import-{DateTime.Now:yyyyMMdd-HHmmss}.zip"), true); } catch { }
        int n = 0;
        foreach (var e in z.Entries)
        {
            var rel = e.FullName.Replace('\\', '/');
            if (e.Length == 0 && rel.EndsWith("/")) continue;
            if (!Allowed(rel) || rel == "backup.json") continue;
            var target = Path.GetFullPath(Path.Combine(dir, rel));
            if (!target.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, true); n++;
        }
        return n;
    }

    // ---------- Dialoge ----------
    public static void ExportInteractive(Window owner)
    {
        var withHist = MessageBox.Show(owner, "Verlauf, Ereignisse und Geschwindigkeitstests mit sichern?\n\n(Einstellungen, Gerätenamen, Räume und Raumpläne sind immer enthalten.)", "Sicherung erstellen", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (withHist == MessageBoxResult.Cancel) return;
        var dlg = new SaveFileDialog { Title = "Sicherung speichern", Filter = "ZIP-Datei (*.zip)|*.zip", FileName = $"FritzNetMonitor-Sicherung-{DateTime.Now:yyyyMMdd}.zip", DefaultExt = ".zip" };
        if (dlg.ShowDialog(owner) != true) return;
        try
        {
            Export(dlg.FileName, withHist == MessageBoxResult.Yes);
            MessageBox.Show(owner, "Die Sicherung wurde gespeichert:\n" + dlg.FileName + "\n\nHinweis: Kennwörter sind nicht enthalten (sie liegen im Windows-Tresor). Auf einem neuen PC müssen sie neu eingegeben werden.", "Sicherung erstellen", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show(owner, "Die Sicherung ist fehlgeschlagen: " + ex.Message, "Sicherung erstellen", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    /// <summary>Wählt eine Sicherung, fragt nach, spielt sie ein und startet die App neu. Rückgabe: true, wenn die App neu startet.</summary>
    public static bool RestoreInteractive(Window owner, string? initialDir = null)
    {
        var dlg = new OpenFileDialog { Title = "Sicherung einspielen", Filter = "ZIP-Datei (*.zip)|*.zip" };
        if (initialDir != null && Directory.Exists(initialDir)) dlg.InitialDirectory = initialDir;
        if (dlg.ShowDialog(owner) != true) return false;
        if (MessageBox.Show(owner, "Die Sicherung überschreibt die aktuellen Einstellungen, Namen, Räume und Raumpläne dieses Profils.\n\nDer bisherige Stand wird vorher als ZIP im Datenordner abgelegt. Danach startet die App neu.\n\nFortfahren?", "Sicherung einspielen", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
        try
        {
            int n = Import(dlg.FileName);
            MessageBox.Show(owner, $"{n} Dateien wurden eingespielt. Die App startet jetzt neu.\n\nHinweis: Kennwörter sind nicht Teil der Sicherung und müssen ggf. neu eingegeben werden.", "Sicherung einspielen", MessageBoxButton.OK, MessageBoxImage.Information);
            var args = Environment.GetCommandLineArgs().Skip(1).Where(a => a != "--wizard").Select(a => a.Contains(' ') ? "\"" + a + "\"" : a);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, string.Join(' ', args)) { UseShellExecute = false });
            Tray.Exiting = true; Environment.Exit(0);
            return true;
        }
        catch (Exception ex) { MessageBox.Show(owner, "Die Sicherung konnte nicht eingespielt werden: " + ex.Message, "Sicherung einspielen", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
    }
}
