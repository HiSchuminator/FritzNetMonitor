using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FritzNetMonitor;

/// <summary>Umzugspaket (*.fnmx): Einstellungen, Gerätenamen, Räume, Raumpläne, Kameras UND alle gespeicherten Kennwörter
/// in einer mit Kennwort verschlüsselten Datei (PBKDF2-SHA256, AES-256-GCM). Zum Einlesen auf einem anderen PC.</summary>
public static class Transfer
{
    const string Magic = "FNMX1";
    const int Iter = 300_000;
    public record Meta(string Machine, string User, DateTime Created, string Version, string Profile, bool History, int Secrets);

    // ---------- Verschlüsselung (öffentlich für Tests) ----------
    public static byte[] Encrypt(byte[] plain, string password, string meta)
    {
        var salt = RandomNumberGenerator.GetBytes(16); var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iter, HashAlgorithmName.SHA256, 32);
        var mb = Encoding.UTF8.GetBytes(meta); var ct = new byte[plain.Length]; var tag = new byte[16];
        using (var g = new AesGcm(key, 16)) g.Encrypt(nonce, plain, ct, tag, mb);
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes(Magic)); ms.Write(BitConverter.GetBytes(mb.Length)); ms.Write(mb);
        ms.Write(salt); ms.Write(nonce); ms.Write(tag); ms.Write(ct);
        return ms.ToArray();
    }

    /// <summary>Liest nur den (unverschlüsselten, aber beglaubigten) Kopf: Rechnername, Datum usw.</summary>
    public static Meta? ReadMeta(byte[] file)
    {
        try
        {
            if (file.Length < 9 || Encoding.ASCII.GetString(file, 0, 5) != Magic) return null;
            int len = BitConverter.ToInt32(file, 5); if (len < 0 || 9 + len > file.Length) return null;
            return JsonSerializer.Deserialize<Meta>(Encoding.UTF8.GetString(file, 9, len));
        }
        catch { return null; }
    }

    /// <summary>Entschlüsselt; bei falschem Kennwort oder beschädigter Datei wird eine CryptographicException ausgelöst.</summary>
    public static byte[] Decrypt(byte[] file, string password)
    {
        if (file.Length < 9 || Encoding.ASCII.GetString(file, 0, 5) != Magic) throw new InvalidDataException("Das ist kein FritzNetMonitor-Umzugspaket.");
        int len = BitConverter.ToInt32(file, 5); int o = 9;
        if (len < 0 || o + len + 44 > file.Length) throw new InvalidDataException("Die Datei ist beschädigt.");
        var mb = file[o..(o + len)]; o += len;
        var salt = file[o..(o + 16)]; o += 16; var nonce = file[o..(o + 12)]; o += 12; var tag = file[o..(o + 16)]; o += 16;
        var ct = file[o..];
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iter, HashAlgorithmName.SHA256, 32);
        var pt = new byte[ct.Length];
        using var g = new AesGcm(key, 16);
        g.Decrypt(nonce, ct, tag, pt, mb);
        return pt;
    }

    // ---------- Inhalt ----------
    /// <summary>Alle Kennwort-Ziele des aktuellen Profils (relativ zum Profil-Präfix, damit sie auch in einem anderen Profil funktionieren).</summary>
    static List<string> SecretTargets()
    {
        var targets = new List<string> { SecretStore.FritzTarget };
        try { targets.AddRange(CredentialStore.Load().DeviceCreds.Keys.Select(SecretStore.DeviceTarget)); } catch { }
        try { targets.AddRange(AppSettingsStore.Current.Cameras.Select(c => c.PwTarget)); } catch { }
        targets.Add(Updater.TokenTarget);
        return targets.Distinct().ToList();
    }

    static string Rel(string t) => t.StartsWith(AppEnv.ProfilePrefix) ? "P|" + t[AppEnv.ProfilePrefix.Length..] : "G|" + t;
    static string Abs(string r) => r.StartsWith("P|") ? AppEnv.ProfilePrefix + r[2..] : r[2..];

    public static int Export(string path, string password, bool withHistory)
    {
        if (SecretStore.IsLocked) throw new InvalidOperationException("Der Kennwort-Tresor ist gesperrt. Bitte zuerst mit dem Master-Kennwort entsperren.");
        var secrets = new Dictionary<string, string>();
        foreach (var t in SecretTargets()) { var v = SecretStore.Read(t); if (!string.IsNullOrEmpty(v)) secrets[Rel(t)] = v; }
        var tmp = Path.Combine(Path.GetTempPath(), "fnmx-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            Backup.Export(tmp, withHistory);
            using (var z = ZipFile.Open(tmp, ZipArchiveMode.Update))
            {
                var e = z.CreateEntry("secrets.json"); using var w = new StreamWriter(e.Open()); w.Write(JsonSerializer.Serialize(secrets));
            }
            var meta = new Meta(Environment.MachineName, Environment.UserName, DateTime.Now, Updater.Current.ToString(3), AppEnv.Profile, withHistory, secrets.Count);
            File.WriteAllBytes(path, Encrypt(File.ReadAllBytes(tmp), password, JsonSerializer.Serialize(meta)));
            return secrets.Count;
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>Spielt ein Umzugspaket ein. Rückgabe: Anzahl Dateien und Anzahl Kennwörter.</summary>
    public static (int Files, int Secrets) Import(string path, string password)
    {
        var plain = Decrypt(File.ReadAllBytes(path), password);
        var tmp = Path.Combine(Path.GetTempPath(), "fnmx-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            File.WriteAllBytes(tmp, plain);
            Dictionary<string, string> secrets;
            using (var z = ZipFile.OpenRead(tmp))
            {
                var se = z.GetEntry("secrets.json");
                secrets = se == null ? new() : JsonSerializer.Deserialize<Dictionary<string, string>>(new StreamReader(se.Open()).ReadToEnd()) ?? new();
            }
            int files = Backup.Import(tmp);
            int n = 0;
            foreach (var (r, v) in secrets) { if (r.Length < 3 || (r[0] != 'P' && r[0] != 'G')) continue; SecretStore.Write(Abs(r), v); n++; }
            return (files, n);
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    public static string FileName() => $"FritzNetMonitor-Umzug-{string.Concat(Environment.MachineName.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'))}-{DateTime.Now:yyyyMMdd}.fnmx";

    // ---------- Dialoge ----------
    static string? AskPassword(Window owner, string title, string text, bool confirm)
    {
        var w = Dlg.Base(owner, title, 480); var p = new StackPanel { Margin = new Thickness(20) };
        p.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        p.Children.Add(Dlg.Label(confirm ? "Kennwort für das Paket" : "Kennwort")); var a = new PasswordBox { Margin = new Thickness(0, 0, 0, 6) }; p.Children.Add(a);
        PasswordBox? b = null;
        if (confirm) { p.Children.Add(Dlg.Label("Kennwort wiederholen")); b = new PasswordBox { Margin = new Thickness(0, 0, 0, 6) }; p.Children.Add(b); }
        var err = new TextBlock { Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) }; p.Children.Add(err);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Dlg.Btn(confirm ? "Erstellen" : "Einlesen", true); var no = Dlg.Btn("Abbrechen", false, true);
        ok.Click += (_, _) =>
        {
            if (confirm && a.Password.Length < 8) { err.Text = "Bitte mindestens 8 Zeichen verwenden."; return; }
            if (confirm && a.Password != b!.Password) { err.Text = "Die beiden Kennwörter sind nicht gleich."; return; }
            if (a.Password.Length == 0) { err.Text = "Bitte das Kennwort eingeben."; return; }
            w.DialogResult = true;
        };
        row.Children.Add(ok); row.Children.Add(no); p.Children.Add(row); w.Content = p;
        a.Focus();
        return w.ShowDialog() == true ? a.Password : null;
    }

    public static void ExportInteractive(Window owner)
    {
        var hist = MessageBox.Show(owner, "Verlauf, Ereignisse und Geschwindigkeitstests mit ins Umzugspaket legen?\n\n(Einstellungen, Geräte, Namen, Räume, Raumpläne, Kameras und alle gespeicherten Kennwörter sind immer enthalten.)", "Umzugspaket erstellen", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (hist == MessageBoxResult.Cancel) return;
        var pw = AskPassword(owner, "Umzugspaket erstellen", "Das Paket enthält auch Ihre Kennwörter (FRITZ!Box, Geräte, Kameras) und wird deshalb verschlüsselt. Wählen Sie ein Kennwort, das Sie auf dem neuen PC eingeben können. Es wird nirgends gespeichert – ohne dieses Kennwort lässt sich das Paket nicht öffnen.", true);
        if (pw == null) return;
        var dlg = new SaveFileDialog { Title = "Umzugspaket speichern", Filter = "FritzNetMonitor-Umzugspaket (*.fnmx)|*.fnmx", FileName = FileName(), DefaultExt = ".fnmx" };
        if (dlg.ShowDialog(owner) != true) return;
        try
        {
            int n = Export(dlg.FileName, pw, hist == MessageBoxResult.Yes);
            MessageBox.Show(owner, $"Das Umzugspaket wurde gespeichert:\n{dlg.FileName}\n\nEnthalten: Einstellungen, Geräte, Räume, Kameras und {n} gespeicherte Kennwörter – verschlüsselt. Auf dem neuen PC: Einstellungen → Datensicherung → „Umzugspaket einlesen …“.", "Umzugspaket erstellen", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show(owner, "Das Umzugspaket konnte nicht erstellt werden: " + ex.Message, "Umzugspaket erstellen", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    public static void ImportInteractive(Window owner)
    {
        var dlg = new OpenFileDialog { Title = "Umzugspaket einlesen", Filter = "FritzNetMonitor-Umzugspaket (*.fnmx)|*.fnmx" };
        if (dlg.ShowDialog(owner) != true) return;
        try
        {
            var meta = ReadMeta(File.ReadAllBytes(dlg.FileName));
            if (meta == null) { MessageBox.Show(owner, "Das ist kein FritzNetMonitor-Umzugspaket.", "Umzugspaket einlesen", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            var info = $"Erstellt auf „{meta.Machine}“ am {meta.Created:dd.MM.yyyy HH:mm} (Version {meta.Version}, {meta.Secrets} Kennwörter).";
            var pw = AskPassword(owner, "Umzugspaket einlesen", info + "\n\nDie aktuellen Einstellungen, Namen, Räume und Kennwörter dieses Profils werden ersetzt; der bisherige Stand wird vorher als ZIP im Datenordner abgelegt. Danach startet die App neu.", false);
            if (pw == null) return;
            (int Files, int Secrets) r;
            try { r = Import(dlg.FileName, pw); }
            catch (CryptographicException) { MessageBox.Show(owner, "Das Kennwort ist falsch oder die Datei ist beschädigt. Es wurde nichts verändert.", "Umzugspaket einlesen", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            MessageBox.Show(owner, $"{r.Files} Dateien und {r.Secrets} Kennwörter wurden eingelesen (Paket von „{meta.Machine}“). Die App startet jetzt neu.", "Umzugspaket einlesen", MessageBoxButton.OK, MessageBoxImage.Information);
            var args = Environment.GetCommandLineArgs().Skip(1).Where(a => a != "--wizard").Select(a => a.Contains(' ') ? "\"" + a + "\"" : a);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, string.Join(' ', args)) { UseShellExecute = false });
            Tray.Exiting = true; Environment.Exit(0);
        }
        catch (Exception ex) { MessageBox.Show(owner, "Das Umzugspaket konnte nicht eingelesen werden: " + ex.Message, "Umzugspaket einlesen", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
