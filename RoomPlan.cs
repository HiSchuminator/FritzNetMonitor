using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace FritzNetMonitor;

// ---------- Daten ----------
public class PlanPos { public double X { get; set; } public double Y { get; set; } }
public class PlanPt
{
    public double X { get; set; } public double Y { get; set; } public int Sig { get; set; } public string Info { get; set; } = "";
    public DateTime T { get; set; } public string Note { get; set; } = "";
}

public class PlanFloor
{
    public string Name { get; set; } = "Etage";
    public string ImageFile { get; set; } = "";
    public Dictionary<string, PlanPos> Pos { get; set; } = new();
    public List<PlanPt> Pts { get; set; } = new();
    public double? MetersWide { get; set; }          // wie viele Meter die Planbreite misst (Maßstab)
}

public class PlanFile { public List<PlanFloor> Floors { get; set; } = new(); public int Active { get; set; } }

public static class PlanStore
{
    static string FilePath => System.IO.Path.Combine(AppEnv.Dir, "plan.json");
    static string BakDir => System.IO.Path.Combine(AppEnv.Dir, "plan-sicherung");
    public static string ImageDir { get { var d = System.IO.Path.Combine(AppEnv.Dir, "plans"); Directory.CreateDirectory(d); return d; } }
    static PlanFile? _f;
    public static PlanFile F => _f ??= Load();
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true };

    static PlanFile? Read(string path) { try { return File.Exists(path) ? JsonSerializer.Deserialize<PlanFile>(File.ReadAllText(path)) : null; } catch { return null; } }

    static PlanFile Load()
    {
        if (AppEnv.Demo) return new PlanFile();
        var cur = Read(FilePath);
        if (cur != null) return cur;     // vorhanden (auch bewusst leer): so lassen. Nur bei fehlender oder beschädigter Datei zurückholen
        // Datei fehlt, ist leer oder beschädigt: den neuesten gesicherten Stand mit Etagen zurückholen (Raumpläne gehen so nicht still verloren)
        try
        {
            if (Directory.Exists(BakDir))
                foreach (var f in new DirectoryInfo(BakDir).GetFiles("plan-*.json").OrderByDescending(x => x.Name))
                {
                    var b = Read(f.FullName);
                    if (b != null && b.Floors.Count > 0) { AppEnv.Log($"Raumplan aus Sicherung {f.Name} wiederhergestellt ({b.Floors.Count} Etage(n))"); try { File.WriteAllText(FilePath, JsonSerializer.Serialize(b, Opt)); } catch { } return b; }
                }
        }
        catch (Exception ex) { AppEnv.Log("Raumplan-Wiederherstellung: " + ex.Message); }
        return cur ?? new PlanFile();
    }

    /// <summary>Speichert atomar (erst temporär, dann ersetzen) und legt vorher eine Sicherung des alten Stands an: je Tag eine, die letzten 10 bleiben.
    /// Ein leerer Plan überschreibt nie einen vorhandenen mit Etagen.</summary>
    public static void Save(bool allowEmpty = false)
    {
        if (AppEnv.Demo) return;
        try
        {
            var old = Read(FilePath);
            if (old != null && old.Floors.Count > 0)
            {
                Directory.CreateDirectory(BakDir);
                var day = System.IO.Path.Combine(BakDir, $"plan-{DateTime.Now:yyyyMMdd}.json");
                if (!File.Exists(day) || F.Floors.Count > 0) File.Copy(FilePath, day, true);
                foreach (var x in new DirectoryInfo(BakDir).GetFiles("plan-*.json").OrderByDescending(x => x.Name).Skip(10)) try { x.Delete(); } catch { }
                if (F.Floors.Count == 0 && !allowEmpty) { AppEnv.Log("Raumplan: leerer Plan wird nicht über einen vorhandenen geschrieben"); return; }
            }
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(F, Opt));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
            PlanCloud.NotifyChanged();
        }
        catch (Exception ex) { AppEnv.Log("Raumplan speichern: " + ex.Message); }
    }

    /// <summary>Legt vor einem Löschen eine zeitgestempelte Sicherung des aktuellen Plans (Daten und Bilder) an.</summary>
    public static void Snapshot(string why)
    {
        if (AppEnv.Demo || F.Floors.Count == 0) return;
        try
        {
            Directory.CreateDirectory(BakDir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.WriteAllText(System.IO.Path.Combine(BakDir, $"plan-{stamp}-{why}.json"), JsonSerializer.Serialize(F, Opt));
            var img = System.IO.Path.Combine(BakDir, "bilder"); Directory.CreateDirectory(img);
            foreach (var f in F.Floors.Where(x => x.ImageFile.Length > 0 && !System.IO.Path.IsPathRooted(x.ImageFile)))
            { var src = FullPath(f); var dst = System.IO.Path.Combine(img, f.ImageFile); if (File.Exists(src) && !File.Exists(dst)) File.Copy(src, dst); }
        }
        catch (Exception ex) { AppEnv.Log("Raumplan-Sicherung: " + ex.Message); }
    }

    public static List<(string Name, DateTime When, int Floors)> Backups()
    {
        var l = new List<(string, DateTime, int)>();
        try { if (Directory.Exists(BakDir)) foreach (var f in new DirectoryInfo(BakDir).GetFiles("plan-*.json").OrderByDescending(x => x.LastWriteTime)) { var r = Read(f.FullName); if (r != null && r.Floors.Count > 0) l.Add((f.Name, f.LastWriteTime, r.Floors.Count)); } } catch { }
        return l;
    }

    /// <summary>Spielt eine Sicherung ein (der jetzige Stand wird vorher selbst gesichert) und holt fehlende Bilder zurück.</summary>
    public static bool Restore(string name)
    {
        var r = Read(System.IO.Path.Combine(BakDir, name)); if (r == null || r.Floors.Count == 0) return false;
        Snapshot("vor-Wiederherstellung");
        foreach (var f in r.Floors.Where(x => x.ImageFile.Length > 0 && !System.IO.Path.IsPathRooted(x.ImageFile)))
        { var bak = System.IO.Path.Combine(BakDir, "bilder", f.ImageFile); var dst = FullPath(f); if (!File.Exists(dst) && File.Exists(bak)) try { File.Copy(bak, dst); } catch { } }
        _f = r; Save(); return true;
    }

    internal static void Reset() => _f = null;
    public static string FullPath(PlanFloor f) => System.IO.Path.IsPathRooted(f.ImageFile) ? f.ImageFile : System.IO.Path.Combine(ImageDir, f.ImageFile);
}

