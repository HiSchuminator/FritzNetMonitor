using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

public class LogEntry
{
    public DateTime T { get; set; }
    public string Kind { get; set; } = "";       // Internet | Gerät | Smart Home | Neu
    public string Text { get; set; } = "";
    public bool Bad { get; set; }
    public string? Detail { get; set; }          // bei Internet-Ausfällen: Einschätzung und Kabelwerte zum Zeitpunkt
    /// <summary>Genauere Ereignisart (aus Text und Kennzeichen abgeleitet), zum Filtern und Anzeigen.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Type
    {
        get
        {
            var x = Text.ToLowerInvariant();
            if (Kind == "Neu" || x.StartsWith("neues gerät")) return "Neues Gerät";
            if (x.Contains("wieder online") || x.Contains("wieder erreichbar") || x.Contains("wieder verbunden")) return "Wieder da";
            if (x.Contains("selbsttest")) return "Selbsttest";
            if (x.Contains("batterie")) return "Batterie";
            if (Kind == "Internet" && Bad) return "Ausfall";
            if (x.Contains("offline") || x.Contains("nicht erreichbar")) return "Offline";
            if (x.Contains("fenster-offen")) return "Warnung";
            if (x.Contains("gesetzt") || x.Contains("angewendet") || x.Contains("zurückgesetzt") || x.Contains("ausgeschaltet") || x.Contains("eingeschaltet") || x.Contains("geschaltet") || x.Contains("neue adresse") || x.Contains("wiedererkannt") || x.Contains("internetzugang")) return "Änderung";
            return Bad ? "Warnung" : "Info";
        }
    }
    public static readonly string[] Types = { "Ausfall", "Offline", "Warnung", "Batterie", "Neues Gerät", "Wieder da", "Änderung", "Selbsttest", "Info" };
    [System.Text.Json.Serialization.JsonIgnore] public string TimeText => T.ToString("dd.MM.yyyy HH:mm");
    [System.Text.Json.Serialization.JsonIgnore] public string Level => Bad ? "bad" : "ok";
}

/// <summary>Störungsprotokoll: Offline-/Online-Wechsel, Internet-Ausfälle, Batterie, neue Geräte (events.jsonl, 90 Tage).</summary>
public static class EventLog
{
    static string FilePath => Path.Combine(AppEnv.Dir, "events.jsonl");
    static List<LogEntry>? _all;
    public static List<LogEntry> All => _all ??= Load();
    public static event Action? Changed;

    static List<LogEntry> Load()
    {
        var l = new List<LogEntry>();
        if (AppEnv.Demo) return l;
        try
        {
            if (File.Exists(FilePath))
                foreach (var line in File.ReadLines(FilePath))
                    try { var e = JsonSerializer.Deserialize<LogEntry>(line); if (e != null && DateTime.Now - e.T < TimeSpan.FromDays(90)) l.Add(e); } catch { }
        }
        catch { }
        return l;
    }

    public static void Add(string kind, string text, bool bad, string? detail = null)
    {
        var e = new LogEntry { T = DateTime.Now, Kind = kind, Text = text, Bad = bad, Detail = detail };
        All.Add(e);
        if (!AppEnv.Demo) { try { File.AppendAllText(FilePath, JsonSerializer.Serialize(e) + Environment.NewLine); } catch { } }
        Changed?.Invoke();
    }

    /// <summary>Ergänzt fehlende Einträge (z. B. aus dem Protokoll der FRITZ!Box) und sortiert nach Zeit.</summary>
    public static int Merge(IEnumerable<LogEntry> add)
    {
        var l = add.ToList(); if (l.Count == 0) return 0;
        All.AddRange(l); All.Sort((a, b) => a.T.CompareTo(b.T));
        if (!AppEnv.Demo) { try { File.WriteAllLines(FilePath, All.Select(e => JsonSerializer.Serialize(e))); } catch { } }
        Changed?.Invoke();
        return l.Count;
    }

