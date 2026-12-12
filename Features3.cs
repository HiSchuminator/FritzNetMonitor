using System.Globalization;
using System.Net;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

// ============================================================ Langzeit-Tageswerte (400 Tage)
public class DayAgg
{
    public DateTime D { get; set; }
    public long Unc { get; set; }
    public double? Mer { get; set; }
    public double? Us { get; set; }
    public double? DsMin { get; set; }
    public double? DsMax { get; set; }
    public int N { get; set; }
    public double DownMin { get; set; }     // Minuten ohne Internet
    public int Outs { get; set; }
}

/// <summary>Tagesverdichtung des Verlaufs: bleibt 400 Tage erhalten, auch wenn die Einzelmesswerte nach 30 Tagen gelöscht werden (daily.jsonl).</summary>
public static class Daily
{
    static string FilePath => Path.Combine(AppEnv.Dir, "daily.jsonl");
    static SortedDictionary<DateTime, DayAgg>? _all;
    static DateTime _saved = DateTime.MinValue;
    public static SortedDictionary<DateTime, DayAgg> All => _all ??= Load();

    static SortedDictionary<DateTime, DayAgg> Load()
    {
        var d = new SortedDictionary<DateTime, DayAgg>();
        if (AppEnv.Demo) return d;
        try
        {
            if (File.Exists(FilePath))
                foreach (var line in File.ReadLines(FilePath))
                    try { var a = JsonSerializer.Deserialize<DayAgg>(line); if (a != null && DateTime.Today - a.D.Date < TimeSpan.FromDays(400)) d[a.D.Date] = a; } catch { }
        }
        catch { }
        return d;
    }

    /// <summary>Verdichtet alle Tage, für die Einzelmesswerte vorliegen (heute immer neu, ältere nur, wenn sie fehlen).</summary>
    public static void Update(bool force = false)
    {
        try
        {
            foreach (var day in CableTrend.Days())
            {
                bool today = day.Date == DateTime.Today;
                if (!today && All.ContainsKey(day.Date) && All[day.Date].N >= day.Count) continue;
                var outs = ProviderReport.Outages(day.Date, day.Date.AddDays(1));
                All[day.Date] = new DayAgg
                {
                    D = day.Date, Unc = day.UncorrAdd, Mer = day.MerMin, Us = day.UsMax, DsMin = day.DsMin, DsMax = day.DsMax, N = day.Count,
                    DownMin = Math.Round(outs.Sum(o => o.Length.TotalMinutes), 1), Outs = outs.Count
                };
            }
            // Ausfälle aus dem Protokoll auch für Tage ohne Messwerte
            foreach (var o in ProviderReport.Outages(DateTime.Today.AddDays(-90), DateTime.Now.AddDays(1)).GroupBy(o => o.From.Date))
                if (All.TryGetValue(o.Key, out var a)) { a.Outs = o.Count(); a.DownMin = Math.Round(o.Sum(x => x.Length.TotalMinutes), 1); }
            if (AppEnv.Demo) return;
            if (!force && DateTime.Now - _saved < TimeSpan.FromMinutes(10)) return;
            foreach (var k in All.Keys.Where(k => DateTime.Today - k > TimeSpan.FromDays(400)).ToList()) All.Remove(k);
            File.WriteAllLines(FilePath, All.Values.Select(a => JsonSerializer.Serialize(a)));
            _saved = DateTime.Now;
        }
        catch (Exception ex) { AppEnv.Log("Tageswerte: " + ex.Message); }
    }

    /// <summary>Nur Demo: 90 weitere Tage vor dem 30-Tage-Verlauf, mit langsam steigenden Kabelfehlern.</summary>
    public static void SeedDemo()
    {
        if (!AppEnv.Demo) return;
        var rnd = new Random(11);
        for (int i = 31; i <= 120; i++)
        {
            var d = DateTime.Today.AddDays(-i); double drift = (120 - i) / 90.0;       // 0 (alt) … 1 (neuer)
            bool out1 = rnd.NextDouble() < 0.07;
            All[d] = new DayAgg
            {
                D = d, Unc = (long)(80 + drift * 180 + rnd.Next(0, 90)), Mer = Math.Round(37.4 - drift * 1.8 + rnd.NextDouble() * 0.4, 1),
                Us = Math.Round(43 + drift * 1.2 + rnd.NextDouble(), 1), DsMin = -2, DsMax = 5, N = 140, DownMin = out1 ? Math.Round(3 + rnd.NextDouble() * 40, 1) : 0, Outs = out1 ? 1 : 0
            };
        }
    }
}

