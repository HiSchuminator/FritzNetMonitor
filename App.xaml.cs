using System.Windows;
using System.Windows.Media;
namespace FritzNetMonitor;

public partial class App : Application
{
    public static bool Dark { get; private set; }
    static System.Threading.Mutex? _mutex; static System.Threading.EventWaitHandle? _showEvt;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains("--setup"))
        {
            // Installations-Assistent: ohne Hauptfenster (base.OnStartup würde MainWindow öffnen)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ApplyTheme(e.Args);
            if (e.Args.Contains("--silent")) SetupWizard.RunSilent();
            else SetupWizard.Run(e.Args.Contains("--dry"), e.Args.Contains("--fresh"));
            Shutdown(); return;
        }
        // Nur eine Instanz je Profil: eine zweite Instanz holt das vorhandene Fenster nach vorn und beendet sich
        bool testRun = e.Args.Any(x => x is "--plan-test" or "--demo" or "--transfer-test" or "--selftest" or "--heat-write-test" or "--camera-test" or "--wizard-test" or "--backup-test" or "--wol-test" or "--rule-test" or "--update-test" or "--wizard");
        if (!testRun)
        {
            int pi = Array.IndexOf(e.Args, "--profile");
            var prof = pi >= 0 && pi + 1 < e.Args.Length ? e.Args[pi + 1] : "default";
            var safe = new string(prof.Where(char.IsLetterOrDigit).ToArray());
            _mutex = new System.Threading.Mutex(true, "FritzNetMonitor.Instance." + safe, out bool first);
            _showEvt = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, "FritzNetMonitor.Show." + safe);
            if (!first) { _showEvt.Set(); ShutdownMode = ShutdownMode.OnExplicitShutdown; Shutdown(); return; }
            new System.Threading.Thread(() =>
            {
                while (_showEvt.WaitOne())
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        var w = MainWindow; if (w == null) return;
                        w.Show(); if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                        w.Activate(); w.Topmost = true; w.Topmost = false; w.Focus();
                    }));
            }) { IsBackground = true }.Start();
        }
        base.OnStartup(e);
        int ut = Array.IndexOf(e.Args, "--update-test");
        if (ut >= 0 && ut + 1 < e.Args.Length)
        {
            var (info, src, err) = Task.Run(() => Updater.CheckAsync(e.Args[ut + 1])).GetAwaiter().GetResult();
            var dl = Environment.GetEnvironmentVariable("FNM_UPDATE_DL") == "1" ? "; " + Task.Run(() => Updater.SelfTestDownloadAsync(e.Args[ut + 1])).GetAwaiter().GetResult() : "";
            System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "update-test.txt"), $"installed={Updater.Current}; new={(info?.Version ?? "none")}; source={src}; error={err}{dl}");
            Shutdown(); return;
        }
        if (e.Args.Contains("--rule-test")) { AppEnv.Demo = e.Args.Contains("--demo"); RuleTests.Run(); Shutdown(); return; }
        if (e.Args.Contains("--wol-test"))
        {
            // Nur mit erfundener MAC (02:...), die kein echtes Gerät hat: lokal mitlauschen und das Paket prüfen
            var res = new System.Text.StringBuilder();
            try
            {
                using var rx = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Any, 9));
                var got = new List<byte[]>(); var cts = new CancellationTokenSource(4000);
                var listen = Task.Run(async () => { try { while (true) got.Add((await rx.ReceiveAsync(cts.Token)).Buffer); } catch { } });
                Task.Run(() => DeviceId.WakeAsync("02:00:00:AA:BB:CC")).GetAwaiter().GetResult();
                listen.Wait(4500);
                bool ok = got.Count > 0 && got.All(p => p.Length == 102 && p.Take(6).All(b => b == 0xFF) && Enumerable.Range(0, 16).All(r => p.Skip(6 + r * 6).Take(6).SequenceEqual(new byte[] { 2, 0, 0, 0xAA, 0xBB, 0xCC })));
                res.AppendLine($"Pakete empfangen: {got.Count}; Format korrekt: {ok}");
            }
            catch (Exception ex) { res.AppendLine("FEHLER " + ex.Message); }
            System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wol-test.txt"), res.ToString());
            Shutdown(); return;
        }
        if (e.Args.Contains("--backup-test") && AppEnv.Profile == "bktest")
        {
            System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "backup-test.txt"), BackupSelfTest());
            Shutdown(); return;
        }
        if (e.Args.Contains("--plan-test") && AppEnv.Profile == "plantest")
        {
            var sb = new System.Text.StringBuilder(); var d = AppEnv.Dir;
            try
            {
                var plan = System.IO.Path.Combine(d, "plan.json");
                PlanStore.Reset(); PlanStore.F.Floors.Clear(); PlanStore.F.Floors.Add(new PlanFloor { Name = "EG", ImageFile = "eg.png", Pos = { ["k1"] = new PlanPos { X = .5, Y = .5 } } });
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(PlanStore.ImageDir, "eg.png"), new byte[] { 1, 2, 3 });
                PlanStore.Save(); PlanStore.Save();
                sb.AppendLine("Gespeichert: " + System.IO.File.Exists(plan));
                System.IO.File.Delete(plan); PlanStore.Reset();
                sb.AppendLine("Nach Löschen der Datei (fehlt) und Neuladen: " + PlanStore.F.Floors.Count + " Etage(n) (Wiederherstellung aus Tagessicherung), Datei wieder da: " + System.IO.File.Exists(plan));
                PlanStore.F.Floors.Clear(); PlanStore.Save();
                PlanStore.Reset(); sb.AppendLine("Leerer Plan überschreibt nicht: " + PlanStore.F.Floors.Count + " Etage(n) nach Neuladen");
                PlanStore.Snapshot("vor-Loeschen"); sb.AppendLine("Sicherungen: " + string.Join(", ", PlanStore.Backups().Select(b => b.Name)));
                PlanStore.F.Floors.Clear(); PlanStore.Save(true); PlanStore.Reset(); var afterDel = PlanStore.F.Floors.Count;
                sb.AppendLine("Bewusstes Löschen (allowEmpty) greift sofort: Datei leer = " + (System.IO.File.ReadAllText(plan).Contains("\"Floors\": []")));
                var bk = PlanStore.Backups().First(b => b.Name.Contains("vor-Loeschen")).Name; System.IO.File.Delete(System.IO.Path.Combine(PlanStore.ImageDir, "eg.png"));
                sb.AppendLine("Zurückholen: " + PlanStore.Restore(bk) + "; Etagen " + PlanStore.F.Floors.Count + "; Bild wieder da: " + System.IO.File.Exists(System.IO.Path.Combine(PlanStore.ImageDir, "eg.png")));
            }
            catch (Exception ex) { sb.AppendLine("FEHLER " + ex); }
            try
            {
                // GitHub-Paket: verschlüsseln, entschlüsseln, Prüfsumme, falsches Kennwort, bösartiges ZIP
                var fp1 = PlanCloud.Fingerprint(d); var pack = PlanCloud.Pack(d, "Testkennwort-1");
                var raw = System.Text.Encoding.Latin1.GetString(pack);
                var outDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "plan-unpack-test"); if (System.IO.Directory.Exists(outDir)) System.IO.Directory.Delete(outDir, true);
                int n = PlanCloud.Unpack(pack, "Testkennwort-1", outDir);
                sb.AppendLine($"Paket: {pack.Length} Byte; Klartext 'EG' in Datei: {raw.Contains("\"EG\"")}; entpackt: {n} Dateien; plan.json da: {System.IO.File.Exists(System.IO.Path.Combine(outDir, "plan.json"))}; Bild da: {System.IO.File.Exists(System.IO.Path.Combine(outDir, "plans", "eg.png"))}");
                try { PlanCloud.Unpack(pack, "falsch", outDir + "2"); sb.AppendLine("Falsches Kennwort: KEIN Fehler (schlecht)"); } catch (System.Security.Cryptography.CryptographicException) { sb.AppendLine("Falsches Kennwort abgelehnt: ja"); }
                PlanStore.F.Floors.Add(new PlanFloor { Name = "OG" }); PlanStore.Save();
                sb.AppendLine("Prüfsumme ändert sich nach Planänderung: " + (PlanCloud.Fingerprint(d) != fp1) + "; gleich ohne Änderung: " + (PlanCloud.Fingerprint(d) == PlanCloud.Fingerprint(d)));
                // bösartiges Paket: Pfade nach außen
                using var ms = new System.IO.MemoryStream();
                using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
                    foreach (var nm in new[] { "plan.json", "../evil.txt", "plans/../../evil2.txt", "plans/sub/x.png", "evil.exe" }) using (var w = new System.IO.StreamWriter(z.CreateEntry(nm).Open())) w.Write("x");
                var evil = Transfer.Encrypt(ms.ToArray(), "pw123456", "{}"); var evDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "plan-evil-test"); if (System.IO.Directory.Exists(evDir)) System.IO.Directory.Delete(evDir, true);
                int en = PlanCloud.Unpack(evil, "pw123456", evDir);
                sb.AppendLine($"Bösartiges Paket: {en} Datei(en) entpackt (erwartet 1); evil.txt außerhalb: {System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "evil.txt"))}");
                foreach (var x in new[] { outDir, outDir + "2", evDir }) try { System.IO.Directory.Delete(x, true); } catch { }
            }
            catch (Exception ex) { sb.AppendLine("FEHLER Paket " + ex); }
            try { System.IO.Directory.Delete(d, true); } catch { }
            System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "plan-test.txt"), sb.ToString());
            Shutdown(); return;
        }
        if (e.Args.Contains("--transfer-test") && AppEnv.Profile == "bktest")
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                var d = AppEnv.Dir; System.IO.Directory.CreateDirectory(d);
                System.IO.File.WriteAllText(System.IO.Path.Combine(d, "meta.json"), "ORIGINAL-META");
                SecretStore.Write(SecretStore.FritzTarget, "TESTKENNWORT-42");
                var f = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "transfer-test.fnmx");
                int n = Transfer.Export(f, "Paket-Kennwort-1", false);
                var raw = System.IO.File.ReadAllText(f, System.Text.Encoding.Latin1);
                sb.AppendLine($"Export: {n} Kennwort(er); Datei {new System.IO.FileInfo(f).Length} Bytes; Klartext-Kennwort in Datei: {raw.Contains("TESTKENNWORT-42")}; Name: {Transfer.FileName()}");
                System.IO.File.WriteAllText(System.IO.Path.Combine(d, "meta.json"), "GEAENDERT");
                SecretStore.Delete(SecretStore.FritzTarget);
                sb.AppendLine("Kennwort nach Löschen: " + (SecretStore.Read(SecretStore.FritzTarget) ?? "(leer)"));
                try { Transfer.Import(f, "falsch"); sb.AppendLine("Falsches Kennwort: KEIN Fehler (schlecht)"); } catch (System.Security.Cryptography.CryptographicException) { sb.AppendLine("Falsches Kennwort abgelehnt: ja"); }
                var r = Transfer.Import(f, "Paket-Kennwort-1");
                sb.AppendLine($"Import: {r.Files} Dateien, {r.Secrets} Kennwörter; meta={System.IO.File.ReadAllText(System.IO.Path.Combine(d, "meta.json"))}; Kennwort={SecretStore.Read(SecretStore.FritzTarget)}");
                SecretStore.Delete(SecretStore.FritzTarget); System.IO.File.Delete(f);
            }
            catch (Exception ex) { sb.AppendLine("FEHLER " + ex); }
            System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "transfer-test.txt"), sb.ToString());
            Shutdown(); return;
        }
        ApplyTheme(e.Args);
    }

    /// <summary>Testhilfe (nur im Profil "bktest"): Sicherung erstellen, Daten verändern, einspielen, vergleichen, Zip-Slip prüfen.</summary>
    static string BackupSelfTest()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            var d = AppEnv.Dir; System.IO.Directory.CreateDirectory(System.IO.Path.Combine(d, "plans"));
            System.IO.File.WriteAllText(System.IO.Path.Combine(d, "meta.json"), "ORIGINAL-META");
            System.IO.File.WriteAllText(System.IO.Path.Combine(d, "plans", "p1.json"), "ORIGINAL-PLAN");
            System.IO.File.WriteAllText(System.IO.Path.Combine(d, "history.jsonl"), "ORIGINAL-HIST");
            var zip = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bktest.zip");
            Backup.Export(zip, true);
            using (var z = System.IO.Compression.ZipFile.OpenRead(zip)) sb.AppendLine("Einträge: " + string.Join(", ", z.Entries.Select(x => x.FullName)));
            System.IO.File.WriteAllText(System.IO.Path.Combine(d, "meta.json"), "GEAENDERT");
            System.IO.File.Delete(System.IO.Path.Combine(d, "plans", "p1.json"));
            int n = Backup.Import(zip);
            sb.AppendLine($"Import: {n} Dateien; meta={System.IO.File.ReadAllText(System.IO.Path.Combine(d, "meta.json"))}; plan={(System.IO.File.Exists(System.IO.Path.Combine(d, "plans", "p1.json")) ? System.IO.File.ReadAllText(System.IO.Path.Combine(d, "plans", "p1.json")) : "FEHLT")}; hist={System.IO.File.ReadAllText(System.IO.Path.Combine(d, "history.jsonl"))}");
            sb.AppendLine("Sicherheitskopie vorhanden: " + System.IO.Directory.GetFiles(d, "Sicherung-vor-Import-*.zip").Length);
            // Zip-Slip und fremde Dateien
            var evil = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bkevil.zip");
            if (System.IO.File.Exists(evil)) System.IO.File.Delete(evil);
            using (var z = System.IO.Compression.ZipFile.Open(evil, System.IO.Compression.ZipArchiveMode.Create))
            {
                foreach (var nm in new[] { "backup.json", "../evil.txt", "..\\evil2.txt", "evil3.exe", "plans/../../evil4.txt" })
                    using (var w = new System.IO.StreamWriter(z.CreateEntry(nm).Open())) w.Write("x");
            }
            int n2 = Backup.Import(evil);
            var parent = System.IO.Path.GetDirectoryName(d)!;
            sb.AppendLine($"Bösartiges ZIP: {n2} Dateien extrahiert; evil.txt außerhalb={System.IO.File.Exists(System.IO.Path.Combine(parent, "evil.txt"))}; evil3.exe={System.IO.File.Exists(System.IO.Path.Combine(d, "evil3.exe"))}");
            try { Backup.Import(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "update-test.txt")); sb.AppendLine("Fremde Datei: KEIN Fehler (schlecht)"); } catch (Exception ex) { sb.AppendLine("Fremde Datei abgelehnt: " + ex.GetType().Name); }
        }
        catch (Exception ex) { sb.AppendLine("FEHLER " + ex); }
        return sb.ToString();
    }

    void ApplyTheme(string[] args)
    {
        var e = new { Args = args };
        var t = AppSettingsStore.Current.Theme;
        Dark = t == "dark" || e.Args.Contains("--dark") || (t == "auto" && SystemUsesDark());
        if (!Dark) return;
        void S(string key, string hex) => Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        S("Bg", "#0F1419"); S("Card", "#1A212B"); S("Line", "#262F3B"); S("Text", "#E5E7EB"); S("Muted", "#9CA3AF");
        S("GhostBg", "#263247"); S("Hover", "#222E42"); S("Sel", "#1E3A6B"); S("RowHover", "#1F2A3D"); S("RowSel", "#1E3A6B"); S("RowLine", "#243044");
        S("Paper", "#121B2A"); S("InputBg", "#0F1623"); S("SideBg", "#141A22"); S("Err", "#F87171");
    }

    static bool SystemUsesDark()
    {
        try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int v && v == 0; }
        catch { return false; }
    }
}
