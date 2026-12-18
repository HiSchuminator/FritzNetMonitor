using System.Windows;
using System.Windows.Controls;

namespace FritzNetMonitor;

/// <summary>Zeigt in Kennwortfeldern Punkte, wenn dort schon ein Kennwort gespeichert ist. Ein Klick ins Feld leert die Punkte zum Neueintippen; bleibt das Feld leer, kommen sie zurück.</summary>
public static class SecretDots
{
    public const string Dots = "••••••••";
    public static string Val(PasswordBox pb) => pb.Password == Dots ? "" : pb.Password;
    public static bool Stored(string target) { try { return !SecretStore.IsLocked && !string.IsNullOrEmpty(SecretStore.Read(target)); } catch { return false; } }

    /// <summary>Hinterlegt Punkte (stored = es gibt ein gespeichertes Kennwort) und richtet das Verhalten beim Anklicken ein.</summary>
    public static void Mark(PasswordBox pb, bool stored, string? tip = null)
    {
        if (pb.Tag is not Func<bool> existing)
        {
            bool st = stored; Func<bool> f = () => st; pb.Tag = f;
            pb.GotKeyboardFocus += (_, _) => { if (pb.Password == Dots) pb.Clear(); };
            pb.LostKeyboardFocus += (_, _) => { if (pb.Password.Length == 0 && ((Func<bool>)pb.Tag)()) pb.Password = Dots; };
        }
        else { bool st = stored; pb.Tag = (Func<bool>)(() => st); }
        if (stored) { pb.Password = Dots; pb.ToolTip = tip ?? "Ein Kennwort ist gespeichert (Punkte). Zum Ändern anklicken und neu eintippen."; }
        else { if (pb.Password == Dots) pb.Clear(); pb.ToolTip = null; }
    }
}

static class Dlg
{
    public static Button Btn(string text, bool def = false, bool cancel = false) =>
        new() { Content = text, Padding = new Thickness(14, 5, 14, 5), IsDefault = def, IsCancel = cancel, Margin = new Thickness(8, 0, 0, 0) };

    public static Window Base(Window? owner, string title, double width)
    {
        var w = new Window
        {
            Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen, ShowInTaskbar = false
        };
        if (owner != null) w.Owner = owner;
        return w;
    }

    public static TextBlock Label(string t) => new() { Text = t, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 4, 0, 2) };
}

/// <summary>Eigener Name, Raum und Notiz zu einem Gerät.</summary>
public static class MetaDialog
{
    /// <summary>Ergebnis "Angeschlossen an": "" automatisch, "-" direkt an der Box, sonst Schlüssel des Adapters (nur gültig, wenn Adapter übergeben wurden).</summary>
    public static string? ViaResult;

