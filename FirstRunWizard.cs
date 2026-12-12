using System.Globalization;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace FritzNetMonitor;

public class FirstRunResult
{
    public string Host = "", User = "", Password = "";
    public bool Remember = true;
}

/// <summary>Einrichtungsassistent für die Grundkonfiguration (erster Start, oder Einstellungen → Einrichtungsassistent).</summary>
public static class FirstRunWizard
{
    static readonly HttpClient Probe = new() { Timeout = TimeSpan.FromSeconds(2) };

    /// <summary>Sucht die FRITZ!Box im Heimnetz (TR-064-Beschreibung auf Port 49000).</summary>
    static async Task<string?> DetectBoxAsync()
    {
        var hosts = new[] { "fritz.box", "192.168.178.1", "192.168.0.1", "192.168.188.1", "192.168.1.1" };
        var res = await Task.WhenAll(hosts.Select(async h =>
        {
            try { using var r = await Probe.GetAsync($"http://{h}:49000/tr64desc.xml"); return r.IsSuccessStatusCode; } catch { return false; }
        }));
        for (int i = 0; i < hosts.Length; i++) if (res[i]) return hosts[i];
        return null;
    }

    public static FirstRunResult? Run(Window owner)
    {
        var s = AppSettingsStore.Current;
        var cred = CredentialStore.Load();
        string origOllama = s.OllamaUrl, origModel = s.OllamaModel;
        WizardWindow win = null!;
        var result = new FirstRunResult();

        // ============ 1. Verbindung ============
        var host = Wiz.Field(cred.Host.Length > 0 ? cred.Host : "fritz.box");
        var user = Wiz.Field(cred.User);
        var pw = new PasswordBox { Padding = new Thickness(6, 5, 6, 5), Margin = new Thickness(0, 0, 0, 10) };
        var find = Dlg.Btn("Suchen"); find.Margin = new Thickness(8, 0, 0, 10);
        var findInfo = Wiz.Text("", muted: true, size: 12, margin: new Thickness(0, -4, 0, 8));
        find.Click += async (_, _) =>
        {
            find.IsEnabled = false; findInfo.Text = "Suche FRITZ!Box im Heimnetz …";
            var h = await DetectBoxAsync();
            if (h != null) { host.Text = h; findInfo.Text = "FRITZ!Box gefunden: " + h; if (user.Text.Length == 0) { try { user.Text = await FritzClient.GetFirstUserAsync(h); } catch { } } }
            else findInfo.Text = "Keine FRITZ!Box gefunden. Bitte die Adresse manuell eintragen (z. B. 192.168.178.1).";
            find.IsEnabled = true;
        };
        var hostRow = new DockPanel(); DockPanel.SetDock(find, Dock.Right); hostRow.Children.Add(find); hostRow.Children.Add(host);
        var p1 = Wiz.Page();
        p1.Children.Add(Wiz.Text("Tragen Sie die Zugangsdaten Ihrer FRITZ!Box ein. Das Kennwort wird nur zur Anmeldung an der Box im lokalen Netz verwendet.", muted: true));
        p1.Children.Add(Wiz.Labeled("Adresse der FRITZ!Box", hostRow)); p1.Children.Add(findInfo);
        p1.Children.Add(Wiz.Labeled("Benutzer", user));
        p1.Children.Add(Wiz.Labeled("Kennwort", pw));
        p1.Children.Add(Wiz.Card(Wiz.Text("Hinweis: In der FRITZ!Box muss unter Heimnetz → Netzwerk → Netzwerkeinstellungen die Option „Zugriff für Anwendungen zulassen“ aktiviert sein. Der Benutzer braucht das Recht „FRITZ!Box Einstellungen“.", muted: true, size: 12, margin: new Thickness(0))));
        var restoreBtn = Dlg.Btn("Vorhandene Sicherung einspielen …"); restoreBtn.Margin = new Thickness(0, 4, 0, 0); restoreBtn.HorizontalAlignment = HorizontalAlignment.Left; restoreBtn.Style = (Style)Application.Current.FindResource("Ghost");
        restoreBtn.Click += (_, _) => Backup.RestoreInteractive(win);
        p1.Children.Add(restoreBtn);
        var okMsg = "";

        async Task<string?> TestConnection()
        {
            if (Environment.GetCommandLineArgs().Contains("--wizard-test")) { result.Host = host.Text.Trim(); result.User = "test"; okMsg = "Verbindung übersprungen (Testlauf)"; return null; }
            if (host.Text.Trim().Length == 0 || user.Text.Trim().Length == 0 || pw.Password.Length == 0)
                return "Bitte Adresse, Benutzer und Kennwort eintragen.";
            try
            {
                using var c = new FritzClient(host.Text.Trim(), user.Text.Trim(), pw.Password);
                var d = await c.GetNetworkDevicesAsync();
                okMsg = $"Verbindung erfolgreich – {d.Count} Geräte gefunden.";
                result.Host = host.Text.Trim(); result.User = user.Text.Trim(); result.Password = pw.Password;
                return null;
            }
            catch (Exception ex)
            {
                return "Verbindung fehlgeschlagen: " + ex.Message + "\nBitte Adresse, Benutzer und Kennwort prüfen (und den Zugriff für Anwendungen in der FRITZ!Box).";
            }
        }

        // ============ 2. Kennwort & Sicherheit ============
        bool portable = AppEnv.Portable;
        var rSave = Wiz.Radio(portable ? "Kennwort speichern (verschlüsselt mit Master-Kennwort)" : "Kennwort speichern (empfohlen)",
            portable ? "Der portable Modus speichert Kennwörter nur mit Master-Kennwort, falls der Datenträger verloren geht."
                     : "Windows-verschlüsselt im Windows-Tresor. Die App meldet sich beim Start automatisch an.", "pw", true);
        var rNoSave = Wiz.Radio("Nicht speichern", "Das Kennwort muss bei jedem Start der App eingegeben werden.", "pw", false);
        var cMaster = Wiz.Check("Zusätzlich mit Master-Kennwort schützen (wird beim Start abgefragt)", portable);
        if (portable) cMaster.IsEnabled = false;
        var p2 = Wiz.Page();
        p2.Children.Add(rSave); p2.Children.Add(rNoSave);
        p2.Children.Add(Wiz.Text("Master-Kennwort", muted: true, size: 12, margin: new Thickness(0, 12, 0, 2)));
        p2.Children.Add(cMaster);
        p2.Children.Add(Wiz.Text("Mit Master-Kennwort sind gespeicherte Kennwörter zusätzlich verschlüsselt und erst nach Eingabe nutzbar. Ohne das Master-Kennwort sind sie nicht wiederherstellbar.", muted: true, size: 12));

        // ============ 3. Darstellung & Start ============
        var theme = new ComboBox { Width = 230, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var t in new[] { "Wie Windows (automatisch)", "Hell", "Dunkel" }) theme.Items.Add(t);
        theme.SelectedIndex = s.Theme == "light" ? 1 : s.Theme == "dark" ? 2 : 0;
        var startKeys = new List<string> { "last" };
        var startCombo = new ComboBox { Width = 230, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        startCombo.Items.Add("Zuletzt geöffnete Seite");
        foreach (var kv in MainWindow.PageTitles.Where(k => k.Key != "HelpTab")) { startKeys.Add(kv.Key); startCombo.Items.Add(kv.Value); }
        startCombo.SelectedIndex = Math.Max(0, startKeys.IndexOf(s.StartPage));
        var boxName = Wiz.Field(s.BoxName);
        var price = Wiz.Field(s.PricePerKwh.ToString("0.00", CultureInfo.GetCultureInfo("de-DE")));
        price.Width = 110; price.HorizontalAlignment = HorizontalAlignment.Left;
        var p3 = Wiz.Page();
        p3.Children.Add(Wiz.Labeled("Design (wirkt nach einem Neustart der App)", theme));
        p3.Children.Add(Wiz.Labeled("Startseite nach dem Anmelden", startCombo));
        p3.Children.Add(Wiz.Labeled("Name der FRITZ!Box (Anzeige links unten)", boxName, "Leer lassen = Modell der FRITZ!Box automatisch."));
        p3.Children.Add(Wiz.Labeled("Strompreis in € pro kWh (für die Seite „Stromverbrauch“)", price));

        // ============ 4. Meldungen & Hintergrund ============
        var cTray = Wiz.Check("Beim Schließen im Infobereich weiterlaufen (Überwachung bleibt aktiv)", s.CloseToTray);
        var cAuto = Wiz.Check("Mit Windows starten (im Infobereich, ohne Fenster)", s.Autostart);
        if (portable) { cAuto.IsEnabled = false; cAuto.IsChecked = false; cAuto.Content = "Mit Windows starten (im portablen Modus nicht verfügbar)"; }
        var nOff = Wiz.Check("Gerät geht offline", s.NotifyOffline);
        var nNew = Wiz.Check("Neues, unbekanntes Gerät im Netz", s.NotifyNew);
        var nBat = Wiz.Check("Batterie schwach / Smart-Home-Gerät nicht erreichbar", s.NotifyBattery);
        var nNet = Wiz.Check("Internetverbindung getrennt / wieder da", s.NotifyInternet);
        var nProb = Wiz.Check("Erkannte Probleme (Kabelsignal, Ausfälle, schwaches WLAN …)", s.NotifyProblems);
        var cQuiet = Wiz.Check("Stille Zeiten (keine Hinweise):", s.QuietEnabled);
        var qFrom = new TextBox { Text = s.QuietFrom, Width = 56, Padding = new Thickness(4, 3, 4, 3) };
        var qTo = new TextBox { Text = s.QuietTo, Width = 56, Padding = new Thickness(4, 3, 4, 3) };
        var qRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 0, 0, 6) };
        qRow.Children.Add(new TextBlock { Text = "von ", VerticalAlignment = VerticalAlignment.Center }); qRow.Children.Add(qFrom);
        qRow.Children.Add(new TextBlock { Text = "  bis ", VerticalAlignment = VerticalAlignment.Center }); qRow.Children.Add(qTo);
        qRow.Children.Add(new TextBlock { Text = "  Uhr (hh:mm)", VerticalAlignment = VerticalAlignment.Center, Foreground = System.Windows.Media.Brushes.Gray });
        var cRep = Wiz.Check("Wöchentlichen HTML-Bericht automatisch speichern", s.AutoReport);
        var p4 = Wiz.Page();
        p4.Children.Add(cTray); p4.Children.Add(cAuto);
        p4.Children.Add(Wiz.Text("Windows-Hinweise melden, wenn …", muted: true, size: 12, margin: new Thickness(0, 12, 0, 2)));
        p4.Children.Add(nOff); p4.Children.Add(nNew); p4.Children.Add(nBat); p4.Children.Add(nNet); p4.Children.Add(nProb);
        p4.Children.Add(cQuiet); p4.Children.Add(qRow); p4.Children.Add(cRep);

