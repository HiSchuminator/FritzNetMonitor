using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FritzNetMonitor;

/// <summary>Kamera-Werkzeuge: Erreichbarkeit (Ereignis bei Ausfall), neue Adresse über die MAC finden, Großansicht, Diagnose „Alles prüfen“.</summary>
public partial class MainWindow
{
    readonly HashSet<string> _camDown = new();
    readonly Dictionary<string, int> _camFails = new();
    DispatcherTimer? _camHealthTimer;

    static string NormMac(string? m) => new string((m ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    static (string Host, int Port) CamEndpoint(CamEntry c)
    {
        int port = 2020;
        if (Uri.TryCreate(c.Service, UriKind.Absolute, out var u) && u.Port > 0) port = u.Port;
        return (c.Ip, port);
    }

    static async Task<bool> TcpOpenAsync(string host, int port, int ms)
    {
        try
        {
            using var tcp = new TcpClient(); using var cts = new CancellationTokenSource(ms);
            await tcp.ConnectAsync(host, port, cts.Token); return true;
        }
        catch { return false; }
    }

    void InitCamTools()
    {
        if (AppEnv.Demo) return;
        _camHealthTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _camHealthTimer.Tick += (_, _) => _ = ProbeCamerasAsync();
        _camHealthTimer.Start();
        _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(20000); await ProbeCamerasAsync(); });
    }

    /// <summary>Alle 60 s prüfen, ob jede Kamera auf ihrem ONVIF-Anschluss antwortet. Nach zwei Fehlversuchen in Folge gilt sie als ausgefallen (Ereignis), bei Rückkehr gibt es ein zweites Ereignis.</summary>
    async Task ProbeCamerasAsync()
    {
        var cams = AppSettingsStore.Current.Cameras.ToList(); if (cams.Count == 0) return;
        var res = await Task.WhenAll(cams.Select(async c => { var (h, p) = CamEndpoint(c); return (c, ok: await TcpOpenAsync(h, p, 2500)); }));
        foreach (var (c, ok) in res) NoteCam(c, ok, "keine Antwort auf Port " + CamEndpoint(c).Port + " (Strom, WLAN oder Adresse prüfen)");
    }

    void NoteCam(CamEntry c, bool ok, string reason)
    {
        bool changed = false;
        if (ok)
        {
            _camFails[c.Id] = 0;
            if (_camDown.Remove(c.Id)) { changed = true; EventLog.Add("Kamera", $"Kamera „{c.DisplayName}“ ({c.Ip}) ist wieder erreichbar", false); Tray.Notify("Kamera wieder erreichbar", $"„{c.DisplayName}“ ({c.Ip}) antwortet wieder.", false); AppEnv.Log($"Kamera {c.DisplayName} ({c.Ip}): wieder erreichbar"); }
        }
        else
        {
            var n = _camFails.GetValueOrDefault(c.Id) + 1; _camFails[c.Id] = n;
            if (n >= 2 && _camDown.Add(c.Id)) { changed = true; EventLog.Add("Kamera", $"Kamera „{c.DisplayName}“ ({c.Ip}) nicht erreichbar: {reason}", true); Tray.Notify("Kamera nicht erreichbar", $"„{c.DisplayName}“ ({c.Ip}) antwortet nicht.", true); AppEnv.Log($"Kamera {c.DisplayName} ({c.Ip}): nicht erreichbar – {reason}"); }
        }
        if (changed) { UpdateCameras(); UpdateNavBadges(); }
    }

