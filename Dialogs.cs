using System.Windows;
using System.Windows.Controls;

namespace FritzNetMonitor;

static class Dlg
{
    public static Button Btn(string text, bool def = false, bool cancel = false) =>
        new() { Content = text, Padding = new Thickness(14, 5, 14, 5), IsDefault = def, IsCancel = cancel, Margin = new Thickness(8, 0, 0, 0) };

    public static Window Base(Window? owner, string title, double width)
    {
        var w = new Window
        {
            Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen, ShowInTaskbar = false
        };
        if (owner != null) w.Owner = owner;
        return w;
    }

    public static TextBlock Label(string t) => new() { Text = t, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 4, 0, 2) };
}

/// <summary>Eigener Name, Raum und Notiz zu einem Gerät.</summary>
public static class MetaDialog
{
    /// <summary>Ergebnis "Angeschlossen an": "" automatisch, "-" direkt an der Box, sonst Schlüssel des Adapters (nur gültig, wenn Adapter übergeben wurden).</summary>
    public static string? ViaResult;

    public static bool Show(Window owner, string title, string original, ref string alias, ref string room, ref string note, ref bool important, List<(string key, string name)>? adapters = null, string via = "")
    {
        var w = Dlg.Base(owner, "Gerät bearbeiten", 420);
        var a = new TextBox { Text = alias, Padding = new Thickness(6, 4, 6, 4) };
        var r = new ComboBox { IsEditable = true, Text = room, Padding = new Thickness(6, 4, 6, 4) };
        foreach (var x in MetaStore.Rooms()) r.Items.Add(x);
        var n = new TextBox { Text = note, Padding = new Thickness(6, 4, 6, 4), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 15 });
        p.Children.Add(new TextBlock { Text = "Originalname: " + original, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap });
        p.Children.Add(Dlg.Label("Eigener Name (wird in Karte und Listen angezeigt)")); p.Children.Add(a);
        p.Children.Add(Dlg.Label("Raum / Ort")); p.Children.Add(r);
        p.Children.Add(Dlg.Label("Notiz")); p.Children.Add(n);
        ComboBox? via2 = null;
        if (adapters is { Count: > 0 })
        {
            via2 = new ComboBox { Padding = new Thickness(6, 4, 6, 4) };
            via2.Items.Add("Automatisch (laut FRITZ!Box)"); via2.Items.Add("Direkt an der FRITZ!Box");
            foreach (var ad in adapters) via2.Items.Add(ad.name);
            int ix = adapters.FindIndex(x => x.key == via);
            via2.SelectedIndex = via == "-" ? 1 : ix >= 0 ? ix + 2 : 0;
            p.Children.Add(Dlg.Label("Angeschlossen an (Powerline-Adapter / Repeater)")); p.Children.Add(via2);
        }
        var imp = new CheckBox { Content = "★ Wichtiges Gerät (Offline-Meldungen, oben im Verlauf)", IsChecked = important, Margin = new Thickness(0, 10, 0, 0) };
        p.Children.Add(imp);
        p.Children.Add(new TextBlock { Text = "Wird nur lokal auf diesem PC gespeichert.", Foreground = System.Windows.Media.Brushes.Gray, FontSize = 11, Margin = new Thickness(0, 6, 0, 10) });
        var b = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Dlg.Btn("Speichern", def: true); ok.Click += (_, _) => w.DialogResult = true;
        b.Children.Add(Dlg.Btn("Abbrechen", cancel: true)); b.Children.Add(ok);
        p.Children.Add(b);
        w.Content = p; w.Loaded += (_, _) => a.Focus();
        if (w.ShowDialog() != true) return false;
        alias = a.Text.Trim(); room = r.Text.Trim(); note = n.Text.Trim(); important = imp.IsChecked == true;
        if (via2 != null) ViaResult = via2.SelectedIndex == 0 ? "" : via2.SelectedIndex == 1 ? "-" : adapters![via2.SelectedIndex - 2].key;
        return true;
    }
}

