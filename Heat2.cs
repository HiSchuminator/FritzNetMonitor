using System.Windows;
using System.Windows.Controls;

namespace FritzNetMonitor;

/// <summary>Anwesenheit aus markierten Geräten (z. B. Handys): zu Hause / abwesend, mit Wartezeit gegen kurze WLAN-Aussetzer.</summary>
public static class Presence
{
    /// <summary>Wertet den Zustand aus. Rückgabe: "" = keine Änderung, sonst der neue Zustand ("home"/"away") nach einem Wechsel zwischen bekannten Zuständen.</summary>
    public static string Eval(AppSettings s, IEnumerable<NetDevice> net, DateTime now)
    {
        if (s.PresenceKeys.Count == 0) { s.PresenceState = ""; s.PresenceOfflineSince = null; return ""; }
        bool any = net.Any(d => d.IsOnline && s.PresenceKeys.Contains(d.Key));
        string prev = s.PresenceState, next = prev;
        if (any) { s.PresenceOfflineSince = null; next = "home"; }
        else
        {
            s.PresenceOfflineSince ??= now;
            if ((now - s.PresenceOfflineSince.Value).TotalMinutes >= Math.Max(5, s.PresenceAwayMinutes)) next = "away";
            else if (prev == "") next = "";        // noch unklar
        }
        if (next == prev || next == "") return "";
        s.PresenceState = next; s.PresenceSince = now;
        return prev == "" ? "" : next;             // erster Zustand: nur merken, nichts vorschlagen
    }
}

/// <summary>Auswahlfenster mit einer Dropdown-Liste.</summary>
public static class PickDialog
{
    public static int Ask(Window owner, string title, string label, IList<string> items)
    {
        var w = Dlg.Base(owner, title, 460);
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var cb = new ComboBox { Margin = new Thickness(0, 0, 0, 12), SelectedIndex = 0 }; foreach (var i in items) cb.Items.Add(i);
        p.Children.Add(cb);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Dlg.Btn("OK", true); var no = Dlg.Btn("Abbrechen", false, true); ok.Click += (_, _) => w.DialogResult = true;
        row.Children.Add(ok); row.Children.Add(no); p.Children.Add(row);
        w.Content = p; return w.ShowDialog() == true ? cb.SelectedIndex : -1;
    }

    /// <summary>Mehrfachauswahl; Rückgabe null = abgebrochen.</summary>
    public static HashSet<string>? Multi(Window owner, string title, string label, IList<(string Key, string Text)> items, ISet<string> selected)
    {
        var w = Dlg.Base(owner, title, 520);
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var list = new StackPanel(); var boxes = new List<(string, CheckBox)>();
        foreach (var it in items) { var c = new CheckBox { Content = it.Text, IsChecked = selected.Contains(it.Key), Margin = new Thickness(0, 2, 0, 2) }; list.Children.Add(c); boxes.Add((it.Key, c)); }
        p.Children.Add(new ScrollViewer { Content = list, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 12) });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Dlg.Btn("OK", true); var no = Dlg.Btn("Abbrechen", false, true); ok.Click += (_, _) => w.DialogResult = true;
        row.Children.Add(ok); row.Children.Add(no); p.Children.Add(row);
        w.Content = p;
        return w.ShowDialog() == true ? boxes.Where(b => b.Item2.IsChecked == true).Select(b => b.Item1).ToHashSet() : null;
    }
}

public partial class MainWindow
{
    (string Profile, string Text)? _presenceSuggestion;