        // ============ 5. KI-Auswertung (optional) ============
        var aiUrl = Wiz.Field(s.OllamaUrl);
        var aiStatus = Wiz.Text("");
        var aiHw = Wiz.Text("", muted: true, size: 12);
        var aiBtn = Dlg.Btn("Installieren"); aiBtn.Margin = new Thickness(0, 4, 0, 6); aiBtn.HorizontalAlignment = HorizontalAlignment.Left; aiBtn.Visibility = Visibility.Collapsed;
        var aiRetry = Dlg.Btn("Erneut suchen"); aiRetry.Margin = new Thickness(0, 4, 0, 6); aiRetry.HorizontalAlignment = HorizontalAlignment.Left; aiRetry.Style = (Style)Application.Current.FindResource("Ghost");
        var cAi = Wiz.Check("KI-Auswertung verwenden (empfohlenes Modell vorauswählen)", true);
        string bestName = "", chosenModel = s.OllamaModel; double bestGb = 0; bool pulling = false, aiFound = false;
        CancellationTokenSource? pullCts = null;
        var p5 = Wiz.Page();
        p5.Children.Add(Wiz.Text("Die Analyse kann mit einer lokalen KI (Ollama) Zusammenhänge erklären. Das ist optional; alles läuft auf diesem PC, nur Messwerte und Gerätenamen werden verarbeitet.", muted: true));
        p5.Children.Add(Wiz.Labeled("Adresse von Ollama", aiUrl, "Standard: http://localhost:11434 (dieser PC)."));
        p5.Children.Add(aiStatus); p5.Children.Add(aiHw);
        var aiRow = new StackPanel { Orientation = Orientation.Horizontal }; aiRow.Children.Add(aiBtn); aiRow.Children.Add(aiRetry);
        p5.Children.Add(aiRow); p5.Children.Add(cAi);

