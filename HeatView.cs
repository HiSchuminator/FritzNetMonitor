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

    public void Render()
    {
        _p.Children.Clear();
        var devs = _smart.Where(d => d.HasThermostat).ToList();
        if (devs.Count == 0)
        {
            _p.Children.Add(Card(new TextBlock { Text = "Keine Heizkörperregler gefunden. Angelernte DECT-Thermostate erscheinen hier automatisch.", Foreground = Muted, TextWrapping = TextWrapping.Wrap }));
            return;
        }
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

        // ---- Räume
        foreach (var g in devs.GroupBy(d => d.Room.Length > 0 ? d.Room : "Ohne Raum").OrderBy(g => g.Key == "Ohne Raum" ? "~" : g.Key))
        {
            var rp = new StackPanel();
            rp.Children.Add(new TextBlock { Text = g.Key, FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 6) });
            foreach (var d in g.OrderBy(x => x.DisplayName))
            {
                var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                double[] w = { 230, 110, 110, 150, 0, 0 };
                for (int i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w[i]) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var name = new StackPanel(); name.Children.Add(new TextBlock { Text = d.DisplayName, FontWeight = FontWeights.SemiBold });
                var sub = new List<string>(); if (d.Battery.Length > 0) sub.Add("Batterie " + d.Battery + (d.BatteryLow ? " ⚠" : ""));
                if (d.Komfort != null || d.Absenk != null) sub.Add($"Komfort {d.Komfort:0.#} / Absenk {d.Absenk:0.#} °C");
                if (d.NextChange != null) sub.Add($"nächster Wechsel {d.NextChange:ddd HH:mm}" + (d.NextTemp != null ? $" auf {d.NextTemp:0.#} °C" : ""));
                if (sub.Count > 0) name.Children.Add(new TextBlock { Text = string.Join(" · ", sub), Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
                grid.Children.Add(name);
                void Col(int c, string top, string bottom) { var s = new StackPanel(); s.Children.Add(new TextBlock { Text = top, FontSize = 18, FontWeight = FontWeights.SemiBold }); s.Children.Add(new TextBlock { Text = bottom, Foreground = Muted, FontSize = 11.5 }); Grid.SetColumn(s, c); grid.Children.Add(s); }
                Col(1, d.TIst is double ti ? $"{ti:0.0} °C" : "–", "Ist");
                Col(2, d.TSoll is double ts ? $"{ts:0.0} °C" : "Aus", "Soll");
                var st = Status(d);
                var stT = new TextBlock { Text = st.Text, Foreground = B(st.Color), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(stT, 3); grid.Children.Add(stT);
                var bs = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                if (d.IsPresent)
                {
                    bs.Children.Add(Btn("Temperatur …", () => SetRequested?.Invoke(d))); bs.Children.Add(Btn("Aus", () => OffRequested?.Invoke(d)));
                    var more = Btn("⋯", () => { });
                    var cm = new ContextMenu(); more.ContextMenu = cm; more.Click += (_, _) => { cm.PlacementTarget = more; cm.IsOpen = true; };
                    void Mi(string h, string key, bool en = true) { var m = new MenuItem { Header = h, IsEnabled = en }; m.Click += (_, _) => HeatAction?.Invoke(d, key); cm.Items.Add(m); }
                    Mi("🔥 Boost 30 Minuten", "boost"); if (d.Boost) Mi("Boost beenden", "boostoff");
                    Mi("🪟 Lüften (15 Minuten)", "lueften");
                    Mi(d.Komfort != null ? $"Komforttemperatur ({d.Komfort:0.#} °C)" : "Komforttemperatur", "komfort", d.Komfort != null);
                    Mi(d.Absenk != null ? $"Absenktemperatur ({d.Absenk:0.#} °C)" : "Absenktemperatur", "absenk", d.Absenk != null);
                    more.ToolTip = "Boost, Lüften, Komfort-/Absenktemperatur"; bs.Children.Add(more);
                }
                Grid.SetColumn(bs, 4); grid.Children.Add(bs);
                rp.Children.Add(grid);
            }
            _p.Children.Add(Card(rp));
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
        double price = s.PricePerKwh, kwh = _smart.Where(d => d.PowerW != null).Sum(d => PowerView.Kwh(d.Key, now.AddDays(-30), now));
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