    public static void Demo()
    {
        var n = DateTime.Now; var l = All; l.Clear();
        void A(double h, string k, string t, bool bad) => l.Add(new LogEntry { T = n.AddHours(-h), Kind = k, Text = t, Bad = bad });
        A(2, "Gerät", "iPad-Kinder ist wieder online", false); A(2.6, "Gerät", "iPad-Kinder offline", true);
        A(9, "Internet", "Internet wieder verbunden", false); A(9.1, "Internet", "Internetverbindung getrennt (ERROR_NO_CARRIER)", true); l[^1].Detail = "Anbieter|Vermutlich Störung beim Anbieter oder an der Leitung (Kabelsignal fehlt).|kein Kabelsignal gemeldet";
        A(20, "Smart Home", "Heizung Bad: Batterie schwach", true); A(31, "Neu", "Neues Gerät im Netz: ESP_4F2A1C", true);
        A(50, "Gerät", "Synology-NAS ist wieder online", false); A(50.3, "Gerät", "Synology-NAS offline", true);
        A(76, "Internet", "Internet wieder verbunden", false); A(76.02, "Internet", "Internetverbindung getrennt (ERROR_NONE)", true); l[^1].Detail = "Unklar|Die Einwahl beim Anbieter schlägt fehl – Ursache noch unklar.|Qualität min. 35.1 dB, DS -3…6 dBmV, US max. 45.5 dBmV";
        A(30, "Internet", "Internet wieder verbunden", false); A(30.4, "Internet", "Internetverbindung getrennt (ERROR_NONE)", true); l[^1].Detail = "Anbieter|Die Ausfälle passen zu auffälligen Kabelwerten – vermutlich Leitungs-/Anbieterproblem.|Qualität min. 29.4 dB, DS -4…7 dBmV, US max. 51.2 dBmV";
    }
}

