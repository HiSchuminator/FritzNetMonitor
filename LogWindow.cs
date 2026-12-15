using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FritzNetMonitor;

/// <summary>Protokoll in der App: neueste Einträge oben, Filter, Suche, Kopieren und die Diagnose „Alles prüfen“.</summary>
public class LogWindow : Window
{
    static readonly (string Label, Regex? Rx)[] Filters =
    {
        ("Alle", null),
        ("Kamera", new Regex(@"Kamera", RegexOptions.IgnoreCase)),
        ("Fehler und Probleme", new Regex(@"fehlgeschlagen|Fehler|keine Verbindung|abgelehnt|Zeitüberschreitung|nicht erreichbar|Problem|FEHLER", RegexOptions.IgnoreCase)),
        ("Heizung und Aktionen", new Regex(@"Aktion|Soll|Heiz|Thermostat|Boost|Privacy|Schwenken", RegexOptions.IgnoreCase)),
        ("Start und Updates", new Regex(@"Start v|Selbsttest|Update|Diagnose", RegexOptions.IgnoreCase)),
    };
    static readonly Regex Routine = new(@"GetAddonInfos Felder|Standbild ok", RegexOptions.Compiled);

    readonly TextBox _view = new() { IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new Thickness(0), TextWrapping = TextWrapping.NoWrap };
    readonly TextBox _diag = new() { IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12.5, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed, MaxHeight = 260, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8) };
    readonly ComboBox _filter = new() { Width = 170, Margin = new Thickness(0, 0, 8, 0) };
    readonly TextBox _search = new() { Width = 160, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Nur Zeilen mit diesem Text" };
    readonly CheckBox _hideRoutine = new() { Content = "Routinezeilen ausblenden", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Blendet die regelmäßigen Zeilen („GetAddonInfos“, „Standbild ok“) aus, damit Fehler besser auffallen." };
    readonly TextBlock _count = new() { Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    readonly Func<Task<string>> _diagnose; readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromSeconds(3) };
    DateTime _seen; long _seenLen = -1; Button? _diagBtn;

    static string FilePath => Path.Combine(AppEnv.Dir, "debug.log");

    public LogWindow(Window owner, Func<Task<string>> diagnose)
    {
        _diagnose = diagnose; Owner = owner; Title = "Protokoll und Diagnose"; Width = 1000; Height = 640; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var g = new Grid { Margin = new Thickness(12) };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var f in Filters) _filter.Items.Add(f.Label); _filter.SelectedIndex = 0;
        bar.Children.Add(_filter); bar.Children.Add(_search); bar.Children.Add(_hideRoutine);
        Button B(string t, Action a, string tip) { var b = new Button { Content = t, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), ToolTip = tip }; b.Click += (_, _) => a(); bar.Children.Add(b); return b; }
        B("Kopieren", () => { try { Clipboard.SetText(Shown(300)); _count.Text = "In die Zwischenablage kopiert (bis zu 300 Zeilen)"; } catch (Exception ex) { _count.Text = ex.Message; } }, "Kopiert die angezeigten Zeilen, z. B. zum Weitergeben.");
        B("Im Editor öffnen", () => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", "\"" + FilePath + "\"") { UseShellExecute = true }); } catch { } }, "Öffnet die Datei debug.log im Editor.");
        _diagBtn = B("🩺 Alles prüfen", () => _ = RunDiagnose(), "Prüft FRITZ!Box, Internet, Smart Home und jede Kamera und nennt bei Problemen die wahrscheinliche Ursache.");
        bar.Children.Add(_count); Grid.SetRow(bar, 0); g.Children.Add(bar);
        Grid.SetRow(_diag, 1); g.Children.Add(_diag);
        Grid.SetRow(_view, 2); g.Children.Add(_view);
        Content = g;
        _filter.SelectionChanged += (_, _) => Reload(true); _search.TextChanged += (_, _) => Reload(true); _hideRoutine.Click += (_, _) => Reload(true);
        _t.Tick += (_, _) => Reload(false); Loaded += (_, _) => { Reload(true); _t.Start(); }; Closed += (_, _) => _t.Stop();
    }

    List<string> Lines()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            var l = File.ReadAllLines(FilePath).Where(x => x.Length > 0).ToList();
            if (l.Count > 1 && string.CompareOrdinal(l[0].Length >= 19 ? l[0][..19] : "", l[^1].Length >= 19 ? l[^1][..19] : "") < 0) l.Reverse();
            return l;
        }
        catch { return new(); }
    }

    string Shown(int max)
    {
        var rx = Filters[Math.Max(0, _filter.SelectedIndex)].Rx; var q = _search.Text.Trim(); bool hide = _hideRoutine.IsChecked == true;
        var l = Lines().Where(x => (rx == null || rx.IsMatch(x)) && (q.Length == 0 || x.Contains(q, StringComparison.OrdinalIgnoreCase)) && !(hide && Routine.IsMatch(x))).Take(max)
            .Select(x => x.Length > 420 ? x[..420] + " …" : x);
        return string.Join("\n", l);
    }

    void Reload(bool force)
    {
        try
        {
            var fi = new FileInfo(FilePath); if (!force && fi.Exists && fi.LastWriteTime == _seen && fi.Length == _seenLen) return;
            _seen = fi.Exists ? fi.LastWriteTime : default; _seenLen = fi.Exists ? fi.Length : -1;
            var t = Shown(600); _view.Text = t.Length > 0 ? t : "Keine passenden Einträge.";
            _count.Text = $"{t.Split('\n').Length} Zeilen angezeigt · neueste oben";
        }
        catch { }
    }

    async Task RunDiagnose()
    {
        _diagBtn!.IsEnabled = false; _diag.Visibility = Visibility.Visible; _diag.Text = "Prüfe … (das dauert bis zu etwa 30 Sekunden)";
        try { _diag.Text = await _diagnose(); } catch (Exception ex) { _diag.Text = "Die Prüfung ist fehlgeschlagen: " + ex.Message; AppEnv.Log("Diagnose fehlgeschlagen: " + ex.Message); }
        finally { _diagBtn.IsEnabled = true; Reload(true); }
    }
}
