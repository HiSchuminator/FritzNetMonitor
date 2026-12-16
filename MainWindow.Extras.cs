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
        ["LogTab"] = "Ereignisse", ["PowerTab"] = "Stromverbrauch", ["HeatTab"] = "Heizung", ["CamTab"] = "Kameras", ["SettingsTab"] = "Einstellungen", ["SetCheckTab"] = "FRITZ!Box-Einstellungen prüfen", ["DiagTab"] = "Protokoll und Diagnose",
    };

    /// <summary>Kurzbeschreibung unter dem Seitentitel: was man dort sehen und einstellen kann.</summary>
    internal static readonly Dictionary<string, string> PageHints = new()
    {
        ["HomeTab"] = "Der Überblick auf einen Blick: Zustand von Internet, Netzwerk, Heizung und Smart Home, aktuelle Probleme und Verläufe. Mit einem Klick auf eine Kachel springen Sie zur passenden Seite.",
        ["MapTab"] = "Zeigt, wie Ihre Geräte mit der FRITZ!Box verbunden sind (LAN, WLAN, Repeater, Powerline). Klicken Sie ein Gerät an, um Details zu sehen. Bei Repeatern und Powerline zeigt die Zahl an der Linie die Datenrate in Mbit/s (grün gut, gelb mittel, rot schwach). Nur ansehen, hier wird nichts verändert.",
        ["PlanTab"] = "Ihr Grundriss mit den Geräten an ihrem Platz. Sie können Geräte per Ziehen platzieren, Räume zeichnen und über „Anzeigen“ Gerätearten ein- oder ausblenden.",
        ["NetTab"] = "Alle Geräte im Heimnetz als Liste: online/offline, Verbindung, Signal, Adresse. Hier können Sie suchen, sortieren, Spalten wählen, Geräte aufwecken oder den Internetzugang eines Geräts sperren (nach Rückfrage).",
        ["ZigTab"] = "Smart-Home-Geräte der FRITZ!Box (Steckdosen, Heizkörperregler, Sensoren, Taster): Zustand, Batterie, Messwerte. Steckdosen und Regler lassen sich hier schalten (nach Rückfrage).",
        ["InetTab"] = "Zustand Ihrer Internetverbindung und des Kabelanschlusses: Geschwindigkeit, Signalpegel, Fehler. Dazu der Geschwindigkeitstest und ein Bericht, den Sie Ihrem Anbieter geben können.",
        ["HistTab"] = "Verlauf über Tage und Wochen: wie viele Geräte online waren, Internet-Geschwindigkeit und Leitungsqualität. Damit erkennen Sie schleichende Verschlechterungen.",
        ["AnalysisTab"] = "Automatische Fehlersuche: die App wertet Ihre Daten nach festen Regeln aus und nennt Probleme mit Lösungshinweisen. Optional erklärt eine lokale KI (Ollama) die Zusammenhänge; dort lässt sich auch ein passendes Modell installieren.",
        ["DriveTab"] = "Zeigt den Zustand der Laufwerke dieses PCs (Gesundheit, Temperatur, freier Platz) und warnt vor drohenden Ausfällen.",
        ["LogTab"] = "Chronik aller Ereignisse: Internet-Ausfälle, Geräte kommen/gehen, Warnungen. Sie können filtern und exportieren.",
        ["PowerTab"] = "Stromverbrauch Ihrer messenden Steckdosen: aktuell, pro Tag und Monat, mit Kosten nach Ihrem Strompreis (den Preis stellen Sie hier ein).",
        ["HeatTab"] = "Heizkörperregler: Ist- und Solltemperatur je Raum, Fenster-offen-Erkennung, Batterie und Sparhinweise. Soll-Temperaturen können Sie hier ändern (nach Rückfrage).",
        ["CamTab"] = "Ihre Kameras: Standbilder, Erreichbarkeit und Steuerung. Hier richten Sie Kameras ein (Adresse, Kamerakonto) und wählen Kacheln oder Raster und das Aktualisierungsintervall.",
        ["SettingsTab"] = "Einstellungen der App: Verbindung zur FRITZ!Box, Benachrichtigungen, Aussehen, KI, Datensicherung und Updates.",
        ["SetCheckTab"] = "Prüft die Einstellungen Ihrer FRITZ!Box auf typische Fehler (Updates, Fernzugriff, Portfreigaben, WLAN-Schutz) und sagt, was Sie tun können. Die App liest nur und ändert nichts an der Box.",
        ["DiagTab"] = "Das Protokoll der App mit Filter und Suche, dazu „Alles prüfen“: testet FRITZ!Box, Internet, Smart Home und Kameras und erklärt auf Wunsch per KI, was los ist.",
        ["HelpTab"] = "Anleitungen und Erklärungen zu allen Seiten der App.",
    };

    void SetPageTitle(string? tab)
    {
        PageHint.Text = tab != null && PageHints.TryGetValue(tab, out var hint) ? hint : "";
        PageHint.Visibility = PageHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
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