public class LogView : Grid
{
    readonly DataGrid _grid = new() { AutoGenerateColumns = false, IsReadOnly = true, HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single };
    readonly ComboBox _kind = new() { Width = 150, Margin = new Thickness(0, 0, 10, 0) };
    readonly ComboBox _range = new() { Width = 130, Margin = new Thickness(0, 0, 10, 0) };
    readonly TextBlock _sum = new() { Foreground = (Brush)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 8, 0, 8), TextWrapping = TextWrapping.Wrap };
    public Window? OwnerWindow;
    readonly HashSet<string> _types = new();                       // leer = alle Ereignisarten
    readonly Dictionary<string, System.Windows.Controls.Primitives.ToggleButton> _chips = new();
    readonly TextBox _search = new() { Width = 200, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 10, 0), ToolTip = "Im Text der Ereignisse suchen" };
    bool _busy;

    System.Windows.Controls.Primitives.ToggleButton Chip(string label)
    {
        var tb = new System.Windows.Controls.Primitives.ToggleButton { Margin = new Thickness(0, 0, 6, 6), Cursor = System.Windows.Input.Cursors.Hand, Tag = label };
        var tpl = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ToggleButton'>" +
            "<Border x:Name='b' CornerRadius='14' Padding='12,4' BorderThickness='1' BorderBrush='#E4E9F0' Background='White'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
            "<ControlTemplate.Triggers><Trigger Property='IsChecked' Value='True'><Setter TargetName='b' Property='Background' Value='#0A84FF'/><Setter TargetName='b' Property='BorderBrush' Value='#0A84FF'/><Setter Property='Foreground' Value='White'/></Trigger>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='#0A84FF'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
        tb.Template = tpl; tb.Foreground = (Brush)Application.Current.FindResource("Text");
        tb.Checked += (_, _) => { if (!_busy) { _types.Add(label); Refresh(); } };
        tb.Unchecked += (_, _) => { if (!_busy) { _types.Remove(label); Refresh(); } };
        return tb;
    }

    public LogView()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        foreach (var s in new[] { "Alle Arten", "Internet", "Gerät", "Smart Home", "Kamera", "Sicherheit", "Neu" }) _kind.Items.Add(s);
        foreach (var s in new[] { "24 Stunden", "7 Tage", "30 Tage", "90 Tage" }) _range.Items.Add(s);
        _kind.SelectedIndex = 0; _range.SelectedIndex = 1;
        var bar = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var exp = new Button { Content = "⭳ CSV", Style = (Style)Application.Current.FindResource("Ghost"), Padding = new Thickness(12, 6, 12, 6) };
        exp.Click += (_, _) => Export();
        DockPanel.SetDock(exp, Dock.Right); bar.Children.Add(exp);
        var sp = new StackPanel { Orientation = Orientation.Horizontal }; sp.Children.Add(_kind); sp.Children.Add(_range); sp.Children.Add(_search); bar.Children.Add(sp);
        Children.Add(bar);
        var chips = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var ty in LogEntry.Types) { var c = Chip(ty); _chips[ty] = c; chips.Children.Add(c); }
        var clear = new Button { Content = "Filter zurücksetzen", Style = (Style)Application.Current.FindResource("Ghost"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 6) };
        clear.Click += (_, _) => { _busy = true; _types.Clear(); foreach (var c in _chips.Values) c.IsChecked = false; _kind.SelectedIndex = 0; _search.Text = ""; _busy = false; Refresh(); };
        chips.Children.Add(clear);
        SetRow(chips, 1); Children.Add(chips);
        SetRow(_sum, 2); Children.Add(_sum);
        _search.TextChanged += (_, _) => Refresh();
        _grid.Columns.Add(new DataGridTextColumn { Header = "Zeit", Binding = new System.Windows.Data.Binding("TimeText"), Width = 150 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Art", Binding = new System.Windows.Data.Binding("Kind"), Width = 110 });
        var typeCol = new DataGridTemplateColumn { Header = "Ereignisart", Width = 130 };
        typeCol.CellTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><TextBlock Text='{Binding Type}' FontWeight='SemiBold' VerticalAlignment='Center' Margin='10,0'/></DataTemplate>");
        _grid.Columns.Add(typeCol);
        _grid.Columns.Add(new DataGridTextColumn { Header = "Ereignis", Binding = new System.Windows.Data.Binding("Text"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.RowStyle = new Style(typeof(DataGridRow), Application.Current.TryFindResource(typeof(DataGridRow)) as Style);
        _grid.HorizontalGridLinesBrush = (Brush)Application.Current.FindResource("Line");
        var trig = new DataTrigger { Binding = new System.Windows.Data.Binding("Bad"), Value = true };
        trig.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x1C))));
        _grid.RowStyle.Triggers.Add(trig);
        SetRow(_grid, 3); Children.Add(_grid);
        _kind.SelectionChanged += (_, _) => Refresh(); _range.SelectionChanged += (_, _) => Refresh();
        EventLog.Changed += () => Dispatcher.Invoke(Refresh);
        Refresh();
    }

    TimeSpan Range => _range.SelectedIndex switch { 0 => TimeSpan.FromHours(24), 1 => TimeSpan.FromDays(7), 2 => TimeSpan.FromDays(30), _ => TimeSpan.FromDays(90) };

    List<LogEntry> Filtered()
    {
        var from = DateTime.Now - Range; string? k = _kind.SelectedIndex > 0 ? (string)_kind.SelectedItem : null;
        var q = _search.Text.Trim();
        return EventLog.All.Where(e => e.T >= from && (k == null || e.Kind == k) && (_types.Count == 0 || _types.Contains(e.Type)) && (q.Length == 0 || e.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase))).OrderByDescending(e => e.T).ToList();
    }

    public void Refresh()
    {
        var l = Filtered(); _grid.ItemsSource = l;
        // Zähler an den Filtern: wie viele Ereignisse der Auswahl (Zeitraum, Art, Suche) gehören zu welcher Ereignisart
        { var from = DateTime.Now - Range; string? k2 = _kind.SelectedIndex > 0 ? (string)_kind.SelectedItem : null; var q2 = _search.Text.Trim();
          var basis = EventLog.All.Where(e => e.T >= from && (k2 == null || e.Kind == k2) && (q2.Length == 0 || e.Text.Contains(q2, StringComparison.CurrentCultureIgnoreCase))).ToList();
          foreach (var (ty, ch) in _chips) { int n = basis.Count(e => e.Type == ty); ch.Content = n > 0 ? $"{ty} · {n}" : ty; ch.Opacity = n == 0 && ch.IsChecked != true ? 0.5 : 1; } }
        var ins = l.Where(e => e.Kind == "Internet" && e.Bad).ToList();
        // Ausfalldauer: getrennt → wieder verbunden
        TimeSpan total = TimeSpan.Zero; int pairs = 0; TimeSpan longest = TimeSpan.Zero;
        var all = EventLog.All.Where(e => e.Kind == "Internet" && e.T >= DateTime.Now - Range).OrderBy(e => e.T).ToList();
        for (int i = 0; i < all.Count; i++)
            if (all[i].Bad && i + 1 < all.Count && !all[i + 1].Bad) { var d = all[i + 1].T - all[i].T; total += d; pairs++; if (d > longest) longest = d; }
        _sum.Text = $"{l.Count} Ereignisse · Internet-Ausfälle: {ins.Count}" + (pairs > 0 ? $" (zusammen {Fmt(total)}, längster {Fmt(longest)})" : "") +
                    $" · Geräte offen/offline gemeldet: {l.Count(e => e.Kind == "Gerät" && e.Bad)}";
    }

    static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalSeconds} s";

    void Export()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"Ereignisse_{DateTime.Now:yyyyMMdd}.csv", Filter = "CSV (*.csv)|*.csv" };
        if (dlg.ShowDialog(OwnerWindow) != true) return;
        var sb = new StringBuilder("Zeit;Art;Ereignisart;Ereignis\r\n");
        foreach (var e in Filtered()) sb.Append($"{e.TimeText};{e.Kind};{e.Type};\"{e.Text.Replace("\"", "\"\"")}\"\r\n");
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
    }
}