/// <summary>Misst die WLAN-Signalstärke dieses PCs (Windows: netsh wlan show interfaces).</summary>
public static class WifiProbe
{
    public static (int sig, string info)? Read()
    {
        try
        {
            var psi = new ProcessStartInfo("netsh", "wlan show interfaces") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(4000);
            var m = Regex.Match(o, @"^\s*Signal\s*:\s*(\d+)\s*%", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            var ssid = Regex.Match(o, @"^\s*SSID\s*:\s*(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
            var ch = Regex.Match(o, @"^\s*(Channel|Kanal)\s*:\s*(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            string band = ch.Success ? (int.Parse(ch.Groups[2].Value) > 14 ? "5 GHz" : "2,4 GHz") : "";
            return (int.Parse(m.Groups[1].Value), $"{ssid} {band}".Trim());
        }
        catch { return null; }
    }
}

// ---------- Ansicht ----------
public class PlanView : Grid
{
    enum Mode { Move, Place, Scale, Measure }

    readonly ComboBox _floors = new() { MinWidth = 150, Margin = new Thickness(0, 0, 8, 0) };
    readonly ListBox _unplaced = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly Grid _stage = new() { Background = Brushes.White, ClipToBounds = true };
    readonly Image _img = new() { Stretch = Stretch.Fill };
    readonly Image _heat = new() { Stretch = Stretch.Fill, IsHitTestVisible = false, Opacity = 0.85 };
    readonly Canvas _lines = new() { IsHitTestVisible = false };
    readonly Canvas _markers = new();
    readonly Canvas _top = new();
    readonly TextBlock _hint = new() { Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), FontSize = 12 };
    readonly CheckBox _cLines = new() { Content = "Verbindungen", IsChecked = true, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _cCircles = new() { Content = "WLAN-Kreise", IsChecked = true, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _cNames = new() { Content = "Namen", IsChecked = true, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _cHeat = new() { Content = "Heatmap", IsChecked = true, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };

    Mode _mode = Mode.Move;
    string? _placeKey;
    readonly List<Point> _scalePts = new();
    BitmapImage? _bmp;
    double _w, _h;                       // Anzeigegröße des Plans

    List<NetDevice> _net = new(); List<SmartDevice> _smart = new(); MapNode? _root;
    readonly Dictionary<string, MapNode> _nodes = new();
    public Action<string>? ShowKey;
    public Window? OwnerWindow;
    readonly Dictionary<string, FrameworkElement> _marks = new();

    PlanFloor? Floor => PlanStore.F.Floors.Count == 0 ? null : PlanStore.F.Floors[Math.Clamp(PlanStore.F.Active, 0, PlanStore.F.Floors.Count - 1)];

    static Brush B(string h) => (Brush)new BrushConverter().ConvertFromString(h)!;

    public PlanView()
    {
        PlanCloud.Changed += () => Dispatcher.BeginInvoke(new Action(PlanChangedForCloud));
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Werkzeugleiste
        var bar = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        SetColumnSpan(bar, 2);
        Button Btn(string t, Action a, string tip = "")
        {
            var b = new Button { Content = t, Style = (Style)Application.Current.FindResource("Ghost"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), ToolTip = tip };
            b.Click += (_, _) => a(); return b;
        }
        bar.Children.Add(_floors);
        bar.Children.Add(Btn("＋ Plan laden", AddFloor, "Grundriss als Bild (PNG/JPG) hinzufügen"));
        bar.Children.Add(Btn("✎", RenameFloor, "Plan umbenennen"));
        bar.Children.Add(Btn("🗑", RemoveFloor, "Plan entfernen"));
        var cloud = Btn("☁ GitHub ▾", () => { }, "Raumplan verschlüsselt in einem privaten GitHub-Repository sichern oder von dort zurückholen");
        cloud.Click += (_, _) => CloudMenu(cloud);
        bar.Children.Add(cloud);
        bar.Children.Add(Btn("↩ Zurückholen …", RestorePlan, "Gesicherten Stand des Raumplans zurückholen (z. B. nach versehentlichem Löschen)"));
        var typeBtn = Btn("👁 Anzeigen ▾", () => { }, "Auswählen, welche Gerätetypen auf dem Plan und in der Liste erscheinen: Kameras, Heizkörperregler, Steckdosen …");
        typeBtn.Click += (_, _) => TypeMenu(typeBtn);
        bar.Children.Add(typeBtn);
        bar.Children.Add(new Border { Width = 12 });
        foreach (var c in new[] { _cLines, _cCircles, _cNames, _cHeat }) { c.Checked += (_, _) => Redraw(); c.Unchecked += (_, _) => Redraw(); bar.Children.Add(c); }
        bar.Children.Add(Btn("📏 Maßstab", () => StartMode(Mode.Scale, "Maßstab: zwei Punkte auf dem Plan anklicken, deren Abstand Sie kennen (z. B. eine Wandlänge)."), "Maßstab setzen"));
        bar.Children.Add(Btn("📶 Messen", () => StartMode(Mode.Measure, "Messen: Stellen Sie sich mit dem Laptop an eine Stelle und klicken Sie dort auf den Plan. Die WLAN-Stärke dieses PCs wird gemessen. Mit Esc beenden."), "Messpunkt für die Heatmap setzen"));
        bar.Children.Add(Btn("🔧 Repeater-Tipp", RepeaterTip, "Aus den Messpunkten einen Standort für einen Repeater vorschlagen"));
        bar.Children.Add(Btn("Messpunkte löschen", ClearPts));
        bar.Children.Add(Btn("⤢ Einpassen", () => { _zoom = 1; _tx = _ty = 0; ApplyView(); }, "Zoom zurücksetzen (Mausrad = Zoom, Ziehen = Verschieben)"));
        bar.Children.Add(Btn("⭳ Bild", SavePng, "Plan mit Geräten als PNG speichern"));
        Children.Add(bar);

        // linke Liste
        var left = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        SetRow(left, 1);
        var cap = new StackPanel(); DockPanel.SetDock(cap, Dock.Top);
        cap.Children.Add(new TextBlock { Text = "Noch nicht platziert", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        cap.Children.Add(_hint);
        left.Children.Add(cap);
        left.Children.Add(_unplaced);
        Children.Add(left);
        _unplaced.SelectionChanged += (_, _) =>
        {
            if (_unplaced.SelectedItem is ListBoxItem li && li.Tag is string k) { _placeKey = k; StartMode(Mode.Place, "Jetzt auf den Plan klicken, um „" + KeyName(k) + "“ zu platzieren."); }
        };

        // Bühne
        var host = new Border { Style = (Style)Application.Current.FindResource("CardBorder"), Padding = new Thickness(0) };
        SetRow(host, 1); SetColumn(host, 1);
        var area = new Grid();
        area.SizeChanged += (_, e) => Layout(area.ActualWidth, area.ActualHeight);
        _stage.HorizontalAlignment = HorizontalAlignment.Center; _stage.VerticalAlignment = VerticalAlignment.Center;
        _stage.Children.Add(_img); _stage.Children.Add(_heat); _stage.Children.Add(_lines); _stage.Children.Add(_markers); _stage.Children.Add(_top);
        _stage.MouseLeftButtonDown += Stage_Click;
        area.Children.Add(_stage);
        host.Child = area;
        Children.Add(host);
        _area = area;

        _floors.SelectionChanged += (_, _) =>
        {
            if (_floors.SelectedIndex >= 0 && _floors.SelectedIndex != PlanStore.F.Active) { PlanStore.F.Active = _floors.SelectedIndex; PlanStore.Save(); LoadFloor(); }
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) StartMode(Mode.Move, ""); };
        Focusable = true;
        InitView();
        LoadFloors();
    }

    readonly Grid _area;

    // ---------- Zoom / Verschieben ----------
    double _zoom = 1, _tx, _ty;
    Point? _tip;
    readonly ScaleTransform _scaleT = new(1, 1);
    readonly TranslateTransform _moveT = new();
    bool _panning; Point _panStart; double _panTx, _panTy;

    void InitView()
    {
        _area.ClipToBounds = true;
        _stage.RenderTransformOrigin = new Point(0.5, 0.5);
        _stage.RenderTransform = new TransformGroup { Children = { _scaleT, _moveT } };
        _area.MouseWheel += (_, e) =>
        {
            if (_w < 20) return;
            double old = _zoom, nz = Math.Clamp(old * (e.Delta > 0 ? 1.18 : 1 / 1.18), 1, 8);
            if (Math.Abs(nz - old) < 1e-6) return;
            var p = e.GetPosition(_stage); double cx = _w / 2, cy = _h / 2;
            _zoom = nz; _tx += (old - nz) * (p.X - cx); _ty += (old - nz) * (p.Y - cy);
            if (_zoom <= 1.001) { _zoom = 1; _tx = _ty = 0; }
            ApplyView(); e.Handled = true;
        };
        _area.MouseMove += (_, e) =>
        {
            if (!_panning) return;
            var p = e.GetPosition(_area); _tx = _panTx + (p.X - _panStart.X); _ty = _panTy + (p.Y - _panStart.Y); ApplyView();
        };
        _area.MouseLeftButtonUp += (_, _) => { if (_panning) { _panning = false; _area.ReleaseMouseCapture(); } };
    }

    readonly List<FrameworkElement> _keep = new();
    readonly List<(System.Windows.Shapes.Shape S, double W)> _strokes = new();
    /// <summary>Linien und Kreisränder behalten beim Zoomen ihre Bildschirmstärke (Strichmuster wächst mit der Stärke mit, bleibt also im Verhältnis).</summary>
    void KeepStroke(System.Windows.Shapes.Shape s) { _strokes.Add((s, s.StrokeThickness)); s.StrokeThickness = Math.Max(0.4, _strokes[^1].W / _zoom); }
    /// <summary>Hält ein Element beim Zoomen des Plans gleich groß; es bleibt um den Ankerpunkt (0..1) herum an seiner Stelle.</summary>
    void Keep(FrameworkElement el, double ax, double ay)
    {
        el.RenderTransformOrigin = new Point(ax, ay);
        el.RenderTransform = new ScaleTransform(1 / _zoom, 1 / _zoom);
        _keep.Add(el);
    }

    void ApplyView()
    {
        _scaleT.ScaleX = _scaleT.ScaleY = _zoom;
        foreach (var k in _keep) if (k.RenderTransform is ScaleTransform st) st.ScaleX = st.ScaleY = 1 / _zoom;   // Symbole und Beschriftungen bleiben beim Zoomen gleich groß
        foreach (var (s, w) in _strokes) s.StrokeThickness = Math.Max(0.4, w / _zoom);                                // ebenso Linien und Kreisränder
        // Plan nie ganz aus dem Bild schieben
        double mx = (_zoom - 1) * _w / 2 + 40, my = (_zoom - 1) * _h / 2 + 40;
        _tx = Math.Clamp(_tx, -mx, mx); _ty = Math.Clamp(_ty, -my, my);
        _moveT.X = _tx; _moveT.Y = _ty;
    }

    /// <summary>Schwache Bereiche (&lt; 40 %) aus den Messpunkten ermitteln und einen Standort vorschlagen, der selbst noch guten Empfang (&gt;= 50 %) hat.</summary>
    void RepeaterTip()
    {
        var f = Floor;
        if (f == null || f.Pts.Count < 3) { MessageBox.Show(OwnerWindow, "Für einen Tipp werden mindestens 3 Messpunkte benötigt (📶 Messen).", "Repeater-Tipp", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        double aspect = _h / _w; int cols = 40, rows = Math.Max(8, (int)Math.Round(cols * aspect));
        double[,] est = new double[cols, rows]; bool[,] known = new bool[cols, rows];
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                double px = (x + 0.5) / cols, py = (y + 0.5) / rows, num = 0, den = 0, near = 9;
                foreach (var p in f.Pts)
                {
                    double dx = px - p.X, dy = (py - p.Y) * aspect, d2 = dx * dx + dy * dy + 1e-5;
                    double w = 1 / (d2 * d2); num += w * p.Sig; den += w; near = Math.Min(near, Math.Sqrt(d2));
                }
                est[x, y] = num / den; known[x, y] = near < 0.22;
            }
        int weak = 0; foreach (var k in Enumerable.Range(0, cols * rows)) { int x = k % cols, y = k / cols; if (known[x, y] && est[x, y] < 40) weak++; }
        if (weak == 0) { _tip = null; Redraw(); _hint.Text = "Keine Funklöcher gefunden – alle Messpunkte haben ≥ 40 % Signal. Weitere Messpunkte in den Randbereichen könnten das Bild verbessern."; return; }
        double best = -1; Point bp = default; const double R = 0.2;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                if (!known[x, y] || est[x, y] < 50) continue;
                double cx = (x + 0.5) / cols, cy = (y + 0.5) / rows, score = 0;
                for (int y2 = 0; y2 < rows; y2++)
                    for (int x2 = 0; x2 < cols; x2++)
                    {
                        if (!known[x2, y2] || est[x2, y2] >= 40) continue;
                        double dx = cx - (x2 + 0.5) / cols, dy = (cy - (y2 + 0.5) / rows) * aspect;
                        double d = Math.Sqrt(dx * dx + dy * dy); if (d < R) score += (1 - d / R) * (50 - Math.Min(40, est[x2, y2]) + 10);
                    }
                score += est[x, y] * 0.05;
                if (score > best) { best = score; bp = new Point(cx, cy); }
            }
        if (best <= 0) { _tip = null; Redraw(); _hint.Text = "Es gibt Funklöcher, aber keinen Standort mit ausreichendem Empfang (≥ 50 %) in der Nähe. Ein Repeater wäre dort zu weit von der Box; besser eine Zwischenstation oder Powerline-Repeater."; return; }
        _tip = bp; Redraw();
        _hint.Text = $"📍 Vorschlag: Repeater an der markierten Stelle (dort ≈ {est[(int)Math.Min(cols - 1, bp.X * cols), (int)Math.Min(rows - 1, bp.Y * rows)]:0} % Empfang). Er verbessert die {weak} schwachen Bereiche in der Umgebung. Nach dem Aufstellen neu messen.";
    }

    // ---------- Daten übernehmen ----------
    public void Update(List<NetDevice> net, List<SmartDevice> smart, MapNode? root)
    {
        _net = net; _smart = smart; _root = root;
        _nodes.Clear();
        void Walk(MapNode n) { if (n.Net != null) _nodes[n.Net.Key] = n; else if (n.Smart != null) _nodes[n.Smart.Key] = n; foreach (var c in n.Children) Walk(c); }
        if (root != null) Walk(root);
        RebuildList(); Redraw();
    }

    void StartMode(Mode m, string hint)
    {
        _mode = m; _scalePts.Clear();
        if (m != Mode.Place) { _placeKey = null; _unplaced.SelectedIndex = -1; }
        _hint.Text = hint.Length > 0 ? hint : "Geräte per Maus verschieben. Gerät in der Liste wählen und auf den Plan klicken, um es zu platzieren.";
        _stage.Cursor = m == Mode.Move ? Cursors.Arrow : Cursors.Cross;
        if (m == Mode.Move) _hint.Text = "Geräte per Maus verschieben. Gerät in der Liste wählen und auf den Plan klicken, um es zu platzieren.";
        Redraw();
    }

    // ---------- Pläne ----------
    void LoadFloors()
    {
        _floors.Items.Clear();
        foreach (var f in PlanStore.F.Floors) _floors.Items.Add(f.Name);
        if (PlanStore.F.Floors.Count > 0) _floors.SelectedIndex = Math.Clamp(PlanStore.F.Active, 0, PlanStore.F.Floors.Count - 1);
        LoadFloor();
    }

    void LoadFloor()
    {
        _bmp = null; _img.Source = null; _tip = null; _zoom = 1; _tx = _ty = 0; ApplyView();
        var f = Floor;
        if (f != null)
        {
            try
            {
                var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.UriSource = new Uri(PlanStore.FullPath(f)); b.EndInit(); b.Freeze();
                _bmp = b; _img.Source = b;
            }
            catch { }
        }
        _hint.Text = f == null ? "Noch kein Plan. „＋ Plan laden“ wählt ein Bild Ihres Grundrisses." : "Geräte per Maus verschieben. Gerät in der Liste wählen und auf den Plan klicken, um es zu platzieren.";
        Layout(_area.ActualWidth, _area.ActualHeight); RebuildList();
    }

    void AddFloor()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Bilder (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp", Title = "Grundriss auswählen" };
        if (dlg.ShowDialog(OwnerWindow) != true) return;
        var name = Prompt.Ask(OwnerWindow!, "Name des Plans", "Name (z. B. Erdgeschoss):", System.IO.Path.GetFileNameWithoutExtension(dlg.FileName));
        if (name == null) return;
        var file = Guid.NewGuid().ToString("N") + System.IO.Path.GetExtension(dlg.FileName);
        File.Copy(dlg.FileName, System.IO.Path.Combine(PlanStore.ImageDir, file), true);
        PlanStore.F.Floors.Add(new PlanFloor { Name = name.Length > 0 ? name : "Etage " + (PlanStore.F.Floors.Count + 1), ImageFile = file });
        PlanStore.F.Active = PlanStore.F.Floors.Count - 1; PlanStore.Save(); LoadFloors();
    }

    void RenameFloor()
    {
        var f = Floor; if (f == null) return;
        var n = Prompt.Ask(OwnerWindow!, "Plan umbenennen", "Neuer Name:", f.Name);
        if (string.IsNullOrWhiteSpace(n)) return;
        f.Name = n; PlanStore.Save(); LoadFloors();
    }

    void RemoveFloor()
    {
        var f = Floor; if (f == null) return;
        if (MessageBox.Show(OwnerWindow, $"Plan „{f.Name}“ mit allen Positionen und Messpunkten entfernen?", "Plan entfernen", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        PlanStore.Snapshot("vor-Loeschen");      // Daten und Bild bleiben in „plan-sicherung“ erhalten; über „Zurückholen“ wiederherstellbar
        PlanStore.F.Floors.Remove(f); PlanStore.F.Active = 0; PlanStore.Save(true); LoadFloors();
    }

    void CloudMenu(FrameworkElement anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Mi(string h, Action a) { var m = new MenuItem { Header = h }; m.Click += (_, _) => a(); cm.Items.Add(m); }
        var s = AppSettingsStore.Current; var w = OwnerWindow!;
        Mi("Jetzt auf GitHub sichern …", async () => { if (MessageBox.Show(w, "Raumplan jetzt verschlüsselt auf GitHub sichern?", "Raumplan auf GitHub", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) await PlanCloud.BackupNowAsync(w); });
        Mi("Von GitHub zurückholen …", async () => { if (await PlanCloud.RestoreAsync(w)) LoadFloors(); });
        cm.Items.Add(new Separator());
        Mi("Einrichten / ändern …", async () => await PlanCloud.SetupAsync(w));
        Mi(s.PlanCloudMode == "never" ? "Nachfrage wieder einschalten" : "Nicht mehr nachfragen", () => PlanCloud.ToggleAsk(w));
        if (PlanCloud.Configured) Mi("Zugangsdaten entfernen", () => { if (MessageBox.Show(w, "Token und Kennwort aus dem Windows-Tresor entfernen? Bereits hochgeladene Sicherungen bleiben auf GitHub.", "Raumplan auf GitHub", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) PlanCloud.RemoveCredentials(); });
        cm.IsOpen = true;
    }

    DispatcherTimer? _askTimer;
    void PlanChangedForCloud()
    {
        if (OwnerWindow == null || AppEnv.Demo) return;
        _askTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        _askTimer.Tick -= AskTick; _askTimer.Tick += AskTick; _askTimer.Stop(); _askTimer.Start();     // erst fragen, wenn eine Weile nichts mehr geändert wurde
    }
    async void AskTick(object? s, EventArgs e) { _askTimer?.Stop(); if (OwnerWindow != null) await PlanCloud.AskIfChangedAsync(OwnerWindow); }

    void RestorePlan()
    {
        var list = PlanStore.Backups();
        if (list.Count == 0) { MessageBox.Show(OwnerWindow, "Es gibt noch keine gesicherten Stände. Sicherungen entstehen automatisch beim Speichern und vor dem Löschen.", "Raumplan zurückholen", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        var cm = new ContextMenu();
        foreach (var (name, when, n) in list.Take(12))
        {
            var nm = name; var mi = new MenuItem { Header = $"{when:dd.MM.yyyy HH:mm} · {n} Plan/Pläne" + (name.Contains("vor-") ? " (vor " + (name.Contains("Loeschen") || name.Contains("loeschen") ? "Löschen" : "Wiederherstellung") + ")" : "") };
            mi.Click += (_, _) =>
            {
                if (MessageBox.Show(OwnerWindow, $"Raumplan auf den Stand vom {when:dd.MM.yyyy HH:mm} zurücksetzen?\n\nDer jetzige Stand wird vorher selbst gesichert.", "Raumplan zurückholen", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                if (PlanStore.Restore(nm)) LoadFloors(); else MessageBox.Show(OwnerWindow, "Diese Sicherung konnte nicht gelesen werden.");
            };
            cm.Items.Add(mi);
        }
        cm.IsOpen = true;
    }

    void ClearPts()
    {
        var f = Floor; if (f == null || f.Pts.Count == 0) return;
        if (MessageBox.Show(OwnerWindow, "Alle Messpunkte dieses Plans löschen?", "Messpunkte", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        PlanStore.Snapshot("vor-Messpunkte-loeschen"); f.Pts.Clear(); PlanStore.Save(); Redraw();
    }

    // ---------- Layout ----------
    void Layout(double aw, double ah)
    {
        if (_bmp == null || aw < 50 || ah < 50) { _stage.Width = 0; _stage.Height = 0; Redraw(); return; }
        double s = Math.Min(aw / _bmp.PixelWidth, ah / _bmp.PixelHeight);
        _w = Math.Max(10, _bmp.PixelWidth * s); _h = Math.Max(10, _bmp.PixelHeight * s);
        _stage.Width = _w; _stage.Height = _h;
        Redraw();
    }

    string KeyName(string key) => _net.FirstOrDefault(d => d.Key == key)?.DisplayName ?? _smart.FirstOrDefault(s => s.Key == key)?.DisplayName ?? key;

    MapNode NodeFor(string key)
    {
        if (_nodes.TryGetValue(key, out var n)) return n;
        var d = _net.FirstOrDefault(x => x.Key == key); var s = _smart.FirstOrDefault(x => x.Key == key);
        return new MapNode { Name = d?.DisplayName ?? s?.DisplayName ?? key, Net = d, Smart = s, Kind = s != null ? (s.Radio == "DECT" ? NodeKind.Dect : NodeKind.Zigbee) : NodeKind.Client, Model = d?.Model ?? "" };
    }

    /// <summary>Listenname; bei eingerichteten Kameras (Tapo C200/C230 …) zur Unterscheidung mit der eigenen Bezeichnung, z. B. „C200 (Springer)“.</summary>
    string ListLabel(string k) => WithCam(k, KeyName(k));

    string WithCam(string k, string name)
    {
        var d = _net.FirstOrDefault(x => x.Key == k);
        if (d == null) return name;
        string mac = new string((d.Mac ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        var cam = AppSettingsStore.Current.Cameras.FirstOrDefault(c => (d.Ip.Length > 0 && c.Ip == d.Ip) || (c.Mac.Length > 0 && c.Mac == mac));
        return cam != null && cam.Name.Length > 0 && !name.Contains(cam.Name, StringComparison.OrdinalIgnoreCase) ? $"{name} ({cam.Name})" : name;
    }

    static readonly string[] Types = { "Kameras", "Heizkörperregler", "Steckdosen und Schalter", "Sensoren und weitere Smart-Home-Geräte", "Netzwerk-Technik (Repeater, Powerline)", "Handys und Computer" };

    /// <summary>Gerätetyp für die Anzeige-Auswahl; die FRITZ!Box selbst ist immer sichtbar (leer).</summary>
    string TypeOf(string key)
    {
        var d = _net.FirstOrDefault(x => x.Key == key); var s = _smart.FirstOrDefault(x => x.Key == key);
        if (s != null) return s.HasThermostat ? Types[1] : s.HasSwitch ? Types[2] : Types[3];
        if (d == null) return Types[5];
        string mac = new string((d.Mac ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (AppSettingsStore.Current.Cameras.Any(c => (d.Ip.Length > 0 && c.Ip == d.Ip) || (c.Mac.Length > 0 && c.Mac == mac)) || Onvif.LooksLikeCamera(d) || System.Text.RegularExpressions.Regex.IsMatch(d.DisplayName, @"^C\d{3}[A-Z]?$")) return Types[0];
        var kind = NodeFor(key).Kind;
        if (kind == NodeKind.Box) return "";
        if (kind is NodeKind.Repeater or NodeKind.Powerline) return Types[4];
        return Types[5];
    }

    bool Hidden(string key) { var t = TypeOf(key); return t.Length > 0 && AppSettingsStore.Current.PlanHide.Contains(t); }

    void TypeMenu(Button anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var t in Types)
        {
            var tt = t; var mi = new MenuItem { Header = tt, IsCheckable = true, IsChecked = !AppSettingsStore.Current.PlanHide.Contains(tt), StaysOpenOnClick = true };
            mi.Click += (_, _) => { var h = AppSettingsStore.Current.PlanHide; if (mi.IsChecked) h.Remove(tt); else if (!h.Contains(tt)) h.Add(tt); AppSettingsStore.Save(); RebuildList(); Redraw(); };
            cm.Items.Add(mi);
        }
        cm.IsOpen = true;
    }

    void RebuildList()
    {
        _unplaced.Items.Clear();
        var f = Floor;
        var keys = _net.Where(d => d.IsOnline && d.Key.Length > 0).Select(d => d.Key).Concat(_smart.Select(s => s.Key)).Distinct();
        foreach (var k in keys.Where(k => (f == null || !f.Pos.ContainsKey(k)) && !Hidden(k)).OrderBy(KeyName, StringComparer.OrdinalIgnoreCase))
            _unplaced.Items.Add(new ListBoxItem { Content = ListLabel(k), Tag = k, Padding = new Thickness(6, 3, 6, 3) });
    }

    // ---------- Zeichnen ----------
    Point Px(PlanPos p) => new(p.X * _w, p.Y * _h);

    public void Redraw()
    {
        var f = Floor;
        _lines.Children.Clear(); _top.Children.Clear(); _marks.Clear(); _markers.Children.Clear(); _heat.Source = null; _keep.Clear(); _strokes.Clear();
        if (f == null || _bmp == null || _w < 20) return;

        DrawHeat(f);
        DrawLinesAndCircles(f);
        foreach (var (key, pos) in f.Pos.ToList())
        {
            if (!_net.Any(d => d.Key == key) && !_smart.Any(s => s.Key == key)) continue;   // Gerät nicht mehr bekannt
            if (Hidden(key)) continue;
            var node = NodeFor(key);
            var online = node.Net?.IsOnline ?? node.Smart?.IsPresent ?? true;
            var g = new Grid { Opacity = online ? 1 : 0.5, Cursor = Cursors.Hand, ToolTip = WithCam(key, node.Name) + (online ? "" : " (offline)") };
            g.Children.Add(new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = node.Kind == NodeKind.Box ? B("#2563EB") : Brushes.White, BorderBrush = node.IsNew ? B("#F97316") : B("#CBD5E1"), BorderThickness = new Thickness(node.IsNew ? 2 : 1),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.25 } });
            var ic = IconSet.Badge(node, 26); ic.HorizontalAlignment = HorizontalAlignment.Center; ic.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(ic);
            if (_cNames.IsChecked == true)
                g.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255)), CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(0, 40, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock { Text = WithCam(key, node.Name), FontSize = 10.5, MaxWidth = 130, TextTrimming = TextTrimming.CharacterEllipsis } });
            g.Width = 130; g.Height = 56; g.HorizontalAlignment = HorizontalAlignment.Left; g.VerticalAlignment = VerticalAlignment.Top;
            if (g.Children[0] is FrameworkElement circle) { circle.HorizontalAlignment = HorizontalAlignment.Center; circle.VerticalAlignment = VerticalAlignment.Top; }
            ic.VerticalAlignment = VerticalAlignment.Top; ic.Margin = new Thickness(0, 4, 0, 0);
            Place(g, pos); Keep(g, 0.5, 0.375);
            Wire(g, key);
            _markers.Children.Add(g); _marks[key] = g;
        }
        // Messpunkte und Maßstabspunkte
        foreach (var p in f.Pts)
        {
            var pt = p;
            var dot = new Ellipse { Width = 11, Height = 11, Fill = Brushes.White, Stroke = B("#111827"), StrokeThickness = 1.4, Cursor = Cursors.Hand };
            dot.ToolTip = $"{p.Sig} % {p.Info}" + (p.T > DateTime.MinValue ? $"\n{p.T:dd.MM.yyyy HH:mm}" : "") + (p.Note.Length > 0 ? "\n" + p.Note : "") + "\n(ziehen = verschieben, Rechtsklick = Optionen)";
            Canvas.SetLeft(dot, p.X * _w - 5.5); Canvas.SetTop(dot, p.Y * _h - 5.5); _top.Children.Add(dot); Keep(dot, 0.5, 0.5);
            bool down = false, moved = false;
            dot.MouseLeftButtonDown += (_, e) => { if (_mode != Mode.Move) return; down = true; moved = false; dot.CaptureMouse(); e.Handled = true; };
            dot.MouseMove += (_, e) =>
            {
                if (!down) return; moved = true; var q = e.GetPosition(_stage);
                pt.X = Math.Clamp(q.X / _w, 0, 1); pt.Y = Math.Clamp(q.Y / _h, 0, 1);
                Canvas.SetLeft(dot, pt.X * _w - 5.5); Canvas.SetTop(dot, pt.Y * _h - 5.5);
            };
            dot.MouseLeftButtonUp += (_, e) => { if (!down) return; down = false; dot.ReleaseMouseCapture(); e.Handled = true; if (moved) { PlanStore.Save(); Redraw(); } };
            var cm = new ContextMenu();
            var note = new MenuItem { Header = "Notiz bearbeiten …" };
            note.Click += (_, _) => { var n = Prompt.Ask(OwnerWindow!, "Messpunkt", "Notiz (z. B. „Sofa, 5 GHz“):", pt.Note); if (n != null) { pt.Note = n; PlanStore.Save(); Redraw(); } };
            var del = new MenuItem { Header = "Messpunkt löschen" };
            del.Click += (_, _) => { f.Pts.Remove(pt); PlanStore.Save(); Redraw(); };
            cm.Items.Add(note); cm.Items.Add(del); dot.ContextMenu = cm;
        }
        if (_tip is Point tp)
        {
            var star = new TextBlock { Text = "📍", FontSize = 26, ToolTip = "Vorschlag für den Standort eines Repeaters", IsHitTestVisible = false };
            Canvas.SetLeft(star, tp.X * _w - 14); Canvas.SetTop(star, tp.Y * _h - 28); _top.Children.Add(star); Keep(star, 0.5, 1);
            var lbl = new TextBlock { Text = "Repeater-Tipp", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("#7C3AED"), Background = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), IsHitTestVisible = false };
            Canvas.SetLeft(lbl, tp.X * _w - 28); Canvas.SetTop(lbl, tp.Y * _h + 2); _top.Children.Add(lbl); Keep(lbl, 0.5, 0);
        }
        foreach (var sp in _scalePts)
        {
            var dot = new Ellipse { Width = 10, Height = 10, Fill = B("#DC2626") };
            Canvas.SetLeft(dot, sp.X * _w - 5); Canvas.SetTop(dot, sp.Y * _h - 5); _top.Children.Add(dot); Keep(dot, 0.5, 0.5);
        }
        if (f.MetersWide is double mw && _cNames.IsChecked == true)
        {
            var sb = new TextBlock { Text = $"Maßstab: Planbreite ≈ {mw:0.#} m", FontSize = 10.5, Foreground = Brushes.Gray, Background = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)) };
            Canvas.SetLeft(sb, 6); Canvas.SetTop(sb, _h - 20); _top.Children.Add(sb); Keep(sb, 0, 1);
        }
    }

    static void Place(FrameworkElement g, PlanPos p, double w = 0, double h = 0) { }

    void Place(Grid g, PlanPos pos)
    {
        Canvas.SetLeft(g, pos.X * _w - 65); Canvas.SetTop(g, pos.Y * _h - 21);
    }

    bool _dragMoved;
    void Wire(Grid g, string key)
    {
        Point start = default; bool down = false;
        g.MouseLeftButtonDown += (_, e) =>
        {
            if (_mode != Mode.Move) return;
            down = true; _dragMoved = false; start = e.GetPosition(_stage); g.CaptureMouse(); e.Handled = true;
        };
        g.MouseMove += (_, e) =>
        {
            if (!down || Floor == null) return;
            var p = e.GetPosition(_stage);
            if (!_dragMoved && (Math.Abs(p.X - start.X) > 3 || Math.Abs(p.Y - start.Y) > 3)) _dragMoved = true;
            if (!_dragMoved) return;
            var pos = Floor.Pos[key]; pos.X = Math.Clamp(p.X / _w, 0.01, 0.99); pos.Y = Math.Clamp(p.Y / _h, 0.01, 0.99);
            Place(g, pos); _lines.Children.Clear(); DrawLinesAndCircles(Floor);
        };
        g.MouseLeftButtonUp += (_, e) =>
        {
            if (!down) return; down = false; g.ReleaseMouseCapture(); e.Handled = true;
            if (_dragMoved) PlanStore.Save(); else ShowKey?.Invoke(key);
        };
        var menu = new ContextMenu();
        var rm = new MenuItem { Header = "Vom Plan entfernen" };
        rm.Click += (_, _) => { Floor?.Pos.Remove(key); PlanStore.Save(); RebuildList(); Redraw(); };
        menu.Items.Add(rm);
        g.ContextMenu = menu;
    }

    void DrawLinesAndCircles(PlanFloor f)
    {
        if (_cCircles.IsChecked == true)
            foreach (var (key, pos) in f.Pos)
            {
                var d = _net.FirstOrDefault(x => x.Key == key);
                if (d?.Signal is not int sig || !d.IsOnline || Hidden(key)) continue;
                var c = Px(pos); double r = 30;
                var col = sig >= 70 ? "#16A34A" : sig >= 40 ? "#EAB308" : "#DC2626";
                var el = new Ellipse
                {
                    Width = r * 2, Height = r * 2, Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(col)) { Opacity = 0.22 },
                    Stroke = B(col), StrokeThickness = 1.6, ToolTip = $"{d.DisplayName}: WLAN {sig} % ({d.SignalQuality}) {d.Band}"
                };
                KeepStroke(el); Canvas.SetLeft(el, c.X - r); Canvas.SetTop(el, c.Y - 4 - r + 17); _lines.Children.Add(el);
                var tb = new TextBlock { Text = sig + " %", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B(col) };
                Keep(tb, 0, 0.5); Canvas.SetLeft(tb, c.X + 14); Canvas.SetTop(tb, c.Y - 28); _lines.Children.Add(tb);
            }

        if (_cLines.IsChecked != true || _root == null) return;
        void Walk(MapNode parent)
        {
            string? pk = parent.Net?.Key ?? parent.Smart?.Key;
            foreach (var ch in parent.Children)
            {
                string? ck = ch.Net?.Key ?? ch.Smart?.Key;
                if (pk != null && ck != null && !Hidden(pk) && !Hidden(ck) && f.Pos.TryGetValue(pk, out var a) && f.Pos.TryGetValue(ck, out var b))
                {
                    var (brush, dash, w) = ConnTypes.Style(string.IsNullOrEmpty(ch.Conn) ? "Sonstige" : ch.Conn);
                    var pa = Px(a); var pb = Px(b);
                    var ln = new Line { X1 = pa.X, Y1 = pa.Y + 0, X2 = pb.X, Y2 = pb.Y + 0, Stroke = brush, StrokeThickness = w, StrokeDashArray = dash == null ? null : new DoubleCollection(dash), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                    KeepStroke(ln); _lines.Children.Add(ln);
                    if (f.MetersWide is double mw)
                    {
                        double m = Math.Sqrt(Math.Pow((a.X - b.X) * mw, 2) + Math.Pow((a.Y - b.Y) * mw * _h / _w, 2));
                        var tb = new TextBlock { Text = $"{m:0.#} m", FontSize = 10, Foreground = brush, Background = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)) };
                        Keep(tb, 0.5, 0.5); Canvas.SetLeft(tb, (pa.X + pb.X) / 2 - 12); Canvas.SetTop(tb, (pa.Y + pb.Y) / 2 - 8); _lines.Children.Add(tb);
                    }
                }
                Walk(ch);
            }
        }
        Walk(_root);
    }

    void DrawHeat(PlanFloor f)
    {
        if (_cHeat.IsChecked != true || f.Pts.Count == 0) return;
        int cols = 90, rows = Math.Max(10, (int)Math.Round(cols * _h / _w));
        var wb = new WriteableBitmap(cols, rows, 96, 96, PixelFormats.Bgra32, null);
        var buf = new byte[cols * rows * 4];
        double aspect = _h / _w;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                double px = (x + 0.5) / cols, py = (y + 0.5) / rows, num = 0, den = 0, near = 9;
                foreach (var p in f.Pts)
                {
                    double dx = px - p.X, dy = (py - p.Y) * aspect, d2 = dx * dx + dy * dy + 1e-5;
                    double wgt = 1 / (d2 * d2); num += wgt * p.Sig; den += wgt; near = Math.Min(near, Math.Sqrt(d2));
                }
                double sig = num / den;
                double t = Math.Clamp((sig - 20) / 60, 0, 1);                 // 20 % rot … 80 % grün
                var c = FromHsv(t * 120, 0.85, 0.95);
                double alpha = 150 * Math.Exp(-near / 0.22);                  // weit von Messpunkten entfernt ausblenden
                int i = (y * cols + x) * 4;
                buf[i] = c.B; buf[i + 1] = c.G; buf[i + 2] = c.R; buf[i + 3] = (byte)Math.Clamp(alpha, 0, 255);
            }
        wb.WritePixels(new Int32Rect(0, 0, cols, rows), buf, cols * 4, 0);
        RenderOptions.SetBitmapScalingMode(_heat, BitmapScalingMode.Linear);
        _heat.Source = wb;
    }

    static Color FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = h switch { < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), _ => (0.0, c, x) };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    // ---------- Klicks auf den Plan ----------
    void Stage_Click(object sender, MouseButtonEventArgs e)
    {
        var f = Floor; if (f == null || _w < 20) return;
        var p = e.GetPosition(_stage); double fx = Math.Clamp(p.X / _w, 0, 1), fy = Math.Clamp(p.Y / _h, 0, 1);
        switch (_mode)
        {
            case Mode.Move:
                if (_zoom > 1.001) { _panning = true; _panStart = e.GetPosition(_area); _panTx = _tx; _panTy = _ty; _area.CaptureMouse(); }
                break;
            case Mode.Place when _placeKey != null:
                f.Pos[_placeKey] = new PlanPos { X = fx, Y = fy }; PlanStore.Save();
                StartMode(Mode.Move, ""); RebuildList(); break;
            case Mode.Scale:
                _scalePts.Add(new Point(fx, fy)); Redraw();
                if (_scalePts.Count == 2)
                {
                    double len = Math.Sqrt(Math.Pow(_scalePts[0].X - _scalePts[1].X, 2) + Math.Pow((_scalePts[0].Y - _scalePts[1].Y) * _h / _w, 2));   // in Planbreiten
                    var txt = Prompt.Ask(OwnerWindow!, "Maßstab", "Wie lang ist diese Strecke in Metern?", "5");
                    if (txt != null && double.TryParse(txt.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m) && m > 0 && len > 0.001)
                    { f.MetersWide = m / len; PlanStore.Save(); }
                    StartMode(Mode.Move, "");
                }
                break;
            case Mode.Measure:
                var r = WifiProbe.Read();
                if (r == null) { MessageBox.Show(OwnerWindow, "Dieser PC ist nicht per WLAN verbunden – die Signalstärke kann nicht gemessen werden.", "Messen", MessageBoxButton.OK, MessageBoxImage.Information); break; }
                f.Pts.Add(new PlanPt { X = fx, Y = fy, Sig = r.Value.sig, Info = r.Value.info, T = DateTime.Now }); _tip = null; PlanStore.Save(); Redraw();
                _hint.Text = $"Gemessen: {r.Value.sig} % ({r.Value.info}). Weitere Stelle anklicken oder Esc zum Beenden.";
                break;
        }
    }

    // ---------- Export ----------
    void SavePng()
    {
        if (_bmp == null || _w < 20) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"Raumplan_{DateTime.Now:yyyyMMdd_HHmm}.png", Filter = "PNG-Bild (*.png)|*.png" };
        if (dlg.ShowDialog(OwnerWindow) != true) return;
        SaveTo(dlg.FileName);
        MessageBox.Show(OwnerWindow, "Gespeichert:\n" + dlg.FileName, "Export");
    }

    public void SaveTo(string path)
    {
        _stage.Measure(new Size(_w, _h)); _stage.Arrange(new Rect(0, 0, _w, _h));
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(_w * 2), (int)Math.Ceiling(_h * 2), 192, 192, PixelFormats.Pbgra32);
        rtb.Render(_stage);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path); enc.Save(fs);
    }

    // ---------- Demo ----------
    public void LoadDemoFloor(string imagePath)
    {
        PlanStore.F.Floors.Clear();
        var f = new PlanFloor { Name = "Erdgeschoss", ImageFile = imagePath, MetersWide = 14 };
        double[] xy(double a, double b) => new[] { a, b };
        var spots = new Dictionary<string, double[]>
        {
            ["FRITZ!Box 6690 Pro"] = xy(0.14, 0.50), ["FRITZ!Repeater 6000 Büro"] = xy(0.80, 0.22), ["Synology-NAS"] = xy(0.14, 0.78), ["Desktop-Heiko"] = xy(0.30, 0.20),
            ["Wohnzimmer-TV"] = xy(0.34, 0.70), ["Brother-Drucker"] = xy(0.55, 0.20), ["iPhone-Heiko"] = xy(0.45, 0.50), ["ThinkPad-Büro"] = xy(0.86, 0.12),
            ["Büro-PC"] = xy(0.70, 0.12), ["Pixel-Büro"] = xy(0.90, 0.32), ["Sonos-Büro"] = xy(0.74, 0.34), ["Galaxy-S24"] = xy(0.58, 0.78), ["FRITZ!Powerline 1260E Flur"] = xy(0.50, 0.40),
        };
        foreach (var d in _net)
            if (spots.TryGetValue(d.Name, out var s)) f.Pos[d.Key] = new PlanPos { X = s[0], Y = s[1] };
        var rnd = new Random(3);
        foreach (var (x, y) in new[] { (0.12, 0.45), (0.25, 0.45), (0.38, 0.45), (0.52, 0.50), (0.66, 0.40), (0.80, 0.30), (0.88, 0.18), (0.30, 0.78), (0.52, 0.80), (0.74, 0.70), (0.90, 0.62), (0.20, 0.20) })
        {
            double dist = Math.Sqrt(Math.Pow(x - 0.14, 2) + Math.Pow((y - 0.5) * 0.6, 2));
            f.Pts.Add(new PlanPt { X = x, Y = y, Sig = (int)Math.Clamp(98 - dist * 95 + rnd.Next(-6, 6), 8, 99), Info = "Demo" });
        }
        PlanStore.F.Floors.Add(f); PlanStore.F.Active = 0;
        LoadFloors();
    }
}
