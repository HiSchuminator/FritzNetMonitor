using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace FritzNetMonitor;

/// <summary>Sicherung des Raumplans in einem privaten GitHub-Repository – verschlüsselt (AES-256-GCM wie beim Umzugspaket).
/// GitHub sieht nur die verschlüsselte Datei. Token und Paketkennwort liegen im Windows-Tresor dieses Kontos und gehören nicht ins Umzugspaket:
/// auf einem anderen Rechner müssen beide neu eingegeben werden. Es wird nie ohne Rückfrage hochgeladen.</summary>
public static class PlanCloud
{
    static string TokenTarget => AppEnv.ProfilePrefix + "plancloud-token";
    static string PwTarget => AppEnv.ProfilePrefix + "plancloud-pw";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };

    public static event Action? Changed;
    public static void NotifyChanged() => Changed?.Invoke();

    public static bool ValidRepo(string repo) => Regex.IsMatch(repo ?? "", @"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/(?!\.{1,2}$)[A-Za-z0-9_.-]{1,100}$");
    static string Machine => string.Concat(Environment.MachineName.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
    static string RemoteDir => "raumplan";
    static string RemoteName => $"{Machine}-{(AppEnv.Profile.Length == 0 ? "Standard" : new string(AppEnv.Profile.Where(char.IsLetterOrDigit).ToArray()))}.fnmx";

    public static bool Configured => ValidRepo(AppSettingsStore.Current.PlanCloudRepo) && !string.IsNullOrEmpty(Safe(() => SecretStore.Read(TokenTarget)));
    static string? Safe(Func<string?> f) { try { return SecretStore.IsLocked ? null : f(); } catch { return null; } }

    // ---------- Paket (öffentlich für Tests) ----------
    /// <summary>Prüfsumme über Plan, Bilder und Raumzuordnungen: ändert sich, sobald sich am Plan etwas ändert.</summary>
    public static string Fingerprint(string dir)
    {
        using var h = SHA256.Create(); var sb = new StringBuilder();
        foreach (var f in Files(dir)) sb.Append(f.Rel).Append(':').Append(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.Full)))).Append(';');
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    static List<(string Rel, string Full)> Files(string dir)
    {
        var l = new List<(string, string)>();
        foreach (var n in new[] { "plan.json", "meta.json" }) { var p = Path.Combine(dir, n); if (File.Exists(p)) l.Add((n, p)); }
        var pd = Path.Combine(dir, "plans");
        if (Directory.Exists(pd)) foreach (var f in Directory.GetFiles(pd).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) l.Add(("plans/" + Path.GetFileName(f), f));
        return l;
    }

    public static byte[] Pack(string dir, string password)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true)) foreach (var (rel, full) in Files(dir)) z.CreateEntryFromFile(full, rel, CompressionLevel.Optimal);
        var meta = JsonSerializer.Serialize(new Transfer.Meta(Environment.MachineName, Environment.UserName, DateTime.Now, Updater.Current.ToString(3), AppEnv.Profile, false, 0));
        return Transfer.Encrypt(ms.ToArray(), password, meta);
    }

    /// <summary>Entschlüsselt und legt die Dateien in einen Zielordner (nur plan.json, meta.json und plans/NAME – nichts anderes, kein Pfad nach außen).</summary>
    public static int Unpack(byte[] file, string password, string targetDir)
    {
        var plain = Transfer.Decrypt(file, password); int n = 0;
        using var z = new ZipArchive(new MemoryStream(plain), ZipArchiveMode.Read);
        foreach (var e in z.Entries)
        {
            var rel = e.FullName.Replace('\\', '/');
            bool ok = rel is "plan.json" or "meta.json" || (rel.StartsWith("plans/") && rel.IndexOf('/', 6) < 0 && rel.Length > 6 && !rel.Contains(".."));
            if (!ok || e.Length == 0) continue;
            var target = Path.GetFullPath(Path.Combine(targetDir, rel));
            if (!target.StartsWith(Path.GetFullPath(targetDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); e.ExtractToFile(target, true); n++;
        }
        return n;
    }

    // ---------- GitHub ----------
    static HttpRequestMessage Req(HttpMethod m, string url, string token, string accept = "application/vnd.github+json")
    {
        var r = new HttpRequestMessage(m, url);
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        r.Headers.UserAgent.ParseAdd("FritzNetMonitor"); r.Headers.Accept.ParseAdd(accept); r.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return r;
    }

    /// <summary>Prüft Repository und Token: muss existieren, privat sein und Schreibrecht haben.</summary>
    public static async Task<string?> CheckAsync(string repo, string token)
    {
        if (!ValidRepo(repo)) return "Bitte das Repository als „Besitzer/Name“ angeben, z. B. MeinKonto/FritzNetMonitor-Daten.";
        try
        {
            using var resp = await Http.SendAsync(Req(HttpMethod.Get, $"https://api.github.com/repos/{repo}", token));
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound || resp.StatusCode == System.Net.HttpStatusCode.Unauthorized) return "Repository nicht gefunden oder Token ungültig. Das Token braucht Zugriff auf genau dieses Repository.";
            if (!resp.IsSuccessStatusCode) return "GitHub meldet: " + (int)resp.StatusCode;
            var j = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
            if (j?["private"]?.GetValue<bool>() != true) return "Das Repository ist öffentlich. Aus Sicherheitsgründen sichert die App nur in ein privates Repository – bitte auf GitHub auf „privat“ stellen.";
            if (j?["permissions"]?["push"]?.GetValue<bool>() != true) return "Das Token darf nicht schreiben. Es braucht für dieses Repository das Recht „Contents: Read and write“.";
            return null;
        }
        catch (Exception ex) { return "Keine Verbindung zu GitHub: " + ex.Message; }
    }

    public static async Task UploadAsync(string dir)
    {
        var s = AppSettingsStore.Current;
        var token = Safe(() => SecretStore.Read(TokenTarget)); var pw = Safe(() => SecretStore.Read(PwTarget));
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(pw)) throw new Exception("Zugangsdaten fehlen oder der Tresor ist gesperrt. Bitte „Einrichten …“ wählen.");
        var bad = await CheckAsync(s.PlanCloudRepo, token); if (bad != null) throw new Exception(bad);
        var data = Pack(dir, pw); var path = $"{RemoteDir}/{RemoteName}"; var url = $"https://api.github.com/repos/{s.PlanCloudRepo}/contents/{path}";
        string? sha = null;
        using (var g = await Http.SendAsync(Req(HttpMethod.Get, url, token)))
            if (g.IsSuccessStatusCode) sha = JsonNode.Parse(await g.Content.ReadAsStringAsync())?["sha"]?.ToString();
        var body = new JsonObject { ["message"] = $"Raumplan von {Environment.MachineName} {DateTime.Now:yyyy-MM-dd HH:mm}", ["content"] = Convert.ToBase64String(data) };
        if (sha != null) body["sha"] = sha;
        var put = Req(HttpMethod.Put, url, token); put.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var pr = await Http.SendAsync(put);
        if (!pr.IsSuccessStatusCode) throw new Exception("GitHub hat die Sicherung abgelehnt (" + (int)pr.StatusCode + "). " + Trim(await pr.Content.ReadAsStringAsync()));
        s.PlanCloudLastHash = Fingerprint(dir); s.PlanCloudLastUpload = DateTime.Now; AppSettingsStore.Save();
    }

    static string Trim(string s) { try { return JsonNode.Parse(s)?["message"]?.ToString() ?? ""; } catch { return ""; } }

    public static async Task<List<(string Name, long Size)>> ListAsync()
    {
        var s = AppSettingsStore.Current; var token = Safe(() => SecretStore.Read(TokenTarget)) ?? throw new Exception("Kein Token gespeichert. Bitte „Einrichten …“ wählen.");
        using var resp = await Http.SendAsync(Req(HttpMethod.Get, $"https://api.github.com/repos/{s.PlanCloudRepo}/contents/{RemoteDir}", token));
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return new();
        if (!resp.IsSuccessStatusCode) throw new Exception("GitHub meldet: " + (int)resp.StatusCode);
        var arr = JsonNode.Parse(await resp.Content.ReadAsStringAsync())?.AsArray() ?? new JsonArray();
        return arr.Select(x => (Name: x?["name"]?.ToString() ?? "", Size: x?["size"]?.GetValue<long>() ?? 0)).Where(x => x.Name.EndsWith(".fnmx", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public static async Task<byte[]> DownloadAsync(string name)
    {
        var s = AppSettingsStore.Current; var token = Safe(() => SecretStore.Read(TokenTarget)) ?? throw new Exception("Kein Token gespeichert.");
        if (name.Contains('/') || name.Contains('\\') || name.Contains("..")) throw new Exception("Ungültiger Dateiname.");
        using var resp = await Http.SendAsync(Req(HttpMethod.Get, $"https://api.github.com/repos/{s.PlanCloudRepo}/contents/{RemoteDir}/{Uri.EscapeDataString(name)}", token, "application/vnd.github.raw+json"));
        if (!resp.IsSuccessStatusCode) throw new Exception("GitHub meldet: " + (int)resp.StatusCode);
        return await resp.Content.ReadAsByteArrayAsync();
    }

    // ---------- Dialoge ----------
    /// <summary>Repository, Token und Paketkennwort eingeben und prüfen. Gibt true zurück, wenn gespeichert wurde.</summary>
    public static async Task<bool> SetupAsync(Window owner)
    {
        var s = AppSettingsStore.Current;
        var w = Dlg.Base(owner, "Raumplan auf GitHub sichern", 520); var p = new StackPanel { Margin = new Thickness(20) };
        p.Children.Add(new TextBlock { Text = "Der Plan wird verschlüsselt in ein PRIVATES GitHub-Repository hochgeladen. GitHub sieht nur die verschlüsselte Datei.\n\n1. Legen Sie auf GitHub ein privates Repository an (z. B. „FritzNetMonitor-Daten“).\n2. Erstellen Sie unter Settings → Developer settings → Fine-grained tokens ein Token nur für dieses Repository mit dem Recht „Contents: Read and write“.\n3. Tragen Sie beides hier ein. Token und Kennwort werden im Windows-Tresor dieses Kontos gespeichert, sie wandern nicht ins Umzugspaket.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        p.Children.Add(Dlg.Label("Repository (Besitzer/Name)")); var repo = new TextBox { Text = s.PlanCloudRepo.Length > 0 ? s.PlanCloudRepo : "HiSchuminator/FritzNetMonitor-Daten", Padding = new Thickness(6, 4, 6, 4) }; p.Children.Add(repo);
        p.Children.Add(Dlg.Label("Token (bleibt leer = gespeichertes behalten)")); var tok = new PasswordBox { Padding = new Thickness(4) }; p.Children.Add(tok); SecretDots.Mark(tok, SecretDots.Stored(TokenTarget));
        p.Children.Add(Dlg.Label("Kennwort für die Verschlüsselung (mindestens 8 Zeichen; ohne dieses Kennwort ist die Sicherung unbrauchbar)")); var pw1 = new PasswordBox { Padding = new Thickness(4) }; p.Children.Add(pw1); SecretDots.Mark(pw1, SecretDots.Stored(PwTarget));
        p.Children.Add(Dlg.Label("Kennwort wiederholen")); var pw2 = new PasswordBox { Padding = new Thickness(4) }; p.Children.Add(pw2);
        var err = new TextBlock { Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 6) }; p.Children.Add(err);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Dlg.Btn("Prüfen und speichern", true); var no = Dlg.Btn("Abbrechen", false, true);
        ok.Click += async (_, _) =>
        {
            var token = SecretDots.Val(tok).Length > 0 ? SecretDots.Val(tok) : Safe(() => SecretStore.Read(TokenTarget)) ?? "";
            if (token.Length == 0) { err.Text = "Bitte das Token eingeben."; return; }
            var havePw = !string.IsNullOrEmpty(Safe(() => SecretStore.Read(PwTarget)));
            if (SecretDots.Val(pw1).Length > 0 || !havePw)
            {
                if (SecretDots.Val(pw1).Length < 8) { err.Text = "Das Kennwort braucht mindestens 8 Zeichen."; return; }
                if (SecretDots.Val(pw1) != pw2.Password) { err.Text = "Die beiden Kennwörter sind nicht gleich."; return; }
            }
            ok.IsEnabled = false; err.Foreground = System.Windows.Media.Brushes.Gray; err.Text = "Prüfe Verbindung …";
            var bad = await CheckAsync(repo.Text.Trim(), token);
            ok.IsEnabled = true; err.Foreground = System.Windows.Media.Brushes.Firebrick;
            if (bad != null) { err.Text = bad; return; }
            try
            {
                if (SecretDots.Val(tok).Length > 0) SecretStore.Write(TokenTarget, SecretDots.Val(tok));
                if (SecretDots.Val(pw1).Length > 0) SecretStore.Write(PwTarget, SecretDots.Val(pw1));
            }
            catch (Exception ex) { err.Text = "Speichern im Tresor fehlgeschlagen: " + ex.Message; return; }
            s.PlanCloudRepo = repo.Text.Trim(); AppSettingsStore.Save(); w.DialogResult = true;
        };
        row.Children.Add(ok); row.Children.Add(no); p.Children.Add(row); w.Content = p;
        return w.ShowDialog() == true;
    }

    /// <summary>Drei Antworten: Ja, Nicht jetzt, Nie fragen. Rückgabe 0/1/2.</summary>
    static int Choice(Window owner, string title, string text, string a, string b, string c)
    {
        var w = Dlg.Base(owner, title, 480); var p = new StackPanel { Margin = new Thickness(20) }; int res = 1;
        p.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ba = Dlg.Btn(a, true); var bb = Dlg.Btn(b, false, true); var bc = Dlg.Btn(c);
        ba.Click += (_, _) => { res = 0; w.DialogResult = true; }; bb.Click += (_, _) => { res = 1; w.DialogResult = false; }; bc.Click += (_, _) => { res = 2; w.DialogResult = false; };
        row.Children.Add(ba); row.Children.Add(bb); row.Children.Add(bc); p.Children.Add(row); w.Content = p; w.ShowDialog(); return res;
    }

    /// <summary>Jetzt sichern (nach Rückfrage durch den Aufrufer). Richtet bei Bedarf zuerst ein.</summary>
    public static async Task BackupNowAsync(Window owner, bool quiet = false)
    {
        try
        {
            if (!Configured && !await SetupAsync(owner)) return;
            await UploadAsync(AppEnv.Dir);
            MessageBox.Show(owner, $"Der Raumplan ist verschlüsselt in „{AppSettingsStore.Current.PlanCloudRepo}“ gesichert ({RemoteDir}/{RemoteName}).", "Raumplan auf GitHub", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show(owner, "Die Sicherung auf GitHub ist fehlgeschlagen:\n" + ex.Message, "Raumplan auf GitHub", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    /// <summary>Nach Änderungen am Plan: höchstens einmal pro 12 Stunden fragen, ob gesichert werden soll.</summary>
    public static async Task AskIfChangedAsync(Window owner)
    {
        var s = AppSettingsStore.Current;
        if (AppEnv.Demo || !AppEnv.InternetUp || s.PlanCloudMode == "never" || PlanStore.F.Floors.Count == 0) return;
        if ((DateTime.Now - s.PlanCloudAskedAt).TotalHours < 12) return;
        if (Fingerprint(AppEnv.Dir) == s.PlanCloudLastHash) return;
        s.PlanCloudAskedAt = DateTime.Now; AppSettingsStore.Save();
        var r = Choice(owner, "Raumplan sichern?", "Der Raumplan hat sich geändert. Soll er verschlüsselt in Ihrem privaten GitHub-Repository gesichert werden?\n\n" + (Configured ? $"Ziel: {s.PlanCloudRepo}" : "Dafür ist eine einmalige Einrichtung nötig (Repository und Token)."), "Ja, sichern", "Nicht jetzt", "Nie fragen");
        if (r == 2) { s.PlanCloudMode = "never"; AppSettingsStore.Save(); MessageBox.Show(owner, "Die Nachfrage ist aus. Sie können sie im Raumplan unter „☁ GitHub“ wieder einschalten.", "Raumplan sichern", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (r == 0) await BackupNowAsync(owner);
    }

    /// <summary>Holt einen Stand von GitHub, fragt nach dem Kennwort und stellt Plan (und auf Wunsch Namen/Räume) wieder her. true = Plan wurde ersetzt.</summary>
    public static async Task<bool> RestoreAsync(Window owner)
    {
        try
        {
            if (!Configured && !await SetupAsync(owner)) return false;
            var list = await ListAsync();
            if (list.Count == 0) { MessageBox.Show(owner, "Im Repository liegt noch keine Sicherung.", "Raumplan von GitHub", MessageBoxButton.OK, MessageBoxImage.Information); return false; }
            string? pick = null;
            if (list.Count == 1) pick = list[0].Name;
            else
            {
                var cm = new ContextMenu { PlacementTarget = owner, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint }; var tcs = new TaskCompletionSource<string?>();
                foreach (var (name, size) in list) { var n = name; var mi = new MenuItem { Header = $"{name} ({size / 1024} KB)" }; mi.Click += (_, _) => tcs.TrySetResult(n); cm.Items.Add(mi); }
                cm.Closed += async (_, _) => { await Task.Delay(300); tcs.TrySetResult(null); }; cm.IsOpen = true; pick = await tcs.Task;
            }
            if (pick == null) return false;
            var data = await DownloadAsync(pick);
            var meta = Transfer.ReadMeta(data);
            var pw = Safe(() => SecretStore.Read(PwTarget)); byte[]? dummy = null;
            string tmp = Path.Combine(Path.GetTempPath(), "fnm-plan-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                int n = -1;
                if (!string.IsNullOrEmpty(pw)) { try { n = Unpack(data, pw, tmp); } catch (CryptographicException) { n = -1; } }
                if (n < 0)
                {
                    var ask = Prompt.Ask(owner, "Kennwort der Sicherung", $"Sicherung von {meta?.Machine ?? "?"} vom {meta?.Created:dd.MM.yyyy HH:mm}.\nKennwort für die Verschlüsselung:", "");
                    if (ask == null) return false;
                    try { n = Unpack(data, ask, tmp); } catch (CryptographicException) { MessageBox.Show(owner, "Falsches Kennwort oder beschädigte Datei.", "Raumplan von GitHub", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                }
                _ = dummy;
                if (n <= 0) { MessageBox.Show(owner, "Die Sicherung enthält keinen Raumplan.", "Raumplan von GitHub", MessageBoxButton.OK, MessageBoxImage.Information); return false; }
                var hasMeta = File.Exists(Path.Combine(tmp, "meta.json"));
                if (MessageBox.Show(owner, $"Raumplan auf den Stand von {meta?.Machine ?? "?"} ({meta?.Created:dd.MM.yyyy HH:mm}) zurücksetzen?\n\nDer jetzige Plan wird vorher gesichert.", "Raumplan von GitHub", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
                bool withMeta = hasMeta && MessageBox.Show(owner, "Auch die Gerätenamen und Raumzuordnungen aus der Sicherung übernehmen?\n\n(Ja = ersetzt die jetzigen; der bisherige Stand wird als Datei im Datenordner abgelegt.)", "Raumplan von GitHub", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
                PlanStore.Snapshot("vor-GitHub-Wiederherstellung");
                var dir = AppEnv.Dir;
                if (withMeta) { var cur = Path.Combine(dir, "meta.json"); if (File.Exists(cur)) File.Copy(cur, Path.Combine(dir, $"meta-vor-GitHub-{DateTime.Now:yyyyMMdd-HHmmss}.json"), true); File.Copy(Path.Combine(tmp, "meta.json"), cur, true); }
                if (Directory.Exists(Path.Combine(tmp, "plans"))) foreach (var f in Directory.GetFiles(Path.Combine(tmp, "plans"))) File.Copy(f, Path.Combine(PlanStore.ImageDir, Path.GetFileName(f)), true);
                File.Copy(Path.Combine(tmp, "plan.json"), Path.Combine(dir, "plan.json"), true);
                PlanStore.Reset();
                return true;
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }
        catch (Exception ex) { MessageBox.Show(owner, "Das Zurückholen von GitHub ist fehlgeschlagen:\n" + ex.Message, "Raumplan von GitHub", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
    }

    public static void RemoveCredentials()
    {
        try { SecretStore.Delete(TokenTarget); SecretStore.Delete(PwTarget); } catch { }
        var s = AppSettingsStore.Current; s.PlanCloudLastHash = ""; AppSettingsStore.Save();
    }

    public static void ToggleAsk(Window owner)
    {
        var s = AppSettingsStore.Current; s.PlanCloudMode = s.PlanCloudMode == "never" ? "ask" : "never"; AppSettingsStore.Save();
        MessageBox.Show(owner, s.PlanCloudMode == "never" ? "Die Nachfrage ist aus." : "Die App fragt nach Änderungen am Plan wieder nach (höchstens alle 12 Stunden).", "Raumplan sichern", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
