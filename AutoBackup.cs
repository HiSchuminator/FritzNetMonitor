using System.IO;
using System.Windows;

namespace FritzNetMonitor;

/// <summary>Automatische Sicherung nach Zeitplan: eine ZIP pro Tag in einen frei wählbaren Ordner (z. B. NAS), die ältesten werden gelöscht.</summary>
public static class AutoBackup
{
    const string Prefix = "FritzNetMonitor-Auto-";

    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FritzNetMonitor-Sicherung");
    public static string Dir(AppSettings s) => s.AutoBackupDir.Length > 0 ? s.AutoBackupDir : DefaultDir;

    public static bool Due(AppSettings s, DateTime now) => s.AutoBackup && (now - s.LastAutoBackup).TotalHours >= 24;

    /// <summary>Schreibt eine Sicherung (erst unter temporärem Namen, dann umbenannt) und räumt alte auf. Rückgabe: Dateiname.</summary>
    public static string Run(AppSettings s, DateTime now)
    {
        var dir = Dir(s); Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{Prefix}{now:yyyyMMdd-HHmm}.zip");
        var tmp = file + ".tmp";
        try { Backup.Export(tmp, true); File.Move(tmp, file, true); }
        catch { try { File.Delete(tmp); } catch { } throw; }
        Prune(dir, s.AutoBackupKeep);
        return file;
    }

    /// <summary>Behält die neuesten <paramref name="keep"/> automatischen Sicherungen, fremde Dateien bleiben unberührt.</summary>
    public static int Prune(string dir, int keep)
    {
        keep = Math.Max(1, keep); int n = 0;
        var old = Directory.EnumerateFiles(dir, Prefix + "*.zip").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).Skip(keep).ToList();
        foreach (var f in old) { try { File.Delete(f); n++; } catch { } }
        return n;
    }

    public static string? Newest(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, Prefix + "*.zip").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).FirstOrDefault() : null;
}

public partial class MainWindow
{
    bool _autoBackupBusy; DateTime _autoBackupRetry;

    void CheckAutoBackup()
    {
        var s = AppSettingsStore.Current;
        if (AppEnv.Demo || _autoBackupBusy || DateTime.Now < _autoBackupRetry || !AutoBackup.Due(s, DateTime.Now)) return;
        _autoBackupBusy = true;
        _ = Task.Run(() =>
        {
            try
            {
                var f = AutoBackup.Run(s, DateTime.Now);
                Dispatcher.BeginInvoke(new Action(() => { s.LastAutoBackup = DateTime.Now; AppSettingsStore.Save(); AppEnv.Log("Automatische Sicherung: " + f); }));
            }
            catch (Exception ex)
            {
                _autoBackupRetry = DateTime.Now.AddHours(1);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    AppEnv.Log("Automatische Sicherung fehlgeschlagen: " + ex.Message);
                    EventLog.Add("Sicherung", "Automatische Sicherung fehlgeschlagen: " + ex.Message, true);
                    Tray.Notify("Sicherung fehlgeschlagen", ex.Message, true);
                }));
            }
            finally { _autoBackupBusy = false; }
        });
    }
}