    /// <summary>Hat die FRITZ!Box einer Kamera eine neue Adresse gegeben, übernimmt die App sie (Zuordnung über die MAC-Adresse, die beim ersten Mal gemerkt wird).</summary>
    void FollowCameraAddresses()
    {
        var cams = AppSettingsStore.Current.Cameras; if (cams.Count == 0 || _netAll.Count == 0) return;
        bool save = false;
        foreach (var c in cams)
        {
            if (c.Mac.Length == 0)
            {
                var d = _netAll.FirstOrDefault(x => x.Ip == c.Ip && NormMac(x.Mac).Length > 0);
                if (d != null) { c.Mac = NormMac(d.Mac); save = true; AppEnv.Log($"Kamera {c.DisplayName}: MAC-Adresse gemerkt ({c.Mac[..6]}…)"); }
                continue;
            }
            var m = _netAll.FirstOrDefault(x => NormMac(x.Mac) == c.Mac && x.Ip.Length > 0);
            if (m == null || m.Ip == c.Ip || cams.Any(o => o != c && o.Ip == m.Ip)) continue;
            string old = c.Ip; c.Ip = m.Ip; if (c.Service.Contains(old)) c.Service = c.Service.Replace(old, m.Ip);
            _camInfo.Remove(c.Id); _cam?.Images.Remove(c.Id); _camFails[c.Id] = 0; _camDown.Remove(c.Id); save = true;
            EventLog.Add("Kamera", $"Kamera „{c.DisplayName}“ hat eine neue Adresse: {old} → {m.Ip} (automatisch übernommen)", false);
            AppEnv.Log($"Kamera {c.DisplayName}: Adresse {old} → {m.Ip} (über MAC erkannt)");
            _ = SnapshotAsync(c, false);
        }
        if (save) { AppSettingsStore.Save(); UpdateCameras(); }
    }

    void ApplyCamInterval()
    {
        int s = AppSettingsStore.Current.CamIntervalSec;
        if (_camTimer == null) return;
        if (s > 0) { _camTimer.Interval = TimeSpan.FromSeconds(s); _camTimer.Start(); } else _camTimer.Stop();
    }