// ============================================================ Störungsprotokoll
public static class OutageLog
{
    public record Episode(DateTime From, DateTime? To, string Who, string Headline, string Cable)
    {
        public TimeSpan Length => (To ?? DateTime.Now) - From;
        public string Cause => Who switch { "Anbieter" => "vermutlich Anbieter/Leitung", "Lokal" => "vermutlich lokal", _ => "Ursache unklar" };
    }

    /// <summary>Detailtext, der beim Ausfall im Protokoll mitgespeichert wird: Einschätzung und Kabelwerte zu diesem Zeitpunkt.</summary>
    public static string Snapshot(WanInfo? wan)
    {
        try
        {
            var v = Outage.Analyze(wan, null);
            string cable = "";
            if (wan?.Docsis is { Available: true } dx)
            {
                var mer = dx.Ds.Where(c => c.Quality != null).Select(c => c.Quality!.Value).ToList();
                var dp = dx.Ds.Where(c => c.Power != null).Select(c => c.Power!.Value).ToList();
                var up = dx.Us.Where(c => c.Power != null).Select(c => c.Power!.Value).ToList();
                var parts = new List<string>();
                if (mer.Count > 0) parts.Add($"Qualität min. {mer.Min():0.#} dB");
                if (dp.Count > 0) parts.Add($"DS {dp.Min():0.#}…{dp.Max():0.#} dBmV");
                if (up.Count > 0) parts.Add($"US max. {up.Max():0.#} dBmV");
                cable = string.Join(", ", parts);
            }
            else if (wan != null) cable = "kein Kabelsignal gemeldet";
            return v.Who + "|" + v.Headline.Replace("|", "/") + "|" + cable;
        }
        catch { return ""; }
    }

    public static List<Episode> Episodes(int days)
    {
        var res = new List<Episode>(); var from = DateTime.Now.AddDays(-days);
        LogEntry? open = null;
        foreach (var e in EventLog.All.Where(e => e.Kind == "Internet" && e.T >= from).OrderBy(e => e.T))
        {
            if (e.Bad) { open ??= e; }
            else if (open != null) { res.Add(Make(open, e.T)); open = null; }
        }
        if (open != null) res.Add(Make(open, null));
        return res;
    }

    static Episode Make(LogEntry s, DateTime? end)
    {
        var p = (s.Detail ?? "").Split('|');
        string who = p.Length > 0 && p[0].Length > 0 ? p[0] : "Unklar";
        return new Episode(s.T, end, who, p.Length > 1 ? p[1] : "", p.Length > 2 ? p[2] : "");
    }

    public record Stats(int Days, int Count, TimeSpan Down, double AvailPct, TimeSpan Longest, int Provider, int Unclear, int Local, int Tests, int Under90, int Under50);

    public static Stats Summary(int days)
    {
        var eps = Episodes(days);
        var first = new[] { Daily.All.Keys.DefaultIfEmpty(DateTime.Today).Min(), History.All.Select(h => h.T.Date).DefaultIfEmpty(DateTime.Today).Min(), EventLog.All.Select(e => e.T.Date).DefaultIfEmpty(DateTime.Today).Min() }.Min();
        var observed = TimeSpan.FromDays(days); var since = DateTime.Today - first;
        if (since < observed) observed = since + TimeSpan.FromDays(1);
        var down = TimeSpan.FromTicks(eps.Sum(e => e.Length.Ticks));
        double avail = observed.TotalSeconds > 0 ? 100 * (1 - Math.Min(1, down.TotalSeconds / observed.TotalSeconds)) : 100;
        var s = AppSettingsStore.Current; var from = DateTime.Now.AddDays(-days);
        var tests = SpeedTest.All.Where(r => r.T >= from).ToList();
        return new Stats((int)Math.Ceiling(observed.TotalDays), eps.Count, down, avail, eps.Count > 0 ? eps.Max(e => e.Length) : TimeSpan.Zero,
            eps.Count(e => e.Who == "Anbieter"), eps.Count(e => e.Who == "Unklar"), eps.Count(e => e.Who == "Lokal"),
            tests.Count, s.BookedDown > 0 ? tests.Count(r => r.Down < s.BookedDown * 0.9) : 0, s.BookedDown > 0 ? tests.Count(r => r.Down < s.BookedDown * 0.5) : 0);
    }