public static class Prompt
{
    public static string? Ask(Window owner, string title, string label, string initial)
    {
        var w = Dlg.Base(owner, title, 340);
        var t = new TextBox { Text = initial, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 2, 0, 12) };
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }); p.Children.Add(t);
        var b = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Dlg.Btn("OK", def: true); ok.Click += (_, _) => w.DialogResult = true;
        b.Children.Add(Dlg.Btn("Abbrechen", cancel: true)); b.Children.Add(ok);
        p.Children.Add(b); w.Content = p; w.Loaded += (_, _) => { t.Focus(); t.SelectAll(); };
        return w.ShowDialog() == true ? t.Text.Trim() : null;
    }
}

public class SettingsExtras { public Action? Backup, Restore, Boxes; }

public static class SettingsDialog
{
    public static void Show(Window owner, Action onChanged, Action markAllKnown, Action clearHistory, Action? checkUpdate = null, Action? runWizard = null, Action? providerReport = null, SettingsExtras? extras = null)
    {
        var s = AppSettingsStore.Current;
        var w = Dlg.Base(owner, "Einstellungen", 440);
        CheckBox C(string t, bool v) => new() { Content = t, IsChecked = v, Margin = new Thickness(0, 3, 0, 3) };
        var auto = C("Mit Windows starten (im Infobereich, ohne Fenster)", s.Autostart);
        if (AppEnv.Portable) { auto.IsEnabled = false; auto.IsChecked = false; auto.Content = "Mit Windows starten (im portablen Modus nicht verfügbar)"; }
        var tray = C("Beim Schließen im Infobereich weiterlaufen (Überwachung bleibt aktiv)", s.CloseToTray);
        var nOff = C("Gerät geht offline", s.NotifyOffline);
        var nNew = C("Neues, unbekanntes Gerät im Netz", s.NotifyNew);
        var nBat = C("Batterie schwach / Smart-Home-Gerät nicht erreichbar", s.NotifyBattery);
        var nNet = C("Internetverbindung getrennt / wieder da", s.NotifyInternet);
        var nProb = C("Erkannte Probleme (Kabelsignal, Ausfälle, schwaches WLAN …)", s.NotifyProblems);
        var nUpd = C("Verfügbare Updates für FRITZ!Box und Geräte", s.NotifyUpdates);
        var nImp = C("Ausfall wichtiger Geräte (★ / Gruppen mit Alarm) immer melden – auch in den stillen Zeiten", s.ImportantAlarm);
        var confirm = C("Offline erst melden, wenn das Gerät 2 Aktualisierungen in Folge fehlt (weniger Fehlalarme)", s.OfflineConfirm);
        var quiet = C("Stille Zeiten (keine Hinweise):", s.QuietEnabled);
        var qFrom = new TextBox { Text = s.QuietFrom, Width = 56, Padding = new Thickness(4, 2, 4, 2) };
        var qTo = new TextBox { Text = s.QuietTo, Width = 56, Padding = new Thickness(4, 2, 4, 2) };
        var quietRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 0, 0, 4) };
        quietRow.Children.Add(new TextBlock { Text = "von ", VerticalAlignment = VerticalAlignment.Center }); quietRow.Children.Add(qFrom);
        quietRow.Children.Add(new TextBlock { Text = "  bis ", VerticalAlignment = VerticalAlignment.Center }); quietRow.Children.Add(qTo);
        quietRow.Children.Add(new TextBlock { Text = "  Uhr (hh:mm)", VerticalAlignment = VerticalAlignment.Center, Foreground = System.Windows.Media.Brushes.Gray });
        var rep = C("Wöchentlichen HTML-Bericht automatisch speichern", s.AutoReport);
        var repDir = new TextBox { Text = s.ReportDir, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(22, 0, 0, 4), ToolTip = "Zielordner (leer = Dokumente\\FritzNetMonitor-Berichte)" };
        var theme = new ComboBox { Width = 170, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4) };
        foreach (var t in new[] { "Wie Windows (automatisch)", "Hell", "Dunkel" }) theme.Items.Add(t);
        theme.SelectedIndex = s.Theme == "light" ? 1 : s.Theme == "dark" ? 2 : 0;
        var updOn = C("Beim Start nach Updates suchen", s.UpdateCheck);
        var updSrc = new TextBox { Text = s.UpdateSource, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(22, 0, 0, 4), ToolTip = "Ordner/Netzfreigabe oder https-Adresse, in der version.json und FritzNetMonitor-Setup.exe liegen" };
        var updTok = new PasswordBox { Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(22, 0, 0, 4), ToolTip = "Nur für private GitHub-Repositories: Token mit Lesezugriff auf die Releases. Wird im Windows-Tresor gespeichert. Leer = unverändert." };
        var updBtn = Dlg.Btn("Jetzt prüfen"); updBtn.Margin = new Thickness(22, 0, 0, 0); updBtn.HorizontalAlignment = HorizontalAlignment.Left;
        updBtn.Click += (_, _) => { s.UpdateSource = updSrc.Text.Trim(); if (updTok.Password.Length > 0 && !SecretStore.IsLocked) SecretStore.Write(Updater.TokenTarget, updTok.Password); AppSettingsStore.Save(); w.DialogResult = false; checkUpdate?.Invoke(); };
        var startKeys = new List<string> { "last" }; var startCombo = new ComboBox { Width = 230, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4) };
        startCombo.Items.Add("Zuletzt geöffnete Seite");
        foreach (var kv in MainWindow.PageTitles.Where(k => k.Key != "HelpTab")) { startKeys.Add(kv.Key); startCombo.Items.Add(kv.Value); }
        startCombo.SelectedIndex = Math.Max(0, startKeys.IndexOf(s.StartPage));
        var ollama = new TextBox { Text = s.OllamaUrl, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 0, 4), ToolTip = "Adresse des Ollama-Servers. Standard: http://localhost:11434 (dieser PC)" };
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = "Einstellungen", FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 0, 0, 8) });
        p.Children.Add(auto); p.Children.Add(tray);
        p.Children.Add(new TextBlock { Text = "Design (wirkt nach Neustart der App)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        p.Children.Add(theme);
        p.Children.Add(new TextBlock { Text = "Startseite (nach dem Anmelden)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        p.Children.Add(startCombo);
        p.Children.Add(new TextBlock { Text = "Benachrichtigungen (Windows-Hinweis)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        p.Children.Add(nOff); p.Children.Add(nNew); p.Children.Add(nBat); p.Children.Add(nNet); p.Children.Add(nProb); p.Children.Add(nUpd); p.Children.Add(nImp);
        p.Children.Add(confirm); p.Children.Add(quiet); p.Children.Add(quietRow);
        p.Children.Add(new TextBlock { Text = "Bericht", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        p.Children.Add(rep); p.Children.Add(repDir);
        p.Children.Add(new TextBlock { Text = "KI-Auswertung (Ollama)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        p.Children.Add(ollama);
        p.Children.Add(new TextBlock { Text = "Es werden nur Messwerte und Gerätenamen gesendet (keine MAC-Adressen, keine öffentliche IP), nur auf Knopfdruck. Bei einer Adresse außerhalb dieses PCs verlassen diese Angaben den Rechner.", TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray, FontSize = 11, Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(new TextBlock { Text = "Updates", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        p.Children.Add(updOn); p.Children.Add(updSrc);
        p.Children.Add(new TextBlock { Text = "Quelle: Ordner/Freigabe, https-Adresse einer version.json oder github:Besitzer/Repository (Releases). Zugriffstoken nur für private Repositories:", FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(22, 0, 0, 3) });
        p.Children.Add(updTok); p.Children.Add(updBtn);
        p.Children.Add(new TextBlock { Text = "Internet-Anschluss (für den Provider-Bericht)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        var prov = new TextBox { Text = s.Provider, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 0, 4), ToolTip = "Name des Providers (nur im Bericht)" };
        var bookDown = new TextBox { Text = s.BookedDown > 0 ? s.BookedDown.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) : "", Width = 70, Padding = new Thickness(4, 2, 4, 2) };
        var bookUp = new TextBox { Text = s.BookedUp > 0 ? s.BookedUp.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) : "", Width = 70, Padding = new Thickness(4, 2, 4, 2) };
        var bookRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        bookRow.Children.Add(new TextBlock { Text = "Gebucht: Download ", VerticalAlignment = VerticalAlignment.Center }); bookRow.Children.Add(bookDown);
        bookRow.Children.Add(new TextBlock { Text = "  Upload ", VerticalAlignment = VerticalAlignment.Center }); bookRow.Children.Add(bookUp);
        bookRow.Children.Add(new TextBlock { Text = "  Mbit/s", VerticalAlignment = VerticalAlignment.Center, Foreground = System.Windows.Media.Brushes.Gray });
        var autoProv = C("Monatsbericht zum Monatswechsel automatisch speichern", s.AutoProviderReport);
        p.Children.Add(prov); p.Children.Add(bookRow); p.Children.Add(autoProv);
        var spRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 4) };
        var spCombo = new ComboBox { Width = 150 }; spCombo.Items.Add("Aus"); spCombo.Items.Add("Täglich"); spCombo.Items.Add("Wöchentlich"); spCombo.SelectedIndex = Math.Clamp(s.SpeedSchedule, 0, 2);
        var spTime = new TextBox { Text = s.SpeedTime, Width = 56, Padding = new Thickness(4, 2, 4, 2), VerticalContentAlignment = VerticalAlignment.Center };
        spRow.Children.Add(new TextBlock { Text = "Geschwindigkeitstest automatisch: ", VerticalAlignment = VerticalAlignment.Center }); spRow.Children.Add(spCombo);
        spRow.Children.Add(new TextBlock { Text = "  um ", VerticalAlignment = VerticalAlignment.Center }); spRow.Children.Add(spTime);
        spRow.Children.Add(new TextBlock { Text = " Uhr", VerticalAlignment = VerticalAlignment.Center });
        p.Children.Add(spRow);
        p.Children.Add(new TextBlock { Text = "Der Test lädt ca. 100–200 MB und läuft nur, solange die App läuft (Infobereich). Die Ergebnisse erscheinen im Provider-Bericht.", FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 0, 0, 4) });
        if (providerReport != null)
        {
            var pr = Dlg.Btn("Provider-Bericht erstellen …"); pr.Margin = new Thickness(0, 4, 0, 0); pr.HorizontalAlignment = HorizontalAlignment.Left; pr.Style = (Style)Application.Current.FindResource("Ghost");
            pr.ToolTip = "Ausfälle, Geschwindigkeitstests und Kabelsignal eines Monats als HTML-Bericht";
            pr.Click += (_, _) =>
            {
                s.Provider = prov.Text.Trim();
                double.TryParse(bookDown.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var bd); s.BookedDown = bd;
                double.TryParse(bookUp.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var bu); s.BookedUp = bu;
                AppSettingsStore.Save(); w.DialogResult = false; providerReport();
            };
            p.Children.Add(pr);
        }
        p.Children.Add(new TextBlock { Text = "Hilfe bei Problemen", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        var diag = Dlg.Btn("Diagnosepaket erstellen …"); diag.Margin = new Thickness(0); diag.HorizontalAlignment = HorizontalAlignment.Left; diag.Style = (Style)Application.Current.FindResource("Ghost");
        diag.ToolTip = "ZIP mit Version, Systemdaten, Einstellungen (ohne Zugangsdaten), Selbsttest und Fehlerdatei – ohne Verlauf und Gerätelisten";
        diag.Click += (_, _) =>
        {
            try
            {
                var dir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                var f = DiagPack.Create(dir, "");
                System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + f + "\"");
                MessageBox.Show(w, "Das Diagnosepaket liegt auf dem Desktop:\n" + System.IO.Path.GetFileName(f) + "\n\nEs enthält keine Kennwörter, keine Gerätelisten und keinen Verlauf; MAC-Adressen sind maskiert. Bitte vor dem Weitergeben kurz durchsehen.", "Diagnosepaket");
            }
            catch (Exception ex) { MessageBox.Show(w, "Das Paket konnte nicht erstellt werden: " + ex.Message); }
        };
        p.Children.Add(diag);
        var expc = new CheckBox { Content = "Erweiterte Smart-Home-Steuerung (Lampen, Dimmer, Rollläden – noch nicht an echten Geräten geprüft)", IsChecked = AppSettingsStore.Current.ExperimentalControl, Margin = new Thickness(0, 12, 0, 0) };
        expc.Click += (_, _) => { AppSettingsStore.Current.ExperimentalControl = expc.IsChecked == true; AppSettingsStore.Save(); };
        p.Children.Add(expc);
        var ph = AppSettingsStore.Current;
        var php = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var phc = new CheckBox { Content = "Warnungen zusätzlich aufs Handy senden (ntfy)", IsChecked = ph.PhoneAlerts };
        php.Children.Add(phc);
        php.Children.Add(new TextBlock { Text = "Installieren Sie die App „ntfy“ auf dem Handy und abonnieren Sie dort dasselbe Thema. Wer das Thema kennt, kann mitlesen – nehmen Sie deshalb das zufällige Thema oder einen eigenen Server. Gesendet werden Warntexte mit Gerätenamen.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 4, 0, 6) });
        var phs = new TextBox { Text = ph.NtfyServer, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 0, 4), ToolTip = "Server, z. B. https://ntfy.sh" };
        var pht = new TextBox { Text = ph.NtfyTopic, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 0, 4), ToolTip = "Thema (mindestens 8 Zeichen: Buchstaben, Ziffern, - und _)" };
        php.Children.Add(phs); php.Children.Add(pht);
        void SavePh() { ph.PhoneAlerts = phc.IsChecked == true; ph.NtfyServer = phs.Text.Trim(); ph.NtfyTopic = pht.Text.Trim(); AppSettingsStore.Save(); }
        phc.Click += (_, _) => { if (phc.IsChecked == true && !PhoneAlert.Valid(phs.Text.Trim(), pht.Text.Trim())) { MessageBox.Show(w, "Bitte zuerst Server und Thema eintragen (Thema: mindestens 8 Zeichen)."); phc.IsChecked = false; } SavePh(); };
        phs.LostFocus += (_, _) => SavePh(); pht.LostFocus += (_, _) => SavePh();
        var phr = new StackPanel { Orientation = Orientation.Horizontal };
        var phg = Dlg.Btn("Zufälliges Thema"); phg.Margin = new Thickness(0); phg.Style = (Style)Application.Current.FindResource("Ghost"); phg.Click += (_, _) => { pht.Text = PhoneAlert.RandomTopic(); SavePh(); };
        var pht2 = Dlg.Btn("Testnachricht"); pht2.Style = (Style)Application.Current.FindResource("Ghost");
        pht2.Click += async (_, _) =>
        {
            if (!PhoneAlert.Valid(phs.Text.Trim(), pht.Text.Trim())) { MessageBox.Show(w, "Bitte zuerst Server und Thema eintragen."); return; }
            var err = await PhoneAlert.SendAsync(phs.Text.Trim(), pht.Text.Trim(), "FritzNetMonitor", "Testnachricht – die Verbindung funktioniert.", false);
            MessageBox.Show(w, err == null ? "Gesendet. Sie sollte gleich in der ntfy-App erscheinen." : "Das Senden ist fehlgeschlagen: " + err);
        };
        phr.Children.Add(phg); phr.Children.Add(pht2); php.Children.Add(phr);
        p.Children.Add(php);
        p.Children.Add(new TextBlock { Text = "Daten", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 6) });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var known = Dlg.Btn("Alle als bekannt markieren"); known.Margin = new Thickness(0); known.Click += (_, _) => { markAllKnown(); MessageBox.Show(w, "Alle Geräte sind jetzt als bekannt markiert."); };
        var hist = Dlg.Btn("Verlauf löschen");
        hist.Click += (_, _) => { if (MessageBox.Show(w, "Den gesamten gespeicherten Verlauf löschen?", "Verlauf löschen", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) clearHistory(); };
        row.Children.Add(known); row.Children.Add(hist); p.Children.Add(row);
        if (extras != null)
        {
            var bk = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var b1 = Dlg.Btn("Sicherung erstellen …"); b1.Margin = new Thickness(0); b1.Style = (Style)Application.Current.FindResource("Ghost"); b1.ToolTip = "Einstellungen, Namen, Räume und Raumpläne (optional Verlauf) als ZIP sichern – z. B. für einen PC-Wechsel";
            b1.Click += (_, _) => { w.DialogResult = false; extras.Backup?.Invoke(); };
            var b2 = Dlg.Btn("Sicherung einspielen …"); b2.Style = (Style)Application.Current.FindResource("Ghost");
            b2.Click += (_, _) => { w.DialogResult = false; extras.Restore?.Invoke(); };
            bk.Children.Add(b1); bk.Children.Add(b2); p.Children.Add(bk);
            var ab = AppSettingsStore.Current;
            var abp = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var abc = new CheckBox { Content = "Automatisch täglich sichern (mit Verlauf)", IsChecked = ab.AutoBackup };
            abc.Click += (_, _) => { ab.AutoBackup = abc.IsChecked == true; AppSettingsStore.Save(); };
            abp.Children.Add(abc);
            var abr = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var abk = new TextBox { Text = ab.AutoBackupKeep.ToString(), Width = 36, Padding = new Thickness(4, 2, 4, 2), VerticalContentAlignment = VerticalAlignment.Center };
            abk.LostFocus += (_, _) => { if (int.TryParse(abk.Text, out var k) && k is >= 1 and <= 365) { ab.AutoBackupKeep = k; AppSettingsStore.Save(); } else abk.Text = ab.AutoBackupKeep.ToString(); };
            var abd = new TextBox { Text = AutoBackup.Dir(ab), Padding = new Thickness(4, 2, 4, 2), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            abd.LostFocus += (_, _) => { ab.AutoBackupDir = abd.Text.Trim() == AutoBackup.DefaultDir ? "" : abd.Text.Trim(); AppSettingsStore.Save(); };
            var abb = Dlg.Btn("Ordner …"); abb.Margin = new Thickness(0); abb.Style = (Style)Application.Current.FindResource("Ghost");
            abb.Click += (_, _) => { using var fd = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = abd.Text, Description = "Ordner für automatische Sicherungen (z. B. auf dem NAS)" }; if (fd.ShowDialog() == System.Windows.Forms.DialogResult.OK) { abd.Text = fd.SelectedPath; ab.AutoBackupDir = fd.SelectedPath; AppSettingsStore.Save(); } };
            DockPanel.SetDock(abb, Dock.Right); abr.Children.Add(abb); abr.Children.Add(abd); abp.Children.Add(abr);
            var abr2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            abr2.Children.Add(new TextBlock { Text = "Die letzten ", VerticalAlignment = VerticalAlignment.Center }); abr2.Children.Add(abk); abr2.Children.Add(new TextBlock { Text = " Sicherungen behalten", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 0) });
            var abn = Dlg.Btn("Jetzt sichern"); abn.Margin = new Thickness(0, 0, 6, 0); abn.Style = (Style)Application.Current.FindResource("Ghost");
            abn.Click += (_, _) => { try { var f = AutoBackup.Run(ab, DateTime.Now); ab.LastAutoBackup = DateTime.Now; AppSettingsStore.Save(); MessageBox.Show(w, "Gespeichert:\n" + f); } catch (Exception ex) { MessageBox.Show(w, "Die Sicherung ist fehlgeschlagen: " + ex.Message, "Sicherung", MessageBoxButton.OK, MessageBoxImage.Warning); } };
            var abw = Dlg.Btn("Letzte einspielen …"); abw.Style = (Style)Application.Current.FindResource("Ghost"); abw.ToolTip = "Öffnet die Auswahl im Sicherungsordner; die neueste Datei steht oben";
            abw.Click += (_, _) => { var o = w.Owner; w.DialogResult = false; Backup.RestoreInteractive(o, AutoBackup.Dir(ab)); };
            abr2.Children.Add(abn); abr2.Children.Add(abw); abp.Children.Add(abr2);
            abp.Children.Add(new TextBlock { Text = ab.LastAutoBackup == default ? "Noch keine automatische Sicherung." : "Letzte automatische Sicherung: " + ab.LastAutoBackup.ToString("dd.MM.yyyy HH:mm"), Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 6, 0, 0) });
            p.Children.Add(abp);
            var b3 = Dlg.Btn("Alle Boxen im Überblick …"); b3.Margin = new Thickness(0, 8, 0, 0); b3.HorizontalAlignment = HorizontalAlignment.Left; b3.Style = (Style)Application.Current.FindResource("Ghost");
            b3.Click += (_, _) => { w.DialogResult = false; extras.Boxes?.Invoke(); };
            p.Children.Add(b3);
        }
        if (runWizard != null)
        {
            var wz = Dlg.Btn("Einrichtungsassistent …"); wz.Margin = new Thickness(0, 8, 0, 0); wz.HorizontalAlignment = HorizontalAlignment.Left; wz.Style = (Style)Application.Current.FindResource("Ghost");
            wz.ToolTip = "Verbindung und Grundeinstellungen Schritt für Schritt neu durchgehen";
            wz.Click += (_, _) => { w.DialogResult = false; runWizard(); };
            p.Children.Add(wz);
        }
        var b = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var ok = Dlg.Btn("Speichern", def: true); ok.Click += (_, _) => w.DialogResult = true;
        b.Children.Add(Dlg.Btn("Abbrechen", cancel: true)); b.Children.Add(ok); p.Children.Add(b);
        w.Content = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        w.SizeToContent = SizeToContent.Height; w.MaxHeight = Math.Max(400, SystemParameters.WorkArea.Height * 0.92);
        if (w.ShowDialog() != true) return;
        s.Theme = theme.SelectedIndex == 1 ? "light" : theme.SelectedIndex == 2 ? "dark" : "auto";
        s.OllamaUrl = ollama.Text.Trim();
        s.StartPage = startKeys[Math.Max(0, startCombo.SelectedIndex)];
        s.UpdateCheck = updOn.IsChecked == true; s.UpdateSource = updSrc.Text.Trim();
        s.Autostart = auto.IsChecked == true; s.CloseToTray = tray.IsChecked == true;
        s.NotifyOffline = nOff.IsChecked == true; s.NotifyNew = nNew.IsChecked == true;
        s.NotifyBattery = nBat.IsChecked == true; s.NotifyInternet = nNet.IsChecked == true; s.NotifyProblems = nProb.IsChecked == true; s.NotifyUpdates = nUpd.IsChecked == true; s.ImportantAlarm = nImp.IsChecked == true;
        s.OfflineConfirm = confirm.IsChecked == true; s.QuietEnabled = quiet.IsChecked == true;
        if (TimeSpan.TryParse(qFrom.Text, out _)) s.QuietFrom = qFrom.Text.Trim();
        if (TimeSpan.TryParse(qTo.Text, out _)) s.QuietTo = qTo.Text.Trim();
        s.AutoReport = rep.IsChecked == true; s.ReportDir = repDir.Text.Trim();
        s.Provider = prov.Text.Trim(); s.AutoProviderReport = autoProv.IsChecked == true;
        s.SpeedSchedule = spCombo.SelectedIndex; if (TimeSpan.TryParse(spTime.Text, out _)) s.SpeedTime = spTime.Text.Trim();
        { double.TryParse(bookDown.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var bd2); s.BookedDown = bd2 > 0 ? bd2 : 0;
          double.TryParse(bookUp.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var bu2); s.BookedUp = bu2 > 0 ? bu2 : 0; }
        AppSettingsStore.Save();
        Tray.ApplyAutostart(s.Autostart);
        onChanged();
    }
}


/// <summary>Auswahl, welche Geräte an einem Powerline-Adapter/Repeater hängen (auch ausgeschaltete wie ein NAS).</summary>
public static class AssignDialog
{
    /// <summary>Gibt je Gerät-Schlüssel an, ob es an den Adapter gehört; null bei Abbruch.</summary>
    public static Dictionary<string, bool>? Show(Window owner, string adapterName, List<(string key, string name, bool online, bool assigned)> devices)
    {
        var w = Dlg.Base(owner, "Geräte zuordnen", 460);
        var list = new StackPanel();
        var boxes = new List<(string key, CheckBox cb)>();
        foreach (var dv in devices.OrderByDescending(x => x.assigned).ThenBy(x => x.name, StringComparer.OrdinalIgnoreCase))
        {
            var cb = new CheckBox { Content = dv.name + (dv.online ? "" : "  (offline)"), IsChecked = dv.assigned, Margin = new Thickness(0, 2, 0, 2) };
            list.Children.Add(cb); boxes.Add((dv.key, cb));
        }
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = "Geräte an „" + adapterName + "“", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 4) });
        p.Children.Add(new TextBlock { Text = "Markieren Sie die Geräte, die an der LAN-Buchse dieses Geräts hängen. Das gilt auch, wenn sie gerade ausgeschaltet sind – sie erscheinen dann grau auf der Karte.", TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 0, 0, 8) });
        p.Children.Add(new ScrollViewer { Content = list, MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var b = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var ok = Dlg.Btn("Speichern", def: true); ok.Click += (_, _) => w.DialogResult = true;
        b.Children.Add(Dlg.Btn("Abbrechen", cancel: true)); b.Children.Add(ok); p.Children.Add(b);
        w.Content = p;
        if (w.ShowDialog() != true) return null;
        return boxes.ToDictionary(x => x.key, x => x.cb.IsChecked == true);
    }
}
