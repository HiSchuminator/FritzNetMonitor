using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>Analyse: regelbasierte Problemübersicht, KI-Auswertung (Ollama) und Powerline-Adapter mit angeschlossenen Geräten.</summary>
public partial class MainWindow
{
    Border? _aiCard;
    TextBox? _aiOut, _aiQ;
    ComboBox? _aiModel;
    TextBlock? _aiHw, _aiCompare;

    sealed record AiOpt(string Name, ModelRating Rating, long Size)
    {
        public override string ToString() => $"{Name} · {Size / 1e9:0.0} GB · {Stars(Size)} · {Rating.Label}";
    }

    /// <summary>Grobe Qualitätsstufe nach Modellgröße (je mehr Parameter, desto besser Ursachenanalyse und Deutsch).</summary>
    static int Quality(long size) => size < 1.6e9 ? 1 : size < 2.6e9 ? 2 : size < 4.2e9 ? 3 : size < 6e9 ? 4 : 5;
    static string Stars(long size) { int q = Quality(size); return new string('★', q) + new string('☆', 5 - q); }
    static string QualityNote(int q) => q switch { 1 => "nur für sehr einfache Einordnung", 2 => "einfache Einordnung, Fehler und Lücken möglich", 3 => "solide Erklärungen", 4 => "gute, nachvollziehbare Analyse", _ => "sehr gute, ausführliche Analyse" };
    Button? _aiGo, _aiStop, _aiPull; ProgressBar? _aiProg; TextBlock? _aiTime;
    CancellationTokenSource? _pullCts;
    TextBlock? _aiStatus;
    CancellationTokenSource? _aiCts;
    object? _uplinkFor;

    Border PlainCard(UIElement child) => new() { Style = (Style)FindResource("CardBorder"), Padding = new Thickness(18, 14, 18, 12), Margin = new Thickness(0, 0, 0, 12), Child = child };

