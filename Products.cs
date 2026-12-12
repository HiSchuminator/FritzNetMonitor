using System.Xml.Linq;

namespace FritzNetMonitor;

/// <summary>Fähigkeiten eines Smart-Home-Produkts (aus den Elementen des AHA-XML erkannt, nicht aus dem Namen geraten).</summary>
[Flags]
public enum Cap
{
    None = 0, Switch = 1, Thermostat = 2, Dimmer = 4, Color = 8, Blind = 16, PowerMeter = 32, TempSensor = 64, Alarm = 128, Button = 256, OnOff = 512
}

public static class Caps
{
    /// <summary>Liest die Fähigkeiten aus dem &lt;device&gt;-Element der Geräteliste. Unbekannte Elemente werden ignoriert.</summary>
    public static Cap From(XElement d)
    {
        var c = Cap.None;
        if (d.Element("switch") != null) c |= Cap.Switch;
        if (d.Element("simpleonoff") != null) c |= Cap.OnOff;
        if (d.Element("hkr") != null) c |= Cap.Thermostat;
        if (d.Element("levelcontrol") != null) c |= Cap.Dimmer;
        if (d.Element("colorcontrol") != null) c |= Cap.Color;
        if (d.Element("blind") != null) c |= Cap.Blind;
        if (d.Element("powermeter") != null) c |= Cap.PowerMeter;
        if (d.Element("temperature") != null) c |= Cap.TempSensor;
        if (d.Element("alert") != null) c |= Cap.Alarm;
        if (d.Element("button") != null) c |= Cap.Button;
        return c;
    }

    public static string Text(Cap c)
    {
        var l = new List<string>();
        if (c.HasFlag(Cap.Switch) || c.HasFlag(Cap.OnOff)) l.Add("Schalten");
        if (c.HasFlag(Cap.Thermostat)) l.Add("Heizen");
        if (c.HasFlag(Cap.Dimmer)) l.Add("Dimmen");
        if (c.HasFlag(Cap.Color)) l.Add("Farbe");
        if (c.HasFlag(Cap.Blind)) l.Add("Rollladen");
        if (c.HasFlag(Cap.PowerMeter)) l.Add("Strommessung");
        if (c.HasFlag(Cap.TempSensor)) l.Add("Temperatur");
        if (c.HasFlag(Cap.Alarm)) l.Add("Alarm");
        if (c.HasFlag(Cap.Button)) l.Add("Taster");
        return string.Join(", ", l);
    }
}

/// <summary>Was ein Treiber der Oberfläche zur Verfügung stellt. Die App implementiert das (Rückfrage, Fehlerbehandlung, Aktualisierung).</summary>
public interface IProductHost
{
    bool Confirm(string text);
    /// <summary>Führt eine Aktion an der Box aus (prüft Verbindung, fängt Fehler ab, aktualisiert danach die Anzeige).</summary>
    Task RunAsync(string logText, Func<FritzClient, Task> act);
    void SetTemperature(SmartDevice d);
    void ThermostatOff(SmartDevice d);
}

public record ProductAction(string Label, Func<IProductHost, Task> Run);

/// <summary>
/// Ein Treiber bündelt die Steuerung einer Produktart. Neue FRITZ!-Produkte: eine Klasse ableiten, in <see cref="Products.Drivers"/> eintragen – fertig.
/// Aktionen, die nicht an echten Geräten geprüft sind, setzen <see cref="Experimental"/> und erscheinen erst nach Einschalten der erweiterten Steuerung.
/// </summary>
public abstract class ProductDriver
{
    public abstract string Id { get; }
    public virtual bool Experimental => false;
    public abstract bool Matches(SmartDevice d);
    public abstract IEnumerable<ProductAction> Actions(SmartDevice d);
}

public class SwitchDriver : ProductDriver
{
    public override string Id => "switch";
    public override bool Matches(SmartDevice d) => d.HasSwitch;
    public override IEnumerable<ProductAction> Actions(SmartDevice d)
    {
        bool on = d.SwitchOn == true;
        yield return new(on ? "⏻ Ausschalten" : "⏻ Einschalten", h => h.Confirm($"„{d.DisplayName}“ {(on ? "ausschalten" : "einschalten")}?\n\nAngeschlossene Geräte werden {(on ? "vom Strom getrennt" : "mit Strom versorgt")}.")
            ? h.RunAsync($"{d.DisplayName}: {(on ? "ausgeschaltet" : "eingeschaltet")}", c => c.SetSwitchAsync(d.Ain, !on)) : Task.CompletedTask);
    }
}

public class ThermostatDriver : ProductDriver
{
    public override string Id => "thermostat";
    public override bool Matches(SmartDevice d) => d.HasThermostat;
    public override IEnumerable<ProductAction> Actions(SmartDevice d)
    {
        yield return new("🌡 Temperatur setzen …", h => { h.SetTemperature(d); return Task.CompletedTask; });
        yield return new("❄ Heizung aus (Frostschutz)", h => { h.ThermostatOff(d); return Task.CompletedTask; });
    }
}

