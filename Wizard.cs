using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>Eine Seite des Assistenten.</summary>
public class WizardPage
{
    public string Title = "", Subtitle = "";
    public UIElement Body = null!;
    public Action? Enter;                       // beim Anzeigen
    public Func<Task<string?>>? Leave;          // beim Weitergehen (z. B. Verbindung prüfen); liefert Fehlertext oder null
    public Func<bool>? Skip;                    // Seite überspringen
}

/// <summary>Allgemeines Assistentenfenster (Zurück / Weiter / Abbrechen, Schrittanzeige, asynchrone Prüfung beim Weitergehen).</summary>
public class WizardWindow : Window
{
    readonly List<WizardPage> _pages;
    int _i = -1;
    bool _done;
    readonly TextBlock _title = new(), _sub = new(), _err = new(), _step = new();
    readonly ContentControl _body = new();
    readonly Button _back, _next, _cancel;
    readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };

    public string FinishText = "Fertig";
    /// <summary>Wird nach der letzten Seite ausgeführt (z. B. installieren). Fehlertext = Assistent bleibt stehen. Mit ShowDone() lässt sich eine Abschlussseite zeigen.</summary>
    public Func<Task<string?>>? OnFinish;

    public WizardWindow(Window? owner, string title, List<WizardPage> pages, string cancelText = "Abbrechen", double width = 700, double height = 580)
    {
        _pages = pages;
        Title = title; Width = width; Height = height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        if (owner != null) Owner = owner;
        ShowInTaskbar = owner == null;
        SetResourceReference(BackgroundProperty, "Bg"); SetResourceReference(ForegroundProperty, "Text");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Kopf
        var head = new Border { Padding = new Thickness(28, 20, 28, 16), BorderThickness = new Thickness(0, 0, 0, 1) };
        head.SetResourceReference(Border.BackgroundProperty, "Card"); head.SetResourceReference(Border.BorderBrushProperty, "Line");
        var hp = new StackPanel();
        var top = new DockPanel();
        _step.FontSize = 12; _step.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); _step.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_step, Dock.Right);
        _title.FontSize = 21; _title.FontWeight = FontWeights.SemiBold; _title.TextWrapping = TextWrapping.Wrap;
        top.Children.Add(_step); top.Children.Add(_title);
        _sub.FontSize = 13; _sub.TextWrapping = TextWrapping.Wrap; _sub.Margin = new Thickness(0, 4, 0, 0); _sub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        hp.Children.Add(top); hp.Children.Add(_sub); hp.Children.Add(_dots);
        head.Child = hp; Grid.SetRow(head, 0); root.Children.Add(head);

        // Inhalt
        _body.Margin = new Thickness(28, 18, 28, 8);
        var sv = new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(sv, 1); root.Children.Add(sv);

        // Fehler
        _err.Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)); _err.TextWrapping = TextWrapping.Wrap; _err.Margin = new Thickness(28, 0, 28, 8);
        Grid.SetRow(_err, 2); root.Children.Add(_err);

        // Fuß
        var foot = new DockPanel { Margin = new Thickness(28, 8, 28, 18), LastChildFill = false };
        _cancel = Dlg.Btn(cancelText, cancel: true); _cancel.Margin = new Thickness(0); _cancel.Style = (Style)Application.Current.FindResource("Ghost");
        _cancel.Click += (_, _) => { DialogResult = false; };
        _back = Dlg.Btn("‹ Zurück"); _back.Style = (Style)Application.Current.FindResource("Ghost"); _back.Click += (_, _) => Go(-1);
        _next = Dlg.Btn("Weiter ›", def: true); _next.Click += Next_Click;
        DockPanel.SetDock(_cancel, Dock.Left);
        DockPanel.SetDock(_next, Dock.Right); DockPanel.SetDock(_back, Dock.Right);
        foot.Children.Add(_cancel); foot.Children.Add(_next); foot.Children.Add(_back);
        var fb = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = foot }; fb.SetResourceReference(Border.BorderBrushProperty, "Line");
        Grid.SetRow(fb, 3); root.Children.Add(fb);

        Content = root;
        Loaded += (_, _) => Go(1);
    }

    List<WizardPage> Visible => _pages.Where(p => p.Skip == null || !p.Skip()).ToList();
    bool IsLast => _i >= 0 && Visible.LastOrDefault() == _pages[_i];

    void Go(int dir)
    {
        int j = _i + (_i < 0 ? 0 : dir);
        if (_i < 0) j = 0;
        while (j >= 0 && j < _pages.Count && _pages[j].Skip != null && _pages[j].Skip!()) j += (dir == 0 ? 1 : dir);
        if (j < 0 || j >= _pages.Count) return;
        _i = j; Show(_pages[_i]);
    }

    void Show(WizardPage p)
    {
        _err.Text = "";
        _title.Text = p.Title; _sub.Text = p.Subtitle; _sub.Visibility = p.Subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _body.Content = p.Body;
        p.Enter?.Invoke();
        var vis = Visible; int pos = vis.IndexOf(p);
        _step.Text = $"Schritt {pos + 1} von {vis.Count}";
        _dots.Children.Clear();
        for (int k = 0; k < vis.Count; k++)
        {
            var d = new Border { Width = k == pos ? 22 : 8, Height = 5, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 5, 0) };
            if (k <= pos) d.SetResourceReference(Border.BackgroundProperty, "Accent"); else d.SetResourceReference(Border.BackgroundProperty, "Line");
            _dots.Children.Add(d);
        }
        _back.Visibility = pos > 0 ? Visibility.Visible : Visibility.Collapsed;
        _next.Content = IsLast ? FinishText : "Weiter ›";
    }

    void SetBusy(bool busy)
    {
        _next.IsEnabled = !busy; _back.IsEnabled = !busy; _cancel.IsEnabled = !busy;
        Cursor = busy ? System.Windows.Input.Cursors.Wait : null;
    }

    async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_done) { DialogResult = true; return; }
        SetBusy(true);
        try
        {
            var page = _pages[_i];
            _err.Text = "";
            string? error = page.Leave != null ? await page.Leave() : null;
            if (error != null) { _err.Text = error; return; }
            if (IsLast)
            {
                if (OnFinish != null)
                {
                    error = await OnFinish();
                    if (error != null) { _err.Text = error; return; }
                }
                if (!_done) DialogResult = true;
                return;
            }
            Go(1);
        }
        catch (Exception ex) { _err.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    /// <summary>Zeigt eine Abschlussseite (ohne Zurück/Abbrechen); der Knopf schließt den Assistenten mit „true“.</summary>
    public void ShowDone(string title, string subtitle, UIElement body, string button = "Schließen")
    {
        _done = true;
        _title.Text = title; _sub.Text = subtitle; _body.Content = body; _err.Text = "";
        _step.Text = ""; _dots.Children.Clear();
        _back.Visibility = Visibility.Collapsed; _cancel.Visibility = Visibility.Collapsed;
        _next.Content = button;
    }
}