    void AddProblemCards()
    {
        var rules = Diagnose.Rules(_wan, _netAll, _zigAll);
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "Problemanalyse", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 8) });
        string[] icon = { "✔", "ℹ", "⚠", "✖" }; string[] col = { "#15803D", "#2563EB", "#B45309", "#B91C1C" };
        foreach (var r in rules)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = icon[r.Sev], Foreground = Br(col[r.Sev]), FontWeight = FontWeights.Bold });
            var area = new TextBlock { Text = r.Area, Foreground = (Brush)FindResource("Muted") }; Grid.SetColumn(area, 1); g.Children.Add(area);
            var txt = new TextBlock { Text = r.Text, TextWrapping = TextWrapping.Wrap }; Grid.SetColumn(txt, 2); g.Children.Add(txt);
            if (r.Sev >= 1)
            {
                var ask = new Button { Content = "✨ Mit KI analysieren", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(10, 0, 0, 0), FontSize = 11.5, Style = (Style)FindResource("Ghost"), ToolTip = "Übergibt diesen Punkt an die KI-Auswertung und analysiert ihn im Detail" };
                var (pArea, pText) = (r.Area, r.Text);
                ask.Click += (_, _) => AnalyzeProblem(pArea, pText);
                Grid.SetColumn(ask, 3); g.Children.Add(ask);
            }
            p.Children.Add(g);
        }
        p.Children.Add(new TextBlock { Text = "Automatische Auswertung nach festen Regeln (Richtwerte, keine Garantie). Die KI-Auswertung darunter erklärt die Zusammenhänge ausführlicher.", Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 6, 0, 0) });
        AnalysisPanel.Children.Add(PlainCard(p));
        AnalysisPanel.Children.Add(AiCard());
        AddWatchCard();
        AddOutageCard();
        AddOutageLogCard();
        AddSecurityCard();
        AddTrendCard();
        AddLongTermCard();
        AddWlanCard();
        AddWlanOptCard();
        AddPowerlineCards();
    }

    // ---------- KI-Auswertung (Ollama) ----------
    Border AiCard()
    {
        if (_aiCard != null) return _aiCard;
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "KI-Auswertung (Ollama)", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 6) });
        _aiStatus = new TextBlock { Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        p.Children.Add(_aiStatus);
        _aiHw = new TextBlock { Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        p.Children.Add(_aiHw);
        _aiCompare = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), FontSize = 12.5 };
        p.Children.Add(_aiCompare);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(new TextBlock { Text = "Modell:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        _aiModel = new ComboBox { Width = 430, Margin = new Thickness(0, 0, 10, 0) };
        row.Children.Add(_aiModel);
        var reload = new Button { Content = "↻", ToolTip = "Modellliste neu laden", Padding = new Thickness(10, 4, 10, 4), Style = (Style)FindResource("Ghost") };
        reload.Click += (_, _) => LoadAiModels();
        row.Children.Add(reload);
        p.Children.Add(row);
        p.Children.Add(new TextBlock { Text = "Frage oder Problem (optional), z. B. „Warum war das Internet gestern Abend langsam?“ oder „Videocalls ruckeln abends im Büro“:", Margin = new Thickness(0, 0, 0, 4) });
        _aiQ = new TextBox { MinHeight = 50, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 8), Foreground = (Brush)FindResource("Text") };
        p.Children.Add(_aiQ);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        _aiGo = new Button { Content = "✨ Mit KI auswerten", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        _aiStop = new Button { Content = "Stopp", Padding = new Thickness(14, 6, 14, 6), Visibility = Visibility.Collapsed, Style = (Style)FindResource("Ghost") };
        _aiPull = new Button { Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed, Style = (Style)FindResource("Ghost") };
        _aiPull.Click += (_, _) => PullBest();
        _aiGo.Click += (_, _) => RunAi();
        _aiStop.Click += (_, _) => _aiCts?.Cancel();
        bar.Children.Add(_aiGo); bar.Children.Add(_aiPull); bar.Children.Add(_aiStop);
        _aiProg = new ProgressBar { IsIndeterminate = true, Width = 150, Height = 6, Margin = new Thickness(6, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        _aiTime = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Muted"), Visibility = Visibility.Collapsed };
        bar.Children.Add(_aiProg); bar.Children.Add(_aiTime);
        p.Children.Add(bar);
        _aiOut = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 460, Foreground = (Brush)FindResource("Text"), Visibility = Visibility.Collapsed
        };
        p.Children.Add(_aiOut);
        p.Children.Add(new TextBlock
        {
            Text = Ollama.IsLocal ? "Läuft lokal auf diesem PC – es werden nur Messwerte und Gerätenamen an Ollama übergeben." : "Achtung: Die Ollama-Adresse liegt nicht auf diesem PC – Messwerte und Gerätenamen werden dorthin gesendet.",
            Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 6, 0, 0)
        });
        _aiCard = PlainCard(p);
        LoadAiModels();
        return _aiCard;
    }

    async void LoadAiModels()
    {
        if (_aiModel == null || _aiStatus == null) return;
        try
        {
            _aiStatus.Text = "Suche Ollama unter " + Ollama.BaseUrl + " …";
            var models = await Ollama.ModelsAsync();
            Hardware.Refresh(); var hw = Hardware.Current;
            _aiHw!.Text = "Dieser PC: " + hw.Text + ". Die Bewertung der Modelle ist eine grobe Schätzung.";
            var opts = models.Select(m => new AiOpt(m.Name, Hardware.Rate(m.Size), m.Size)).ToList();
            _aiModel.Items.Clear();
            foreach (var o in opts) _aiModel.Items.Add(o);
            // Empfehlung: größtes Modell, das mindestens „gut“ läuft; sonst das schnellste nutzbare
            var rec = opts.Where(o => o.Rating.Rank >= 2).OrderByDescending(o => o.Size).FirstOrDefault()
                      ?? opts.Where(o => o.Rating.Fits).OrderByDescending(o => o.Rating.Tps).FirstOrDefault();
            var saved = opts.FirstOrDefault(o => o.Name == AppSettingsStore.Current.OllamaModel);
            _aiModel.SelectedItem = saved ?? rec ?? opts.FirstOrDefault();
            var best = Hardware.Best();
            bool haveBest = opts.Any(o => o.Rating.Rank >= 2 && o.Size >= best.gb * 0.8e9);
            string hint = rec == null ? (opts.Count == 0 ? "" : " Keines der installierten Modelle läuft auf diesem PC gut.") : $" Empfehlung für diesen PC: {rec.Name}.";
            if (haveBest) hint += " Das bestpassende Modell ist bereits installiert.";
            // Hinweis auf größere Modelle steht im Vergleich unter dem Status
            _aiStatus.Text = models.Count == 0 ? $"Ollama läuft, aber es ist noch kein Modell installiert. Bestpassendes Modell für diesen PC: {best.name} (ca. {best.gb:0.#} GB)." : $"Verbunden mit Ollama · {models.Count} Modell(e).{hint}";
            _aiBest = best.name; _aiBestGb = best.gb;
            // Vorhandene Modelle zuerst nutzen: Installation nur anbieten, wenn kein brauchbares Modell da ist oder das geplante spürbar besser wäre
            var usable = opts.Where(o => o.Rating.Fits && o.Rating.Rank >= 1).OrderByDescending(o => o.Size).FirstOrDefault();
            long bestSize = (long)(best.gb * 1e9);
            bool installedAlready = opts.Any(o => o.Name == best.name);
            bool upgrade = !installedAlready && (usable == null || Quality(bestSize) > Quality(usable.Size));
            _aiPull!.Content = usable == null ? $"⬇ {best.name} installieren (≈ {best.gb:0.#} GB)" : (upgrade ? $"⬇ Optional: {best.name} für bessere Qualität (≈ {best.gb:0.#} GB)" : $"⬇ Passendes Modell {best.name} herunterladen und installieren (≈ {best.gb:0.#} GB)");
            _aiPull.Visibility = !installedAlready ? Visibility.Visible : Visibility.Collapsed;
            var sb = new System.Text.StringBuilder();
            if (opts.Count > 0)
            {
                sb.AppendLine("Vorhandene Modelle (werden zuerst genutzt):");
                foreach (var o in opts.OrderByDescending(x => x.Size))
                    sb.AppendLine($"  • {o.Name} – Qualität {Stars(o.Size)} ({QualityNote(Quality(o.Size))}) · {o.Rating.Label}");
            }
            sb.AppendLine(installedAlready ? $"Passendes Modell für diesen PC: {best.name} (≈ {best.gb:0.#} GB) – bereits installiert." : $"Passendes Modell für diesen PC: {best.name} (≈ {best.gb:0.#} GB) – noch nicht installiert. Der Knopf „Herunterladen und installieren“ lädt es über Ollama und wählt es danach aus.");
            if (usable != null && !upgrade) sb.AppendLine($"Einschätzung: {(rec ?? usable).Name} reicht für die Problemanalyse aus – das passende Modell oben zu installieren ist optional.");
            else if (usable != null) { var br = Hardware.Rate(bestSize); sb.AppendLine($"Geplante Erweiterung (optional): {best.name} (≈ {best.gb:0.#} GB Download) – Qualität {Stars(bestSize)} ({QualityNote(Quality(bestSize))}) · {br.Label}. Gegenüber {usable.Name}: +{Quality(bestSize) - Quality(usable.Size)} Qualitätsstufe(n), dafür {(br.Tps < usable.Rating.Tps ? "etwa " + (100 - br.Tps / Math.Max(usable.Rating.Tps, 0.1) * 100).ToString("0") + " % langsamer" : "nicht langsamer")}. Das vorhandene Modell funktioniert weiterhin."); }
            else { var br = Hardware.Rate(bestSize); sb.AppendLine($"Kein vorhandenes Modell läuft auf diesem PC brauchbar. Empfohlen: {best.name} (≈ {best.gb:0.#} GB) – Qualität {Stars(bestSize)} ({QualityNote(Quality(bestSize))}) · {br.Label}."); }
            _aiCompare!.Text = sb.ToString().TrimEnd();
            _aiGo!.IsEnabled = models.Count > 0;
        }
        catch (Exception)
        {
            _aiModel.Items.Clear(); _aiGo!.IsEnabled = false;
            _aiStatus.Text = "Ollama ist unter " + Ollama.BaseUrl + " nicht erreichbar. Ollama starten (ollama.com) oder die Adresse unter Einstellungen → KI-Auswertung ändern, dann ↻ drücken.";
        }
    }

    string _aiBest = ""; double _aiBestGb;

    /// <summary>Lädt das bestpassende Modell über Ollama herunter (nach Bestätigung) und wählt es danach aus.</summary>
    async void PullBest()
    {
        if (_aiPull == null || _aiStatus == null || _aiStop == null || _aiGo == null || _aiBest.Length == 0) return;
        var name = _aiBest;
        var ask = $"Das Modell „{name}“ (ca. {_aiBestGb:0.#} GB) wird über Ollama aus dem Internet geladen und lokal gespeichert.\n\nJetzt installieren?";
        if (MessageBox.Show(this, ask, "KI-Modell installieren", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _aiPull.IsEnabled = false; _aiGo.IsEnabled = false; _aiStop.Visibility = Visibility.Visible;
        _pullCts = new CancellationTokenSource(); var ct = _pullCts.Token;
        var stopHandler = new RoutedEventHandler((_, _) => _pullCts?.Cancel());
        _aiStop.Click += stopHandler;
        try
        {
            _aiStatus.Text = $"Lade {name} … (Start)";
            await Task.Run(() => Ollama.PullAsync(name, (s, f) => Dispatcher.BeginInvoke(() =>
                _aiStatus.Text = $"Lade {name} … {(f != null ? $"{f * 100:0} % " : "")}{s}"), ct));
            AppSettingsStore.Current.OllamaModel = name; AppSettingsStore.Save();
            LoadAiModels();
        }
        catch (OperationCanceledException) { _aiStatus.Text = "Installation abgebrochen (bereits geladene Teile bleiben für einen späteren Versuch erhalten)."; }
        catch (Exception ex) { _aiStatus.Text = "Installation fehlgeschlagen: " + ex.Message; }
        finally { _aiStop.Click -= stopHandler; _aiStop.Visibility = Visibility.Collapsed; _aiPull.IsEnabled = true; _aiGo.IsEnabled = true; _pullCts = null; }
    }

    /// <summary>Einzelnen Punkt der Problemanalyse an die KI übergeben und gezielt analysieren lassen.</summary>
    void AnalyzeProblem(string area, string text)
    {
        if (_aiQ == null || _aiGo == null || _aiCard == null) return;
        _aiCard.BringIntoView();
        if (_aiCts != null) { _aiStatus!.Text = "Die KI arbeitet noch – bitte Stopp drücken oder warten."; return; }
        if (!_aiGo.IsEnabled || _aiModel?.SelectedItem == null) { _aiStatus!.Text = "Die KI-Auswertung ist nicht verfügbar (Ollama nicht erreichbar oder kein Modell installiert)."; return; }
        _aiQ.Text = $"Analysiere genau dieses erkannte Problem im Detail: [{area}] {text}\nNenne mögliche Ursachen, was ich selbst prüfen kann und wann ich den Anbieter kontaktieren sollte.";
        RunAi();
    }

    async void RunAi()
    {
        if (_aiModel?.SelectedItem is not AiOpt sel || _aiOut == null || _aiGo == null || _aiStop == null || _aiStatus == null || _aiQ == null) return;
        var model = sel.Name; bool brief = sel.Rating.Rank <= 1;
        AppSettingsStore.Current.OllamaModel = model; AppSettingsStore.Save();
        var facts = Diagnose.Facts(_wan, _netAll, _zigAll, Diagnose.Rules(_wan, _netAll, _zigAll)) + WatchFacts();
        _aiOut.Visibility = Visibility.Visible;
        _aiGo.IsEnabled = false; _aiStop.Visibility = Visibility.Visible;
        _aiStatus.Text = "Modell " + model + " wird geladen und antwortet … " + (sel.Rating.Rank <= 1 ? " Dieses Modell ist auf diesem PC langsam – ein kleineres wäre schneller." : "");
        _aiCts = new CancellationTokenSource();
        var ct = _aiCts.Token; var q = _aiQ.Text; bool first = true;
        _aiOut.Text = "⏳ Die KI arbeitet … Beim ersten Mal kann es bis zu einer Minute dauern, weil das Modell erst in den Speicher geladen wird. Die Antwort erscheint hier Wort für Wort.";
        var t0 = DateTime.Now; _aiProg!.Visibility = Visibility.Visible; _aiTime!.Visibility = Visibility.Visible; _aiTime.Text = "0 s";
        var tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tick.Tick += (_, _) => _aiTime.Text = first ? $"wartet auf Antwort … {(DateTime.Now - t0).TotalSeconds:0} s" : $"schreibt … {(DateTime.Now - t0).TotalSeconds:0} s"; tick.Start();
        try
        {
            await Task.Run(() => Ollama.ChatAsync(model, facts, q, t => Dispatcher.BeginInvoke(() =>
            {
                if (first) { first = false; _aiStatus.Text = "Antwort von " + model + " …"; _aiOut.Text = ""; }
                _aiOut.AppendText(t); _aiOut.ScrollToEnd();
            }), ct, brief));
            _aiOut.Text = Regex.Replace(_aiOut.Text, @"\*\*|^#{1,4}\s*", "", RegexOptions.Multiline).Trim();
            _aiStatus.Text = $"Fertig ({model}, {DateTime.Now:HH:mm}). Die KI kann irren – Ergebnis mit den Messwerten oben abgleichen.";
        }
        catch (OperationCanceledException) { _aiStatus.Text = "Abgebrochen."; }
        catch (Exception ex) { _aiStatus.Text = "Fehler: " + ex.Message; }
        finally { tick.Stop(); _aiProg.Visibility = Visibility.Collapsed; _aiTime.Visibility = Visibility.Collapsed; _aiGo.IsEnabled = true; _aiStop.Visibility = Visibility.Collapsed; _aiCts = null; }
    }

    // ---------- Powerline: wer hängt an welchem Adapter? ----------
    MapNode? BuildTree()
    {
        try { return MeshBuilder.Build(_meshJson, _netAll, _zigAll, true).root; } catch { return null; }
    }

    /// <summary>Trägt je Netzwerkgerät ein, woran es angeschlossen ist (Spalte „Angeschlossen an“).</summary>
    void AssignUplinks()
    {
        if (ReferenceEquals(_uplinkFor, _netAll)) return;
        _uplinkFor = _netAll;
        var root = BuildTree();
        if (root == null) return;
        void Walk(MapNode n) { foreach (var c in n.Children) { if (c.Net != null) c.Net.Uplink = n.Kind == NodeKind.Box ? "" : n.Name; Walk(c); } }
        Walk(root);
    }

    void AddPowerlineCards()
    {
        var root = BuildTree();
        if (root == null) return;
        var plc = new List<MapNode>();
        void Walk(MapNode n) { foreach (var c in n.Children) { if (c.Kind == NodeKind.Powerline) plc.Add(c); Walk(c); } }
        Walk(root);
        if (plc.Count == 0) return;
        AnalysisPanel.Children.Add(new TextBlock { Text = "Powerline-Adapter und angeschlossene Geräte", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(2, 4, 0, 8) });
        foreach (var a in plc)
        {
            var devs = a.Children.ToList();   // direkt angeschlossen; weitere Adapter haben eine eigene Karte
            var rows = new List<(string, string)>
            {
                ("Status", a.Online ? "● online" : "● offline"),
                ("Verbunden mit", a.ParentName + (a.Conn.Length > 0 ? " (" + a.Conn + ")" : "")),
                ("Verbindungsqualität", a.LinkInfo), ("IP-Adresse", a.Ip), ("Raum", a.Room),
                ("Angeschlossene Geräte", devs.Count == 0 ? "keine laut FRITZ!Box" : devs.Count.ToString())
            };
            foreach (var d in devs)
                rows.Add((d.Name + (d.Kind == NodeKind.Powerline ? "  (Adapter)" : ""),
                    string.Join(" · ", new[] { d.Conn, d.Room, d.Online ? "online" : "offline" }.Where(x => x.Length > 0))));
            AnalysisPanel.Children.Add(Card("🔌 " + a.Name, rows.ToArray()));
        }
        AnalysisPanel.Children.Add(new TextBlock
        {
            Text = "Die Zuordnung stammt aus dem Mesh der FRITZ!Box. Geräte hinter Adaptern anderer Hersteller (z. B. devolo) erscheinen nur, wenn die Box sie dem Adapter zuordnen kann – sonst sehen Sie sie als normale LAN-Geräte.",
            Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(2, 0, 0, 12)
        });
    }
}
