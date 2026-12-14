using System.IO;
using System.Windows;
using System.Windows.Controls;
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
    public Action<bool>? AutoChanged; public bool Auto;
    public string Info = "";

    static Brush Muted => (Brush)Application.Current.FindResource("Muted");
    static Border Card(UIElement c) => new() { Style = (Style)Application.Current.FindResource("CardBorder"), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12), Child = c };
    static Button Btn(string t, Action a) { var b = new Button { Content = t, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), Style = (Style)Application.Current.FindResource("Ghost") }; b.Click += (_, _) => a(); return b; }

    public CamView() { Content = _p; VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }

    public void Update()
    {
        _p.Children.Clear();
        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "Kameras", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 4) });
        top.Children.Add(new TextBlock { Text = "Funktioniert mit Kameras, die den offenen Standard ONVIF unterstützen (z. B. TP-Link Tapo, Reolink, Hikvision, Dahua). Die App spricht nur im Heimnetz direkt mit der Kamera – ohne Cloud und ohne TP-Link-Konto. Bei Tapo zuerst in der Tapo-App unter „Erweiterte Einstellungen → Kamerakonto“ einen Benutzer mit Kennwort anlegen.", Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Btn("Kameras im Netz suchen …", () => DiscoverRequested?.Invoke()));
        row.Children.Add(Btn("Per IP-Adresse hinzufügen …", () => AddManualRequested?.Invoke()));
        var chk = new CheckBox { Content = "Standbilder automatisch aktualisieren (alle 10 s, nur auf dieser Seite)", IsChecked = Auto, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        chk.Click += (_, _) => { Auto = chk.IsChecked == true; AutoChanged?.Invoke(Auto); };
        row.Children.Add(chk); top.Children.Add(row);
        if (Info.Length > 0) top.Children.Add(new TextBlock { Text = Info, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        _p.Children.Add(Card(top));

        var cams = Cams();
        foreach (var c in cams)
        {
            var sp = new StackPanel();
            var online = Online(c);
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
            head.Children.Add(new TextBlock { Text = "📷 " + c.DisplayName, FontWeight = FontWeights.SemiBold, FontSize = 15 });
            head.Children.Add(new TextBlock { Text = online == true ? "  ● online" : online == false ? "  ● offline" : "", Foreground = online == true ? new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)) : new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x1C)), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(head);
            sp.Children.Add(new TextBlock { Text = string.Join(" · ", new[] { c.Ip, c.Hardware, c.Room }.Where(x => x.Length > 0)), Foreground = Muted, Margin = new Thickness(0, 0, 0, 8) });
            if (Images.TryGetValue(c.Id, out var img))
                sp.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6), Child = new Image { Source = img, MaxWidth = 640, MaxHeight = 380, Stretch = Stretch.Uniform } });
            if (Status.TryGetValue(c.Id, out var st) && st.Length > 0) sp.Children.Add(new TextBlock { Text = st, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
            sp.Children.Add(PtzPad(c));
            var r = new StackPanel { Orientation = Orientation.Horizontal };
            r.Children.Add(Btn("Standbild laden", () => SnapshotRequested?.Invoke(c)));
            r.Children.Add(Btn("Privacy Mode ausschalten", () => PrivacyRequested?.Invoke(c, false)));
            r.Children.Add(Btn("Privacy Mode einschalten", () => PrivacyRequested?.Invoke(c, true)));
            r.Children.Add(Btn("Bearbeiten …", () => CredsRequested?.Invoke(c)));
            r.Children.Add(Btn("Stream-Adresse kopieren", () => CopyRequested?.Invoke(c)));
            r.Children.Add(Btn("Entfernen …", () => RemoveRequested?.Invoke(c)));
            sp.Children.Add(r); _p.Children.Add(Card(sp));
        }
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
        wrap.Children.Add(new TextBlock { Text = "Schwenken und Neigen\nJeder Klick bewegt die Kamera ein kleines Stück; danach wird das Standbild neu geladen. Die Mitte fährt die Grundstellung an (nicht jede Kamera hat eine).", Foreground = Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, Margin = new Thickness(12, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center });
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
