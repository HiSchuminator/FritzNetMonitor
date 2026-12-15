using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FritzNetMonitor;

/// <summary>Seite „Kameras“: eingerichtete Kameras mit Standbild, Zustand und Aktionen.</summary>
public class CamView : ScrollViewer
{
    readonly StackPanel _p = new() { Margin = new Thickness(0, 4, 4, 12) };
    public Func<List<CamEntry>> Cams = () => new();
    public Func<CamEntry, bool?> Online = _ => null;
    public Func<List<NetDevice>> Suspects = () => new();
    public Dictionary<string, BitmapSource> Images = new();
    public Dictionary<string, string> Status = new();
    public Action? DiscoverRequested, AddManualRequested;
    public Action<CamEntry, double, double>? PtzRequested; public Action<CamEntry>? PtzHomeRequested; public Action<CamEntry, bool>? PrivacyRequested;
    public Action<CamEntry>? SnapshotRequested, CredsRequested, RemoveRequested, CopyRequested;
    public Action<NetDevice>? AddSuspect;
    public Action<int>? IntervalChanged; public int Interval = 30;
    public Action<bool>? GridChanged; public bool GridMode;
    public Action<CamEntry>? BigRequested; public Func<CamEntry, bool> Down = _ => false;
    static readonly (int Sec, string Label)[] Intervals = { (0, "nur auf Klick"), (10, "alle 10 Sekunden"), (30, "alle 30 Sekunden"), (60, "jede Minute"), (300, "alle 5 Minuten") };
    public string Info = "";

