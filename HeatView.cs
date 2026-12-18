using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Xml.Linq;

namespace FritzNetMonitor;

/// <summary>Heizprofile: Zieltemperatur für alle (oder die Regler eines Raums) und Rückgängig-Speicher.</summary>
public static class HeatProfile
{
    public static readonly string[] Names = { "Abwesend", "Urlaub", "Komfort" };

    public static double Temp(string profile) =>
        AppSettingsStore.Current.HeatProfiles.TryGetValue(profile, out var t) ? t : profile switch { "Abwesend" => 17, "Urlaub" => 12, _ => 21 };

    public static List<SmartDevice> Targets(IEnumerable<SmartDevice> all, string room) =>
        all.Where(d => d.HasThermostat && d.IsPresent && (room.Length == 0 || d.Room.Equals(room, StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>Merkt den aktuellen Stand der Regler (AIN → Soll, null = aus) für „Zurück“.</summary>
    public static void Remember(IEnumerable<SmartDevice> devs)
    {
        var s = AppSettingsStore.Current;
        s.HeatPrevious = devs.ToDictionary(d => d.Ain, d => d.TSoll);
        s.HeatPreviousAt = DateTime.Now;
        AppSettingsStore.Save();
    }
}

/// <summary>Hinweise und Spartipps zur Heizung (aus Reglerdaten und Temperaturverlauf).</summary>
public static class HeatRules
{
    public static List<Finding> Findings(IReadOnlyList<SmartDevice> smart)
    {
        var f = new List<Finding>(); var now = DateTime.Now;
        foreach (var d in smart.Where(x => x.HasThermostat))
        {
            if (!d.IsPresent) continue;
            var series = History.All.Where(h => h.T >= now.AddHours(-6) && h.Th != null && h.Th.ContainsKey(d.Key)).OrderBy(h => h.T).Select(h => (h.T, ist: h.Th![d.Key][0], soll: h.Th[d.Key][1])).ToList();
            if (d.WindowOpen) { f.Add(new(1, "Heizung", $"{d.DisplayName}: Fenster offen erkannt – der Regler heizt solange nicht. Fenster schließen oder Lüftungszeit kurz halten.")); continue; }
            // schneller Temperaturabfall: Fenster vermutlich offen
            var last = series.Where(x => x.T >= now.AddMinutes(-45)).ToList();
            if (last.Count >= 3)
            {
                var drop = last.Max(x => x.ist) - last[^1].ist;
                if (drop >= 2.0 && last[^1].soll >= last[0].soll) { f.Add(new(1, "Heizung", $"{d.DisplayName}: Die Temperatur fällt schnell (−{drop:0.#} °C in kurzer Zeit) – vermutlich ist ein Fenster offen.")); continue; }
            }
            // Raum erreicht das Soll nicht
            var three = series.Where(x => x.T >= now.AddHours(-3)).ToList();
            if (three.Count >= 10 && three.All(x => x.soll >= 16 && x.ist <= x.soll - 2))
                f.Add(new(1, "Heizung", $"{d.DisplayName}: Seit über 3 Stunden mindestens 2 °C unter dem Soll ({three[^1].ist:0.#} statt {three[^1].soll:0.#} °C). Heizung, Ventil, Batterie und Entlüftung prüfen."));
        }
        // Spartipps (nur aus Daten der letzten 3 Tage)
        var from = now.AddDays(-3);
        foreach (var d in smart.Where(x => x.HasThermostat && x.IsPresent))
        {
            var nights = History.All.Where(h => h.T >= from && h.T.Hour < 5 && h.Th != null && h.Th.ContainsKey(d.Key) && h.Th[d.Key][1] > 0).ToList();
            var days = nights.Select(h => h.T.Date).Distinct().Count();
            if (days >= 2 && nights.Count >= 30 && nights.Count(h => h.Th![d.Key][1] >= 20) >= 0.7 * nights.Count)
                f.Add(new(1, "Heizung", $"Spartipp: {d.DisplayName} heizt nachts (0–5 Uhr) auf mindestens 20 °C. Eine Nachtabsenkung auf etwa 17 °C spart je Grad rund 6 % Heizenergie des Raums."));
        }
        foreach (var d in smart.Where(x => x.HasThermostat && x.IsPresent && x.TSoll >= 23))
            f.Add(new(1, "Heizung", $"Spartipp: {d.DisplayName} steht auf {d.TSoll:0.#} °C. Jedes Grad weniger spart rund 6 % Heizenergie des Raums."));
        return f;
    }
}

/// <summary>Seite „Heizung“: Übersicht je Raum, Profile, Hinweise und Temperaturverlauf.</summary>
public class HeatView : ScrollViewer
{
    readonly StackPanel _p = new() { Margin = new Thickness(0, 4, 4, 12) };
    List<SmartDevice> _smart = new();
    string _room = ""; int _range = 0;       // 0 = 24 Stunden, 1 = 7 Tage
    public Action<SmartDevice>? SetRequested, OffRequested;
    public Action<SmartDevice, double>? StepRequested;   // Sollwert direkt um ±0,5 °C ändern (ohne Dialog)
    string _filter = "all";
    public Action<string, string>? ProfileRequested;      // Profil, Raum ("" = alle)
    public Action<string>? ProfileEditRequested;
    public Action? UndoRequested;
    public Action<SmartDevice, string>? HeatAction;
    public Action? PickPresence, TestRequested, FullTestRequested, ApplySuggestion, DismissSuggestion;
    public Func<(string Profile, string Text)?>? Suggestion;
    public Func<List<(string Ain, string Text)>>? WindowHints; public Action<string>? WindowApply, WindowDismiss;
    static Brush B(string h) => (Brush)new BrushConverter().ConvertFromString(h)!;
    static Brush Muted => (Brush)Application.Current.FindResource("Muted");

    public HeatView() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto; Content = _p; }

    public void Update(List<SmartDevice> smart) { _smart = smart; Render(); }

    static Border Card(UIElement c) => new() { Style = (Style)Application.Current.FindResource("CardBorder"), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12), Child = c };
    static Button Btn(string t, Action a) { var b = new Button { Content = t, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), Style = (Style)Application.Current.FindResource("Ghost") }; b.Click += (_, _) => a(); return b; }

