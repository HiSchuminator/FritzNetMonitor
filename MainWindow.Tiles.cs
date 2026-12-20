using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

public partial class MainWindow
{
    DeviceTiles? _netTiles; SmartTiles? _zigTiles; Button? _netToggle, _zigToggle;
    readonly Dictionary<RadioButton, (Border Box, TextBlock Txt)> _badges = new();

    /// <summary>Kachelansicht für Geräte und Smart Home (umschaltbar auf die Tabelle) sowie Status-Anzeigen in der Seitenleiste.</summary>
    // ---------- Smart-Home-Seite: Suche und Chips für die Funkart (DECT, Zigbee, WLAN …) ----------
    readonly TextBox _zigSearch = new();
    readonly WrapPanel _zigChips = new();
    readonly HashSet<string> _hiddenRadio = new(AppSettingsStore.Current.HiddenRadios.Split('|', StringSplitOptions.RemoveEmptyEntries));
    readonly Dictionary<string, System.Windows.Controls.Primitives.ToggleButton> _radioChips = new();
    bool _zigOnlyProblems, _zigBusy;

    void SaveRadios() { AppSettingsStore.Current.HiddenRadios = string.Join('|', _hiddenRadio); AppSettingsStore.Save(); }

    void ApplyZigFilter()
    {
        if (_zigSearch == null) return;
        var radios = _zigAll.Select(d => d.Radio).Where(r => r.Length > 0).Distinct().OrderBy(r => r == "DECT" ? 0 : r.StartsWith("Zigbee") ? 1 : 2).ThenBy(r => r).ToList();
        if (!radios.SequenceEqual(_radioChips.Keys))
        {
            _zigChips.Children.Clear(); _radioChips.Clear();
            foreach (var r in radios)
            {
                var name = r; var tb = Chips.Make("", !_hiddenRadio.Contains(name), on => { if (_zigBusy) return; if (on) _hiddenRadio.Remove(name); else _hiddenRadio.Add(name); SaveRadios(); ApplyZigFilter(); }, ConnTypes.ColorHex(ConnTypes.Normalize(name)), "Anklicken blendet diese Funkart aus oder wieder ein");
                _radioChips[name] = tb; _zigChips.Children.Add(tb);
            }
            var prob = Chips.Make("Nur Probleme", _zigOnlyProblems, on => { if (_zigBusy) return; _zigOnlyProblems = on; ApplyZigFilter(); }, "#E5484D", "Zeigt nur Geräte, die nicht erreichbar sind oder eine schwache Batterie haben");
            _zigChips.Children.Add(prob);
            var all = new Button { Content = "Alle anzeigen", Style = (Style)FindResource("Ghost"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(4, 0, 0, 6) };
            all.Click += (_, _) => { _zigBusy = true; _hiddenRadio.Clear(); SaveRadios(); _zigOnlyProblems = false; _zigSearch.Text = ""; foreach (var c in _zigChips.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>()) c.IsChecked = c.Content as string != "Nur Probleme"; _zigBusy = false; ApplyZigFilter(); };
            _zigChips.Children.Add(all);
        }
        foreach (var r in radios) _radioChips[r].Content = $"{ConnTypes.Glyph(ConnTypes.Normalize(r))} {r} · {_zigAll.Count(d => d.Radio == r)}";
        _zigChips.Visibility = _zigAll.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var q = _zigSearch.Text.Trim();
        var list = _zigAll.Where(d => !_hiddenRadio.Contains(d.Radio) && (!_zigOnlyProblems || !d.IsPresent || d.BatteryLow)
            && (q.Length == 0 || d.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) || d.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || d.Room.Contains(q, StringComparison.OrdinalIgnoreCase)
                || d.Type.Contains(q, StringComparison.OrdinalIgnoreCase) || d.Product.Contains(q, StringComparison.OrdinalIgnoreCase) || d.Ain.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
        ZigGrid.ItemsSource = list; _zigTiles?.Update(list);
    }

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
            _zigToggle = Ui.ToggleBtn("", "Zwischen Kacheln und Tabelle wechseln", ToggleTiles);
            var zbar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(_zigToggle, Dock.Right); zbar.Children.Add(_zigToggle);
            _zigSearch.ToolTip = "Suchen: Name, Raum, Typ, Modell oder Kennung"; _zigSearch.Height = 34; _zigSearch.VerticalContentAlignment = VerticalAlignment.Center; _zigSearch.TextChanged += (_, _) => ApplyZigFilter();
            zbar.Children.Add(_zigSearch);
            DockPanel.SetDock(zbar, Dock.Top); zp.Children.Insert(0, zbar);
            DockPanel.SetDock(_zigChips, Dock.Top); _zigChips.Margin = new Thickness(0, 0, 0, 6); zp.Children.Insert(1, _zigChips);
        }
        ApplyTileMode();
        // Verlauf: Zeitraum als Chip-Gruppe statt Auswahlfeld
        if (HistRange.Parent is DockPanel hp)
        {
            var seg = Chips.Segment(new[] { "24 Stunden", "7 Tage", "30 Tage" }, HistRange.SelectedIndex, ix => HistRange.SelectedIndex = ix);
            hp.Children.Remove(HistRange); DockPanel.SetDock(seg, Dock.Right); hp.Children.Insert(0, seg);
        }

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
