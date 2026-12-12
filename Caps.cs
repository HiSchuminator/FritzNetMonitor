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
