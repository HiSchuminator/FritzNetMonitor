using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>Aktionen, die die Einstellungsseite vom Hauptfenster braucht.</summary>
public class SettingsActions
{
    public Func<List<NetDevice>>? NetDevices;
    public Action? MarkAllKnown, ClearHistory, CheckUpdate, RunWizard, ProviderReport, Backup, Restore, Boxes, ExportPack, ImportPack;
}

/// <summary>Seite „Einstellungen“: Änderungen werden sofort gespeichert. Jedes Feld erklärt, was erwartet wird, mit Beispiel.</summary>
public class SettingsView : ScrollViewer
{
    readonly StackPanel _root = new() { Margin = new Thickness(0, 4, 8, 24), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Window _owner; readonly SettingsActions _act;
    static Brush Muted => (Brush)Application.Current.FindResource("Muted");
    static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x1C)), Amber = new SolidColorBrush(Color.FromRgb(0xB4, 0x53, 0x09)), Green = new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D));
    static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    AppSettings S => AppSettingsStore.Current;

    public SettingsView(Window owner, SettingsActions act) { _owner = owner; _act = act; Content = _root; VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }

    // ---------- Bausteine ----------
    StackPanel Section(string title, string intro)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 0, 0, 2) });
        if (intro.Length > 0) p.Children.Add(Help(intro, 0, 0, 0, 8));
        _root.Children.Add(new Border { Style = (Style)Application.Current.FindResource("CardBorder"), Padding = new Thickness(18), Margin = new Thickness(0, 0, 0, 14), Child = p });
        return p;
    }

    static TextBlock Help(string t, double l = 0, double tp = 0, double r = 0, double b = 4) => new() { Text = t, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(l, tp, r, b) };
    static TextBlock Label(string t) => new() { Text = t, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) };
    static Button Btn(string t, Action a, string? tip = null) { var b = new Button { Content = t, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 4, 8, 0), Style = (Style)Application.Current.FindResource("Ghost"), HorizontalAlignment = HorizontalAlignment.Left }; if (tip != null) b.ToolTip = tip; b.Click += (_, _) => a(); return b; }

    void Check(StackPanel p, string label, string help, bool value, Action<bool> set)
    {
        var c = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 8, 0, 0) };
        c.Click += (_, _) => { set(c.IsChecked == true); AppSettingsStore.Save(); };
        p.Children.Add(c); if (help.Length > 0) p.Children.Add(Help(help, 22));
    }

    /// <summary>Textfeld mit Titel, Erklärung und Prüfung. validate liefert null (ok), "Text" (Fehler, wird nicht gespeichert) oder "!Text" (Hinweis, wird gespeichert).</summary>
    TextBox Field(StackPanel p, string label, string help, string value, Func<string, string?> validate, Action<string> set, double width = 0, UIElement? after = null)
    {
        p.Children.Add(Label(label)); if (help.Length > 0) p.Children.Add(Help(help));
        var row = new DockPanel { LastChildFill = true };
        var tb = new TextBox { Text = value, Padding = new Thickness(6, 4, 6, 4) }; if (width > 0) { tb.Width = width; tb.HorizontalAlignment = HorizontalAlignment.Left; }
        if (after != null) { DockPanel.SetDock(after, Dock.Right); row.Children.Add(after); }
        row.Children.Add(tb); p.Children.Add(row);
        var msg = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), Visibility = Visibility.Collapsed }; p.Children.Add(msg);
        void Commit()
        {
            var v = tb.Text.Trim(); var err = validate(v);
            if (err != null && !err.StartsWith("!")) { msg.Text = "✘ " + err + " – nicht gespeichert."; msg.Foreground = Red; msg.Visibility = Visibility.Visible; return; }
            set(v); AppSettingsStore.Save();
            msg.Text = err != null ? "⚠ " + err.Substring(1) : "✔ gespeichert"; msg.Foreground = err != null ? Amber : Green; msg.Visibility = Visibility.Visible;
        }
        tb.LostFocus += (_, _) => Commit();
        tb.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };
        tb.TextChanged += (_, _) => msg.Visibility = Visibility.Collapsed;
        return tb;
    }

    Button FolderBtn(Func<TextBox?> box, string desc, TextBox[] holder) =>
        Btn("Ordner wählen …", () =>
        {
            using var fd = new System.Windows.Forms.FolderBrowserDialog { Description = desc, SelectedPath = holder[0]?.Text ?? "" };
            if (fd.ShowDialog() == System.Windows.Forms.DialogResult.OK && holder[0] != null) { holder[0].Text = fd.SelectedPath; holder[0].Focus(); holder[0].MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next)); }
        });

    static string? Time(string v) => TimeSpan.TryParseExact(v, new[] { "h\\:mm", "hh\\:mm" }, CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1) ? null : "Bitte eine Uhrzeit im Format hh:mm eingeben, z. B. 22:00";
    static string? Url(string v, bool allowEmpty) => v.Length == 0 ? (allowEmpty ? null : "Bitte eine Adresse eingeben") : Uri.TryCreate(v, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") && u.Host.Length > 0 ? null : "Die Adresse muss mit http:// oder https:// beginnen, z. B. http://localhost:11434";
    static string? Folder(string v) => v.Length == 0 ? null : (Directory.Exists(v) ? null : "!Dieser Ordner existiert (noch) nicht oder ist gerade nicht erreichbar – er wird beim Speichern angelegt, falls möglich.");
    static string? Mbit(string v) => v.Length == 0 || (double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0 && d <= 100000) ? null : "Bitte eine Zahl in Mbit/s eingeben, z. B. 250 oder 16,5";
    static double Num(string v) => double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0 ? d : 0;
    static string N(double d) => d > 0 ? d.ToString("0.##", De) : "";

    // ---------- Aufbau ----------
    public void Rebuild()
    {
        _root.Children.Clear(); var s = S;

        // --- Allgemein
        var g = Section("Allgemein", "Start, Fenster und Aussehen der App.");
        Check(g, AppEnv.Portable ? "Mit Windows starten (im portablen Modus nicht verfügbar)" : "Mit Windows starten", "Startet die App bei der Windows-Anmeldung im Infobereich (neben der Uhr), ohne Fenster – damit die Überwachung dauerhaft läuft.", s.Autostart && !AppEnv.Portable, v => { s.Autostart = v; Tray.ApplyAutostart(v); });
        if (AppEnv.Portable && g.Children[^2] is CheckBox ac) { ac.IsEnabled = false; ac.IsChecked = false; }
        Check(g, "Beim Schließen im Infobereich weiterlaufen", "Das „X“ oben rechts beendet die App nicht, sondern blendet das Fenster aus; Überwachung und Meldungen laufen weiter. Beenden: Rechtsklick auf das Symbol neben der Uhr → Beenden.", s.CloseToTray, v => s.CloseToTray = v);
        g.Children.Add(Label("Design")); g.Children.Add(Help("Hell, dunkel oder wie in Windows eingestellt. Wirkt nach einem Neustart der App."));
        var theme = new ComboBox { Width = 230, HorizontalAlignment = HorizontalAlignment.Left }; foreach (var t in new[] { "Wie Windows (automatisch)", "Hell", "Dunkel" }) theme.Items.Add(t);
        theme.SelectedIndex = s.Theme == "light" ? 1 : s.Theme == "dark" ? 2 : 0;
        theme.SelectionChanged += (_, _) => { s.Theme = theme.SelectedIndex == 1 ? "light" : theme.SelectedIndex == 2 ? "dark" : "auto"; AppSettingsStore.Save(); };
        g.Children.Add(theme);
        g.Children.Add(Label("Startseite")); g.Children.Add(Help("Diese Seite wird nach der Anmeldung zuerst angezeigt."));
        var keys = new List<string> { "last" }; var start = new ComboBox { Width = 230, HorizontalAlignment = HorizontalAlignment.Left }; start.Items.Add("Zuletzt geöffnete Seite");
        foreach (var kv in MainWindow.PageTitles.Where(k => k.Key is not ("HelpTab" or "SettingsTab"))) { keys.Add(kv.Key); start.Items.Add(kv.Value); }
        start.SelectedIndex = Math.Max(0, keys.IndexOf(s.StartPage));
        start.SelectionChanged += (_, _) => { s.StartPage = keys[Math.Max(0, start.SelectedIndex)]; AppSettingsStore.Save(); };
        g.Children.Add(start);

        // --- Benachrichtigungen
        var n = Section("Benachrichtigungen", "Windows-Hinweise unten rechts. Was hier abgewählt ist, wird nicht gemeldet (im Ereignisprotokoll steht es trotzdem).");
        Check(n, "Gerät geht offline", "", s.NotifyOffline, v => s.NotifyOffline = v);
        Check(n, "Neues, unbekanntes Gerät im Netz", "Hilfreich, um fremde Geräte im WLAN zu bemerken.", s.NotifyNew, v => s.NotifyNew = v);
        Check(n, "Batterie schwach / Smart-Home-Gerät nicht erreichbar", "", s.NotifyBattery, v => s.NotifyBattery = v);
        Check(n, "Internetverbindung getrennt / wieder da", "", s.NotifyInternet, v => s.NotifyInternet = v);
        Check(n, "Erkannte Probleme", "Kabelsignal, wiederholte Ausfälle, schwaches WLAN und Ähnliches aus der Analyse.", s.NotifyProblems, v => s.NotifyProblems = v);
        Check(n, "Verfügbare Updates für FRITZ!Box und Geräte", "", s.NotifyUpdates, v => s.NotifyUpdates = v);
        Check(n, "Ausfall wichtiger Geräte immer melden", "Gilt für Geräte mit ★ und Gruppen mit Alarm – auch in den stillen Zeiten.", s.ImportantAlarm, v => s.ImportantAlarm = v);
        Check(n, "Offline erst nach zwei Aktualisierungen in Folge melden", "Vermeidet Fehlalarme, wenn ein Gerät nur kurz nicht antwortet. Die Meldung kommt dadurch ein paar Minuten später.", s.OfflineConfirm, v => s.OfflineConfirm = v);
        Check(n, "Stille Zeiten (keine Hinweise)", "In dieser Zeit gibt es keine Windows-Hinweise, außer bei wichtigen Geräten (siehe oben).", s.QuietEnabled, v => s.QuietEnabled = v);
        var qr = new StackPanel { Orientation = Orientation.Horizontal };
        n.Children.Add(Label("Stille Zeit von … bis"));
        n.Children.Add(Help("Uhrzeiten im Format hh:mm. Beispiel: von 22:00 bis 07:00 (über Mitternacht möglich)."));
        var qf = new TextBox { Text = s.QuietFrom, Width = 70, Padding = new Thickness(6, 4, 6, 4) }; var qt = new TextBox { Text = s.QuietTo, Width = 70, Padding = new Thickness(6, 4, 6, 4) };
        var qm = new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 0) };
        void QSave() { var e = Time(qf.Text.Trim()) ?? Time(qt.Text.Trim()); if (e != null) { qm.Text = "✘ " + e + " – nicht gespeichert."; qm.Foreground = Red; return; } s.QuietFrom = qf.Text.Trim(); s.QuietTo = qt.Text.Trim(); AppSettingsStore.Save(); qm.Text = "✔ gespeichert"; qm.Foreground = Green; }
        qf.LostFocus += (_, _) => QSave(); qt.LostFocus += (_, _) => QSave();
        qr.Children.Add(qf); qr.Children.Add(new TextBlock { Text = "  bis  ", VerticalAlignment = VerticalAlignment.Center }); qr.Children.Add(qt); qr.Children.Add(new TextBlock { Text = "  Uhr", VerticalAlignment = VerticalAlignment.Center });
        n.Children.Add(qr); n.Children.Add(qm);

        // --- Handy
        var ph = Section("Warnungen aufs Handy (ntfy)", "Zusätzlich zu den Windows-Hinweisen können Warnungen über den kostenlosen Dienst ntfy auf Ihr Handy kommen – auch unterwegs. Installieren Sie dazu die App „ntfy“ und abonnieren Sie dort dasselbe Thema.");
        var phc = new CheckBox { Content = "Warnungen aufs Handy senden", IsChecked = s.PhoneAlerts, Margin = new Thickness(0, 4, 0, 0) };
        var topicBox = new TextBox[1]; TextBox? srvBox = null;
        phc.Click += (_, _) =>
        {
            if (phc.IsChecked == true && !PhoneAlert.Valid(s.NtfyServer, s.NtfyTopic)) { MessageBox.Show(_owner, "Bitte zuerst Server und Thema eintragen (Thema: mindestens 8 Zeichen).", "ntfy"); phc.IsChecked = false; }
            s.PhoneAlerts = phc.IsChecked == true; AppSettingsStore.Save();
        };
        ph.Children.Add(phc);
        srvBox = Field(ph, "ntfy-Server", "Adresse des Servers, mit https://. Der öffentliche Dienst ist https://ntfy.sh; wer einen eigenen Server betreibt, trägt dessen Adresse ein.", s.NtfyServer, v => Url(v, false), v => s.NtfyServer = v);
        topicBox[0] = Field(ph, "Thema", "Name des „Kanals“, den Sie auf dem Handy abonnieren. Erlaubt: Buchstaben, Ziffern, - und _, mindestens 8 Zeichen. Beispiel: fnm-k3j9x2m4q8w1z7v5. Das Thema wirkt wie ein Kennwort: Wer es kennt, liest mit – nehmen Sie am besten das zufällige Thema.", s.NtfyTopic,
            v => v.Length == 0 || PhoneAlert.Valid("https://x", v) ? null : "Das Thema braucht mindestens 8 Zeichen aus Buchstaben, Ziffern, - und _", v => s.NtfyTopic = v);
        var pr = new StackPanel { Orientation = Orientation.Horizontal };
        pr.Children.Add(Btn("Zufälliges Thema erzeugen", () => { topicBox[0].Text = PhoneAlert.RandomTopic(); s.NtfyTopic = topicBox[0].Text; AppSettingsStore.Save(); }));
        pr.Children.Add(Btn("Testnachricht senden", async () =>
        {
            if (!PhoneAlert.Valid(s.NtfyServer, s.NtfyTopic)) { MessageBox.Show(_owner, "Bitte zuerst Server und Thema eintragen.", "ntfy"); return; }
            var err = await PhoneAlert.SendAsync(s.NtfyServer, s.NtfyTopic, "FritzNetMonitor", "Testnachricht – die Verbindung funktioniert.", false);
            MessageBox.Show(_owner, err == null ? "Gesendet. Sie sollte gleich in der ntfy-App erscheinen." : "Das Senden ist fehlgeschlagen: " + err, "ntfy");
        }));
        pr.Children.Add(Btn("Server prüfen", async () => MessageBox.Show(_owner, await PhoneAlert.CheckServerAsync(s.NtfyServer), "ntfy-Server")));
        pr.Children.Add(Btn("Eigenen Server einrichten …", () => MessageBox.Show(_owner, PhoneAlert.OwnServerGuide, "Eigener ntfy-Server")));
        ph.Children.Add(pr);
        ph.Children.Add(Help("Gesendet werden nur Warntexte mit Gerätenamen.", 0, 6));

        // --- Berichte und Provider
        var rp = Section("Berichte und Internetanbieter", "Hilft, Ausfälle und zu niedrige Geschwindigkeit gegenüber dem Anbieter zu belegen.");
        Check(rp, "Wöchentlichen Netzwerk-Bericht automatisch speichern", "Eine HTML-Datei mit Geräten, Ausfällen und Auffälligkeiten der Woche.", s.AutoReport, v => s.AutoReport = v);
        var repBox = new TextBox[1];
        repBox[0] = Field(rp, "Speicherort der Berichte", "Ordner, in dem die Berichte abgelegt werden. Leer lassen = Dokumente\\FritzNetMonitor-Berichte. Beispiele: D:\\Berichte\\Netz oder \\\\Fischu-NAS\\Backup\\Berichte", s.ReportDir, Folder, v => s.ReportDir = v, 0, FolderBtn(() => repBox[0], "Ordner für die Berichte", repBox));
        Field(rp, "Name des Internetanbieters", "Erscheint nur im Provider-Bericht. Beispiel: Vodafone Kabel", s.Provider, _ => null, v => s.Provider = v, 320);
        Field(rp, "Gebuchte Download-Geschwindigkeit (Mbit/s)", "Laut Vertrag. Nur Zahl, ohne Einheit. Beispiel: 1000 oder 250. Der Bericht vergleicht damit die gemessenen Werte. Leer = unbekannt.", N(s.BookedDown), Mbit, v => s.BookedDown = Num(v), 120);
        Field(rp, "Gebuchte Upload-Geschwindigkeit (Mbit/s)", "Laut Vertrag, nur Zahl. Beispiel: 50. Bei Kabelanschlüssen ist der Upload meist deutlich kleiner als der Download.", N(s.BookedUp), Mbit, v => s.BookedUp = Num(v), 120);
        Check(rp, "Provider-Bericht zum Monatswechsel automatisch speichern", "Am Monatsanfang wird der Bericht des Vormonats im Berichtsordner abgelegt.", s.AutoProviderReport, v => s.AutoProviderReport = v);
        rp.Children.Add(Label("Geschwindigkeitstest automatisch")); rp.Children.Add(Help("Misst regelmäßig die tatsächliche Internetgeschwindigkeit und trägt sie in den Provider-Bericht ein. Der Test lädt etwa 100–200 MB und läuft nur, solange die App läuft (auch im Infobereich)."));
        var spRow = new StackPanel { Orientation = Orientation.Horizontal };
        var sp = new ComboBox { Width = 150 }; sp.Items.Add("Aus"); sp.Items.Add("Täglich"); sp.Items.Add("Wöchentlich"); sp.SelectedIndex = Math.Clamp(s.SpeedSchedule, 0, 2);
        var spt = new TextBox { Text = s.SpeedTime, Width = 70, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(10, 0, 0, 0) };
        var spm = new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 0) };
        sp.SelectionChanged += (_, _) => { s.SpeedSchedule = sp.SelectedIndex; AppSettingsStore.Save(); };
        spt.LostFocus += (_, _) => { var e = Time(spt.Text.Trim()); if (e != null) { spm.Text = "✘ " + e + " – nicht gespeichert."; spm.Foreground = Red; } else { s.SpeedTime = spt.Text.Trim(); AppSettingsStore.Save(); spm.Text = "✔ gespeichert"; spm.Foreground = Green; } };
        spRow.Children.Add(sp); spRow.Children.Add(new TextBlock { Text = "  um ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) }); spRow.Children.Add(spt); spRow.Children.Add(new TextBlock { Text = "  Uhr (hh:mm, z. B. 03:30)", VerticalAlignment = VerticalAlignment.Center, Foreground = Muted });
        rp.Children.Add(spRow); rp.Children.Add(spm);
        rp.Children.Add(Btn("Provider-Bericht erstellen …", () => _act.ProviderReport?.Invoke(), "Ausfälle, Geschwindigkeitstests und Kabelsignal eines Monats als HTML-Bericht"));

        // --- KI
        var ai = Section("KI-Auswertung (Ollama)", "Optional: Die Analyse-Seite kann ihre Messwerte von einem lokalen KI-Programm (Ollama) erklären lassen. Gesendet werden nur Messwerte und Gerätenamen (keine MAC-Adressen, keine öffentliche IP) und nur auf Knopfdruck.");
        Field(ai, "Adresse des Ollama-Servers", "Standard ist dieser PC: http://localhost:11434. Läuft Ollama auf einem anderen Rechner, dessen Adresse eintragen, z. B. http://192.168.178.40:11434 – dann verlassen die Angaben diesen PC.", s.OllamaUrl, v => Url(v, false), v => s.OllamaUrl = v);

        // --- Tapo
        var tp = Section("Tapo-Steckdosen und -Lampen", "Zeigt TP-Link-Tapo-Geräte (Steckdosen P100/P110/P115, Leiste P300, Lampen) bei den Smart-Home-Geräten und im Stromverbrauch, mit Leistung (P110/P115) und Schalter. Neue Tapo-Geräte werden automatisch gefunden. Die Verbindung läuft nur im Heimnetz, nicht über die TP-Link-Cloud.");
        Field(tp, "E-Mail des TP-Link-Kontos", "Dieselbe E-Mail wie in der Tapo-App. Leer lassen = Tapo-Anbindung aus.", s.TapoUser, v => v.Length == 0 || v.Contains('@') ? null : "Bitte die E-Mail-Adresse des TP-Link-Kontos eintragen.", v => s.TapoUser = v.Trim());
        tp.Children.Add(Label("Kennwort des TP-Link-Kontos")); tp.Children.Add(Help("Wird verschlüsselt im Windows-Tresor gespeichert und nur an Ihre Tapo-Geräte im Heimnetz gesendet. In der Tapo-App unter „Ich“ → „Tapo Lab / Konto“ lässt sich das Kennwort prüfen. Zum Löschen den Knopf unten benutzen.", 0, 0));
        var tpw = new PasswordBox { Padding = new Thickness(6, 4, 6, 4) }; tp.Children.Add(tpw);
        var tpMsg = new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap }; tp.Children.Add(tpMsg);
        SecretDots.Mark(tpw, SecretDots.Stored(TapoPlugs.Target));
        tpw.LostFocus += (_, _) => { var v = SecretDots.Val(tpw); if (v.Length > 0 && !SecretStore.IsLocked) { SecretStore.Write(TapoPlugs.Target, v); SecretDots.Mark(tpw, true); tpMsg.Text = "✔ Kennwort gespeichert"; tpMsg.Foreground = (Brush)new BrushConverter().ConvertFromString("#16A34A")!; } };
        Field(tp, "Weitere Adressen (optional)", "Nur nötig, wenn ein Tapo-Gerät in der Geräteliste nicht „Tapo“ oder seine Modellnummer im Namen trägt. IP-Adressen mit Komma getrennt, z. B. 192.168.178.61, 192.168.178.62.", s.TapoIps, v => null, v => s.TapoIps = v.Trim());
        var tpr = new StackPanel { Orientation = Orientation.Horizontal };
        tpr.Children.Add(Btn("Verbindung testen", async () => { AppSettingsStore.Save(); tpMsg.Text = "Prüfe …"; var r = await TapoPlugs.TestAsync(_act.NetDevices?.Invoke() ?? new List<NetDevice>()); MessageBox.Show(_owner, r, "Tapo-Geräte"); tpMsg.Text = ""; }));
        tpr.Children.Add(Btn("Kennwort löschen", () => { SecretStore.Delete(TapoPlugs.Target); SecretDots.Mark(tpw, false); tpMsg.Text = "Kennwort gelöscht"; }));
        tp.Children.Add(tpr);

        // --- Strompreis
        var spr = Section("Strompreis", "Mit dem Preis rechnet die App alle Stromkosten aus (Kachel „Stromverbrauch“, Monatswerte, Heizung). Die Zahlen stehen auf Ihrer Stromrechnung oder im Vertrag.");
        Field(spr, "Arbeitspreis in € je kWh (brutto)", "Der Preis je Kilowattstunde mit Mehrwertsteuer, z. B. 0,32 – oder in Cent: 32. Nur dieser Wert geht in die Kosten der Geräte ein.", s.PricePerKwh.ToString("0.0000", System.Globalization.CultureInfo.GetCultureInfo("de-DE")).TrimEnd('0').TrimEnd(','),
            v => { if (v.Length == 0) return null; return double.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0 && d < 500 ? null : "Bitte eine Zahl größer 0 eintragen, z. B. 0,32 oder 32 (Cent)."; },
            v => { if (double.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0) s.PricePerKwh = d >= 5 ? d / 100 : d; });
        Field(spr, "Grundpreis in € pro Monat (optional)", "Der feste Betrag des Anbieters unabhängig vom Verbrauch (steht oft als Jahrespreis auf der Rechnung: durch 12 teilen). Er hängt nicht an einzelnen Geräten und fließt deshalb nicht in deren Kosten ein; die Seite „Stromverbrauch“ zeigt ihn nur als Hinweis.", s.BasePricePerMonth > 0 ? s.BasePricePerMonth.ToString("0.00", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) : "",
            v => v.Length == 0 || (double.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d >= 0 && d < 1000) ? null : "Bitte einen Betrag eintragen, z. B. 12,50.",
            v => s.BasePricePerMonth = double.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d >= 0 ? d : 0);

        // --- MQTT
        var mq = Section("MQTT (Zähler und Messwerte)", "Liest Messwerte von einem MQTT-Server im Heimnetz (z. B. Mosquitto oder Home Assistant), zu dem Geräte ihre Werte senden: Tasmota/Hichi, Shelly mit MQTT oder ein auf einen eigenen Server umgestellter OBI Energy Tracker. Nur lesend. Jedes Thema mit Leistungs- oder Zählerwerten erscheint als Zähler in der Smart-Home-Liste und kann dort umbenannt werden.");
        Field(mq, "Adresse des MQTT-Servers (leer = aus)", "z. B. 192.168.178.40 oder 192.168.178.40:1883. Mit mqtts://… oder Port 8883 wird verschlüsselt verbunden.", s.MqttServer, v => null, v => s.MqttServer = v.Trim());
        Field(mq, "Benutzername (optional)", "Nur wenn der Server Anmeldung verlangt.", s.MqttUser, v => null, v => s.MqttUser = v.Trim());
        mq.Children.Add(Label("Kennwort (optional)")); mq.Children.Add(Help("Wird verschlüsselt im Windows-Tresor gespeichert und nur an Ihren MQTT-Server gesendet."));
        var mqw = new PasswordBox { Padding = new Thickness(6, 4, 6, 4) }; mq.Children.Add(mqw);
        SecretDots.Mark(mqw, SecretDots.Stored(ExtraSecrets.Mqtt));
        mqw.LostFocus += (_, _) => { var v = SecretDots.Val(mqw); if (v.Length > 0 && !SecretStore.IsLocked) { SecretStore.Write(ExtraSecrets.Mqtt, v); SecretDots.Mark(mqw, true); } };
        Field(mq, "Themen", "Welche Themen gelesen werden, mit Komma getrennt; # steht für „alles darunter“, + für eine Ebene. Standard: obi/#, tele/+/SENSOR (OBI-Server und Tasmota).", s.MqttTopics, v => v.Trim().Length == 0 ? "Bitte mindestens ein Thema eintragen." : null, v => s.MqttTopics = v.Trim());
        Check(mq, "Zertifikat des Servers nicht prüfen", "Nur bei verschlüsselter Verbindung zu einem eigenen Server im Heimnetz mit selbst erstelltem Zertifikat.", s.MqttInsecure, v => s.MqttInsecure = v);
        Field(mq, "Faktor Zählerstand → Wattstunden", "Nur nötig, wenn ein Gerät nur einen Zählerstand sendet (wie der OBI-Lesekopf): daraus berechnet die App die Leistung. 1 = Zählerstand ist in Wattstunden; 1000 = in kWh. Die Einheit des OBI-Zählerstands ist nicht sicher bekannt.", s.MqttEnergyToWh.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture), v => double.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0 ? null : "Bitte eine Zahl größer 0 eintragen.", v => { if (double.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0) s.MqttEnergyToWh = d; });
        var mqr = new StackPanel { Orientation = Orientation.Horizontal };
        mqr.Children.Add(Btn("Verbindung testen", async () => { AppSettingsStore.Save(); var r = await MqttMeters.TestAsync(new MqttMeters.Config(s.MqttServer, s.MqttUser, SecretStore.IsLocked ? "" : (SecretStore.Read(ExtraSecrets.Mqtt) ?? ""), s.MqttTopics, s.MqttInsecure, s.MqttEnergyToWh)); MessageBox.Show(_owner, r, "MQTT"); }));
        mq.Children.Add(mqr);

        // --- OBI-Konto
        var ob = Section("OBI-Konto (Energy Tracker, inoffiziell)", "Der OBI Energy Tracker bietet keine lokale Schnittstelle. Mit E-Mail und Kennwort Ihres heyOBI-Kontos kann die App – nur lesend – bei OBI nachsehen, was der Tracker meldet. Die Schnittstelle ist nicht offiziell, von Dritten erforscht und kann sich ändern. Die Zugangsdaten gehen nur an obi.de und die OBI-Server.");
        Field(ob, "E-Mail des OBI-Kontos", "Dieselbe E-Mail wie in der heyOBI-App. Leer lassen = aus.", s.ObiUser, v => v.Length == 0 || v.Contains('@') ? null : "Bitte die E-Mail-Adresse des OBI-Kontos eintragen.", v => s.ObiUser = v.Trim());
        ob.Children.Add(Label("Kennwort des OBI-Kontos")); ob.Children.Add(Help("Wird verschlüsselt im Windows-Tresor gespeichert und nur an OBI gesendet."));
        var obw = new PasswordBox { Padding = new Thickness(6, 4, 6, 4) }; ob.Children.Add(obw);
        SecretDots.Mark(obw, SecretDots.Stored(ExtraSecrets.Obi));
        obw.LostFocus += (_, _) => { var v = SecretDots.Val(obw); if (v.Length > 0 && !SecretStore.IsLocked) { SecretStore.Write(ExtraSecrets.Obi, v); SecretDots.Mark(obw, true); } };
        var obr = new StackPanel { Orientation = Orientation.Horizontal };
        obr.Children.Add(Btn("Verbindung testen", async () => { AppSettingsStore.Save(); var pw = SecretStore.IsLocked ? "" : (SecretStore.Read(ExtraSecrets.Obi) ?? ""); var r = await ObiCloud.TestAsync(s.ObiUser, pw); MessageBox.Show(_owner, r, "OBI-Konto"); }));
        obr.Children.Add(Btn("Kennwort löschen", () => { SecretStore.Delete(ExtraSecrets.Obi); SecretDots.Mark(obw, false); }));
        ob.Children.Add(obr);

        // --- Stromzähler
        var ms = Section("Stromzähler (Shelly, Tasmota, Hichi)", "Liest Geräte, die ihren Verbrauch selbst im WLAN anbieten: Shelly (Plug, 1PM, EM, 3EM, Pro) und Tasmota-Geräte, auch ein Lesekopf (Hichi/SML) am Haushaltszähler. Ohne Konto, ohne Cloud, nur lesend. Erkannt wird am Namen („Shelly“, „Tasmota“, „Hichi“ …). Der OBI Energy Tracker spricht nur mit der OBI-Cloud und lässt sich lokal nicht auslesen.");
        Field(ms, "Adressen (optional)", "Nur nötig, wenn der Name des Geräts in der Geräteliste nichts verrät. IP-Adressen mit Komma getrennt, z. B. 192.168.178.70, 192.168.178.71.", s.MeterIps, v => null, v => s.MeterIps = v.Trim());

        // --- Updates
        var up = Section("Updates", "Die App kann sich selbst aktualisieren.");
        Check(up, "Beim Start nach Updates suchen", "", s.UpdateCheck, v => s.UpdateCheck = v);
        Field(up, "Update-Quelle", "Woher neue Versionen kommen. Erlaubt sind:\n• GitHub: github:Besitzer/Repository oder die Adresse des Repositories, z. B. github:HiSchuminator/FritzNetMonitor\n• Ordner oder Netzfreigabe mit version.json und FritzNetMonitor-Setup.exe, z. B. \\\\Fischu-NAS\\Software\\FritzNetMonitor oder D:\\Updates\n• https-Adresse einer version.json, z. B. https://beispiel.de/fnm/version.json", s.UpdateSource,
            v => v.Length == 0 || v.StartsWith("github:", StringComparison.OrdinalIgnoreCase) || v.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || v.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? null : Directory.Exists(v) ? null : "!Dieser Ordner wurde nicht gefunden. Bitte den Pfad prüfen (z. B. D:\\Updates oder \\\\Server\\Freigabe).", v => s.UpdateSource = v);
        up.Children.Add(Label("Zugriffstoken (nur für private GitHub-Repositories)")); up.Children.Add(Help("Ein Token mit Lesezugriff auf die Releases, das Sie selbst bei GitHub erzeugen. Für öffentliche Quellen leer lassen. Es wird verschlüsselt im Windows-Tresor gespeichert und nie angezeigt." + (SecretStore.IsLocked ? "" : (SecretStore.Read(Updater.TokenTarget) is { Length: > 0 } ? " Es ist bereits ein Token gespeichert; ein neues Token ersetzt es." : " Es ist noch kein Token gespeichert."))));
        var tok = new PasswordBox { Padding = new Thickness(6, 4, 6, 4) }; up.Children.Add(tok);
        var tokMsg = new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 0) }; up.Children.Add(tokMsg);
        SecretDots.Mark(tok, SecretDots.Stored(Updater.TokenTarget));
        tok.LostFocus += (_, _) => { var tv = SecretDots.Val(tok); if (tv.Length > 0 && !SecretStore.IsLocked) { SecretStore.Write(Updater.TokenTarget, tv); SecretDots.Mark(tok, true); tokMsg.Text = "✔ Token gespeichert"; tokMsg.Foreground = Green; } };
        up.Children.Add(Btn("Jetzt nach Updates suchen", () => { AppSettingsStore.Save(); _act.CheckUpdate?.Invoke(); }));

        // --- Datensicherung
        var bk = Section("Datensicherung", "Sichert Einstellungen, Gerätenamen, Räume und Raumpläne (optional auch den Verlauf) als ZIP. Kennwörter sind in dieser Sicherung nicht enthalten. Für einen PC-Wechsel mit allen Zugängen gibt es das verschlüsselte Umzugspaket.");
        var br = new StackPanel { Orientation = Orientation.Horizontal };
        br.Children.Add(Btn("Sicherung erstellen …", () => _act.Backup?.Invoke())); br.Children.Add(Btn("Sicherung einspielen …", () => _act.Restore?.Invoke())); bk.Children.Add(br);
        bk.Children.Add(Help("Umzugspaket (verschlüsselt): enthält zusätzlich alle gespeicherten Kennwörter (FRITZ!Box, Geräte, Kameras). Es wird mit einem Kennwort geschützt, das Sie beim Erstellen wählen und auf dem neuen PC eingeben. Der Dateiname enthält den Namen dieses Rechners.", 0, 6));
        var brp = new StackPanel { Orientation = Orientation.Horizontal }; brp.Children.Add(Btn("Umzugspaket erstellen …", () => _act.ExportPack?.Invoke())); brp.Children.Add(Btn("Umzugspaket einlesen …", () => _act.ImportPack?.Invoke())); bk.Children.Add(brp);
        Check(bk, "Automatisch täglich sichern (mit Verlauf)", "Legt einmal am Tag eine Sicherung im unten gewählten Ordner ab.", s.AutoBackup, v => s.AutoBackup = v);
        var abBox = new TextBox[1];
        abBox[0] = Field(bk, "Ordner für die automatischen Sicherungen", "Am besten auf einer anderen Platte oder dem NAS, damit die Sicherung einen Plattenausfall überlebt. Leer lassen = Dokumente\\FritzNetMonitor-Sicherung. Beispiel: \\\\Fischu-NAS\\Backup\\FritzNetMonitor", AutoBackup.Dir(s),
            Folder, v => s.AutoBackupDir = v == AutoBackup.DefaultDir ? "" : v, 0, FolderBtn(() => abBox[0], "Ordner für automatische Sicherungen (z. B. auf dem NAS)", abBox));
        Field(bk, "Anzahl aufbewahrter Sicherungen", "Ältere Sicherungen werden automatisch gelöscht. Zahl von 1 bis 365, Beispiel: 7 (eine Woche).", s.AutoBackupKeep.ToString(), v => int.TryParse(v, out var k) && k is >= 1 and <= 365 ? null : "Bitte eine ganze Zahl von 1 bis 365 eingeben", v => s.AutoBackupKeep = int.Parse(v), 90);
        var br2 = new StackPanel { Orientation = Orientation.Horizontal };
        br2.Children.Add(Btn("Jetzt sichern", () => { try { var f = AutoBackup.Run(s, DateTime.Now); s.LastAutoBackup = DateTime.Now; AppSettingsStore.Save(); MessageBox.Show(_owner, "Gespeichert:\n" + f); Rebuild(); } catch (Exception ex) { MessageBox.Show(_owner, "Die Sicherung ist fehlgeschlagen: " + ex.Message, "Sicherung", MessageBoxButton.OK, MessageBoxImage.Warning); } }));
        br2.Children.Add(Btn("Letzte einspielen …", () => Backup.RestoreInteractive(_owner, AutoBackup.Dir(s)), "Öffnet die Auswahl im Sicherungsordner; die neueste Datei steht oben"));
        bk.Children.Add(br2);
        bk.Children.Add(Help(s.LastAutoBackup == default ? "Noch keine automatische Sicherung." : "Letzte automatische Sicherung: " + s.LastAutoBackup.ToString("dd.MM.yyyy HH:mm"), 0, 4));

        // --- Erweitert
        var ex2 = Section("Erweitert und Hilfe bei Problemen", "");
        Check(ex2, "Erweiterte Smart-Home-Steuerung", "Lampen, Dimmer und Rollläden. Noch nicht an echten Geräten geprüft – deshalb nur auf Wunsch einschalten.", s.ExperimentalControl, v => s.ExperimentalControl = v);
        var er = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        er.Children.Add(Btn("Einrichtungsassistent …", () => _act.RunWizard?.Invoke(), "Verbindung und Grundeinstellungen Schritt für Schritt neu durchgehen"));
        er.Children.Add(Btn("Alle Boxen im Überblick …", () => _act.Boxes?.Invoke())); ex2.Children.Add(er);
        ex2.Children.Add(Label("Diagnosepaket")); ex2.Children.Add(Help("Erstellt auf dem Desktop eine ZIP mit Version, Systemdaten, Einstellungen (ohne Zugangsdaten), Selbsttest und Fehlerdatei – ohne Verlauf und Gerätelisten; MAC-Adressen sind maskiert. Bitte vor dem Weitergeben kurz durchsehen."));
        ex2.Children.Add(Btn("Diagnosepaket erstellen …", () =>
        {
            try { var f = DiagPack.Create(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), ""); System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + f + "\""); MessageBox.Show(_owner, "Das Diagnosepaket liegt auf dem Desktop:\n" + Path.GetFileName(f), "Diagnosepaket"); }
            catch (Exception ex) { MessageBox.Show(_owner, "Das Paket konnte nicht erstellt werden: " + ex.Message); }
        }));
        ex2.Children.Add(Label("Gespeicherte Daten")); ex2.Children.Add(Help("„Alle als bekannt markieren“ nimmt allen aktuell sichtbaren Geräten die Markierung „Neu“. „Verlauf löschen“ entfernt die gespeicherten Messpunkte (Diagramme beginnen dann von vorn)."));
        var dr = new StackPanel { Orientation = Orientation.Horizontal };
        dr.Children.Add(Btn("Alle als bekannt markieren", () => { _act.MarkAllKnown?.Invoke(); MessageBox.Show(_owner, "Alle Geräte sind jetzt als bekannt markiert."); }));
        dr.Children.Add(Btn("Verlauf löschen …", () => { if (MessageBox.Show(_owner, "Den gesamten gespeicherten Verlauf löschen? Das kann nicht rückgängig gemacht werden.", "Verlauf löschen", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) _act.ClearHistory?.Invoke(); }));
        ex2.Children.Add(dr);
    }
}