    public static string Dur(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s" : $"{(int)t.TotalSeconds} s";

    /// <summary>Beleg als Text (Zwischenablage / Mail an den Anbieter) – ohne Namen und Adressen.</summary>
    public static string Text(int days)
    {
        var st = Summary(days); var eps = Episodes(days); var s = AppSettingsStore.Current; var De = CultureInfo.GetCultureInfo("de-DE");
        var sb = new StringBuilder();
        sb.AppendLine($"Störungsprotokoll der letzten {st.Days} Tage (Stand {DateTime.Now:dd.MM.yyyy HH:mm})");
        if (s.Provider.Length > 0) sb.AppendLine($"Anbieter/Tarif: {s.Provider}" + (s.BookedDown > 0 ? $" ({s.BookedDown:0} / {s.BookedUp:0} Mbit/s gebucht)" : ""));
        sb.AppendLine($"Ausfälle: {st.Count}, Ausfallzeit gesamt: {Dur(st.Down)}, längster Ausfall: {Dur(st.Longest)}, Verfügbarkeit: {st.AvailPct.ToString("0.00", De)} %");
        var cov = Coverage.Of(days); sb.AppendLine($"Abdeckung der Aufzeichnung: {cov.Pct:0} % des Zeitraums ({cov.Gaps} Lücken, in denen die App nicht lief; Ausfälle in Lücken sind nur enthalten, soweit sie im Protokoll der FRITZ!Box standen)");
        if (st.Count > 0) sb.AppendLine($"Einschätzung: {st.Provider} vermutlich Anbieter/Leitung, {st.Unclear} unklar, {st.Local} lokal");
        foreach (var e in eps.OrderBy(x => x.From))
            sb.AppendLine($"- {e.From:dd.MM.yyyy HH:mm} bis {(e.To?.ToString("HH:mm") ?? "andauernd")} ({Dur(e.Length)}): {e.Cause}" + (e.Cable.Length > 0 ? $" – Kabelwerte: {e.Cable}" : ""));
        if (st.Tests > 0 && s.BookedDown > 0) sb.AppendLine($"Geschwindigkeit: {st.Under90} von {st.Tests} Tests unter 90 %, {st.Under50} unter 50 % der gebuchten Rate.");
        var d = CableTrend.LongDays().Where(x => x.Date >= DateTime.Today.AddDays(-days)).ToList();
        if (d.Count > 0) sb.AppendLine($"Kabel: nicht korrigierbare Fehler Ø {d.Average(x => (double)x.UncorrAdd):N0} pro Tag, schlechteste Signalqualität {d.Where(x => x.MerMin != null).Select(x => x.MerMin!.Value).DefaultIfEmpty(0).Min():0.#} dB.");
        sb.AppendLine("Bitte um Prüfung der Leitung und Rückmeldung.");
        return sb.ToString();
    }

    public static string Html(int days)
    {
        static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
        var st = Summary(days); var eps = Episodes(days).OrderBy(e => e.From).ToList();
        var sb = new StringBuilder();
        sb.Append($"<h2>Ausfälle mit Einschätzung (letzte {st.Days} Tage)</h2>");
        var cov = Coverage.Of(days); sb.Append($"<p class=\"n\">Abdeckung der Aufzeichnung: {cov.Pct:0} % des Zeitraums ({cov.Gaps} Lücken, in denen die App nicht lief; fehlende Ausfälle werden aus dem Protokoll der FRITZ!Box ergänzt, soweit es sie noch enthält).</p>");
        if (eps.Count == 0) { sb.Append("<p class=\"ok\">Keine Ausfälle aufgezeichnet.</p>"); return sb.ToString(); }
        sb.Append($"<p>{st.Count} Ausfälle, Ausfallzeit {Dur(st.Down)}, Verfügbarkeit {st.AvailPct.ToString("0.00", CultureInfo.GetCultureInfo("de-DE"))} %. Einschätzung der App: {st.Provider}× Anbieter/Leitung, {st.Unclear}× unklar, {st.Local}× lokal.</p>");
        sb.Append("<table><tr><th>Beginn</th><th>Dauer</th><th>Einschätzung</th><th>Kabelwerte beim Ausfall</th></tr>");
        foreach (var e in eps) sb.Append($"<tr><td>{e.From:dd.MM.yyyy HH:mm}</td><td class=\"bad\">{Dur(e.Length)}</td><td>{H(e.Cause)}</td><td>{H(e.Cable)}</td></tr>");
        sb.Append("</table>");
        return sb.ToString();
    }
}

// ============================================================ Ursachen: mehrere Geräte hinter demselben Knoten
public static class Cause
{
    public record Group(string Node, List<NetDevice> Devices, bool NodeOffline);