    (string Text, string Color) Status(SmartDevice d)
    {
        if (!d.IsPresent) return ("nicht erreichbar", "#B91C1C");
        if (d.Boost) return ("Boost" + (d.BoostEnd != null ? " bis " + d.BoostEnd.Value.ToString("HH:mm") : ""), "#7C3AED");
        if (d.WindowOpen) return ("Fenster offen", "#B45309");
        if (d.TSoll == null) return ("Heizung aus", "#6B7280");
        if (d.TIst is double i && i <= d.TSoll - 2) return ("deutlich zu kalt", "#B45309");
        if (d.TIst is double j && j < d.TSoll - 0.5) return ("heizt auf", "#2563EB");
        return ("Soll erreicht", "#15803D");
    }

    // ---- Kacheln: Zustand, Farbe, Aufbau (wie in der Android-App)
    enum Kind { Heat, Idle, Window, Boost, Off, Offline }
    static Kind KindOf(SmartDevice d) => !d.IsPresent ? Kind.Offline : d.WindowOpen ? Kind.Window : d.Boost ? Kind.Boost : d.TSoll == null ? Kind.Off : d.TIst is double i && i < d.TSoll - 0.3 ? Kind.Heat : Kind.Idle;
    static string KindColor(Kind k) => k switch { Kind.Heat => "#FF8A3D", Kind.Idle => "#1F9D63", Kind.Window => "#C27C0E", Kind.Boost => "#F2571D", Kind.Off => "#3B7DD8", _ => "#E5484D" };
    static string KindText(SmartDevice d, Kind k) => k switch
    {
        Kind.Heat => "🔥  Heizt", Kind.Idle => "✔  Temperatur erreicht", Kind.Window => "🪟  Fenster offen – Regler pausiert",
        Kind.Boost => "⚡  Boost" + (d.BoostEnd != null ? " bis " + d.BoostEnd.Value.ToString("HH:mm") : ""), Kind.Off => "❄  Aus – Frostschutz", _ => "⚠  Nicht erreichbar"
    };
    static Brush Tint(string hex, byte alpha) { var c = (Color)ColorConverter.ConvertFromString(hex); return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)); }
    static double Pos(double v) => Math.Clamp((v - 8) / 20.0, 0, 1);

    Border Pill(string text, string hex) => new() { CornerRadius = new CornerRadius(12), Background = Tint(hex, 0x26), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 4), Child = new TextBlock { Text = text, Foreground = B(hex), FontWeight = FontWeights.SemiBold, FontSize = 12 } };

    void AddOverview(List<SmartDevice> devs)
    {
        var live = devs.Where(d => d.IsPresent && d.TIst != null).ToList();
        int heating = devs.Count(d => KindOf(d) is Kind.Heat or Kind.Boost), wins = devs.Count(d => d.WindowOpen), low = devs.Count(d => d.BatteryLow), offl = devs.Count(d => !d.IsPresent);
        var sum = new StackPanel();
        var big = new StackPanel { Orientation = Orientation.Horizontal };
        big.Children.Add(new TextBlock { Text = live.Count > 0 ? live.Average(d => d.TIst!.Value).ToString("0.0") + " °C" : "–", FontSize = 32, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Bottom });
        big.Children.Add(new TextBlock { Text = "  Ø in den Räumen · " + devs.Count + " Regler", Foreground = Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 5) });
        sum.Children.Add(big);
        var pills = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        pills.Children.Add(Pill($"{heating} von {devs.Count - offl} heizen", "#FF8A3D"));
        if (wins > 0) pills.Children.Add(Pill($"{wins} Fenster offen", "#C27C0E"));
        if (low > 0) pills.Children.Add(Pill($"{low} Batterie schwach", "#E5484D"));
        if (offl > 0) pills.Children.Add(Pill($"{offl} nicht erreichbar", "#E5484D"));
        if (wins + low + offl == 0) pills.Children.Add(Pill("keine Auffälligkeiten", "#1F9D63"));
        sum.Children.Add(pills);
        // Filter
        var fr = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (key, label) in new[] { ("all", "Alle"), ("heat", "Heizt"), ("off", "Aus"), ("warn", "Warnungen") })
        {
            var k = key; var btn = Btn(label, () => { _filter = k; Render(); });
            if (_filter == k) { btn.Background = (Brush)Application.Current.FindResource("Sel"); btn.Foreground = (Brush)Application.Current.FindResource("Accent"); btn.FontWeight = FontWeights.SemiBold; }
            fr.Children.Add(btn);
        }
        sum.Children.Add(fr);
        _p.Children.Add(Card(sum));

        var list = devs.Where(d => { var k = KindOf(d); return _filter switch { "heat" => k is Kind.Heat or Kind.Boost, "off" => k == Kind.Off, "warn" => k is Kind.Window or Kind.Offline || d.BatteryLow, _ => true }; })
            .OrderBy(d => d.Room.Length == 0).ThenBy(d => d.Room).ThenBy(d => d.DisplayName).ToList();
        if (list.Count == 0) { _p.Children.Add(new TextBlock { Text = "Keine Räume in dieser Auswahl.", Foreground = Muted, Margin = new Thickness(6, 0, 0, 12) }); return; }
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 0) };
        foreach (var d in list) wrap.Children.Add(Tile(d));
        _p.Children.Add(wrap);
    }

    UIElement Tile(SmartDevice d)
    {
        var k = KindOf(d); var col = KindColor(k); const double W = 276;
        var outer = new Border { Style = (Style)Application.Current.FindResource("CardBorder"), Width = W, Margin = new Thickness(0, 0, 12, 12) };
        var inner = new Border { CornerRadius = new CornerRadius(15), Background = Tint(col, 0x22), Padding = new Thickness(14, 12, 14, 10) };
        outer.Child = inner;
        var sp = new StackPanel(); inner.Child = sp;
        var top = new DockPanel();
        var bat = new TextBlock { Text = d.Battery.Length == 0 ? "" : (d.BatteryLow ? "⚠ " : "") + d.Battery, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = d.BatteryLow ? B("#E5484D") : Muted, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(bat, Dock.Right); top.Children.Add(bat);
        top.Children.Add(new TextBlock { Text = d.DisplayName, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        sp.Children.Add(top);
        if (d.Room.Length > 0) sp.Children.Add(new TextBlock { Text = d.Room, Foreground = Muted, FontSize = 11.5 });
        var ist = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        ist.Children.Add(new TextBlock { Text = d.TIst is double ti ? ti.ToString("0.0") : "–", FontSize = 36, FontWeight = FontWeights.Bold });
        if (d.TIst != null) ist.Children.Add(new TextBlock { Text = " °C", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 7) });
        if (d.TIst != null) ist.Children.Add(new TextBlock { Text = "  gemessen", FontSize = 12, Foreground = Muted, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8) });
        sp.Children.Add(ist);
        sp.Children.Add(new Border { CornerRadius = new CornerRadius(9), Background = B(col), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = k switch { Kind.Heat => "Die gemessene Temperatur liegt unter dem eingestellten Soll: das Ventil ist offen und der Raum wird aufgeheizt.", Kind.Idle => "Das Soll ist erreicht, das Ventil ist zu. Die Heizung wärmt erst wieder, wenn es abkühlt.", Kind.Window => "Der Regler hat ein offenes Fenster erkannt und heizt solange nicht, um Energie zu sparen.", Kind.Boost => "Boost: der Regler heizt kurzzeitig mit voller Leistung und fällt danach auf den Heizplan zurück.", Kind.Off => "Der Regler ist aus: Er hält nur Frostschutz (etwa 8 °C). Zum Heizen ein Soll setzen oder + drücken.", _ => "Der Regler antwortet nicht: Batterie, Funkreichweite zur FRITZ!Box oder Anlernen prüfen." },
            Child = new TextBlock { Text = KindText(d, k), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap } });
        if (d.TIst != null)
        {
            double bw = W - 28 - 2;
            var bar = new Grid { Height = 12, Width = bw, Margin = new Thickness(0, 8, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
            bar.Children.Add(new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Tint("#808080", 0x30), VerticalAlignment = VerticalAlignment.Center });
            bar.Children.Add(new Border { Height = 6, Width = Math.Max(4, bw * Pos(d.TIst.Value)), CornerRadius = new CornerRadius(3), Background = B(col), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
            if (d.TSoll is double s) bar.Children.Add(new Border { Width = 3, Height = 12, CornerRadius = new CornerRadius(1.5), Background = (Brush)Application.Current.FindResource("Text"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(bw * Pos(s) - 1.5, 0, 0, 0) });
            sp.Children.Add(bar);
        }
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(btns, Dock.Right);
        Button Round(string t, string tip, Action a) { var b = Btn(t, a); b.Width = 32; b.Height = 32; b.Padding = new Thickness(0); b.Margin = new Thickness(4, 0, 0, 0); b.FontSize = 17; b.ToolTip = tip; return b; }
        if (d.IsPresent)
        {
            btns.Children.Add(Round("−", "0,5 °C kälter", () => StepRequested?.Invoke(d, -0.5)));
            btns.Children.Add(Round("+", "0,5 °C wärmer", () => StepRequested?.Invoke(d, 0.5)));
            var more = Round("⋯", "Boost, Lüften, Komfort, Absenken, Temperatur, Aus", () => { });
            var cm = new ContextMenu(); more.ContextMenu = cm; more.Click += (_, _) => { cm.PlacementTarget = more; cm.IsOpen = true; };
            void Mi(string h, Action a, bool en = true) { var m = new MenuItem { Header = h, IsEnabled = en }; m.Click += (_, _) => a(); cm.Items.Add(m); }
            Mi("Temperatur eingeben …", () => SetRequested?.Invoke(d));
            Mi("🔥 Boost 30 Minuten", () => HeatAction?.Invoke(d, "boost")); if (d.Boost) Mi("Boost beenden", () => HeatAction?.Invoke(d, "boostoff"));
            Mi("🪟 Lüften (15 Minuten)", () => HeatAction?.Invoke(d, "lueften"));
            Mi(d.Komfort != null ? $"Komforttemperatur ({d.Komfort:0.#} °C)" : "Komforttemperatur", () => HeatAction?.Invoke(d, "komfort"), d.Komfort != null);
            Mi(d.Absenk != null ? $"Absenktemperatur ({d.Absenk:0.#} °C)" : "Absenktemperatur", () => HeatAction?.Invoke(d, "absenk"), d.Absenk != null);
            Mi("Heizung aus (Frostschutz)", () => OffRequested?.Invoke(d), d.TSoll != null);
            btns.Children.Add(more);
        }
        row.Children.Add(btns);
        row.Children.Add(new TextBlock { Text = d.TSoll is double so ? $"Soll {so:0.0} °C" : "Soll aus", Foreground = Muted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(row);
        var sub = new List<string>();
        if (d.NextChange != null) sub.Add($"nächster Wechsel {d.NextChange:ddd HH:mm}" + (d.NextTemp != null ? $" auf {d.NextTemp:0.#} °C" : ""));
        if (d.Komfort != null || d.Absenk != null) sub.Add(string.Join(" · ", new[] { d.Komfort != null ? $"Komfort {d.Komfort:0.#} °C" : "", d.Absenk != null ? $"Absenk {d.Absenk:0.#} °C" : "" }.Where(x => x.Length > 0)));
        if (sub.Count > 0) sp.Children.Add(new TextBlock { Text = string.Join("\n", sub), Foreground = Muted, FontSize = 11, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        return outer;
    }

    public void Render()
    {
        _p.Children.Clear();
        var devs = _smart.Where(d => d.HasThermostat).ToList();
        if (devs.Count == 0)
        {
            _p.Children.Add(Card(new TextBlock { Text = "Keine Heizkörperregler gefunden. Angelernte DECT-Thermostate erscheinen hier automatisch.", Foreground = Muted, TextWrapping = TextWrapping.Wrap }));
            return;
        }
        // ---- Zusammenfassung und Kacheln
        AddOverview(devs);

        // ---- Profile
        var pp = new StackPanel();
        pp.Children.Add(new TextBlock { Text = "Heizprofile", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 2) });
        pp.Children.Add(new TextBlock { Text = "Setzt alle Regler (oder die eines Raums) auf eine Zieltemperatur. Vorher wird der Stand gemerkt – „Zurück“ stellt ihn wieder her. Es gibt immer eine Rückfrage.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var row = new WrapPanel();
        var rooms = devs.Select(d => d.Room).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r).ToList();
        var rc = new ComboBox { Width = 170, Margin = new Thickness(0, 0, 12, 6), VerticalContentAlignment = VerticalAlignment.Center };
        rc.Items.Add("Alle Räume"); foreach (var r in rooms) rc.Items.Add(r);
        rc.SelectedItem = rooms.Contains(_room) ? _room : "Alle Räume"; if (!rooms.Contains(_room)) _room = "";
        rc.SelectionChanged += (_, _) => { _room = rc.SelectedIndex <= 0 ? "" : (string)rc.SelectedItem; };
        row.Children.Add(rc);
        foreach (var n in HeatProfile.Names)
        {
            var name = n;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 6) };
            sp.Children.Add(Btn($"{name} · {HeatProfile.Temp(name):0.#} °C", () => ProfileRequested?.Invoke(name, _room)));
            var ed = Btn("✎", () => ProfileEditRequested?.Invoke(name)); ed.ToolTip = "Temperatur dieses Profils ändern"; ed.Margin = new Thickness(-4, 0, 0, 0); sp.Children.Add(ed);
            row.Children.Add(sp);
        }
        var prev = AppSettingsStore.Current;
        var undo = Btn(prev.HeatPrevious.Count > 0 ? $"↩ Zurück (Stand von {prev.HeatPreviousAt:dd.MM. HH:mm})" : "↩ Zurück", () => UndoRequested?.Invoke());
        undo.IsEnabled = prev.HeatPrevious.Count > 0; undo.Margin = new Thickness(0, 0, 0, 6); row.Children.Add(undo);
        pp.Children.Add(row);
        // Anwesenheit
        var pst = AppSettingsStore.Current;
        var pr = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var chk = new CheckBox { Content = "Bei Abwesenheit/Rückkehr ein Profil vorschlagen", IsChecked = pst.PresenceSuggest, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 6) };
        chk.Click += (_, _) => { pst.PresenceSuggest = chk.IsChecked == true; AppSettingsStore.Save(); };
        pr.Children.Add(chk);
        pr.Children.Add(Btn($"Anwesenheits-Geräte wählen … ({pst.PresenceKeys.Count})", () => PickPresence?.Invoke()));
        pr.Children.Add(new TextBlock { Text = pst.PresenceKeys.Count == 0 ? "" : pst.PresenceState == "home" ? "Zurzeit: zu Hause" : pst.PresenceState == "away" ? $"Zurzeit: abwesend seit {pst.PresenceSince:dd.MM. HH:mm}" : "Zurzeit: noch unklar", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 6) });
        pp.Children.Add(pr);
        var tb = Btn("Smart-Home-Test …", () => TestRequested?.Invoke()); tb.ToolTip = "Schaltet ein Gerät kurz, prüft es und stellt den alten Zustand wieder her"; tb.HorizontalAlignment = HorizontalAlignment.Left; pp.Children.Add(tb);
        var tb2 = Btn("Vollständiger Schreibtest …", () => FullTestRequested?.Invoke()); tb2.ToolTip = "Prüft Soll, Aus, Boost, Lüften und Heizprofil am Regler und stellt danach den alten Zustand wieder her"; tb2.HorizontalAlignment = HorizontalAlignment.Left; tb2.Margin = new Thickness(0, 6, 0, 0); pp.Children.Add(tb2);
        _p.Children.Add(Card(pp));

        // ---- Vorschlag nach Anwesenheit
        var sug = Suggestion?.Invoke();
        if (sug != null)
        {
            var sp2 = new StackPanel();
            sp2.Children.Add(new TextBlock { Text = "Vorschlag", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 4) });
            sp2.Children.Add(new TextBlock { Text = sug.Value.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            var r2 = new StackPanel { Orientation = Orientation.Horizontal };
            r2.Children.Add(Btn("Anwenden …", () => ApplySuggestion?.Invoke())); r2.Children.Add(Btn("Verwerfen", () => DismissSuggestion?.Invoke()));
            sp2.Children.Add(r2);
            _p.Children.Add(Card(sp2));
        }

        // ---- Fenster-offen-Verdacht
        foreach (var (wain, wtext) in WindowHints?.Invoke() ?? new())
        {
            var wp = new StackPanel();
            wp.Children.Add(new TextBlock { Text = "Fenster offen?", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 4) });
            wp.Children.Add(new TextBlock { Text = wtext, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            var wr = new StackPanel { Orientation = Orientation.Horizontal };
            wr.Children.Add(Btn("Lüften starten …", () => WindowApply?.Invoke(wain))); wr.Children.Add(Btn("Verwerfen", () => WindowDismiss?.Invoke(wain)));
            wp.Children.Add(wr); _p.Children.Add(Card(wp));
        }

        // ---- Hinweise
        var tips = HeatRules.Findings(_smart);
        if (tips.Count > 0)
        {
            var tp = new StackPanel();
            tp.Children.Add(new TextBlock { Text = "Hinweise und Spartipps", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 6) });
            foreach (var t in tips) tp.Children.Add(new TextBlock { Text = "• " + t.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) });
            _p.Children.Add(Card(tp));
        }

        // ---- Energie und Kosten
        _p.Children.Add(Card(CostPanel(devs)));

        // ---- Verlauf
        var vp = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var rcb = new ComboBox { Width = 130, SelectedIndex = _range }; rcb.Items.Add("24 Stunden"); rcb.Items.Add("7 Tage"); DockPanel.SetDock(rcb, Dock.Right);
        rcb.SelectionChanged += (_, _) => { if (_range != rcb.SelectedIndex) { _range = rcb.SelectedIndex; Render(); } };
        head.Children.Add(rcb); head.Children.Add(new TextBlock { Text = "Temperaturverlauf", FontWeight = FontWeights.SemiBold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center });
        vp.Children.Add(head);
        vp.Children.Add(new TextBlock { Text = "Durchgezogen: gemessene Temperatur · gestrichelt: Soll. Der Verlauf wird ab dem Start dieser Version aufgezeichnet.", Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) });
        var from = DateTime.Now.AddHours(_range == 0 ? -24 : -24 * 7);
        foreach (var d in devs.OrderBy(x => x.Room).ThenBy(x => x.DisplayName))
        {
            vp.Children.Add(new TextBlock { Text = d.DisplayName + (d.Room.Length > 0 ? " · " + d.Room : ""), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
            vp.Children.Add(Chart(d.Key, from));
        }
        _p.Children.Add(Card(vp));
        _p.Children.Add(new TextBlock { Text = "Der Heizplan (Zeitschaltung) selbst lässt sich über die Schnittstellen der FRITZ!Box nicht ändern, nur in der Box: Heimnetz → Smart Home → Gerät → Heizplan. Die App zeigt Komfort-/Absenktemperatur und den nächsten Wechsel und kann Boost, Lüften sowie Komfort-/Absenktemperatur setzen (Schaltfläche ⋯).", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 0, 0) });
    }

    StackPanel CostPanel(List<SmartDevice> devs)
    {
        var s = AppSettingsStore.Current; var now = DateTime.Now;
        var sp = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var box = new TextBox { Width = 80, Text = s.HeatCostPerMonth > 0 ? s.HeatCostPerMonth.ToString("0.##") : "", Padding = new Thickness(6, 3, 6, 3), VerticalContentAlignment = VerticalAlignment.Center };
        box.LostFocus += (_, _) =>
        {
            var v = double.TryParse(box.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) && x >= 0 ? x : 0;
            if (v != s.HeatCostPerMonth) { s.HeatCostPerMonth = v; AppSettingsStore.Save(); Render(); }
        };
        var inp = new StackPanel { Orientation = Orientation.Horizontal }; inp.Children.Add(new TextBlock { Text = "Heizkosten pro Monat (€): ", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center }); inp.Children.Add(box);
        DockPanel.SetDock(inp, Dock.Right); head.Children.Add(inp);
        head.Children.Add(new TextBlock { Text = "Energie und Kosten (letzte 30 Tage)", FontWeight = FontWeights.SemiBold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(head);
        var map = devs.ToDictionary(d => d.Key, d => d.Room.Length > 0 ? d.Room : d.DisplayName);
        var rooms = HeatCost.Shares(History.All, map, now.AddDays(-30), now);
        double price = s.PricePerKwh, kwh = _smart.Where(d => d.PowerW != null && d.Type != "Stromzähler").Sum(d => PowerView.Kwh(d.Key, now.AddDays(-30), now));
        var lines = new List<string>();
        if (kwh > 0) lines.Add($"Strom der Steckdosen: {kwh:0.0} kWh ≈ {kwh * price:0.00} €");
        if (rooms.Count == 0 || rooms.Sum(r => r.DegreeHours) <= 0) lines.Add("Für die Heizung liegen noch zu wenig Messwerte vor (der Verlauf wird ab dieser Version aufgezeichnet).");
        else
        {
            foreach (var r in rooms.Where(r => r.Share > 0))
                lines.Add($"{r.Name}: {r.Share * 100:0} % des Heizaufwands (Ø Soll {r.AvgSoll:0.#} °C)" + (s.HeatCostPerMonth > 0 ? $" ≈ {r.Share * s.HeatCostPerMonth:0.00} € pro Monat" : ""));
            if (s.HeatCostPerMonth > 0 && kwh > 0) lines.Add($"Zusammen (Heizung + Steckdosen): ≈ {s.HeatCostPerMonth + kwh * price:0.00} € pro Monat");
        }
        foreach (var l in lines) sp.Children.Add(new TextBlock { Text = "• " + l, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) });
        sp.Children.Add(new TextBlock { Text = "Die Regler messen keinen Verbrauch. Der Heizaufwand wird aus Soll-Temperatur und Zeit geschätzt (Grundtemperatur 15 °C) und auf den eingetragenen Monatsbetrag verteilt, den Sie z. B. aus Ihrer Abschlagszahlung kennen. Das ist eine Schätzung, keine Abrechnung.", Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        return sp;
    }

    UIElement Chart(string key, DateTime from)
    {
        var pts = History.All.Where(h => h.T >= from && h.Th != null && h.Th.ContainsKey(key)).OrderBy(h => h.T).Select(h => (h.T, ist: h.Th![key][0], soll: h.Th[key][1])).ToList();
        var host = new Grid { Height = 130, Margin = new Thickness(0, 0, 0, 4) };
        if (pts.Count < 2) { host.Children.Add(new TextBlock { Text = "Noch zu wenig Messwerte.", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }); return host; }
        var cv = new Canvas { ClipToBounds = true }; host.Children.Add(cv);
        void Draw()
        {
            cv.Children.Clear(); double w = host.ActualWidth, h = host.ActualHeight; if (w < 50) return;
            double left = 36, bottom = 16, pw = w - left - 4, ph = h - bottom - 4;
            var vals = pts.Select(p => p.ist).Concat(pts.Where(p => p.soll > 0).Select(p => p.soll)).ToList();
            double min = Math.Floor(vals.Min()) - 1, max = Math.Ceiling(vals.Max()) + 1; if (max - min < 4) max = min + 4;
            double X(DateTime t) => left + pw * (t - from).TotalSeconds / (DateTime.Now - from).TotalSeconds;
            double Y(double v) => 4 + ph * (1 - (v - min) / (max - min));
            for (double v = Math.Ceiling(min); v <= max; v += Math.Max(1, Math.Round((max - min) / 4)))
            {
                var ln = new Line { X1 = left, X2 = w - 4, Y1 = Y(v), Y2 = Y(v), Stroke = B("#E5E7EB"), StrokeThickness = 1 }; cv.Children.Add(ln);
                var tx = new TextBlock { Text = v.ToString("0"), FontSize = 10.5, Foreground = Muted }; Canvas.SetLeft(tx, 4); Canvas.SetTop(tx, Y(v) - 8); cv.Children.Add(tx);
            }
            int ticks = _range == 0 ? 4 : 7;
            for (int i = 0; i <= ticks; i++)
            {
                var t = from.AddSeconds((DateTime.Now - from).TotalSeconds * i / ticks);
                var tx = new TextBlock { Text = _range == 0 ? t.ToString("HH:mm") : t.ToString("ddd dd."), FontSize = 10.5, Foreground = Muted };
                Canvas.SetLeft(tx, Math.Min(w - 40, Math.Max(left - 4, X(t) - 14))); Canvas.SetTop(tx, h - 14); cv.Children.Add(tx);
            }
            void Line(Func<(DateTime T, double ist, double soll), double?> sel, Brush col, DoubleCollection? dash, double th)
            {
                var cur = new PointCollection(); DateTime? last = null;
                void Flush() { if (cur.Count >= 2) cv.Children.Add(new Polyline { Points = cur, Stroke = col, StrokeThickness = th, StrokeDashArray = dash, StrokeLineJoin = PenLineJoin.Round }); cur = new PointCollection(); }
                foreach (var p in pts)
                {
                    var v = sel(p); if (v == null) { Flush(); last = null; continue; }
                    if (last != null && p.T - last > History.MaxGap) Flush();
                    cur.Add(new Point(X(p.T), Y(v.Value))); last = p.T;
                }
                Flush();
            }
            Line(p => p.soll > 0 ? p.soll : (double?)null, B("#F59E0B"), new DoubleCollection { 4, 3 }, 1.6);
            Line(p => p.ist, B("#2563EB"), null, 2);
        }
        host.SizeChanged += (_, _) => Draw(); host.Loaded += (_, _) => Draw();
        return host;
    }
}

public partial class MainWindow
{
    HeatView? _heat;
    void InitHeat()
    {
        _heat = new HeatView();
        _heat.SetRequested = s => SetTemperature(s);
        _heat.OffRequested = s => ThermostatOff(s);
        _heat.StepRequested = StepTemperature;
        _heat.ProfileRequested = (p, room) => ApplyHeatProfile(p, room);
        _heat.ProfileEditRequested = EditHeatProfile;
        _heat.UndoRequested = UndoHeatProfile;
        _heat.HeatAction = HeatAction; _heat.PickPresence = PickPresenceDevices; _heat.TestRequested = SmartHomeTest; _heat.FullTestRequested = FullHeatTest;
        _heat.Suggestion = () => _presenceSuggestion;
        _heat.WindowHints = () => _windowHints.Select(kv => (kv.Key, kv.Value.Text)).ToList(); _heat.WindowApply = WindowHintApply; _heat.WindowDismiss = WindowHintDismiss;
        _heat.ApplySuggestion = () => { var s = _presenceSuggestion; _presenceSuggestion = null; if (s != null) ApplyHeatProfile(s.Value.Profile, ""); UpdateHeat(); };
        _heat.DismissSuggestion = () => { _presenceSuggestion = null; UpdateHeat(); };
        HeatHost.Content = _heat;
    }

    void UpdateHeat()
    {
        bool any = _zigAll.Any(d => d.HasThermostat);
        NavHeat.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        CheckPresence();
        CheckWindowHints();
        _heat?.Update(_zigAll);
    }

    readonly Dictionary<string, CancellationTokenSource> _stepSend = new();
    /// <summary>+/− auf der Kachel: Sollwert um 0,5 °C ändern. Die Anzeige springt sofort, an die Box geht nach kurzer Pause nur der Endwert (mehrere Klicks = ein Befehl).</summary>
    void StepTemperature(SmartDevice d, double delta)
    {
        double now = d.TSoll ?? (delta > 0 ? (d.Absenk ?? 17) - delta : 8);
        double t = Math.Round((now + delta) * 2) / 2;
        d.TSoll = t < 8 ? null : Math.Min(28, t);
        d.Boost = false;
        _heat?.Update(_zigAll);
        if (_client == null) return;     // Demo: nur die Anzeige ändern
        if (_stepSend.TryGetValue(d.Ain, out var old)) old.Cancel();
        var cts = new CancellationTokenSource(); _stepSend[d.Ain] = cts; var target = d.TSoll;
        _ = Safe(async () =>
        {
            try { await Task.Delay(700, cts.Token); } catch (TaskCanceledException) { return; }
            await _client!.SetThermostatAsync(d.Ain, target);
            EventLog.Add("Smart Home", $"{d.DisplayName}: Soll-Temperatur auf {(target is double v ? v.ToString("0.0") + " °C" : "aus")} gesetzt", false);
            await Task.Delay(1500); await RefreshAsync();
        });
    }

    void EditHeatProfile(string name)
    {
        var txt = Prompt.Ask(this, "Profil „" + name + "“", "Zieltemperatur in °C (8 – 28):", HeatProfile.Temp(name).ToString("0.0"));
        if (txt == null) return;
        if (!double.TryParse(txt.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) || t < 8 || t > 28)
        { MessageBox.Show(this, "Bitte einen Wert zwischen 8 und 28 °C eingeben."); return; }
        AppSettingsStore.Current.HeatProfiles[name] = t; AppSettingsStore.Save(); UpdateHeat();
    }

    void ApplyHeatProfile(string profile, string room) => _ = Safe(async () =>
    {
        if (!NeedClient()) return;
        var t = HeatProfile.Temp(profile);
        var devs = HeatProfile.Targets(_zigAll, room);
        if (devs.Count == 0) { MessageBox.Show(this, "Keine erreichbaren Heizkörperregler" + (room.Length > 0 ? " im Raum „" + room + "“" : "") + "."); return; }
        var list = string.Join("\n", devs.Take(12).Select(d => $"• {d.DisplayName}: {(d.TSoll is double s ? s.ToString("0.#") + " °C" : "aus")} → {t:0.#} °C")) + (devs.Count > 12 ? $"\n… und {devs.Count - 12} weitere" : "");
        if (!Confirm($"Profil „{profile}“ ({t:0.#} °C) auf {devs.Count} Regler anwenden?\n\n{list}\n\nDer bisherige Stand wird gemerkt („Zurück“).")) return;
        HeatProfile.Remember(devs);
        foreach (var d in devs) { await _client!.SetThermostatAsync(d.Ain, t); await Task.Delay(250); }
        EventLog.Add("Smart Home", $"Heizprofil „{profile}“ ({t:0.#} °C) auf {devs.Count} Regler angewendet", false);
        await Task.Delay(1500); await RefreshAsync();
    });

    void UndoHeatProfile() => _ = Safe(async () =>
    {
        if (!NeedClient()) return;
        var s = AppSettingsStore.Current; if (s.HeatPrevious.Count == 0) return;
        var devs = _zigAll.Where(d => d.HasThermostat && d.IsPresent && s.HeatPrevious.ContainsKey(d.Ain)).ToList();
        if (devs.Count == 0) { MessageBox.Show(this, "Die gemerkten Regler sind nicht erreichbar."); return; }
        var list = string.Join("\n", devs.Take(12).Select(d => $"• {d.DisplayName}: {(d.TSoll is double c ? c.ToString("0.#") + " °C" : "aus")} → {(s.HeatPrevious[d.Ain] is double p ? p.ToString("0.#") + " °C" : "aus")}"));
        if (!Confirm($"Stand vom {s.HeatPreviousAt:dd.MM. HH:mm} wiederherstellen?\n\n{list}")) return;
        foreach (var d in devs) { await _client!.SetThermostatAsync(d.Ain, s.HeatPrevious[d.Ain]); await Task.Delay(250); }
        s.HeatPrevious = new(); AppSettingsStore.Save();
        EventLog.Add("Smart Home", $"Heizung auf den gemerkten Stand zurückgesetzt ({devs.Count} Regler)", false);
        await Task.Delay(1500); await RefreshAsync();
    });
}
