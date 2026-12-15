using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

public static partial class SettingsCheck
{
    public static List<SettingCheck> Run(SecurityInfo s, IReadOnlyList<NetDevice> net, IReadOnlyList<CamEntry> cams) => Run(s, net, cams.Select(c => (c.Ip, c.Mac, c.Name)));
    public static string AckKey(SettingCheck c) => c.Id;
    public static bool IsAcked(SettingCheck c) => AppSettingsStore.Current.CheckAcks.TryGetValue(c.Id, out var sig) && sig == c.Sig;
    public static void Ack(SettingCheck c, bool on) { var a = AppSettingsStore.Current.CheckAcks; if (on) a[c.Id] = c.Sig; else a.Remove(c.Id); AppSettingsStore.Save(); }

    /// <summary>Neu aufgetretene, nicht bestätigte Warnungen (zum Melden). Beim allerersten Lauf wird nur gemerkt, nichts gemeldet.</summary>
    public static List<SettingCheck> NewWarnings(List<SettingCheck> all)
    {
        var s = AppSettingsStore.Current; bool first = s.CheckSeen.Count == 0 && !s.CheckSeen.Contains("init");
        var res = new List<SettingCheck>();
        foreach (var c in all.Where(x => x.Sev > 0 && !IsAcked(x)))
        {
            var k = c.Id + "|" + c.Sig;
            if (!s.CheckSeen.Contains(k)) { s.CheckSeen.Add(k); if (!first) res.Add(c); }
        }
        if (first && !s.CheckSeen.Contains("init")) s.CheckSeen.Add("init");
        if (s.CheckSeen.Count > 200) s.CheckSeen.RemoveRange(0, s.CheckSeen.Count - 200);
        AppSettingsStore.Save();
        return res;
    }
}