    static bool Is(NetDevice d, string node) => d.DisplayName.Equals(node, StringComparison.OrdinalIgnoreCase) || d.Name.Equals(node, StringComparison.OrdinalIgnoreCase) || d.Alias.Equals(node, StringComparison.OrdinalIgnoreCase);

    /// <summary>Fasst Geräte, die hinter demselben Powerline-Adapter/Repeater hängen und gemeinsam ausgefallen sind, zu einer Ursache zusammen (mindestens 2).</summary>
    public static List<Group> Find(IEnumerable<NetDevice> offline, IReadOnlyList<NetDevice> all) =>
        offline.Where(d => d.Uplink.Length > 0 && !d.IsGuest).GroupBy(d => d.Uplink).Where(g => g.Count() >= 2)
            .Select(g => new Group(g.Key, g.ToList(), all.Any(x => !x.IsOnline && Is(x, g.Key)))).ToList();

    public static string Text(Group g)
    {
        var names = string.Join(", ", g.Devices.Take(5).Select(d => d.DisplayName)) + (g.Devices.Count > 5 ? $" und {g.Devices.Count - 5} weitere" : "");
        return g.NodeOffline
            ? $"{g.Devices.Count} Geräte hinter „{g.Node}“ sind ausgefallen ({names}) – „{g.Node}“ selbst ist offline. Ursache vermutlich dort: Stromversorgung, Steckdose oder Verbindung prüfen."
            : $"{g.Devices.Count} Geräte hinter „{g.Node}“ sind gleichzeitig ausgefallen ({names}) – vermutlich liegt es an „{g.Node}“ (Verbindung/Stromversorgung) und nicht an den einzelnen Geräten.";
    }