    public static bool Show(Window owner, string title, string original, ref string alias, ref string room, ref string note, ref bool important, List<(string key, string name)>? adapters = null, string via = "")
    {
        var w = Dlg.Base(owner, "Gerät bearbeiten", 420);
        var a = new TextBox { Text = alias, Padding = new Thickness(6, 4, 6, 4) };
        var r = new ComboBox { IsEditable = true, Text = room, Padding = new Thickness(6, 4, 6, 4) };
        foreach (var x in MetaStore.Rooms()) r.Items.Add(x);
        var n = new TextBox { Text = note, Padding = new Thickness(6, 4, 6, 4), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 15 });
        p.Children.Add(new TextBlock { Text = "Originalname: " + original, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap });
        p.Children.Add(Dlg.Label("Eigener Name (wird in Karte und Listen angezeigt)")); p.Children.Add(a);
        p.Children.Add(Dlg.Label("Raum / Ort")); p.Children.Add(r);
        p.Children.Add(Dlg.Label("Notiz")); p.Children.Add(n);
        ComboBox? via2 = null;
        if (adapters is { Count: > 0 })
        {
            via2 = new ComboBox { Padding = new Thickness(6, 4, 6, 4) };
            via2.Items.Add("Automatisch (laut FRITZ!Box)"); via2.Items.Add("Direkt an der FRITZ!Box");
            foreach (var ad in adapters) via2.Items.Add(ad.name);
            int ix = adapters.FindIndex(x => x.key == via);
            via2.SelectedIndex = via == "-" ? 1 : ix >= 0 ? ix + 2 : 0;
            p.Children.Add(Dlg.Label("Angeschlossen an (Powerline-Adapter / Repeater)")); p.Children.Add(via2);
        }
        var imp = new CheckBox { Content = "★ Wichtiges Gerät (Offline-Meldungen, oben im Verlauf)", IsChecked = important, Margin = new Thickness(0, 10, 0, 0) };
        p.Children.Add(imp);
        p.Children.Add(new TextBlock { Text = "Wird nur lokal auf diesem PC gespeichert.", Foreground = System.Windows.Media.Brushes.Gray, FontSize = 11, Margin = new Thickness(0, 6, 0, 10) });
        var b = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Dlg.Btn("Speichern", def: true); ok.Click += (_, _) => w.DialogResult = true;
        b.Children.Add(Dlg.Btn("Abbrechen", cancel: true)); b.Children.Add(ok);
        p.Children.Add(b);
        w.Content = p; w.Loaded += (_, _) => a.Focus();
        if (w.ShowDialog() != true) return false;
        alias = a.Text.Trim(); room = r.Text.Trim(); note = n.Text.Trim(); important = imp.IsChecked == true;
        if (via2 != null) ViaResult = via2.SelectedIndex == 0 ? "" : via2.SelectedIndex == 1 ? "-" : adapters![via2.SelectedIndex - 2].key;
        return true;
    }
}

public static class Prompt
{
    public static string? Ask(Window owner, string title, string label, string initial)
    {
        var w = Dlg.Base(owner, title, 340);
        var t = new TextBox { Text = initial, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 2, 0, 12) };
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }); p.Children.Add(t);
        var b = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Dlg.Btn("OK", def: true); ok.Click += (_, _) => w.DialogResult = true;
        b.Children.Add(Dlg.Btn("Abbrechen", cancel: true)); b.Children.Add(ok);
        p.Children.Add(b); w.Content = p; w.Loaded += (_, _) => { t.Focus(); t.SelectAll(); };
        return w.ShowDialog() == true ? t.Text.Trim() : null;
    }
}

/// <summary>Auswahl, welche Geräte an einem Powerline-Adapter/Repeater hängen (auch ausgeschaltete wie ein NAS).</summary>
public static class AssignDialog
{
    /// <summary>Gibt je Gerät-Schlüssel an, ob es an den Adapter gehört; null bei Abbruch.</summary>
    public static Dictionary<string, bool>? Show(Window owner, string adapterName, List<(string key, string name, bool online, bool assigned)> devices)
    {
        var w = Dlg.Base(owner, "Geräte zuordnen", 460);
        var list = new StackPanel();
        var boxes = new List<(string key, CheckBox cb)>();
        foreach (var dv in devices.OrderByDescending(x => x.assigned).ThenBy(x => x.name, StringComparer.OrdinalIgnoreCase))
        {
            var cb = new CheckBox { Content = dv.name + (dv.online ? "" : "  (offline)"), IsChecked = dv.assigned, Margin = new Thickness(0, 2, 0, 2) };
            list.Children.Add(cb); boxes.Add((dv.key, cb));
        }
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = "Geräte an „" + adapterName + "“", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 4) });
        p.Children.Add(new TextBlock { Text = "Markieren Sie die Geräte, die an der LAN-Buchse dieses Geräts hängen. Das gilt auch, wenn sie gerade ausgeschaltet sind – sie erscheinen dann grau auf der Karte.", TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 0, 0, 8) });
        p.Children.Add(new ScrollViewer { Content = list, MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var b = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var ok = Dlg.Btn("Speichern", def: true); ok.Click += (_, _) => w.DialogResult = true;
        b.Children.Add(Dlg.Btn("Abbrechen", cancel: true)); b.Children.Add(ok); p.Children.Add(b);
        w.Content = p;
        if (w.ShowDialog() != true) return null;
        return boxes.ToDictionary(x => x.key, x => x.cb.IsChecked == true);
    }
}