/// <summary>Fenster „Einstellungen prüfen“: eine Karte je Prüfpunkt mit Ampel, Begründung und „als gewollt markieren“.</summary>
public class SettingsCheckView : UserControl
{
    readonly StackPanel _list = new(); readonly TextBlock _sum = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
    readonly Func<List<SettingCheck>> _run; readonly Func<Task>? _refresh; readonly TextBlock _stamp = new() { Foreground = (Brush)Application.Current.FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) }; Button? _reBtn; readonly TextBox _aiOut = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, MaxHeight = 220, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    List<SettingCheck> _cur = new();

    public SettingsCheckView(Func<List<SettingCheck>> run, Func<string, Action<string>, Task>? ai, Func<Task>? refresh = null)
    {
        _run = run; _refresh = refresh;
        var g = new Grid { Margin = new Thickness(14) };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var top = new StackPanel();
        top.Children.Add(_sum);
        top.Children.Add(new TextBlock { Text = "Die App liest die Einstellungen nur und ändert nichts an der Box. „Als gewollt markieren“ merkt sich den aktuellen Stand; ändert er sich (z. B. neue Portfreigabe), kommt die Warnung wieder.", TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 0, 0, 8) });
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var re = new Button { Content = "↻ Neu prüfen", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) }; re.Click += (_, _) => _ = ReloadAsync(); _reBtn = re;
        bar.Children.Add(re);
        if (ai != null)
        {
            var kb = new Button { Content = "✨ Mit KI erklären", Padding = new Thickness(12, 5, 12, 5), ToolTip = "Die lokale KI (Ollama) erklärt die Ergebnisse in Alltagssprache und sagt, was zuerst zu tun ist." };
            kb.Click += async (_, _) => { kb.IsEnabled = false; _aiOut.Visibility = Visibility.Visible; _aiOut.Text = "KI denkt nach …"; bool first = true;
                try { await ai(Facts(), t => Dispatcher.BeginInvoke(() => { if (first) { _aiOut.Text = ""; first = false; } _aiOut.AppendText(t); })); } catch (Exception ex) { _aiOut.Text = "KI nicht erreichbar: " + ex.Message; } finally { kb.IsEnabled = true; } };
            bar.Children.Add(kb);
        }
        bar.Children.Add(_stamp);
        top.Children.Add(bar); top.Children.Add(_aiOut);
        var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
        Grid.SetRow(top, 0); Grid.SetRow(sv, 1); g.Children.Add(top); g.Children.Add(sv); Content = g;
        Load();
    }

    /// <summary>Fragt die FRITZ!Box neu ab (Knopf zeigt „Prüfe …“, danach Uhrzeit der Prüfung) und baut die Karten neu auf.</summary>
    public async Task ReloadAsync()
    {
        _reBtn!.IsEnabled = false; _reBtn.Content = "Prüfe …"; _stamp.Text = "Frage die FRITZ!Box ab …"; _list.Opacity = 0.4;
        try { if (_refresh != null) await _refresh(); Load(); }
        catch (Exception ex) { _stamp.Text = "Abfrage fehlgeschlagen: " + ex.Message; AppEnv.Log("Einstellungen prüfen: " + ex.Message); }
        finally { _reBtn.Content = "↻ Neu prüfen"; _reBtn.IsEnabled = true; _list.Opacity = 1; }
    }

    string Facts() => "Ergebnis der Prüfung der FRITZ!Box-Einstellungen:\n" + string.Join("\n", _cur.Select(c => $"[{(c.Sev == 0 ? "OK" : c.Sev == 1 ? "prüfen" : "WARNUNG")}{(SettingsCheck.IsAcked(c) ? ", als gewollt markiert" : "")}] {c.Title}: {c.Text.Replace('\n', ' ')}"));

    void Load()
    {
        _cur = _run(); _list.Children.Clear(); _stamp.Text = "Geprüft um " + DateTime.Now.ToString("HH:mm:ss") + " Uhr";
        int red = _cur.Count(c => c.Sev == 2 && !SettingsCheck.IsAcked(c)), yel = _cur.Count(c => c.Sev == 1 && !SettingsCheck.IsAcked(c));
        _sum.Text = _cur.Count == 0 ? "Noch keine Daten – bitte zuerst mit der FRITZ!Box verbinden und „Neu prüfen“." : red > 0 ? $"{red} Warnung(en), {yel} Hinweis(e)" : yel > 0 ? $"Keine Warnung, aber {yel} Punkt(e) zum Prüfen" : "Alles in Ordnung";
        _sum.Foreground = red > 0 ? Ui.Red : yel > 0 ? Ui.Amber : Ui.Green;
        foreach (var c in _cur.OrderByDescending(x => SettingsCheck.IsAcked(x) ? -1 : x.Sev))
        {
            bool ack = SettingsCheck.IsAcked(c); var col = ack || c.Sev == 0 ? Ui.Green : c.Sev == 2 ? Ui.Red : Ui.Amber;
            var sp = new StackPanel();
            var head = new DockPanel();
            var pill = Ui.Pill(ack ? "gewollt" : c.Sev == 0 ? "in Ordnung" : c.Sev == 2 ? "Warnung" : "prüfen", ack ? Ui.Gray : col); DockPanel.SetDock(pill, Dock.Right); head.Children.Add(pill);
            head.Children.Add(new TextBlock { Text = c.Title, FontWeight = FontWeights.SemiBold, FontSize = 14.5 });
            sp.Children.Add(head);
            sp.Children.Add(new TextBlock { Text = c.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            if (c.Hint.Length > 0) sp.Children.Add(new TextBlock { Text = "So ändern: " + c.Hint, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0) });
            if (c.Sev > 0)
            {
                var cc = c; var b = new Button { Content = ack ? "Markierung aufheben" : "Als gewollt markieren", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Style = (Style)Application.Current.FindResource("Ghost") };
                b.Click += (_, _) => { SettingsCheck.Ack(cc, !SettingsCheck.IsAcked(cc)); Load(); };
                sp.Children.Add(b);
            }
            _list.Children.Add(Ui.Card(sp, col, 12, new Thickness(0, 0, 0, 8)));
        }
    }
}