    /// <summary>Aktuell offline, aber in den letzten 3 Stunden noch online: nach Knoten gruppiert.</summary>
    public static List<Finding> Findings(IReadOnlyList<NetDevice> net)
    {
        var f = new List<Finding>();
        var since = DateTime.Now.AddHours(-3);
        var recent = new HashSet<string>(History.All.Where(h => h.T >= since).SelectMany(h => h.On));
        var off = net.Where(d => !d.IsOnline && d.Key.Length > 0 && recent.Contains(d.Key));
        foreach (var g in Find(off, net)) f.Add(new(g.NodeOffline ? 2 : 1, "Ursache", Text(g)));
        var on = net.Count(d => d.IsOnline && !d.IsGuest); var offAll = off.Count(d => !d.IsGuest);
        if (offAll >= 4 && offAll >= 0.6 * (on + offAll))
            f.Add(new(2, "Ursache", $"{offAll} von {on + offAll} Geräten sind gleichzeitig ausgefallen – das spricht für ein gemeinsames Problem (Switch, Stromversorgung, Box) und nicht für defekte Einzelgeräte."));
        return f;
    }
}


// ============================================================ MainWindow: Karten
public partial class MainWindow
{
    void AddOutageLogCard()
    {
        var days = 90;
        var st = OutageLog.Summary(days); var eps = OutageLog.Episodes(days).OrderByDescending(e => e.From).Take(10).ToList();
        var muted = (Brush)FindResource("Muted");
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "Störungsprotokoll", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(new TextBlock { Text = $"Beleg für den Anbieter · Zeitraum: {st.Days} Tage", Foreground = muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) });
        var k = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        void Kpi(string v, string l, string? c = null)
        {
            var b = new StackPanel { Margin = new Thickness(0, 0, 28, 4) };
            var t = new TextBlock { Text = v, FontSize = 20, FontWeight = FontWeights.SemiBold }; if (c != null) t.Foreground = Br(c);
            b.Children.Add(t); b.Children.Add(new TextBlock { Text = l, Foreground = muted, FontSize = 12 }); k.Children.Add(b);
        }
        Kpi(st.Count.ToString(), "Ausfälle", st.Count > 0 ? "#B91C1C" : "#15803D");
        Kpi(OutageLog.Dur(st.Down), "Ausfallzeit gesamt");
        Kpi(st.AvailPct.ToString("0.00", CultureInfo.GetCultureInfo("de-DE")) + " %", "Verfügbarkeit");
        if (st.Count > 0) Kpi(OutageLog.Dur(st.Longest), "längster Ausfall");
        if (st.Tests > 0 && AppSettingsStore.Current.BookedDown > 0) Kpi($"{st.Under90} von {st.Tests}", "Tests unter 90 % der Buchung", st.Under90 > 0 ? "#B45309" : null);
        p.Children.Add(k);
        var cov = Coverage.Of(days);
        p.Children.Add(new TextBlock { Text = $"Aufzeichnung: {cov.Pct:0} % des Zeitraums" + (cov.Gaps > 0 ? $" · {cov.Gaps} Lücke(n), z. B. PC aus – fehlende Ausfälle werden aus dem Protokoll der FRITZ!Box ergänzt" : ""), Foreground = cov.Pct < 90 ? Br("#B45309") : muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap });
        if (eps.Count == 0) p.Children.Add(new TextBlock { Text = "Keine Ausfälle aufgezeichnet.", Foreground = Br("#15803D") });
        else
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int r = 0;
            void Row(string a, string b, string c, string d, bool head = false, string? col = null)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var arr = new[] { a, b, c, d };
                for (int i = 0; i < 4; i++)
                {
                    var t = new TextBlock { Text = arr[i], Margin = new Thickness(0, 2, 10, 2), TextWrapping = TextWrapping.Wrap, FontSize = head ? 12 : 13.5 };
                    if (head) t.Foreground = muted; else if (i == 1 && col != null) t.Foreground = Br(col);
                    Grid.SetRow(t, r); Grid.SetColumn(t, i); g.Children.Add(t);
                }
                r++;
            }
            Row("Beginn", "Dauer", "Einschätzung", "Kabelwerte beim Ausfall", true);
            foreach (var e in eps) Row(e.From.ToString("dd.MM.yyyy HH:mm"), e.To == null ? "andauernd" : OutageLog.Dur(e.Length), e.Cause, e.Cable.Length > 0 ? e.Cable : "–", false, "#B91C1C");
            p.Children.Add(g);
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var cp = new Button { Content = "Beleg als Text kopieren", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0), Style = (Style)FindResource("Ghost") };
        cp.Click += (_, _) => { try { Clipboard.SetText(OutageLog.Text(days)); cp.Content = "✔ Kopiert"; } catch { cp.Content = "Kopieren nicht möglich"; } };
        var rb = new Button { Content = "Provider-Bericht erstellen …", Padding = new Thickness(12, 5, 12, 5), Style = (Style)FindResource("Ghost") };
        rb.Click += (_, _) => ProviderReport_Click();
        row.Children.Add(cp); row.Children.Add(rb); p.Children.Add(row);
        p.Children.Add(new TextBlock { Text = "Erfasst werden nur Zeiten, in denen die App lief. Die Einschätzung stammt aus Kabelwerten und Erreichbarkeit zum Zeitpunkt des Ausfalls.", Foreground = muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        AnalysisPanel.Children.Add(PlainCard(p));
    }

    void AddLongTermCard()
    {
        var all = CableTrend.LongDays();
        if (all.Count == 0 || (all.Max(d => d.Date) - all.Min(d => d.Date)).TotalDays < 20) return;
        var muted = (Brush)FindResource("Muted");
        var weeks = all.GroupBy(d => d.Date.AddDays(-(((int)d.Date.DayOfWeek + 6) % 7))).OrderBy(g => g.Key).TakeLast(14).ToList();
        var daily = Daily.All;
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "Langzeit-Trend (Wochen)", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(new TextBlock { Text = $"Verdichtete Tageswerte über {Math.Ceiling((all.Max(d => d.Date) - all.Min(d => d.Date)).TotalDays) + 1:0} Tage – so wird eine schleichende Verschlechterung über Monate sichtbar", Foreground = muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap });
        var g = new Grid();
        double[] w = { 110, 0, 100, 110, 80, 110 };
        for (int i = 0; i < 6; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 1 ? new GridLength(1, GridUnitType.Star) : new GridLength(w[i]) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] hd = { "Woche ab", "Fehler pro Tag (Ø)", "", "Qualität (Ø Min.)", "Ausfälle", "Ausfallzeit" };
        for (int c = 0; c < 6; c++) if (hd[c].Length > 0) { var t = new TextBlock { Text = hd[c], Foreground = muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) }; Grid.SetColumn(t, c); g.Children.Add(t); }
        var avgs = weeks.Select(x => x.Average(d => (double)d.UncorrAdd)).ToList(); double max = Math.Max(1, avgs.Max());
        int row = 1;
        for (int i = 0; i < weeks.Count; i++)
        {
            var wk = weeks[i]; g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            void Cell(int col, UIElement e) { Grid.SetRow(e, row); Grid.SetColumn(e, col); g.Children.Add(e); }
            Cell(0, new TextBlock { Text = wk.Key.ToString("dd.MM.yy"), Foreground = muted, Margin = new Thickness(0, 2, 0, 2) });
            var bar = new Border { Height = 10, CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left, Background = Br(avgs[i] >= 500 ? "#DC2626" : avgs[i] >= 100 ? "#F59E0B" : "#22C55E"), VerticalAlignment = VerticalAlignment.Center };
            var host = new Grid(); var av = avgs[i]; host.SizeChanged += (_, e) => bar.Width = av <= 0 ? 2 : Math.Max(3, (e.NewSize.Width - 10) * av / max); host.Children.Add(bar);
            Cell(1, host);
            Cell(2, new TextBlock { Text = av.ToString("N0"), Margin = new Thickness(0, 2, 10, 2) });
            var m = wk.Where(d => d.MerMin != null).Select(d => d.MerMin!.Value).ToList();
            Cell(3, new TextBlock { Text = m.Count > 0 ? $"{m.Average():0.#} dB" : "–", Margin = new Thickness(0, 2, 0, 2) });
            int outs = 0; double down = 0;
            foreach (var d in wk) if (daily.TryGetValue(d.Date, out var da)) { outs += da.Outs; down += da.DownMin; }
            Cell(4, new TextBlock { Text = outs.ToString(), Foreground = outs > 0 ? Br("#B91C1C") : null, Margin = new Thickness(0, 2, 0, 2) });
            Cell(5, new TextBlock { Text = down > 0 ? OutageLog.Dur(TimeSpan.FromMinutes(down)) : "–", Margin = new Thickness(0, 2, 0, 2) });
            row++;
        }
        p.Children.Add(g);
        var lt = CableTrend.LongTermFinding();
        if (lt != null) p.Children.Add(new TextBlock { Text = lt.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Foreground = lt.Sev >= 2 ? Br("#B91C1C") : lt.Sev == 1 ? Br("#B45309") : muted });
        AnalysisPanel.Children.Add(PlainCard(p));
    }
}