    void ShowBigCam(CamEntry c)
    {
        if (_cam == null) return;
        var img = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(8) };
        var info = new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(8, 0, 8, 8) };
        var w = new Window { Title = c.DisplayName, Owner = this, Width = 1100, Height = 700, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Brushes.Black };
        var g = new Grid(); g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var bar = new DockPanel { Background = Brushes.White };
        var btn = new Button { Content = "📸 Jetzt aktualisieren", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8) }; DockPanel.SetDock(btn, Dock.Right); btn.Click += (_, _) => _ = SnapshotAsync(c, true);
        bar.Children.Add(btn); bar.Children.Add(info);
        Grid.SetRow(bar, 1); g.Children.Add(img); g.Children.Add(bar); w.Content = g;
        void Sync() { if (_cam.Images.TryGetValue(c.Id, out var s)) img.Source = s; info.Text = _cam.Status.TryGetValue(c.Id, out var st) ? st : ""; }
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; int n = 0;
        t.Tick += (_, _) => { Sync(); if (++n % 5 == 0 && !AppEnv.Demo) _ = SnapshotAsync(c, false); }; w.Closed += (_, _) => t.Stop();
        Sync(); t.Start(); w.Show();
    }

    /// <summary>Prüft FRITZ!Box, Internet, Smart Home und alle Kameras und nennt bei Problemen die wahrscheinliche Ursache.</summary>
    async Task<string> DiagnoseAsync()
    {
        var sb = new StringBuilder();
        string ver = (System.Diagnostics.FileVersionInfo.GetVersionInfo(Environment.ProcessPath ?? "").ProductVersion ?? "").Split('+')[0];
        sb.AppendLine($"Prüfung vom {DateTime.Now:dd.MM.yyyy HH:mm:ss} · Version {ver}");
        int bad = 0;
        void Ok(string t) { sb.AppendLine("✔ " + t); AppEnv.Log("Diagnose ok: " + t); }
        void No(string t, string hint = "") { bad++; sb.AppendLine("✘ " + t); if (hint.Length > 0) sb.AppendLine("     → " + hint); AppEnv.Log("Diagnose Problem: " + t + (hint.Length > 0 ? " | " + hint : "")); }
        void Note(string t) { sb.AppendLine("ℹ " + t); }

        if (AppEnv.Demo) { Note("Demo-Modus: Es gibt keine echte FRITZ!Box, deshalb sind hier keine Prüfungen möglich."); return sb.ToString(); }
        if (_client == null) No("Keine Verbindung zur FRITZ!Box eingerichtet.", "Unter „Einstellungen“ Adresse (meist fritz.box), Benutzer und Kennwort eintragen.");
        else
        {
            try { var sw = System.Diagnostics.Stopwatch.StartNew(); var d = await _client.GetNetworkDevicesAsync(); Ok($"FRITZ!Box antwortet ({sw.ElapsedMilliseconds} ms): {d.Count} Geräte, {d.Count(x => x.IsOnline)} online."); }
            catch (Exception ex) { No("FRITZ!Box antwortet nicht: " + ex.Message, "Ist der PC im Heimnetz? Stimmen Adresse, Benutzer und Kennwort?"); }
            try { var w = await _client.GetWanAsync(); if (w.Connected) Ok("Internet ist verbunden."); else No("Die FRITZ!Box meldet: keine Internetverbindung.", "Kabel, Modem und Störungsmeldungen des Anbieters prüfen."); }
            catch (Exception ex) { No("Internetstatus nicht abrufbar: " + ex.Message); }
            try
            {
                var z = await _client.GetSmartDevicesAsync(); var off = z.Where(x => !x.IsPresent).ToList(); var low = z.Where(x => x.BatteryLow).ToList();
                if (z.Count == 0) Note("Keine Smart-Home-Geräte angelernt.");
                else if (off.Count == 0 && low.Count == 0) Ok($"Smart Home: {z.Count} Geräte, alle erreichbar, Batterien in Ordnung.");
                else { if (off.Count > 0) No($"Smart Home: {off.Count} Gerät(e) nicht erreichbar: {string.Join(", ", off.Take(4).Select(x => x.DisplayName))}", "Batterie, Funkreichweite oder Strom prüfen."); if (low.Count > 0) No($"Smart Home: Batterie schwach bei {string.Join(", ", low.Take(4).Select(x => x.DisplayName))}", "Batterie wechseln."); }
            }
            catch (Exception ex) { No("Smart Home nicht abrufbar: " + ex.Message); }
        }

        // Was braucht Internet, was nicht
        {
            var st = AppSettingsStore.Current; bool net = AppEnv.InternetUp;
            sb.AppendLine(); sb.AppendLine("Internet und Heimnetz:");
            sb.AppendLine(net ? "  Internet ist da: alle Funktionen sind nutzbar." : $"  Kein Internet (seit {AppEnv.InternetDownSince:HH:mm}). Alles im Heimnetz funktioniert weiter: Box, Smart Home, Kameras, Heizung, Strom, Protokoll, diese Prüfung.");
            if (!net) sb.AppendLine("  Pausiert bis das Internet zurück ist: Update-Suche, Geschwindigkeitstest, GitHub-Sicherung, Herstellernamen der Geräte.");
            if (st.PhoneAlerts) sb.AppendLine(PhoneAlert.IsLanServer(st.NtfyServer) ? "  Handy-Warnungen: ntfy-Server im Heimnetz – funktionieren auch ohne Internet." : net ? "  Handy-Warnungen: laufen über das Internet; bei einem Ausfall werden sie gesammelt und danach nachgesendet. Ein ntfy-Server im Heimnetz würde auch dann sofort senden." : "  Handy-Warnungen: werden gesammelt und nach der Rückkehr des Internets nachgesendet.");
            if (st.OllamaModel.Length > 0)
            {
                try { using var cts = new CancellationTokenSource(3000); var ms = await Ollama.ModelsAsync(); if (ms.Any(m => m.Name == st.OllamaModel)) Ok($"Lokale KI bereit ({st.OllamaModel}) – arbeitet ohne Internet."); else No($"Das KI-Modell „{st.OllamaModel}“ ist in Ollama nicht installiert.", "Unter „Analyse → KI-Auswertung“ ein vorhandenes Modell wählen."); }
                catch { No("Die lokale KI (Ollama) ist nicht erreichbar.", "Ollama starten (" + Ollama.BaseUrl + "). Ein einmal geladenes Modell braucht kein Internet."); }
            }
        }

        var cams = AppSettingsStore.Current.Cameras.ToList();
        if (cams.Count == 0) Note("Keine Kamera eingerichtet.");
        else
        {
            if (Onvif.FindFfmpeg() == null) No("ffmpeg fehlt.", "Tapo-Kameras liefern Standbilder nur über den Videostrom. Installation: PowerShell → winget install Gyan.FFmpeg, danach die App neu starten.");
            else Ok("ffmpeg ist vorhanden (Standbilder aus dem Videostrom möglich).");
            foreach (var c in cams) await DiagnoseCamAsync(c, Ok, No);
        }
        int errs = 0; try { errs = System.IO.File.ReadLines(System.IO.Path.Combine(AppEnv.Dir, "debug.log")).Take(300).Count(l => l.Contains("fehlgeschlagen") && DateTime.TryParse(l.Length >= 19 ? l[..19] : "", out var t) && t > DateTime.Now.AddHours(-1)); } catch { }
        if (errs > 0) Note($"Im Protokoll stehen {errs} Fehlermeldungen aus der letzten Stunde (Filter „Fehler und Probleme“).");
        sb.AppendLine(); sb.AppendLine(bad == 0 ? "Ergebnis: Alles in Ordnung." : $"Ergebnis: {bad} Problem(e) gefunden – Hinweise stehen jeweils darunter.");
        return sb.ToString();
    }

    async Task DiagnoseCamAsync(CamEntry c, Action<string> ok, Action<string, string> no)
    {
        var (host, port) = CamEndpoint(c); string n = $"Kamera „{c.DisplayName}“ ({c.Ip})";
        if (!await TcpOpenAsync(host, port, 2500))
        {
            var d = _netAll.FirstOrDefault(x => x.Ip == c.Ip);
            var other = c.Mac.Length > 0 ? _netAll.FirstOrDefault(x => NormMac(x.Mac) == c.Mac && x.Ip != c.Ip && x.Ip.Length > 0) : null;
            if (other != null) no($"{n} antwortet nicht – die FRITZ!Box meldet sie aber unter {other.Ip}.", "Die App übernimmt die neue Adresse beim nächsten Aktualisieren automatisch.");
            else if (d == null) no($"{n} antwortet nicht, und die FRITZ!Box kennt kein Gerät mit dieser Adresse.", "Die Adresse ist falsch oder hat sich geändert: in der FRITZ!Box unter Heimnetz → Netzwerk nachsehen, dann unter ⋯ → Bearbeiten ändern.");
            else if (!d.IsOnline) no($"{n} ist laut FRITZ!Box offline.", "Strom, WLAN-Empfang oder Standby der Kamera prüfen (in der Tapo-App nachsehen).");
            else no($"{n} ist im Netz, aber Port {port} ist zu.", "In der Tapo-App unter Einstellungen → Erweitert das Kamerakonto einschalten (bei Akku-/Solarkameras ist das nicht möglich).");
            return;
        }
        var pw = SecretStore.Read(c.PwTarget) ?? "";
        if (c.User.Length == 0 || pw.Length == 0) { no($"{n} ist erreichbar, aber es fehlen Benutzername oder Kennwort.", "⋯ → Bearbeiten und das Kamerakonto eintragen."); return; }
        try
        {
            var t = Onvif.InfoAsync(c.Service.Length > 0 ? c.Service : $"http://{c.Ip}:2020/onvif/device_service", c.User, pw);
            if (await Task.WhenAny(t, Task.Delay(12000)) != t) { no($"{n} antwortet zu langsam (über 12 s).", "WLAN-Empfang der Kamera prüfen."); return; }
            var i = await t;
            ok($"{n}: Anmeldung klappt ({i.Manufacturer} {i.Model}, Firmware {i.Firmware}).");
        }
        catch (Exception ex) when (ex.Message.StartsWith("Anmeldung")) { no($"{n}: Anmeldung abgelehnt.", "Benutzername oder Kennwort des Kamerakontos stimmen nicht (nicht der Tapo-Cloud-Login)."); }
        catch (Exception ex) { no($"{n}: Abfrage fehlgeschlagen – {ex.Message}", "Ist ONVIF in der Kamera eingeschaltet?"); }
    }
}