    /// <summary>Wird bei jeder Aktualisierung aufgerufen: erkennt Heimkehr/Abwesenheit und merkt einen Vorschlag (nie eine automatische Aktion).</summary>
    void CheckPresence()
    {
        var s = AppSettingsStore.Current;
        var ch = Presence.Eval(s, _netAll, DateTime.Now);
        if (ch.Length > 0) AppSettingsStore.Save();
        if (ch == "away") { var pe = PresenceHints.Away(_zigAll, DateTime.Now, s.PresenceAwayMinutes); if (pe != null) Publish(new[] { pe }); }
        if (ch.Length == 0 || !s.PresenceSuggest) return;
        var devs = HeatProfile.Targets(_zigAll, "");
        if (devs.Count == 0) return;
        var prof = ch == "away" ? "Abwesend" : "Komfort"; var t = HeatProfile.Temp(prof);
        if (!devs.Any(d => d.TSoll == null || Math.Abs(d.TSoll.Value - t) > 0.1)) return;     // schon so eingestellt
        _presenceSuggestion = (prof, ch == "away" ? $"Alle Anwesenheits-Geräte sind seit {s.PresenceAwayMinutes} Minuten offline. Heizung auf „Abwesend“ ({t:0.#} °C) stellen?" : $"Ein Anwesenheits-Gerät ist wieder im Netz. Heizung auf „Komfort“ ({t:0.#} °C) stellen?");
        Tray.Notify("Heizung: Vorschlag", _presenceSuggestion.Value.Text);
        EventLog.Add("Smart Home", ch == "away" ? "Abwesenheit erkannt – Heizprofil vorgeschlagen" : "Rückkehr erkannt – Heizprofil vorgeschlagen", false);
    }

    void PickPresenceDevices()
    {
        var s = AppSettingsStore.Current;
        var items = _netAll.OrderBy(d => d.DisplayName).Select(d => (d.Key, $"{d.DisplayName}   {(d.IsOnline ? "online" : "offline")}")).ToList();
        var r = PickDialog.Multi(this, "Anwesenheits-Geräte", "Welche Geräte zeigen an, dass jemand zu Hause ist? Am besten Handys mit fester (nicht zufälliger) MAC-Adresse. „Abwesend“ gilt erst, wenn alle gewählten Geräte offline sind.", items, s.PresenceKeys.ToHashSet());
        if (r == null) return;
        s.PresenceKeys = r.ToList(); s.PresenceState = ""; s.PresenceOfflineSince = null; AppSettingsStore.Save(); UpdateHeat();
    }

    void HeatAction(SmartDevice d, string what) => _ = Safe(async () =>
    {
        if (!NeedClient()) return;
        string? text = null; Func<Task>? run = null;
        switch (what)
        {
            case "boost": text = $"Boost für „{d.DisplayName}“ 30 Minuten starten (Regler heizt voll auf)?"; run = () => _client!.SetBoostAsync(d.Ain, 30); break;
            case "boostoff": text = $"Boost von „{d.DisplayName}“ beenden?"; run = () => _client!.SetBoostAsync(d.Ain, 0); break;
            case "lueften": text = $"Lüften für „{d.DisplayName}“: Regler 15 Minuten so behandeln, als wäre das Fenster offen?"; run = () => _client!.SetWindowOpenAsync(d.Ain, 15); break;
            case "komfort" when d.Komfort != null: text = $"„{d.DisplayName}“ auf Komforttemperatur {d.Komfort:0.#} °C setzen?"; run = () => _client!.SetThermostatAsync(d.Ain, d.Komfort); break;
            case "absenk" when d.Absenk != null: text = $"„{d.DisplayName}“ auf Absenktemperatur {d.Absenk:0.#} °C setzen?"; run = () => _client!.SetThermostatAsync(d.Ain, d.Absenk); break;
        }
        if (run == null || !Confirm(text!)) return;
        await run();
        EventLog.Add("Smart Home", $"{d.DisplayName}: {what}", false);
        await Task.Delay(1500); await RefreshAsync();
    });

