using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>Einheitliche Chips für alle Filter- und Auswahlleisten: ein- und ausschaltbar (Mehrfachauswahl) oder als Gruppe mit genau einer Auswahl (Zeitraum, Ansicht).</summary>
public static class Chips
{
    static ControlTemplate Template(string? hex)
    {
        var on = hex == null
            ? "<Setter TargetName='b' Property='Background' Value='{DynamicResource Sel}'/><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource Accent}'/><Setter Property='Foreground' Value='{DynamicResource Accent}'/><Setter Property='FontWeight' Value='SemiBold'/>"
            : "<Setter TargetName='b' Property='Background' Value='{DynamicResource Sel}'/><Setter TargetName='b' Property='BorderBrush' Value='" + hex + "'/><Setter TargetName='b' Property='Opacity' Value='1'/><Setter Property='FontWeight' Value='SemiBold'/>";
        var off = hex == null ? "" : " Opacity='0.55'";
        return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ToggleButton'>" +
            "<Border x:Name='b' CornerRadius='14' Padding='12,3' BorderThickness='1' BorderBrush='Transparent' Background='{DynamicResource GhostBg}'" + off + "><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
            "<ControlTemplate.Triggers><Trigger Property='IsChecked' Value='True'>" + on + "</Trigger>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
    }

    /// <summary>Ein Chip. Mit <paramref name="colorHex"/> in der Farbe einer Verbindungsart, sonst im Standard-Blau.</summary>
    public static ToggleButton Make(string label, bool on, Action<bool>? changed = null, string? colorHex = null, string? tip = null)
    {
        var tb = new ToggleButton
        {
            Content = label, IsChecked = on, Margin = new Thickness(0, 0, 6, 6), FontSize = 12.5, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = tip,
            Foreground = colorHex != null ? (Brush)new BrushConverter().ConvertFromString(colorHex)! : (Brush)Application.Current.FindResource("Text"),
            Template = Template(colorHex)
        };
        if (changed != null) { tb.Checked += (_, _) => changed(true); tb.Unchecked += (_, _) => changed(false); }
        return tb;
    }

    /// <summary>Gruppe mit genau einer Auswahl (wie ein Umschalter): Zeitraum, Ansicht, Intervall.</summary>
    public static WrapPanel Segment(IReadOnlyList<string> labels, int selected, Action<int> changed, string? tip = null)
    {
        var p = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var all = new List<ToggleButton>(); bool busy = false;
        for (int i = 0; i < labels.Count; i++)
        {
            int idx = i; var tb = Make(labels[i], i == selected, null, null, tip);
            tb.Checked += (_, _) => { if (busy) return; busy = true; foreach (var o in all) if (o != tb) o.IsChecked = false; busy = false; changed(idx); };
            tb.Unchecked += (_, _) => { if (!busy && all.All(o => o.IsChecked != true)) { busy = true; tb.IsChecked = true; busy = false; } };   // immer eine Auswahl behalten
            all.Add(tb); p.Children.Add(tb);
        }
        return p;
    }

    /// <summary>Stellt die Auswahl einer Segment-Gruppe von außen um (ohne das Ereignis auszulösen).</summary>
    public static void Select(WrapPanel seg, int index)
    {
        for (int i = 0; i < seg.Children.Count; i++) if (seg.Children[i] is ToggleButton t) t.IsChecked = i == index;
    }
}