/// <summary>Lampen und andere Geräte mit reinem An/Aus (ohne Steckdosen-Funktion).</summary>
public class OnOffDriver : ProductDriver
{
    public override string Id => "onoff";
    public override bool Experimental => true;
    public override bool Matches(SmartDevice d) => d.Caps.HasFlag(Cap.OnOff) && !d.HasSwitch && !d.HasThermostat;
    public override IEnumerable<ProductAction> Actions(SmartDevice d)
    {
        bool on = d.SwitchOn == true;
        yield return new(on ? "💡 Ausschalten" : "💡 Einschalten", h => h.Confirm($"„{d.DisplayName}“ {(on ? "ausschalten" : "einschalten")}?")
            ? h.RunAsync($"{d.DisplayName}: {(on ? "ausgeschaltet" : "eingeschaltet")}", c => c.SetSimpleOnOffAsync(d.Ain, !on)) : Task.CompletedTask);
    }
}

public class DimmerDriver : ProductDriver
{
    public override string Id => "dimmer";
    public override bool Experimental => true;
    public override bool Matches(SmartDevice d) => d.Caps.HasFlag(Cap.Dimmer);
    public override IEnumerable<ProductAction> Actions(SmartDevice d)
    {
        foreach (var p in new[] { 25, 50, 100 })
        {
            var pct = p;
            yield return new($"🔆 Helligkeit {pct} %", h => h.Confirm($"Helligkeit von „{d.DisplayName}“ auf {pct} % setzen?") ? h.RunAsync($"{d.DisplayName}: Helligkeit {pct} %", c => c.SetLevelPercentAsync(d.Ain, pct)) : Task.CompletedTask);
        }
    }
}

public class BlindDriver : ProductDriver
{
    public override string Id => "blind";
    public override bool Experimental => true;
    public override bool Matches(SmartDevice d) => d.Caps.HasFlag(Cap.Blind);
    public override IEnumerable<ProductAction> Actions(SmartDevice d)
    {
        foreach (var (label, target, text) in new[] { ("⬆ Rollladen öffnen", "open", "öffnen"), ("⬇ Rollladen schließen", "close", "schließen"), ("⏹ Rollladen stoppen", "stop", "stoppen") })
        {
            var t = target; var tx = text;
            yield return new(label, h => h.Confirm($"Rollladen „{d.DisplayName}“ {tx}?\n\nPersonen und Gegenstände im Bereich des Rollladens können eingeklemmt werden.") ? h.RunAsync($"{d.DisplayName}: Rollladen {tx}", c => c.SetBlindAsync(d.Ain, t)) : Task.CompletedTask);
        }
    }
}

/// <summary>Register aller Treiber. Hier neue Produktarten eintragen.</summary>
public static class Products
{
    public static readonly List<ProductDriver> Drivers = new()
    {
        new SwitchDriver(), new ThermostatDriver(), new OnOffDriver(), new DimmerDriver(), new BlindDriver(),
    };

    /// <summary>Aktionen für ein Gerät; experimentelle Treiber nur bei eingeschalteter erweiterter Steuerung.</summary>
    public static List<ProductAction> ActionsFor(SmartDevice d, bool experimental) =>
        d.IsPresent ? Drivers.Where(x => (experimental || !x.Experimental) && x.Matches(d)).SelectMany(x => x.Actions(d)).ToList() : new();

    /// <summary>Geräte, für die es keinen Treiber gibt (die App zeigt sie nur an).</summary>
    public static bool HasDriver(SmartDevice d) => Drivers.Any(x => x.Matches(d));
}

/// <summary>Netzwerkprodukte (Repeater, Powerline, weitere FRITZ!Boxen) – bisher nur lesend; hier hängt später eine eigene Steuerung (z. B. Neustart per TR-064) ein.</summary>
public static class NetworkProducts
{
    public static string Describe(MapNode n) => n.Kind switch
    {
        NodeKind.Repeater => "Repeater – nur Anzeige (Steuerung folgt, sobald die App sich an Repeatern anmelden kann)",
        NodeKind.Powerline => "Powerline-Adapter – nur Anzeige",
        NodeKind.Box => "FRITZ!Box",
        _ => "",
    };
}

public partial class MainWindow : IProductHost
{
    bool IProductHost.Confirm(string text) => Confirm(text);

    Task IProductHost.RunAsync(string logText, Func<FritzClient, Task> act) => Safe(async () =>
    {
        if (!NeedClient()) return;
        await act(_client!);
        EventLog.Add("Smart Home", logText, false);
        await Task.Delay(1500); await RefreshAsync();
    });

    void IProductHost.SetTemperature(SmartDevice d) => SetTemperature(d);
    void IProductHost.ThermostatOff(SmartDevice d) => ThermostatOff(d);
}