/// <summary>Kleine Bausteine für Assistentenseiten.</summary>
static class Wiz
{
    public static TextBlock Text(string t, bool muted = false, double size = 13.5, Thickness? margin = null, bool bold = false)
    {
        var tb = new TextBlock { Text = t, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0, 0, 0, 8) };
        if (bold) tb.FontWeight = FontWeights.SemiBold;
        if (muted) tb.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return tb;
    }

    public static TextBox Field(string text = "") => new() { Text = text, Padding = new Thickness(6, 5, 6, 5), Margin = new Thickness(0, 0, 0, 10) };

    public static UIElement Labeled(string label, UIElement control, string? hint = null)
    {
        var p = new StackPanel();
        p.Children.Add(Text(label, muted: true, size: 12, margin: new Thickness(0, 0, 0, 3)));
        p.Children.Add(control);
        if (hint != null) { var h = Text(hint, muted: true, size: 11.5, margin: new Thickness(0, -6, 0, 10)); p.Children.Add(h); }
        return p;
    }

    public static CheckBox Check(string text, bool on, string? sub = null)
    {
        var c = new CheckBox { Content = text, IsChecked = on, Margin = new Thickness(0, 4, 0, 4), FontSize = 13.5 };
        return c;
    }

    public static StackPanel Page() => new() { Margin = new Thickness(0) };

    public static Border Card(UIElement child)
    {
        var b = new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 6, 0, 10), Child = child };
        b.SetResourceReference(Border.BackgroundProperty, "Card"); b.SetResourceReference(Border.BorderBrushProperty, "Line");
        return b;
    }

    public static RadioButton Radio(string text, string sub, string group, bool on)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        var s = new TextBlock { Text = sub, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        s.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); sp.Children.Add(s);
        return new RadioButton { Content = sp, GroupName = group, IsChecked = on, Margin = new Thickness(0, 6, 0, 6) };
    }
}
