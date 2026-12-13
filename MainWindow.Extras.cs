using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FritzNetMonitor;

public partial class MainWindow
{
    internal static readonly Dictionary<string, string> PageTitles = new()
    {
        ["HomeTab"] = "Zuhause", ["MapTab"] = "Netzwerk-Karte", ["PlanTab"] = "Raumplan", ["NetTab"] = "Geräte", ["ZigTab"] = "Zigbee / Smart Home",
        ["InetTab"] = "Internet & Kabel", ["HistTab"] = "Verlauf", ["AnalysisTab"] = "Analyse", ["DriveTab"] = "Laufwerke", ["HelpTab"] = "Hilfe",
        ["LogTab"] = "Ereignisse", ["PowerTab"] = "Stromverbrauch", ["HeatTab"] = "Heizung", ["CamTab"] = "Kameras", ["SettingsTab"] = "Einstellungen",
    };

    void SetPageTitle(string? tab)
    {
        if (tab != null && PageTitles.TryGetValue(tab, out var t)) TitleText.Text = t + (AppEnv.Profile.Length > 0 ? " · " + AppEnv.Profile : "");
    }

    // ---------- Geräteliste: Spalten ----------
    void ApplyColumnVisibility()
    {
        var hidden = AppSettingsStore.Current.HiddenCols;
        foreach (var c in NetGrid.Columns)
            c.Visibility = c.Header is string h && h != "Name" && hidden.Contains(h) ? Visibility.Collapsed : Visibility.Visible;
    }

    void Columns_Click(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, StaysOpen = false };
        var hidden = AppSettingsStore.Current.HiddenCols;
        foreach (var c in NetGrid.Columns)
        {
            if (c.Header is not string h || h == "Name") continue;
            var mi = new MenuItem { Header = h, IsCheckable = true, IsChecked = !hidden.Contains(h), StaysOpenOnClick = true };
            mi.Click += (_, _) =>
            {
                if (mi.IsChecked) hidden.Remove(h); else if (!hidden.Contains(h)) hidden.Add(h);
                AppSettingsStore.Save(); ApplyColumnVisibility();
            };
            m.Items.Add(mi);
        }
        m.IsOpen = true;
    }

    void SaveGroupFlag() { AppSettingsStore.Current.GroupByRoom = GroupRoom.IsChecked == true; }

    void Search_Click(object sender, RoutedEventArgs e) => OpenSearch();

    // ---------- Globale Suche (Strg+K) ----------
    void OpenSearch()
    {
        if (MainView.Visibility != Visibility.Visible) return;
        var items = new List<(string label, string kind, Action go)>();
        foreach (var kv in PageTitles) { var tab = kv.Key; if (tab is "LogTab" or "PowerTab" && FindName(tab) == null) continue; items.Add(("Seite: " + kv.Value, "Seite", () => SelectTab(tab))); }
        foreach (var d in _netAll)
        {
            var dd = d;
            items.Add(($"{d.DisplayName}   {d.Room}  {d.Ip}  {d.Mac}".TrimEnd(), "Gerät", () => { ShowDetail(DetailBuilder.FromNet(dd, _shareAll)); SelectTab("NetTab"); }));
        }
        foreach (var s in _zigAll)
        {
            var ss = s;
            items.Add(($"{s.DisplayName}   {s.Room}  (Smart Home)".TrimEnd(), "Smart Home", () => { ShowDetail(DetailBuilder.FromSmart(ss)); SelectTab("ZigTab"); }));
        }
        foreach (var (id, title) in EnsureHelp().Titles) { var i = id; items.Add(("Hilfe: " + title, "Hilfe", () => ShowHelp(i))); }

        var win = new Window
        {
            Owner = this, Title = "Suchen", Width = 560, Height = 440, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.ToolWindow, ShowInTaskbar = false, Background = (Brush)FindResource("Bg"), ResizeMode = ResizeMode.NoResize,
        };
        var box = new TextBox { Foreground = (Brush)FindResource("Text"), Margin = new Thickness(14, 14, 14, 8), Height = 44, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 15 };
        var list = new ListBox { Margin = new Thickness(14, 0, 14, 14), BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        var panel = new DockPanel(); DockPanel.SetDock(box, Dock.Top); panel.Children.Add(box); panel.Children.Add(list);
        win.Content = panel;
        void Fill()
        {
            var q = box.Text.Trim();
            list.Items.Clear();
            var hits = q.Length == 0
                ? items.Where(i => i.kind == "Seite").ToList()
                : items.Where(i => q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => i.label.Contains(w, StringComparison.OrdinalIgnoreCase))).Take(60).ToList();
            foreach (var h in hits) list.Items.Add(new ListBoxItem { Content = new TextBlock { Text = h.label, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = h.go, Padding = new Thickness(8, 6, 8, 6) });
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }
        void Go() { if (list.SelectedItem is ListBoxItem li && li.Tag is Action a) { win.Close(); a(); } }
        box.TextChanged += (_, _) => Fill();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down) { list.SelectedIndex = Math.Min(list.Items.Count - 1, list.SelectedIndex + 1); e.Handled = true; }
            else if (e.Key == Key.Up) { list.SelectedIndex = Math.Max(0, list.SelectedIndex - 1); e.Handled = true; }
            else if (e.Key == Key.Enter) { Go(); e.Handled = true; }
            else if (e.Key == Key.Escape) { win.Close(); e.Handled = true; }
        };
        list.MouseDoubleClick += (_, _) => Go();
        Fill();
        win.Loaded += (_, _) => box.Focus();
        win.ShowDialog();
    }

    HelpView EnsureHelp()
    {
        if (_help == null) { _help = new HelpView { OpenInBrowser = () => ShowHelpInBrowser() }; HelpHost.Content = _help; }
        return _help;
    }
}
