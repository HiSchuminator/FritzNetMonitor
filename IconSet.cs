using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FritzNetMonitor;

/// <summary>Moderne Linien-Icons (24x24-Raster) als Vektorgrafik, dargestellt in farbigen Abzeichen.</summary>
public static class IconSet
{
    static readonly Dictionary<string, string> Paths = new()
    {
        ["box"] = "M4,14 h16 a2,2 0 0 1 2,2 v3 a2,2 0 0 1 -2,2 h-16 a2,2 0 0 1 -2,-2 v-3 a2,2 0 0 1 2,-2 z M7,14 V6 M17,14 V6 M6,17.5 h.01 M10,17.5 h.01 M7,3 v.01 M17,3 v.01",
        ["repeater"] = "M12,19 h.01 M8.5,15.5 a5,5 0 0 1 7,0 M5,12 a10,10 0 0 1 14,0 M1.5,8.5 a15,15 0 0 1 21,0",
        ["powerline"] = "M9,2 v5 M15,2 v5 M6,7 h12 v3 a6,6 0 0 1 -12,0 z M12,16 v6",
        ["desktop"] = "M4,4 h16 a1,1 0 0 1 1,1 v10 a1,1 0 0 1 -1,1 h-16 a1,1 0 0 1 -1,-1 v-10 a1,1 0 0 1 1,-1 z M8,21 h8 M12,16 v5",
        ["laptop"] = "M5,5 h14 a1,1 0 0 1 1,1 v9 h-16 v-9 a1,1 0 0 1 1,-1 z M2,19 h20 M2,19 l1,-4 M22,19 l-1,-4",
        ["phone"] = "M8,2 h8 a2,2 0 0 1 2,2 v16 a2,2 0 0 1 -2,2 h-8 a2,2 0 0 1 -2,-2 v-16 a2,2 0 0 1 2,-2 z M11,18.5 h2",
        ["tv"] = "M4,6 h16 a1,1 0 0 1 1,1 v10 a1,1 0 0 1 -1,1 h-16 a1,1 0 0 1 -1,-1 v-10 a1,1 0 0 1 1,-1 z M8,21 h8 M9,2.5 l3,3.5 l3,-3.5",
        ["printer"] = "M7,9 V3 h10 v6 M7,18 h-2 a2,2 0 0 1 -2,-2 v-5 a2,2 0 0 1 2,-2 h14 a2,2 0 0 1 2,2 v5 a2,2 0 0 1 -2,2 h-2 M7,14 h10 v7 h-10 z",
        ["nas"] = "M4,4 h16 a1,1 0 0 1 1,1 v5 a1,1 0 0 1 -1,1 h-16 a1,1 0 0 1 -1,-1 v-5 a1,1 0 0 1 1,-1 z M4,13 h16 a1,1 0 0 1 1,1 v5 a1,1 0 0 1 -1,1 h-16 a1,1 0 0 1 -1,-1 v-5 a1,1 0 0 1 1,-1 z M7,7.5 h.01 M7,16.5 h.01 M11,7.5 h6 M11,16.5 h6",
        ["camera"] = "M3,7 h11 a1,1 0 0 1 1,1 v8 a1,1 0 0 1 -1,1 h-11 a1,1 0 0 1 -1,-1 v-8 a1,1 0 0 1 1,-1 z M15,10.5 l6,-3 v9 l-6,-3",
        ["speaker"] = "M7,2 h10 a1,1 0 0 1 1,1 v18 a1,1 0 0 1 -1,1 h-10 a1,1 0 0 1 -1,-1 v-18 a1,1 0 0 1 1,-1 z M12,7 h.01 M12,18 a3.5,3.5 0 1 0 0.01,0 z",
        ["bulb"] = "M9,18 h6 M10,21.5 h4 M12,2.5 a6.5,6.5 0 0 0 -4,11.6 c.9,.8 1.2,1.6 1.2,2.4 h5.6 c0,-.8 .3,-1.6 1.2,-2.4 A6.5,6.5 0 0 0 12,2.5 z",
        ["thermo"] = "M10,14.5 V5 a2,2 0 0 1 4,0 v9.5 a4,4 0 1 1 -4,0 z M12,11 v5",
        ["socket"] = "M5,3 h14 a1,1 0 0 1 1,1 v16 a1,1 0 0 1 -1,1 h-14 a1,1 0 0 1 -1,-1 v-16 a1,1 0 0 1 1,-1 z M9,9 v2.5 M15,9 v2.5 M9,16 a3,3 0 0 0 6,0",
        ["sensor"] = "M5,3 h10 v18 h-10 z M15,3 l4,2 v14 l-4,2 M11.5,12 h.01",
        ["button"] = "M12,3 a9,9 0 1 0 0.01,0 z M12,12 h.01",
        ["chip"] = "M7,7 h10 v10 h-10 z M10,3 v4 M14,3 v4 M10,17 v4 M14,17 v4 M3,10 h4 M3,14 h4 M17,10 h4 M17,14 h4",
    };