        async Task Detect()
        {
            s.OllamaUrl = aiUrl.Text.Trim();
            aiStatus.Text = "Suche Ollama unter " + Ollama.BaseUrl + " …"; aiBtn.Visibility = Visibility.Collapsed; aiFound = false;
            try
            {
                var models = await Ollama.ModelsAsync();
                Hardware.Refresh(); var hw = Hardware.Current;
                aiHw.Text = "Dieser PC: " + hw.Text + ". Die Bewertung ist eine grobe Schätzung.";
                var best = Hardware.Best(); bestName = best.name; bestGb = best.gb;
                var opts = models.Select(m => new { m, r = Hardware.Rate(m.Size) }).ToList();
                var rec = opts.Where(o => o.r.Rank >= 2).OrderByDescending(o => o.m.Size).FirstOrDefault()
                          ?? opts.Where(o => o.r.Fits).OrderByDescending(o => o.r.Tps).FirstOrDefault();
                bool haveBest = opts.Any(o => o.r.Rank >= 2 && o.m.Size >= best.gb * 0.8e9);
                aiFound = true;
                if (rec != null) chosenModel = rec.m.Name;
                aiStatus.Text = $"Ollama gefunden · {models.Count} Modell(e) installiert."
                    + (rec != null ? $" Empfohlen für diesen PC: {rec.m.Name}." : "")
                    + (haveBest ? " Das bestpassende Modell ist bereits installiert." : $" Bestpassendes Modell für diesen PC: {best.name} (ca. {best.gb:0.#} GB).");
                aiBtn.Content = $"⬇ {best.name} installieren (≈ {best.gb:0.#} GB)";
                aiBtn.Visibility = haveBest ? Visibility.Collapsed : Visibility.Visible;
            }
            catch
            {
                aiStatus.Text = "Ollama wurde unter " + Ollama.BaseUrl + " nicht gefunden. Die KI-Auswertung ist optional: Ollama (ollama.com) installieren und hier „Erneut suchen“ wählen – oder später unter Analyse einrichten.";
                aiHw.Text = "";
            }
        }
        aiRetry.Click += async (_, _) => await Detect();
        aiBtn.Click += async (_, _) =>
        {
            if (pulling) { pullCts?.Cancel(); return; }
            if (MessageBox.Show(win, $"Das Modell „{bestName}“ (ca. {bestGb:0.#} GB) wird über Ollama aus dem Internet geladen und lokal gespeichert.\n\nJetzt installieren?", "KI-Modell installieren", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            pulling = true; pullCts = new CancellationTokenSource(); var ct = pullCts.Token; var oldText = aiBtn.Content; aiBtn.Content = "Abbrechen";
            try
            {
                await Task.Run(() => Ollama.PullAsync(bestName, (st, f) => win.Dispatcher.BeginInvoke(() => aiStatus.Text = $"Lade {bestName} … {(f != null ? $"{f * 100:0} % " : "")}{st}"), ct));
                chosenModel = bestName; await Detect(); chosenModel = bestName;
            }
            catch (OperationCanceledException) { aiStatus.Text = "Installation abgebrochen."; aiBtn.Content = oldText; }
            catch (Exception ex) { aiStatus.Text = "Installation fehlgeschlagen: " + ex.Message; aiBtn.Content = oldText; }
            finally { pulling = false; }
        };

        // ============ 6. Updates ============
        var cUpd = Wiz.Check("Beim Start nach Updates suchen", s.UpdateCheck);
        var updSrc = Wiz.Field(s.UpdateSource);
        var p6 = Wiz.Page();
        p6.Children.Add(cUpd);
        p6.Children.Add(Wiz.Labeled("Update-Quelle (optional)", updSrc, "Ordner oder Netzfreigabe mit version.json und FritzNetMonitor-Setup.exe, oder https-Adresse einer version.json. Leer = keine automatische Prüfung."));
        if (portable) p6.Children.Add(Wiz.Text("Im portablen Modus werden Updates nicht automatisch installiert; ersetzen Sie die EXE einfach durch die neue Version.", muted: true, size: 12));

        // ============ 7. Zusammenfassung ============
        var sum = Wiz.Text("");
        var p7 = Wiz.Page(); p7.Children.Add(Wiz.Card(sum));
        string ThemeKey() => theme.SelectedIndex == 1 ? "light" : theme.SelectedIndex == 2 ? "dark" : "auto";

        var pages = new List<WizardPage>
        {
            new() { Title = "Mit der FRITZ!Box verbinden", Subtitle = "Willkommen! In wenigen Schritten ist FritzNetMonitor eingerichtet.", Body = p1, Leave = TestConnection },
            new() { Title = "Kennwort und Sicherheit", Subtitle = "Wie soll das FRITZ!Box-Kennwort behandelt werden?", Body = p2, Leave = () =>
                {
                    bool master = rSave.IsChecked == true && (cMaster.IsChecked == true || portable);
                    if (master && !SecretStore.MasterEnabled)
                        if (MasterDialog.ShowSetup(win, false) != MasterResult.Set) return Task.FromResult<string?>("Das Master-Kennwort wurde nicht eingerichtet. Wählen Sie „Nicht speichern“ oder richten Sie es ein.");
                    result.Remember = rSave.IsChecked == true;
                    return Task.FromResult<string?>(null);
                } },
            new() { Title = "Darstellung und Start", Subtitle = "Aussehen und Standardwerte", Body = p3, Leave = () =>
                {
                    if (!double.TryParse(price.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v <= 0 || v > 5)
                        return Task.FromResult<string?>("Bitte einen gültigen Strompreis eintragen, z. B. 0,35.");
                    return Task.FromResult<string?>(null);
                } },
            new() { Title = "Meldungen und Hintergrund", Subtitle = "Wann soll FritzNetMonitor sich melden?", Body = p4, Leave = () =>
                {
                    if (cQuiet.IsChecked == true && (!TimeSpan.TryParse(qFrom.Text, out _) || !TimeSpan.TryParse(qTo.Text, out _)))
                        return Task.FromResult<string?>("Bitte die stillen Zeiten als hh:mm eintragen, z. B. 22:00 und 07:00.");
                    return Task.FromResult<string?>(null);
                } },
            new() { Title = "KI-Auswertung (optional)", Subtitle = "Erklärt Netzwerkprobleme mit einer lokalen KI", Body = p5,
                    Enter = () => { if (!aiFound && !pulling) _ = Detect(); }, Leave = () => { s.OllamaUrl = aiUrl.Text.Trim(); return Task.FromResult<string?>(null); } },
            new() { Title = "Updates", Subtitle = "Soll nach neuen Versionen gesucht werden?", Body = p6 },
            new() { Title = "Alles bereit", Subtitle = "Bitte prüfen Sie die Auswahl.", Body = p7, Enter = () =>
                {
                    var l = new List<string>
                    {
                        $"FRITZ!Box: {result.Host} (Benutzer {result.User})  ·  {okMsg}",
                        "Kennwort: " + (rSave.IsChecked == true ? (portable || cMaster.IsChecked == true ? "gespeichert, mit Master-Kennwort geschützt" : "Windows-verschlüsselt gespeichert") : "nicht gespeichert"),
                        "Design: " + (string)theme.SelectedItem + "  ·  Startseite: " + (string)startCombo.SelectedItem,
                        "Infobereich: " + (cTray.IsChecked == true ? "ja" : "nein") + "  ·  Autostart: " + (cAuto.IsChecked == true ? "ja" : "nein"),
                        "Hinweise: " + string.Join(", ", new[] { nOff.IsChecked == true ? "offline" : "", nNew.IsChecked == true ? "neue Geräte" : "", nBat.IsChecked == true ? "Batterie" : "", nNet.IsChecked == true ? "Internet" : "" }.Where(x => x.Length > 0).DefaultIfEmpty("keine")),
                        "KI-Auswertung: " + (aiFound && cAi.IsChecked == true && chosenModel.Length > 0 ? chosenModel : "aus / später"),
                        "Updates: " + (cUpd.IsChecked == true ? "beim Start prüfen" : "aus"),
                    };
                    if (ThemeKey() != s.Theme) l.Add("\nDas neue Design wird nach einem Neustart der App aktiv.");
                    sum.Text = string.Join("\n", l);
                } },
        };

        win = new WizardWindow(owner, "FritzNetMonitor – Einrichtung", pages, "Später einrichten", 720, 600) { FinishText = "Fertigstellen" };
        win.OnFinish = () =>
        {
            s.Theme = ThemeKey();
            s.StartPage = startKeys[Math.Max(0, startCombo.SelectedIndex)];
            s.BoxName = boxName.Text.Trim();
            double.TryParse(price.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var pv); if (pv > 0) s.PricePerKwh = pv;
            s.CloseToTray = cTray.IsChecked == true;
            s.Autostart = cAuto.IsChecked == true && !portable;
            s.NotifyOffline = nOff.IsChecked == true; s.NotifyNew = nNew.IsChecked == true; s.NotifyBattery = nBat.IsChecked == true; s.NotifyInternet = nNet.IsChecked == true; s.NotifyProblems = nProb.IsChecked == true;
            s.QuietEnabled = cQuiet.IsChecked == true; s.QuietFrom = qFrom.Text.Trim(); s.QuietTo = qTo.Text.Trim();
            s.AutoReport = cRep.IsChecked == true;
            s.OllamaUrl = aiUrl.Text.Trim();
            s.OllamaModel = aiFound && cAi.IsChecked == true ? chosenModel : s.OllamaModel;
            s.UpdateCheck = cUpd.IsChecked == true; s.UpdateSource = updSrc.Text.Trim();
            s.SetupDone = true;
            AppSettingsStore.Save();
            Tray.ApplyAutostart(s.Autostart);
            return Task.FromResult<string?>(null);
        };

        if (win.ShowDialog() == true) return result;
        s.OllamaUrl = origOllama; s.OllamaModel = origModel;
        return null;
    }
}