public partial class MainWindow
{
    /// <summary>Testhilfe (--render-test --demo): baut alle Seiten mehrfach neu auf und prüft, ob dabei ein Fehler auftritt (Ergebnis: %TEMP%\render-test.txt). Fängt Fehler wie „logisches untergeordnetes Element“ vor der Auslieferung.</summary>
    async void RenderTest()
    {
        var sb = new StringBuilder(); int bad = 0;
        void R(string n, Action a) { try { a(); } catch (Exception ex) { bad++; sb.AppendLine($"FAIL {n}: {ex.GetType().Name}: {ex.Message}"); } }
        string[] tabs = PageTitles.Keys.ToArray();
        for (int round = 1; round <= 4; round++)
        {
            R($"UpdatePlan #{round}", UpdatePlan);
            R($"UpdateCameras #{round}", UpdateCameras);
            R($"UpdateNavBadges #{round}", UpdateNavBadges);
            foreach (var t in tabs)
            {
                R($"Seite {t} #{round}", () => { SelectTab(t); UpdateLayout(); });
                await Task.Delay(120);
            }
            if (round == 2 && _cam != null) { _cam.GridMode = true; R("Kamera-Raster", UpdateCameras); _cam.GridMode = false; R("Kamera-Kacheln", UpdateCameras); }
        }
        try
        {
            var w = new Window { Content = new SettingsCheckView(RunSettingsCheck, null), Width = 860, Height = 700, Left = -3000, Top = 0, ShowInTaskbar = false }; w.Show(); await Task.Delay(800); w.UpdateLayout();
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); rtb.Render((System.Windows.Media.Visual)w.Content);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using (var fs = System.IO.File.Create(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "setcheck.png"))) enc.Save(fs);
            sb.AppendLine("Einstellungen prüfen: Fenster ok (" + RunSettingsCheck().Count + " Prüfpunkte)"); w.Close();
        }
        catch (Exception ex) { bad++; sb.AppendLine("FAIL Einstellungen prüfen: " + ex.Message); }
        try
        {
            var lw = new Window { Content = new DiagView(DiagnoseAsync), Left = -3000, Top = 0, ShowInTaskbar = false, Width = 1000, Height = 360 }; lw.Show(); await Task.Delay(800); lw.UpdateLayout();
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)lw.ActualWidth, (int)lw.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); rtb.Render((System.Windows.Media.Visual)lw.Content);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using (var fs = System.IO.File.Create(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "logwin.png"))) enc.Save(fs); lw.Close();
        }
        catch (Exception ex) { bad++; sb.AppendLine("FAIL Protokollfenster: " + ex.Message); }
        try { var s = await DiagnoseAsync(); sb.AppendLine("Diagnose (Demo): " + s.Split('\n').Length + " Zeilen"); } catch (Exception ex) { bad++; sb.AppendLine("FAIL Diagnose: " + ex.Message); }
        sb.Insert(0, $"{tabs.Length} Seiten, 4 Durchläufe: {(bad == 0 ? "ALLES OK" : bad + " Fehler")}\n");
        System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "render-test.txt"), sb.ToString());
        Application.Current.Shutdown();
    }
}
