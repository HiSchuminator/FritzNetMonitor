using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FritzNetMonitor;

/// <summary>Protokoll in der App: neueste Einträge oben, Filter, Suche, Kopieren und die Diagnose „Alles prüfen“.</summary>
public class DiagView : UserControl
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
    readonly TextBox _ai = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, MaxHeight = 240, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly ComboBox _filter = new() { Width = 190, Height = 32, Margin = new Thickness(0, 0, 8, 6), VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBox _search = new() { Width = 170, Height = 32, Margin = new Thickness(0, 0, 8, 6), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Nur Zeilen mit diesem Text" };
    readonly CheckBox _hideRoutine = new() { Content = "Routinezeilen ausblenden", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6), ToolTip = "Blendet die regelmäßigen Zeilen („GetAddonInfos“, „Standbild ok“) aus, damit Fehler besser auffallen." };
    readonly TextBlock _count = new() { Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 6) };
    readonly Func<Task<string>> _diagnose; readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromSeconds(3) };
    string _lastDiag = ""; CancellationTokenSource? _aiCts; Button? _aiBtn;
    DateTime _seen; long _seenLen = -1; Button? _diagBtn;

    static string FilePath => Path.Combine(AppEnv.Dir, "debug.log");

    public DiagView(Func<Task<string>> diagnose)
    {
        _diagnose = diagnose;
        var g = new Grid { Margin = new Thickness(12) };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var f in Filters) _filter.Items.Add(f.Label); _filter.SelectedIndex = 0;
        bar.Children.Add(_filter); bar.Children.Add(_search); bar.Children.Add(_hideRoutine);
        Button B(string t, Action a, string tip) { var b = new Button { Content = t, Padding = new Thickness(12, 0, 12, 0), Height = 32, Margin = new Thickness(0, 0, 6, 6), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = tip }; b.Click += (_, _) => a(); bar.Children.Add(b); return b; }
        B("Kopieren", () => { try { Clipboard.SetText(Shown(300)); _count.Text = "In die Zwischenablage kopiert (bis zu 300 Zeilen)"; } catch (Exception ex) { _count.Text = ex.Message; } }, "Kopiert die angezeigten Zeilen, z. B. zum Weitergeben.");
        B("Im Editor öffnen", () => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", "\"" + FilePath + "\"") { UseShellExecute = true }); } catch { } }, "Öffnet die Datei debug.log im Editor.");
        _diagBtn = B("Alles prüfen", () => _ = RunDiagnose(), "Prüft FRITZ!Box, Internet, Smart Home und jede Kamera und nennt bei Problemen die wahrscheinliche Ursache.");
        _aiBtn = B("✨ Mit KI erklären", () => _ = RunAi(), "Die lokale KI (Ollama) erklärt das Ergebnis von „Alles prüfen“ und die letzten Fehler im Protokoll und nennt nächste Schritte. Läuft auf diesem PC; es werden nur Prüfergebnis und Protokollzeilen übergeben, nie Kennwörter.");
        bar.Children.Add(_count); Grid.SetRow(bar, 0); g.Children.Add(bar);
        var top = new StackPanel(); top.Children.Add(_diag); top.Children.Add(_ai); Grid.SetRow(top, 1); g.Children.Add(top);
        Grid.SetRow(_view, 2); g.Children.Add(_view);
        Content = g;
        _filter.SelectionChanged += (_, _) => Reload(true); _search.TextChanged += (_, _) => Reload(true); _hideRoutine.Click += (_, _) => Reload(true);
        _t.Tick += (_, _) => Reload(false); Loaded += (_, _) => { Reload(true); _t.Start(); }; Unloaded += (_, _) => { _t.Stop(); _aiCts?.Cancel(); };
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

    /// <summary>Lokale KI (Ollama): erklärt Prüfergebnis und Fehlerzeilen. Ohne vorherige Prüfung wird sie zuerst ausgeführt.</summary>
    async Task RunAi()
    {
        var s = AppSettingsStore.Current;
        if (s.OllamaModel.Length == 0) { _ai.Visibility = Visibility.Visible; _ai.Text = "Es ist noch kein KI-Modell gewählt. Unter „Analyse → KI-Auswertung“ ein Modell auswählen (Ollama muss installiert sein); danach geht es hier."; return; }
        if (!Ollama.IsLocal && MessageBox.Show(Window.GetWindow(this), "Die Ollama-Adresse liegt nicht auf diesem PC. Prüfergebnis und Protokollzeilen (mit Gerätenamen und Adressen) würden dorthin gesendet. Fortfahren?", "KI", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _aiBtn!.IsEnabled = false; _ai.Visibility = Visibility.Visible;
        try
        {
            if (_lastDiag.Length == 0) { _ai.Text = "Prüfe zuerst …"; await RunDiagnose(); }
            var errs = Lines().Where(l => Filters[2].Rx!.IsMatch(l) && !Routine.IsMatch(l)).Take(25).Select(l => l.Length > 300 ? l[..300] : l);
            var facts = "Ergebnis der Selbstprüfung der App:\n" + _lastDiag + "\n\nLetzte Fehler- und Problemzeilen aus dem Protokoll (neueste zuerst):\n" + (errs.Any() ? string.Join("\n", errs) : "keine");
            _aiCts?.Cancel(); _aiCts = new CancellationTokenSource(); _ai.Text = "KI denkt nach … (" + s.OllamaModel + ")";
            bool first = true;
            await Task.Run(() => Ollama.ChatAsync(s.OllamaModel, facts, "Erkläre, was die Prüfung und die Protokollzeilen bedeuten. Nenne die wahrscheinlichste Ursache jedes Problems (Kameras, FRITZ!Box, Smart Home, Internet) und die einfachsten nächsten Schritte.",
                txt => Dispatcher.BeginInvoke(() => { if (first) { _ai.Text = ""; first = false; } _ai.AppendText(txt); _ai.ScrollToEnd(); }), _aiCts.Token, !Hardware.Current.GpuUsable));
            AppEnv.Log("KI-Erklärung zur Diagnose erstellt (" + s.OllamaModel + ")");
        }
        catch (Exception ex) { _ai.Text = "Die KI ist nicht erreichbar oder antwortete nicht: " + ex.Message + "\nIst Ollama gestartet? (" + Ollama.BaseUrl + ")"; AppEnv.Log("KI-Erklärung fehlgeschlagen: " + ex.Message); }
        finally { _aiBtn.IsEnabled = true; }
    }

    async Task RunDiagnose()
    {
        _diagBtn!.IsEnabled = false; _diag.Visibility = Visibility.Visible; _diag.Text = "Prüfe … (das dauert bis zu etwa 30 Sekunden)";
        try { _diag.Text = await _diagnose(); _lastDiag = _diag.Text; } catch (Exception ex) { _diag.Text = "Die Prüfung ist fehlgeschlagen: " + ex.Message; AppEnv.Log("Diagnose fehlgeschlagen: " + ex.Message); }
        finally { _diagBtn.IsEnabled = true; Reload(true); }
    }
}
