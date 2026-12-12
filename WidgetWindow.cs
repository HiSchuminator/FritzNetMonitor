using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FritzNetMonitor;

/// <summary>Kleines schwebendes Fenster (immer im Vordergrund) mit dem Wichtigsten. Ziehen = verschieben, Doppelklick = Hauptfenster.</summary>
public class WidgetWindow : Window
{
    readonly TextBlock _inet = new() { FontWeight = FontWeights.SemiBold, FontSize = 12 };
    readonly TextBlock _count = new() { FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Br("#16A34A") };
    readonly TextBlock _sub = new() { FontSize = 12, Foreground = Br("#6B7280") };
    readonly TextBlock _rate = new() { FontSize = 12, Foreground = Br("#374151"), Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock _warn = new() { FontSize = 12, Foreground = Br("#B45309"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    readonly Canvas _spark = new() { Height = 34, Margin = new Thickness(0, 8, 0, 0) };
    readonly Border _dot = new() { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    public Action? OpenMain;
    public Action? Closed2;

    static Brush Br(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;

    public WidgetWindow()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize;
        Width = 236; SizeToContent = SizeToContent.Height; Title = "FritzNetMonitor Widget";

        var head = new DockPanel();
        var close = new TextBlock { Text = "✕", Foreground = Br("#9CA3AF"), Cursor = Cursors.Hand, ToolTip = "Widget schließen", Padding = new Thickness(6, 0, 0, 0) };
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; Close(); };
        DockPanel.SetDock(close, Dock.Right); head.Children.Add(close);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_dot); row.Children.Add(_inet); head.Children.Add(row);

        var p = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
        p.Children.Add(head);
        var big = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        big.Children.Add(_count);
        big.Children.Add(new TextBlock { Text = "  Geräte online", Foreground = Br("#6B7280"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) });
        p.Children.Add(big); p.Children.Add(_sub); p.Children.Add(_spark); p.Children.Add(_rate); p.Children.Add(_warn);

        Content = new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(14), BorderBrush = Br("#E4E8F0"), BorderThickness = new Thickness(1), Child = p, Margin = new Thickness(8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.22 }
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { OpenMain?.Invoke(); return; }
            try { DragMove(); } catch { }
        };
        LocationChanged += (_, _) => { var s = AppSettingsStore.Current; s.WidgetX = Left; s.WidgetY = Top; };
        Closed += (_, _) => Closed2?.Invoke();
        ToolTip = "Doppelklick: FritzNetMonitor öffnen";

        var st = AppSettingsStore.Current;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var wa = SystemParameters.WorkArea;
        Left = st.WidgetX >= 0 && st.WidgetX < wa.Right - 40 ? st.WidgetX : wa.Right - Width - 16;
        Top = st.WidgetY >= 0 && st.WidgetY < wa.Bottom - 40 ? st.WidgetY : wa.Top + 16;
    }

    public void UpdateData(int online, int offline, WanInfo? wan, List<string> importantDown, DateTime at)
    {
        bool known = wan != null && wan.Status.Length > 0;
        _dot.Background = !known ? Br("#9CA3AF") : wan!.Connected ? Br("#16A34A") : Br("#DC2626");
        _inet.Text = !known ? "Internet: unbekannt" : wan!.Connected ? "Internet verbunden" : "Internet GETRENNT";
        _inet.Foreground = known && !wan!.Connected ? Br("#B91C1C") : Br("#111827");
        _count.Text = online.ToString();
        _sub.Text = $"{offline} offline · Stand {at:HH:mm}";
        _rate.Text = wan != null && (wan.RateDown != null || wan.RateUp != null)
            ? $"↓ {(wan.RateDown ?? 0) * 8 / 1e6:0.0}   ↑ {(wan.RateUp ?? 0) * 8 / 1e6:0.0} Mbit/s" : "";
        _warn.Text = importantDown.Count == 0 ? "" : "⚠ Offline: " + string.Join(", ", importantDown.Take(4)) + (importantDown.Count > 4 ? " …" : "");
        _warn.Visibility = importantDown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        DrawSpark();
    }

    void DrawSpark()
    {
        _spark.Children.Clear();
        var from = DateTime.Now.AddHours(-24);
        var pts = History.All.Where(s => s.T >= from).OrderBy(s => s.T).ToList();
        if (pts.Count < 2) return;
        double w = 202, h = 34;
        int max = Math.Max(1, pts.Max(p => p.On.Count)), min = pts.Min(p => p.On.Count);
        if (max == min) { max++; min = Math.Max(0, min - 1); }
        var pl = new Polyline { Stroke = Br("#2563EB"), StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
        foreach (var p in pts)
            pl.Points.Add(new Point((p.T - from).TotalSeconds / 86400 * w, h - 3 - (double)(p.On.Count - min) / (max - min) * (h - 6)));
        _spark.Children.Add(pl);
        _spark.Children.Add(new Rectangle { Width = w, Height = 1, Fill = Br("#E5E7EB"), Margin = new Thickness(0, h - 1, 0, 0) });
    }
}
