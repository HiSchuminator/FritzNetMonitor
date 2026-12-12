using System.Text.RegularExpressions;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>
/// Verbindungsarten sind datengetrieben: Bekannte Typen haben feste Namen/Farben/Linienstile,
/// unbekannte (neue Firmware, neue Hardware) werden automatisch normalisiert und bekommen
/// eine stabile eigene Farbe und einen eigenen Linienstil.
/// </summary>
public static class ConnTypes
{
    sealed record Def(string Name, string Pattern, string Color, double[]? Dash, double Width, int Order);

    // Reihenfolge = Prüfreihenfolge (spezifisch vor allgemein). Order = Anzeigereihenfolge der Gruppen.
    static readonly List<Def> Known = new()
    {
        new("WLAN", @"wlan|wi-?fi|802\.11|wireless|\b(2[.,]4|5|6) ?ghz", "#0D9488", new[] { 4.0, 3.0 }, 2.2, 1),
        new("Powerline", @"powerline|powerlan|homeplug|\bplc\b|g\.hn|dlan", "#CA8A04", new[] { 6.0, 2.0 }, 2.2, 2),
        new("Zigbee", @"zigbee|han-?fun", "#7C3AED", new[] { 1.0, 3.0 }, 2.6, 3),
        new("DECT", @"\bdect\b|\bule\b", "#EA580C", new[] { 1.0, 3.0 }, 2.6, 4),
        new("Matter/Thread", @"matter|thread", "#DB2777", new[] { 3.0, 2.0, 1.0, 2.0 }, 2.4, 5),
        new("Bluetooth", @"bluetooth|\bble\b", "#0284C7", new[] { 1.0, 2.0 }, 2.4, 6),
        new("Kabel", @"docsis|cable|kabel|coax", "#4B5563", null, 2.6, 7),
        new("Glasfaser", @"fiber|fibre|gpon|ftth|glasfaser|\bont\b", "#059669", null, 2.6, 8),
        new("DSL", @"\bdsl\b|vdsl|adsl", "#92400E", null, 2.6, 9),
        new("Mobilfunk", @"\blte\b|\b5g\b|mobile|cellular|mobilfunk", "#9333EA", new[] { 4.0, 2.0 }, 2.4, 10),
        new("LAN", @"ethernet|\blan\b|\beth\d*\b|gbit|gigabit|wired|rj45|\d+(\.\d+)?\s?g(bit)?e\b", "#2563EB", null, 2.6, 0),
        new("Sonstige", @"^$", "#9CA3AF", new[] { 3.0, 3.0 }, 1.8, 50),
        new("Offline", @"^offline$", "#9CA3AF", new[] { 3.0, 3.0 }, 1.8, 90),
    };

    static readonly Dictionary<string, Def> Dynamic = new(StringComparer.OrdinalIgnoreCase);
    static readonly double[][] DashPool =
    {
        new[] { 5.0, 3.0 }, new[] { 2.0, 2.0 }, new[] { 6.0, 2.0, 1.0, 2.0 }, new[] { 1.0, 4.0 }
    };

    /// <summary>Normalisiert einen beliebigen Roh-Typ auf einen Gruppennamen (leer bleibt leer).</summary>
    public static string Normalize(string? raw)
    {
        raw = (raw ?? "").Trim();
        if (raw.Length == 0) return "";
        foreach (var d in Known)
            if (d.Name != "Sonstige" && Regex.IsMatch(raw, d.Pattern, RegexOptions.IgnoreCase)) return d.Name;

        // Unbekannt: lesbar machen und dynamisch registrieren
        var name = Regex.Replace(raw.Replace('_', ' '), @"\s+", " ").Trim();
        name = char.ToUpperInvariant(name[0]) + name[1..];
        if (!Dynamic.ContainsKey(name))
        {
            int h = StableHash(name);
            Dynamic[name] = new Def(name, "", Hsl(h % 360, 0.62, 0.42), DashPool[h / 7 % DashPool.Length], 2.3, 20 + h % 25);
        }
        return name;
    }

    static Def? Find(string name) =>
        Known.FirstOrDefault(d => d.Name == name) ?? (Dynamic.TryGetValue(name, out var d) ? d : null);

    static Def Fallback => Known.First(d => d.Name == "Sonstige");

    public static (Brush brush, double[]? dash, double width) Style(string name)
    {
        var d = Find(name) ?? Fallback;
        var b = (Brush)new BrushConverter().ConvertFromString(d.Color)!;
        return (b, d.Dash, d.Width);
    }

    public static string ColorHex(string name) => (Find(name) ?? Fallback).Color;
    public static int Order(string name) => (Find(name) ?? Fallback).Order;

    /// <summary>Zeichen für die Legende passend zum Linienstil.</summary>
    public static string Glyph(string name)
    {
        var d = (Find(name) ?? Fallback).Dash;
        return d == null ? "━" : d[0] <= 1.5 ? "┈" : "╍";
    }

    static int StableHash(string s)
    {
        unchecked { int h = 17; foreach (var c in s.ToLowerInvariant()) h = h * 31 + c; return Math.Abs(h == int.MinValue ? 0 : h); }
    }

    static string Hsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x)
        };
        return $"#{(int)((r + m) * 255):X2}{(int)((g + m) * 255):X2}{(int)((b + m) * 255):X2}";
    }
}
