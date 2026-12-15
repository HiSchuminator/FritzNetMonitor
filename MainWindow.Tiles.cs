using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

public partial class MainWindow
{
    DeviceTiles? _netTiles; SmartTiles? _zigTiles; Button? _netToggle, _zigToggle;
    readonly Dictionary<RadioButton, (Border Box, TextBlock Txt)> _badges = new();

    /// <summary>Kachelansicht für Geräte und Smart Home (umschaltbar auf die Tabelle) sowie Status-Anzeigen in der Seitenleiste.</summary>
    void InitTiles()
    {
        _netTiles = new DeviceTiles
        {
            Select = d => { if (!ReferenceEquals(NetGrid.SelectedItem, d)) NetGrid.SelectedItem = d; },
            Edit = d => { NetGrid.SelectedItem = d; EditDeviceCred(); },
            Wake = d => WakeDevice(d),
            Menu = (d, el) => { NetGrid.SelectedItem = d; if (NetGrid.ContextMenu is { } m) { m.PlacementTarget = el; m.IsOpen = true; } }
        };
        if (NetGrid.Parent is DockPanel dp)
        {
            int i = dp.Children.IndexOf(NetGrid); dp.Children.Remove(NetGrid);
            var host = new Grid(); host.Children.Add(NetGrid); host.Children.Add(_netTiles); dp.Children.Insert(i, host);
            _netToggle = Ui.ToggleBtn("", "Zwischen Kacheln und Tabelle wechseln", ToggleTiles);
            var bar = dp.Children.OfType<DockPanel>().FirstOrDefault();
            if (bar != null) { DockPanel.SetDock(_netToggle, Dock.Right); bar.Children.Insert(0, _netToggle); }
        }
        _zigTiles = new SmartTiles
        {
            Select = s => { if (!ReferenceEquals(ZigGrid.SelectedItem, s)) ZigGrid.SelectedItem = s; },
            Toggle = ToggleSmartSwitch
        };
        if (ZigGrid.Parent is DockPanel zp)
        {
            int i = zp.Children.IndexOf(ZigGrid); zp.Children.Remove(ZigGrid);
            var host = new Grid(); host.Children.Add(ZigGrid); host.Children.Add(_zigTiles); zp.Children.Insert(i, host);
            _zigToggle = Ui.ToggleBtn("", "Zwischen Kacheln und Tabelle wechseln", ToggleTiles); _zigToggle.HorizontalAlignment = HorizontalAlignment.Right; _zigToggle.Margin = new Thickness(0, 0, 0, 8);
            DockPanel.SetDock(_zigToggle, Dock.Top); zp.Children.Insert(0, _zigToggle);
        }
        ApplyTileMode();

        var tips = new Dictionary<RadioButton, string>
        {
            [NavHome] = "Zuhause: alles Wichtige auf einen Blick. Der Punkt zeigt grün = in Ordnung, gelb = Hinweis, rot = Problem.",
            [NavMap] = "Netzwerk-Karte: zeigt, welches Gerät an welchem Repeater oder Adapter hängt.",
            [NavPlan] = "Raumplan: Geräte auf Ihrem Grundriss platzieren und die WLAN-Abdeckung als Heatmap sehen.",
            [NavNet] = "Geräte: alle Netzwerkgeräte. Die Zahl zeigt, wie viele gerade online sind.",
            [NavDrive] = "Laufwerke: Festplatten und NAS-Freigaben mit Speicherplatz und Zustand.",
            [NavZig] = "Smart Home: Steckdosen, Thermostate, Lampen und Sensoren. ⚠ = Geräte mit Problem (nicht erreichbar oder Batterie schwach).",
            [NavHeat] = "Heizung: Heizkörperregler steuern. „offen“ = Zahl der Fenster, bei denen die Heizung pausiert.",
            [NavCam] = "Kameras: Standbilder und Steuerung. Die Zahl zeigt erreichbare von eingerichteten Kameras.",
            [NavPower] = "Stromverbrauch: Verbrauch und Kosten der Steckdosen mit Messfunktion. Die Zahl ist die Leistung jetzt.",
            [NavInet] = "Internet & Kabel: Verbindung, Geschwindigkeit und Kabelsignal. Der Punkt zeigt grün = online, rot = offline.",
            [NavHist] = "Verlauf: Kurven über Stunden, Tage und Wochen.",
            [NavAna] = "Analyse: Auswertung von WLAN, Sicherheit und Auffälligkeiten mit Empfehlungen.",
            [NavLog] = "Ereignisse: Protokoll aller Ausfälle und Änderungen. ⚠ = Warnungen der letzten 24 Stunden."
        };
        foreach (var kv in tips) kv.Key.ToolTip = kv.Value;

        foreach (var rb in new[] { NavHome, NavNet, NavZig, NavHeat, NavCam, NavPower, NavInet, NavAna, NavLog })
        {
            if (rb.Content is not StackPanel sp) continue;
            rb.Content = null;
            var g = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(sp);
            var txt = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var box = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 7, 1), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Child = txt, Margin = new Thickness(6, 0, 0, 0) };
            Grid.SetColumn(box, 1); g.Children.Add(box);
            rb.Content = g; _badges[rb] = (box, txt);
        }
    }

    void ToggleTiles() { var s = AppSettingsStore.Current; s.TileView = !s.TileView; AppSettingsStore.Save(); ApplyTileMode(); }

    void ApplyTileMode()
    {
        bool t = AppSettingsStore.Current.TileView;
        if (_netTiles != null) _netTiles.Visibility = t ? Visibility.Visible : Visibility.Collapsed;
        if (_zigTiles != null) _zigTiles.Visibility = t ? Visibility.Visible : Visibility.Collapsed;
        NetGrid.Visibility = t ? Visibility.Collapsed : Visibility.Visible; ZigGrid.Visibility = t ? Visibility.Collapsed : Visibility.Visible;
        foreach (var b in new[] { _netToggle, _zigToggle }) if (b != null) b.Content = t ? "☰  Tabelle" : "▦  Kacheln";
    }

    void ToggleSmartSwitch(SmartDevice d) => _ = Safe(async () =>
    {
        if (!NeedClient()) return;
        bool on = d.SwitchOn == true;
        if (!Confirm($"„{d.DisplayName}“ {(on ? "ausschalten" : "einschalten")}?\n\nAngeschlossene Geräte werden {(on ? "vom Strom getrennt" : "mit Strom versorgt")}.")) return;
        await _client!.SetSwitchAsync(d.Ain, !on);
        EventLog.Add("Smart Home", $"{d.DisplayName}: {(on ? "ausgeschaltet" : "eingeschaltet")}", false);
        await Task.Delay(1500);
        await RefreshAsync();
    });

    void SetBadge(RadioButton rb, string text, Brush? color)
    {
        if (!_badges.TryGetValue(rb, out var b)) return;
        if (string.IsNullOrEmpty(text) || color == null) { b.Box.Visibility = Visibility.Collapsed; return; }
        b.Txt.Text = text; b.Txt.Foreground = color; b.Box.Background = Ui.Tint(color, 0.15); b.Box.Visibility = Visibility.Visible;
    }

    /// <summary>Kleine Status-Plaketten an den Navigationspunkten, damit man ohne Klick sieht, wo etwas los ist.</summary>
    void UpdateNavBadges()
    {
        if (_badges.Count == 0) return;
        bool inetOk = _wan?.Connected == true;
        int zigBad = _zigAll.Count(d => !d.IsPresent || d.BatteryLow);
        SetBadge(NavHome, "●", !inetOk && _wan != null ? Ui.Red : zigBad > 0 ? Ui.Amber : Ui.Green);
        int on = _netAll.Count(d => d.IsOnline);
        SetBadge(NavNet, _netAll.Count > 0 ? $"{on} online" : "", Ui.Green);
        SetBadge(NavZig, _zigAll.Count == 0 ? "" : zigBad > 0 ? $"{zigBad} ⚠" : _zigAll.Count.ToString(), zigBad > 0 ? Ui.Amber : Ui.Gray);
        int win = _zigAll.Count(d => d.HasThermostat && d.WindowOpen);
        SetBadge(NavHeat, win > 0 ? $"{win} offen" : "", Ui.Amber);
        var cams = AppSettingsStore.Current.Cameras;
        int camOn = cams.Count(c => _netAll.FirstOrDefault(d => d.Ip == c.Ip)?.IsOnline == true);
        SetBadge(NavCam, cams.Count == 0 ? "" : _camDown.Count > 0 ? $"{_camDown.Count} ⚠" : $"{camOn}/{cams.Count}", _camDown.Count > 0 ? Ui.Red : camOn == cams.Count ? Ui.Green : Ui.Amber);
        var w = _zigAll.Where(d => d.PowerW != null).Sum(d => d.PowerW!.Value);
        SetBadge(NavPower, _zigAll.Any(d => d.PowerW != null) ? $"{w:0} W" : "", Ui.Blue);
        SetBadge(NavInet, _wan == null ? "" : inetOk ? "●" : "offline", inetOk ? Ui.Green : Ui.Red);
        int bad = EventLog.All.Count(e => e.Bad && e.T > DateTime.Now.AddHours(-24));
        SetBadge(NavLog, bad > 0 ? $"{bad} ⚠" : "", Ui.Amber);
    }
}