    static Brush Muted => (Brush)Application.Current.FindResource("Muted");
    static Border Card(UIElement c) => new() { Style = (Style)Application.Current.FindResource("CardBorder"), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12), Child = c };
    static Button Btn(string t, Action a, string? tip = null) { var b = new Button { Content = t, ToolTip = tip, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), Style = (Style)Application.Current.FindResource("Ghost") }; b.Click += (_, _) => a(); return b; }

    public CamView() { Content = _p; VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }

    public void Update()
    {
        _p.Children.Clear();
        {
            var all = Cams(); int on = all.Count(c => Online(c) == true && !Down(c)), off = all.Count(c => Online(c) == false || Down(c));
            _p.Children.Add(all.Count == 0
                ? Ui.Hero("📷", "Noch keine Kamera eingerichtet", "Kameras im Heimnetz lassen sich unten suchen oder per IP-Adresse hinzufügen.", Ui.Gray)
                : Ui.Hero("📷", on == all.Count ? "Alle Kameras erreichbar" : off > 0 ? $"{off} Kamera(s) nicht erreichbar" : "Kamera-Status wird ermittelt", $"{all.Count} eingerichtet · {on} online"
                    + (all.Count - on - off > 0 ? $" · {all.Count - on - off} unbekannt" : ""), on == all.Count ? Ui.Green : off > 0 ? Ui.Red : Ui.Gray, Interval > 0 ? "Standbild " + Intervals.OrderBy(i => Math.Abs(i.Sec - Interval)).First().Label : ""));
        }
        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "Kameras", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 4) });
        top.Children.Add(new TextBlock { Text = "Funktioniert mit Kameras, die den offenen Standard ONVIF unterstützen (z. B. TP-Link Tapo, Reolink, Hikvision, Dahua). Die App spricht nur im Heimnetz direkt mit der Kamera – ohne Cloud und ohne TP-Link-Konto. Bei Tapo zuerst in der Tapo-App unter „Erweiterte Einstellungen → Kamerakonto“ einen Benutzer mit Kennwort anlegen.", Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Btn("Kameras im Netz suchen …", () => DiscoverRequested?.Invoke(), "Sucht im Heimnetz nach Kameras, die den offenen Standard ONVIF sprechen. Es werden nur Anfragen im eigenen Netz gesendet."));
        row.Children.Add(Btn("Per IP-Adresse hinzufügen …", () => AddManualRequested?.Invoke(), "Fügt eine Kamera von Hand hinzu, wenn die Suche sie nicht findet. Sie brauchen IP-Adresse und das Kamerakonto aus der Kamera-App."));
        var lbl = new TextBlock { Text = "Standbilder:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 6, 0), Foreground = Muted };
        var cb = new ComboBox { Width = 150, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Wie oft die Standbilder neu geladen werden, solange diese Seite offen ist. Bei vielen Kameras einen größeren Abstand wählen: jedes Bild startet ffmpeg und belastet den PC und die Kameras." };
        foreach (var it in Intervals) cb.Items.Add(it.Label);
        cb.SelectedIndex = Array.IndexOf(Intervals, Intervals.OrderBy(i => Math.Abs(i.Sec - Interval)).First());
        cb.SelectionChanged += (_, _) => { if (cb.SelectedIndex >= 0) { Interval = Intervals[cb.SelectedIndex].Sec; IntervalChanged?.Invoke(Interval); } };
        var vl = new TextBlock { Text = "Ansicht:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 6, 0), Foreground = Muted };
        var vb = new ComboBox { Width = 110, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Kacheln: jede Kamera mit Bedienelementen. Raster: nur die Bilder nebeneinander; ein Klick öffnet die Großansicht." };
        vb.Items.Add("Kacheln"); vb.Items.Add("Raster"); vb.SelectedIndex = GridMode ? 1 : 0;
        vb.SelectionChanged += (_, _) => { bool g = vb.SelectedIndex == 1; if (g != GridMode) { GridMode = g; GridChanged?.Invoke(g); } };
        row.Children.Add(lbl); row.Children.Add(cb); row.Children.Add(vl); row.Children.Add(vb);
        top.Children.Add(row);
        if (Info.Length > 0) top.Children.Add(new TextBlock { Text = Info, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        _p.Children.Add(Card(top));

        var cams = Cams();
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        if (GridMode)
        {
            foreach (var c in cams)
            {
                var cc = c; bool down = Down(c) || Online(c) == false;
                var cell = new StackPanel();
                Border imgB = Images.TryGetValue(c.Id, out var gi)
                    ? new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = new Image { Source = gi, Stretch = Stretch.Uniform, Width = 330 } }
                    : new Border { CornerRadius = new CornerRadius(10), Background = Ui.Tint(Ui.Gray, 0.15), Width = 330, Height = 186, Child = new TextBlock { Text = down ? "nicht erreichbar" : "Noch kein Standbild", Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                imgB.Cursor = Cursors.Hand; imgB.ToolTip = "Klick öffnet die Großansicht"; imgB.MouseLeftButtonUp += (_, _) => BigRequested?.Invoke(cc);
                cell.Children.Add(imgB);
                var cap = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 0) };
                cap.Children.Add(new TextBlock { Text = "●  ", Foreground = down ? Ui.Red : Online(c) == true ? Ui.Green : Ui.Gray, VerticalAlignment = VerticalAlignment.Center });
                cap.Children.Add(new TextBlock { Text = c.DisplayName, FontWeight = FontWeights.SemiBold }); cap.Children.Add(new TextBlock { Text = c.Room.Length > 0 ? "  ·  " + c.Room : "", Foreground = Muted });
                cell.Children.Add(cap);
                var gc = Ui.Card(cell, down ? Ui.Red : Online(c) == true ? Ui.Green : Ui.Gray, 10, new Thickness(6)); wrap.Children.Add(gc);
            }
        }
        else
        foreach (var c in cams)
        {
            var sp = new StackPanel();
            var online = Down(c) ? false : Online(c);
            var edge = online == true ? Ui.Green : online == false ? Ui.Red : Ui.Gray;
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            var pill = Ui.Pill(online == true ? "online" : online == false ? "offline" : "unbekannt", edge);
            pill.ToolTip = online == true ? "Die Kamera antwortet im Netzwerk." : online == false ? "Die FRITZ!Box sieht die Kamera nicht im Netz: Strom, WLAN oder Kabel prüfen." : "Zustand noch nicht ermittelt.";
            DockPanel.SetDock(pill, Dock.Right); head.Children.Add(pill);
            head.Children.Add(new TextBlock { Text = "📷  " + c.DisplayName, FontWeight = FontWeights.SemiBold, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(head);
            var sub = Ui.T(string.Join(" · ", new[] { c.Room, c.Hardware, c.Ip }.Where(x => x.Length > 0)), 12, false, "Muted", false); sub.Margin = new Thickness(0, 0, 0, 8); sp.Children.Add(sub);
            if (Images.TryGetValue(c.Id, out var img))
                sp.Children.Add(new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 8), ToolTip = "Letztes Standbild. Klick öffnet die Großansicht; „Standbild“ unten lädt neu.", Child = new Image { Source = img, Stretch = Stretch.Uniform } });
            else sp.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = Ui.Tint(Ui.Gray, 0.15), Height = 150, Margin = new Thickness(0, 0, 0, 8), Child = new TextBlock { Text = "Noch kein Standbild", Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
            if (sp.Children[sp.Children.Count - 1] is Border ib) { ib.Cursor = Cursors.Hand; var cc = c; ib.MouseLeftButtonUp += (_, _) => BigRequested?.Invoke(cc); }
            if (Status.TryGetValue(c.Id, out var st) && st.Length > 0) sp.Children.Add(new TextBlock { Text = st, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
            sp.Children.Add(PtzPad(c));
            var r = new WrapPanel();
            r.Children.Add(Btn("📸 Standbild", () => SnapshotRequested?.Invoke(c), "Lädt jetzt ein aktuelles Foto von der Kamera."));
            r.Children.Add(Btn("🔓 Privacy aus", () => PrivacyRequested?.Invoke(c, false), "Schaltet den Privacy Mode der Kamera aus: Die Linse dreht sich wieder in Aufnahmestellung. Nur Tapo-Kameras, Kamerakonto nötig."));
            r.Children.Add(Btn("🔒 Privacy an", () => PrivacyRequested?.Invoke(c, true), "Schaltet den Privacy Mode ein: Die Linse wird abgedeckt, es gibt keine Bilder und Aufnahmen. Nur Tapo-Kameras, Kamerakonto nötig."));
            var more = Btn("⋯", () => { }, "Bearbeiten, Stream-Adresse kopieren, Entfernen");
            var cm = new ContextMenu(); more.ContextMenu = cm; more.Click += (_, _) => { cm.PlacementTarget = more; cm.IsOpen = true; };
            void Mi(string h, Action a, string tip) { var m = new MenuItem { Header = h, ToolTip = tip }; m.Click += (_, _) => a(); cm.Items.Add(m); }
            Mi("Bearbeiten …", () => CredsRequested?.Invoke(c), "Name, Raum und Kamerakonto ändern.");
            Mi("Stream-Adresse kopieren", () => CopyRequested?.Invoke(c), "Kopiert die RTSP-Adresse für Programme wie VLC.");
            Mi("Entfernen …", () => RemoveRequested?.Invoke(c), "Entfernt die Kamera aus der App (nicht aus dem Netz).");
            r.Children.Add(more);
            sp.Children.Add(r);
            var card = Ui.Card(sp, edge, 14, new Thickness(6)); card.Width = 440; wrap.Children.Add(card);
        }
        _p.Children.Add(wrap);
        if (cams.Count == 0) _p.Children.Add(Card(new TextBlock { Text = "Noch keine Kamera eingerichtet. Mit „Kameras im Netz suchen …“ werden ONVIF-Kameras im Heimnetz gefunden.", Foreground = Muted, TextWrapping = TextWrapping.Wrap }));

        var sus = Suspects().Where(d => !cams.Any(c => c.Ip == d.Ip)).ToList();
        if (sus.Count > 0)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = "Mögliche Kameras in der Geräteliste", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(new TextBlock { Text = "Nach Name oder Hersteller sehen diese Geräte wie Kameras aus.", Foreground = Muted, Margin = new Thickness(0, 0, 0, 6) });
            foreach (var d in sus)
            {
                var rr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
                rr.Children.Add(new TextBlock { Text = $"{d.DisplayName}  ({d.Ip})  ", VerticalAlignment = VerticalAlignment.Center, Width = 300 });
                rr.Children.Add(Btn("Hinzufügen", () => AddSuspect?.Invoke(d))); sp.Children.Add(rr);
            }
            _p.Children.Add(Card(sp));
        }
    }

    /// <summary>Steuerkreuz zum Schwenken und Neigen; jeder Klick bewegt die Kamera kurz in die Richtung (nur Kameras mit ONVIF-PTZ, z. B. Tapo C200/C210).</summary>
    UIElement PtzPad(CamEntry c)
    {
        var g = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 10) };
        for (int i = 0; i < 3; i++) { g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) }); }
        void B(string glyph, int row, int col, double pan, double tilt, string tip)
        {
            var b = new Button { Style = (Style)Application.Current.FindResource("Ghost"), Margin = new Thickness(2), Padding = new Thickness(0), ToolTip = tip,
                Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14 } };
            b.Click += (_, _) => { if (pan == 0 && tilt == 0) PtzHomeRequested?.Invoke(c); else PtzRequested?.Invoke(c, pan, tilt); };
            Grid.SetRow(b, row); Grid.SetColumn(b, col); g.Children.Add(b);
        }
        B("\uE70E", 0, 1, 0, 0.5, "Nach oben neigen"); B("\uE76B", 1, 0, -0.5, 0, "Nach links schwenken"); B("\uE80F", 1, 1, 0, 0, "Grundstellung (Home)");
        B("\uE76C", 1, 2, 0.5, 0, "Nach rechts schwenken"); B("\uE70D", 2, 1, 0, -0.5, "Nach unten neigen");
        var wrap = new StackPanel { Orientation = Orientation.Horizontal };
        wrap.Children.Add(g);
        wrap.Children.Add(new TextBlock { Text = "Schwenken und Neigen", Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), ToolTip = "Jeder Klick bewegt die Kamera ein kleines Stück; danach wird das Standbild neu geladen. Die Mitte fährt die Grundstellung an (nicht jede Kamera hat eine). Nur Kameras mit ONVIF-PTZ, z. B. Tapo C200/C210." });
        return wrap;
    }

    /// <summary>Gezeichnetes Beispielbild für den Demo-Modus.</summary>
    public static BitmapSource DemoImage(string text, Color c)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(c, Color.FromRgb(20, 24, 33), 90), null, new Rect(0, 0, 640, 360));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), null, new Rect(420, 150, 150, 180));
            dc.DrawText(new FormattedText(text, System.Globalization.CultureInfo.GetCultureInfo("de-DE"), FlowDirection.LeftToRight, new Typeface("Segoe UI"), 26, Brushes.White, 1.0), new Point(24, 20));
            dc.DrawText(new FormattedText("Demo-Standbild", System.Globalization.CultureInfo.GetCultureInfo("de-DE"), FlowDirection.LeftToRight, new Typeface("Segoe UI"), 16, Brushes.LightGray, 1.0), new Point(24, 58));
        }
        var rtb = new RenderTargetBitmap(640, 360, 96, 96, PixelFormats.Pbgra32); rtb.Render(dv); rtb.Freeze(); return rtb;
    }
}