    // ---------- Echttest: ein Regler oder eine Steckdose wird geschaltet, geprüft und zurückgesetzt ----------
    void SmartHomeTest() => _ = Safe(async () =>
    {
        if (!NeedClient()) return;
        var cands = _zigAll.Where(d => d.IsPresent && (d.HasThermostat || d.HasSwitch)).ToList();
        if (cands.Count == 0) { MessageBox.Show(this, "Keine erreichbaren Heizkörperregler oder Steckdosen gefunden."); return; }
        int i = PickDialog.Ask(this, "Smart-Home-Test", "Welches Gerät soll getestet werden? Die App ändert den Zustand kurz, prüft ihn über die FRITZ!Box und stellt den alten Zustand wieder her.",
            cands.Select(d => $"{d.DisplayName} ({(d.HasThermostat ? "Heizkörperregler" : "Steckdose")})").ToList());
        if (i < 0) return;
        var dev = cands[i]; var log = new List<string>(); bool ok = true;
        async Task<SmartDevice?> Fresh() { await Task.Delay(4000); return (await _client!.GetSmartDevicesAsync()).FirstOrDefault(x => x.Ain == dev.Ain); }
        void Step(string t, bool good) { log.Add((good ? "✔ " : "✘ ") + t); ok &= good; }
        if (dev.HasThermostat)
        {
            var old = dev.TSoll; double test = old == null ? 20 : old >= 27 ? old.Value - 1 : old.Value + 1;
            if (!Confirm($"„{dev.DisplayName}“: Soll kurz von {(old is double o ? o.ToString("0.#") + " °C" : "aus")} auf {test:0.#} °C setzen, prüfen und danach wieder zurückstellen?")) return;
            try
            {
                await _client!.SetThermostatAsync(dev.Ain, test); var a = await Fresh();
                Step($"Soll auf {test:0.#} °C gesetzt, Box meldet {(a?.TSoll is double x ? x.ToString("0.#") + " °C" : "aus")}", a?.TSoll == test);
            }
            catch (Exception ex) { Step("Setzen fehlgeschlagen: " + ex.Message, false); }
            try
            {
                await _client!.SetThermostatAsync(dev.Ain, old); var b = await Fresh();
                Step($"Alter Stand ({(old is double o2 ? o2.ToString("0.#") + " °C" : "aus")}) wiederhergestellt, Box meldet {(b?.TSoll is double y ? y.ToString("0.#") + " °C" : "aus")}", b?.TSoll == old);
            }
            catch (Exception ex) { Step("ZURÜCKSETZEN FEHLGESCHLAGEN: " + ex.Message + " – bitte Soll-Temperatur selbst prüfen!", false); }
        }
        else
        {
            bool old = dev.SwitchOn == true;
            if (!Confirm($"„{dev.DisplayName}“ kurz {(old ? "aus" : "an")}schalten, prüfen und wieder {(old ? "an" : "aus")}schalten?\n\nAchtung: Das angeschlossene Gerät wird dabei kurz {(old ? "ausgeschaltet" : "eingeschaltet")}.")) return;
            try { await _client!.SetSwitchAsync(dev.Ain, !old); var a = await Fresh(); Step($"Umgeschaltet auf {(!old ? "An" : "Aus")}, Box meldet {(a?.SwitchOn == true ? "An" : "Aus")}", (a?.SwitchOn == true) == !old); }
            catch (Exception ex) { Step("Schalten fehlgeschlagen: " + ex.Message, false); }
            try { await _client!.SetSwitchAsync(dev.Ain, old); var b = await Fresh(); Step($"Alter Zustand ({(old ? "An" : "Aus")}) wiederhergestellt, Box meldet {(b?.SwitchOn == true ? "An" : "Aus")}", (b?.SwitchOn == true) == old); }
            catch (Exception ex) { Step("ZURÜCKSETZEN FEHLGESCHLAGEN: " + ex.Message + " – bitte Zustand selbst prüfen!", false); }
        }
        EventLog.Add("Smart Home", $"Test „{dev.DisplayName}“: {(ok ? "bestanden" : "FEHLGESCHLAGEN")}", !ok);
        MessageBox.Show(this, string.Join("\n", log) + "\n\n" + (ok ? "Test bestanden." : "Test nicht bestanden – siehe oben."), "Smart-Home-Test");
        await RefreshAsync();
    });
}
