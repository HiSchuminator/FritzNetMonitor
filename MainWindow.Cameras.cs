using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FritzNetMonitor;

public partial class MainWindow
{
    CamView? _cam; DispatcherTimer? _camTimer;
    readonly Dictionary<string, Onvif.CamInfo> _camInfo = new();
    readonly HashSet<string> _camBusy = new();

    void InitCameras()
    {
        _cam = new CamView();
        _cam.Cams = () => AppSettingsStore.Current.Cameras;
        _cam.Online = c => _netAll.FirstOrDefault(d => d.Ip == c.Ip) is { } d ? d.IsOnline : (bool?)null;
        _cam.Suspects = () => _netAll.Where(d => d.Ip.Length > 0 && Onvif.LooksLikeCamera(d)).ToList();
        _cam.DiscoverRequested = DiscoverCameras; _cam.AddManualRequested = AddCameraManual;
        _cam.SnapshotRequested = c => _ = SnapshotAsync(c, true); _cam.CredsRequested = c => EditCamCreds(c, true);
        _cam.PtzRequested = (c, p, t) => _ = PtzAsync(c, p, t); _cam.PtzHomeRequested = c => _ = PtzAsync(c, 0, 0);
        _cam.PrivacyRequested = (c, on) => _ = PrivacyAsync(c, on);
        _cam.RemoveRequested = RemoveCamera; _cam.CopyRequested = CopyStreamUrl;
        _cam.AddSuspect = d => AddCamera(new CamEntry { Id = d.Ip, Ip = d.Ip, Name = d.DisplayName, Service = $"http://{d.Ip}:2020/onvif/device_service", Room = d.Room }, true);
        _cam.Interval = AppSettingsStore.Current.CamIntervalSec; _cam.GridMode = AppSettingsStore.Current.CamGrid || Environment.GetCommandLineArgs().Contains("--cam-grid");
        _cam.IntervalChanged = s => { AppSettingsStore.Current.CamIntervalSec = s; AppSettingsStore.Save(); ApplyCamInterval(); AppEnv.Log("Kamera: Standbild-Abstand " + (s > 0 ? s + " s" : "nur auf Klick")); };
        _cam.GridChanged = g => { AppSettingsStore.Current.CamGrid = g; AppSettingsStore.Save(); UpdateCameras(); };
        _cam.BigRequested = ShowBigCam; _cam.Down = c => _camDown.Contains(c.Id);
        _camTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(5, AppSettingsStore.Current.CamIntervalSec)) };
        _camTimer.Tick += (_, _) => { if (Tabs.SelectedItem == CamTab) foreach (var c in AppSettingsStore.Current.Cameras.ToList()) _ = SnapshotAsync(c, false); };
        CamHost.Content = _cam; ApplyCamInterval(); InitCamTools(); UpdateCameras();
        // Beim Programmstart von jeder eingerichteten Kamera ein aktuelles Standbild holen (die Kameras antworten direkt, ohne FRITZ!Box-Anmeldung)
        if (!AppEnv.Demo) _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(1500); foreach (var c in AppSettingsStore.Current.Cameras.ToList()) _ = SnapshotAsync(c, false); });
    }

    void UpdateCameras()
    {
        if (_cam == null) return;
        if (AppEnv.Demo && AppSettingsStore.Current.Cameras.Count == 0)
        {
            AppSettingsStore.Current.Cameras.AddRange(new[] { new CamEntry { Id = "192.168.178.61", Ip = "192.168.178.61", Name = "Tapo C200 Eingang", Hardware = "C200", Room = "Flur" }, new CamEntry { Id = "192.168.178.62", Ip = "192.168.178.62", Name = "Tapo C210 Garten", Hardware = "C210", Room = "Garten" } });
            _cam.Images["192.168.178.61"] = CamView.DemoImage("Eingang", Color.FromRgb(60, 90, 140)); _cam.Images["192.168.178.62"] = CamView.DemoImage("Garten", Color.FromRgb(50, 110, 70));
            _cam.Status["192.168.178.61"] = "Standbild vom " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss"); _cam.Status["192.168.178.62"] = "Standbild vom " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss");
        }
        _cam.Interval = AppSettingsStore.Current.CamIntervalSec; _cam.Update();
    }

    bool AddCamera(CamEntry c, bool askCreds)
    {
        var s = AppSettingsStore.Current;
        if (s.Cameras.Any(x => x.Id == c.Id)) { MessageBox.Show(this, "Diese Kamera ist schon eingerichtet."); return false; }
        s.Cameras.Add(c); AppSettingsStore.Save(); UpdateCameras(); AppEnv.Log($"Kamera hinzugefügt: {c.Name} ({c.Ip}), Benutzer {(c.User.Length > 0 ? "gesetzt" : "leer")}, Dienst {(c.Service.Length > 0 ? Onvif.StripCreds(c.Service) : "Standard")}");
        if (askCreds) EditCamCreds(c, true);
        return true;
    }

    void DiscoverCameras() => _ = Safe(async () =>
    {
        _cam!.Info = "Suche läuft … (ca. 4 Sekunden)"; _cam.Update();
        var found = await Onvif.DiscoverAsync();
        var have = AppSettingsStore.Current.Cameras.Select(c => c.Ip).ToHashSet();
        var fresh = found.Where(f => !have.Contains(f.Ip)).ToList();
        _cam.Info = found.Count == 0 ? "Keine ONVIF-Kamera gefunden. Bei Tapo: in der Tapo-App prüfen, dass die Kamera im selben Netz ist; sonst per IP-Adresse hinzufügen." : $"{found.Count} Gerät(e) gefunden, {fresh.Count} davon noch nicht eingerichtet.";
        _cam.Update();
        AppEnv.Log("Kamera-Suche: gefunden " + (found.Count == 0 ? "nichts" : string.Join(", ", found.Select(f => f.Ip + (f.Hardware.Length > 0 ? " (" + f.Hardware + ")" : "")))) + "; schon eingerichtet: " + (found.Count - fresh.Count));
        if (fresh.Count == 0) { MessageBox.Show(this, found.Count == 0 ? "Es wurde keine Kamera im Netz gefunden.\n\nPrüfen Sie in der Tapo-App, ob die Kamera im selben Netz ist und ONVIF aktiv ist, oder fügen Sie sie per IP-Adresse hinzu." : $"Gefunden wurde nur: {string.Join(", ", found.Select(f => f.Ip))}\n\nDiese Kamera ist bereits eingerichtet. Weitere Kameras antworten nicht auf die Suche – fügen Sie sie per IP-Adresse hinzu (Tapo-App → Kamera → Einstellungen → Geräteinfo).", "Kameras suchen"); return; }
        var items = fresh.Select(f => (f.Ip, $"{(f.Name.Length > 0 ? f.Name : "Kamera")} – {f.Ip}{(f.Hardware.Length > 0 ? " (" + f.Hardware + ")" : "")}")).ToList();
        var sel = PickDialog.Multi(this, "Kameras hinzufügen", "Welche gefundenen Geräte sollen eingerichtet werden? Danach werden die Zugangsdaten des Kamerakontos abgefragt.", items, new HashSet<string>(fresh.Select(f => f.Ip)));
        if (sel == null) return;
        foreach (var f in fresh.Where(f => sel.Contains(f.Ip)))
        {
            if (!AddCamera(new CamEntry { Id = f.Ip, Ip = f.Ip, Name = f.Name, Service = f.Service, Hardware = f.Hardware }, true)) continue;
        }
    });

    void AddCameraManual()
    {
        var w = Dlg.Base(this, "Kamera per IP-Adresse hinzufügen", 440);
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = "Adresse der Kamera", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(new TextBlock { Text = "Erlaubt sind drei Schreibweisen:\n• nur die IP-Adresse, z. B. 192.168.178.121 (dann wird Port 2020 verwendet, wie bei Tapo)\n• IP-Adresse mit Port, z. B. 192.168.178.121:2020\n• die komplette ONVIF-Adresse, z. B. http://192.168.178.121:2020/onvif/device_service\n\nDie IP-Adresse steht in der Tapo-App unter Kamera → Einstellungen → Geräteinfo.", TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
        var ip = new TextBox { Margin = new Thickness(0, 0, 0, 8) }; p.Children.Add(ip);
        p.Children.Add(Dlg.Label("Name (optional, z. B. Eingang)")); var name = new TextBox { Margin = new Thickness(0, 0, 0, 12) }; p.Children.Add(name);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Dlg.Btn("Hinzufügen", true); var no = Dlg.Btn("Abbrechen", false, true); ok.Click += (_, _) => w.DialogResult = true;
        row.Children.Add(ok); row.Children.Add(no); p.Children.Add(row); w.Content = p;
        if (w.ShowDialog() != true) return;
        var parsed = Onvif.ParseAddress(ip.Text);
        if (parsed == null) { MessageBox.Show(this, "Die Adresse konnte nicht gelesen werden. Bitte eine IPv4-Adresse eingeben, z. B. 192.168.178.121, mit Port (192.168.178.121:2020) oder die komplette ONVIF-Adresse (http://192.168.178.121:2020/onvif/device_service)."); return; }
        AddCamera(new CamEntry { Id = parsed.Value.Ip, Ip = parsed.Value.Ip, Name = name.Text.Trim(), Service = parsed.Value.Service }, true);
    }

    void EditCamCreds(CamEntry c, bool thenSnapshot)
    {
        var w = Dlg.Base(this, "Kamera bearbeiten · " + c.DisplayName, 500);
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = "Benutzer und Kennwort des Kamerakontos (Tapo-App: Kamera → Einstellungen → Erweitert → Kamerakonto). Das ist nicht Ihr TP-Link-Konto. Das Kennwort wird verschlüsselt in der Windows-Anmeldeinformationsverwaltung gespeichert und nur an die Kamera im Heimnetz gesendet.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        p.Children.Add(Dlg.Label("Adresse der Kamera")); var addr = new TextBox { Text = c.Service.Length > 0 ? c.Service : c.Ip, Margin = new Thickness(0, 0, 0, 2) }; p.Children.Add(addr);
        p.Children.Add(new TextBlock { Text = "IP-Adresse (z. B. 192.168.178.121), mit Port (192.168.178.121:2020) oder die komplette ONVIF-Adresse (http://192.168.178.121:2020/onvif/device_service).", TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
        p.Children.Add(Dlg.Label("Benutzer")); var user = new TextBox { Text = c.User, Margin = new Thickness(0, 0, 0, 6) }; p.Children.Add(user);
        p.Children.Add(Dlg.Label("Kennwort")); var pw = new PasswordBox { Margin = new Thickness(0, 0, 0, 6) }; p.Children.Add(pw); SecretDots.Mark(pw, !AppEnv.Demo && SecretDots.Stored(c.PwTarget));
        p.Children.Add(Dlg.Label("Name")); var name = new TextBox { Text = c.Name, Margin = new Thickness(0, 0, 0, 6) }; p.Children.Add(name);
        p.Children.Add(Dlg.Label("Raum (optional)")); var room = new TextBox { Text = c.Room, Margin = new Thickness(0, 0, 0, 12) }; p.Children.Add(room);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Dlg.Btn("Speichern", true); var no = Dlg.Btn("Abbrechen", false, true); ok.Click += (_, _) => w.DialogResult = true;
        row.Children.Add(ok); row.Children.Add(no); p.Children.Add(row); w.Content = p;
        if (w.ShowDialog() != true) return;
        var parsed = Onvif.ParseAddress(addr.Text);
        if (parsed == null) { MessageBox.Show(this, "Die Adresse konnte nicht gelesen werden – sie wurde nicht geändert. Bitte eine IPv4-Adresse eingeben, z. B. 192.168.178.121."); }
        else if (AppSettingsStore.Current.Cameras.Any(x => x != c && x.Ip == parsed.Value.Ip)) { MessageBox.Show(this, "Unter dieser Adresse ist schon eine andere Kamera eingerichtet – die Adresse wurde nicht geändert."); }
        else { c.Ip = parsed.Value.Ip; c.Service = parsed.Value.Service; _cam!.Images.Remove(c.Id); _cam.Status.Remove(c.Id); }
        c.User = user.Text.Trim(); c.Name = name.Text.Trim(); c.Room = room.Text.Trim();
        if (SecretDots.Val(pw).Length > 0 && !AppEnv.Demo) SecretStore.Write(c.PwTarget, SecretDots.Val(pw));
        _camInfo.Remove(c.Id); AppSettingsStore.Save(); UpdateCameras();
        if (thenSnapshot && c.User.Length > 0) _ = SnapshotAsync(c, true);
    }

    void RemoveCamera(CamEntry c)
    {
        if (!Confirm($"Kamera „{c.DisplayName}“ aus der App entfernen? Die Kamera selbst wird nicht verändert; das gespeicherte Kennwort wird gelöscht.")) return;
        AppEnv.Log($"Kamera entfernt: {c.Name} ({c.Ip})"); AppSettingsStore.Current.Cameras.Remove(c); if (!AppEnv.Demo) SecretStore.Delete(c.PwTarget);
        _cam!.Images.Remove(c.Id); _cam.Status.Remove(c.Id); _camInfo.Remove(c.Id); AppSettingsStore.Save(); UpdateCameras();
    }

    void CopyStreamUrl(CamEntry c) => _ = Safe(async () =>
    {
        var pw = SecretStore.Read(c.PwTarget) ?? "";
        if (c.User.Length == 0 || pw.Length == 0) { MessageBox.Show(this, "Bitte zuerst die Zugangsdaten eintragen."); return; }
        var info = await GetCamInfo(c, pw);
        var url = info.StreamUrl.Length > 0 ? Onvif.StripCreds(info.StreamUrl) : $"rtsp://{c.Ip}:554/stream1";
        Clipboard.SetText(url);
        MessageBox.Show(this, $"Die Stream-Adresse (ohne Kennwort) liegt in der Zwischenablage:\n\n{url}\n\nIn VLC unter „Medien → Netzwerkstream öffnen“ einfügen; VLC fragt dann nach Benutzer und Kennwort des Kamerakontos.", "Stream-Adresse");
    });

    async Task<Onvif.CamInfo> GetCamInfo(CamEntry c, string pw)
    {
        if (_camInfo.TryGetValue(c.Id, out var i)) return i;
        i = await Onvif.InfoAsync(c.Service.Length > 0 ? c.Service : $"http://{c.Ip}:2020/onvif/device_service", c.User, pw);
        _camInfo[c.Id] = i;
        if (c.Hardware.Length == 0 && i.Model.Length > 0) { c.Hardware = i.Model; AppSettingsStore.Save(); }
        return i;
    }

    /// <summary>Privacy Mode (Objektiv abgedeckt) der Kamera ein- oder ausschalten (Tapo-eigene lokale Schnittstelle, Kamerakonto).</summary>
    async Task PrivacyAsync(CamEntry c, bool on)
    {
        if (_cam == null) return;
        if (AppEnv.Demo) { _cam.Status[c.Id] = "Demo: Der Privacy Mode würde jetzt " + (on ? "eingeschaltet." : "ausgeschaltet."); UpdateCameras(); return; }
        try
        {
            var pw = SecretStore.Read(c.PwTarget) ?? "";
            if (c.User.Length == 0 || pw.Length == 0) { _cam.Status[c.Id] = "Zugangsdaten fehlen – „Bearbeiten …“ wählen."; UpdateCameras(); return; }
            _cam.Status[c.Id] = "Schalte Privacy Mode " + (on ? "ein" : "aus") + " …"; UpdateCameras();
            await TapoApi.SetPrivacyAsync(c.Ip, c.User, pw, on);
            var now = await TapoApi.GetPrivacyAsync(c.Ip, c.User, pw);
            _cam.Status[c.Id] = "Privacy Mode ist jetzt " + (now == true ? "AN (Objektiv abgedeckt)" : now == false ? "AUS" : on ? "eingeschaltet" : "ausgeschaltet") + " – " + DateTime.Now.ToString("HH:mm:ss");
            AppEnv.Log($"Kamera {c.Name} ({c.Ip}): Privacy Mode {(on ? "ein" : "aus")} gesetzt, Kamera meldet {(now == true ? "AN" : now == false ? "AUS" : "unbekannt")}");
            UpdateCameras();
            if (now != true) { await Task.Delay(1200); await SnapshotAsync(c, false); }
        }
        catch (Exception ex) { AppEnv.Log($"Kamera {c.Name} ({c.Ip}): Privacy Mode {(on ? "ein" : "aus")} fehlgeschlagen: {ex.GetType().Name}: {ex.Message}"); _cam.Status[c.Id] = "Privacy Mode nicht umschaltbar: " + ex.Message; UpdateCameras(); }
    }

    async Task PtzAsync(CamEntry c, double pan, double tilt)
    {
        if (_cam == null) return;
        if (AppEnv.Demo) { _cam.Status[c.Id] = "Demo: Die Kamera würde jetzt " + (pan == 0 && tilt == 0 ? "die Grundstellung anfahren." : "schwenken."); UpdateCameras(); return; }
        try
        {
            var pw = SecretStore.Read(c.PwTarget) ?? "";
            if (c.User.Length == 0 || pw.Length == 0) { _cam.Status[c.Id] = "Zugangsdaten fehlen – „Bearbeiten …“ wählen."; UpdateCameras(); return; }
            var info = await GetCamInfo(c, pw);
            var svc = c.Service.Length > 0 ? c.Service : $"http://{c.Ip}:2020/onvif/device_service";
            if (pan == 0 && tilt == 0) await Onvif.PtzHomeAsync(svc, c.User, pw, info.Profile);
            else await Onvif.PtzMoveAsync(svc, c.User, pw, info.Profile, pan, tilt);
            await Task.Delay(500);
            await SnapshotAsync(c, false);
        }
        catch (Exception ex) { AppEnv.Log($"Kamera {c.Name} ({c.Ip}): Schwenken fehlgeschlagen: {ex.GetType().Name}: {ex.Message}"); _cam.Status[c.Id] = "Schwenken nicht möglich: " + ex.Message; UpdateCameras(); }
    }

    /// <summary>Lädt ein Standbild: erst über die ONVIF-Adresse der Kamera, sonst (falls ffmpeg vorhanden) aus dem RTSP-Stream.</summary>
    async Task SnapshotAsync(CamEntry c, bool manual)
    {
        if (_cam == null || AppEnv.Demo || !_camBusy.Add(c.Id)) return;
        try
        {
            var pw = SecretStore.Read(c.PwTarget) ?? "";
            if (c.User.Length == 0 || pw.Length == 0) { _cam.Status[c.Id] = "Zugangsdaten fehlen – „Bearbeiten …“ wählen."; UpdateCameras(); return; }
            if (manual) { _cam.Status[c.Id] = "Lade Standbild …"; UpdateCameras(); }
            byte[]? jpg = null; string how = "";
            var info = await GetCamInfo(c, pw);
            if (info.SnapshotUrl.Length > 0)
                try { jpg = await Onvif.SnapshotHttpAsync(info.SnapshotUrl, c.User, pw); how = "ONVIF"; } catch (Exception ex) { AppEnv.Log("Kamera-Standbild (ONVIF): " + ex.Message); }
            if (jpg == null && info.StreamUrl.Length > 0)
            {
                try { jpg = await Onvif.SnapshotRtspAsync(info.StreamUrl, c.User, pw); how = "Videostrom"; }
                catch (Exception ex) when (ex.Message == "NOFFMPEG")
                { _cam.Status[c.Id] = "Diese Kamera liefert kein Standbild über ONVIF. Für Standbilder aus dem Videostrom wird das kostenlose Programm ffmpeg benötigt (PowerShell: winget install Gyan.FFmpeg; danach die App neu starten)."; UpdateCameras(); return; }
            }
            if (jpg == null) throw new Exception("Die Kamera liefert weder Standbild noch Videostrom-Adresse.");
            var bmp = new BitmapImage(); using (var ms = new MemoryStream(jpg)) { bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = ms; bmp.EndInit(); }
            bmp.Freeze(); _cam.Images[c.Id] = bmp; AppEnv.Log($"Kamera {c.Name} ({c.Ip}): Standbild ok ({jpg.Length / 1024} KB, über {how})"); NoteCam(c, true, ""); _cam.Status[c.Id] = $"Standbild vom {DateTime.Now:dd.MM.yyyy HH:mm:ss} (über {how})";
        }
        catch (Exception ex) { AppEnv.Log($"Kamera {c.Name} ({c.Ip}): Standbild fehlgeschlagen: {ex.GetType().Name}: {ex.Message}"); _cam.Status[c.Id] = "Fehler: " + ex.Message; _camInfo.Remove(c.Id); }
        finally { _camBusy.Remove(c.Id); UpdateCameras(); UpdateHome(); }
    }
}

public partial class MainWindow
{
    /// <summary>--camera-test: sucht ONVIF-Geräte und prüft für eingerichtete Kameras Anmeldung, Standbild-Weg und Bildabruf. Das Bild wird nicht gespeichert, nur Größe und JPEG-Kennung gemeldet.</summary>
    async Task CameraTestAsync()
    {
        var sb = new System.Text.StringBuilder(); void L(string s) => sb.AppendLine(s);
        try
        {
            L($"Kamera-Test {DateTime.Now:dd.MM.yyyy HH:mm}");
            var found = await Onvif.DiscoverAsync(4000);
            L($"ONVIF-Suche: {found.Count} Gerät(e)");
            foreach (var f in found) L($"   {f.Ip}  Name '{f.Name}'  Hardware '{f.Hardware}'  Dienst {f.Service}");
            var sus = _netAll.Where(d => Onvif.LooksLikeCamera(d)).ToList();
            L($"Mögliche Kameras in der Geräteliste (nach Namen): {sus.Count}"); foreach (var d in sus) L($"   {d.Ip}  {d.DisplayName}  {d.Model}");
            L($"ffmpeg gefunden: {(Onvif.FindFfmpeg() is { } ff ? ff : "nein")}");
            foreach (var c in AppSettingsStore.Current.Cameras)
            {
                L($"Kamera {c.DisplayName} ({c.Ip}), Benutzer '{c.User}'");
                var pw = SecretStore.Read(c.PwTarget) ?? "";
                if (c.User.Length == 0 || pw.Length == 0) { L("   keine Zugangsdaten gespeichert – übersprungen"); continue; }
                try
                {
                    var i = await Onvif.InfoAsync(c.Service.Length > 0 ? c.Service : $"http://{c.Ip}:2020/onvif/device_service", c.User, pw);
                    L($"   Anmeldung OK: {i.Manufacturer} {i.Model}, Firmware {i.Firmware}, Profil {i.Profile}");
                    L($"   Standbild-Adresse: {(i.SnapshotUrl.Length > 0 ? Onvif.StripCreds(i.SnapshotUrl) : "keine")}; Stream-Adresse: {(i.StreamUrl.Length > 0 ? Onvif.StripCreds(i.StreamUrl) : "keine")}");
                    byte[]? jpg = null;
                    if (i.SnapshotUrl.Length > 0) try { jpg = await Onvif.SnapshotHttpAsync(i.SnapshotUrl, c.User, pw); L($"   Standbild über ONVIF: {jpg.Length} Bytes, JPEG {Onvif.IsJpeg(jpg)}"); } catch (Exception ex) { L("   Standbild über ONVIF fehlgeschlagen: " + ex.Message); }
                    if (jpg == null && i.StreamUrl.Length > 0) try { jpg = await Onvif.SnapshotRtspAsync(i.StreamUrl, c.User, pw); L($"   Standbild aus Videostrom: {jpg.Length} Bytes, JPEG {Onvif.IsJpeg(jpg)}"); } catch (Exception ex) { L("   Standbild aus Videostrom nicht möglich: " + (ex.Message == "NOFFMPEG" ? "ffmpeg nicht installiert" : ex.Message)); }
                }
                catch (Exception ex) { L("   FEHLER: " + ex.Message); }
            }
        }
        catch (Exception ex) { L("FEHLER: " + ex.Message); }
        File.WriteAllText(Path.Combine(AppEnv.Dir, "camera-test.txt"), sb.ToString(), new System.Text.UTF8Encoding(true));
        Tray.Exiting = true; System.Windows.Application.Current.Shutdown();
    }
}