    static readonly Dictionary<string, Geometry> Cache = new();

    static Geometry Geo(string key)
    {
        if (!Cache.TryGetValue(key, out var g))
        {
            g = Geometry.Parse(Paths[key]);
            g.Freeze();
            Cache[key] = g;
        }
        return g;
    }

    static bool M(string s, string pattern) => Regex.IsMatch(s, pattern, RegexOptions.IgnoreCase);

    public static string Key(MapNode n)
    {
        switch (n.Kind)
        {
            case NodeKind.Box: return "box";
            case NodeKind.Repeater: return "repeater";
            case NodeKind.Powerline: return "powerline";
            case NodeKind.Zigbee:
            case NodeKind.Dect:
                var t = (n.Smart?.Type ?? "") + " " + n.Name;
                if (M(t, "heizk|thermostat|heizung")) return "thermo";
                if (M(t, "steckdose|switch|schalt")) return "socket";
                if (M(t, "lampe|licht|leuchte|bulb")) return "bulb";
                if (M(t, "kontakt|alarm|fenster|tür|bewegung|sensor")) return "sensor";
                if (M(t, "taster|button")) return "button";
                return "chip";
        }
        var s = n.Name + " " + n.Model;
        if (M(s, @"iphone|ipad|android|galaxy|pixel|phone|handy|tablet|\bs\d{2}\b|\bsm-|oneplus|xiaomi|redmi|huawei|oppo")) return "phone";
        if (M(s, @"\btv\b|fire-?tv|roku|chromecast|apple-?tv|bravia|smart-?tv")) return "tv";
        if (M(s, "drucker|printer|brother|canon|epson|\\bhp-|laserjet")) return "printer";
        if (M(s, "nas|synology|diskstation|qnap|storage")) return "nas";
        if (M(s, "cam|kamera|ring|reolink|eufy")) return "camera";
        if (M(s, "sonos|echo|speaker|lautsprecher|homepod")) return "speaker";
        if (M(s, "laptop|notebook|book|surface|thinkpad")) return "laptop";
        if (M(s, "desktop|\\bpc\\b|-pc|workstation")) return "desktop";
        return "chip";
    }

    /// <summary>Farbiges Abzeichen mit Linien-Icon.</summary>
    public static FrameworkElement Badge(MapNode n, double size = 38)
    {
        (string bg, string fg) = n.Kind switch
        {
            NodeKind.Box => ("#33FFFFFF", "#FFFFFF"),
            NodeKind.Repeater => ("#DBEAFE", "#2563EB"),
            NodeKind.Powerline => ("#FEF08A", "#A16207"),
            NodeKind.Zigbee => ("#EDE9FE", "#7C3AED"),
            NodeKind.Dect => ("#FFEDD5", "#EA580C"),
            _ => ("#F1F5F9", "#475569"),
        };
        var conv = new BrushConverter();
        var path = new Path
        {
            Data = Geo(Key(n)), Stroke = (Brush)conv.ConvertFromString(fg)!, StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Width = 24, Height = 24, Fill = Brushes.Transparent
        };
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.28),
            Background = (Brush)conv.ConvertFromString(bg)!,
            Child = new Viewbox { Width = size * 0.58, Height = size * 0.58, Child = path },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
    }
}
