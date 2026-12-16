using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FritzNetMonitor;

public partial class MainWindow
{
    // ================= Mehrere FRITZ!Boxen =================
    /// <summary>Anzeigename der Box: eigener Name, sonst Modell aus dem Mesh, sonst Profilname bzw. "FRITZ!Box".</summary>
    string BoxDisplayName()
    {
        var own = AppSettingsStore.Current.BoxName.Trim();
        if (own.Length > 0) return own;
        var mm = _meshJson == null ? null : System.Text.RegularExpressions.Regex.Match(_meshJson, "\"device_model\"\\s*:\\s*\"(FRITZ!Box[^\"]*)\"");
        if (mm is { Success: true }) return mm.Groups[1].Value;
        return AppEnv.Profile.Length > 0 ? AppEnv.Profile : "FRITZ!Box";
    }

    void UpdateBoxButton()
    {
        var n = BoxDisplayName();
        BoxButton.Content = new TextBlock { Text = "📡  " + n + " ▾", TextTrimming = TextTrimming.CharacterEllipsis };
        BoxButton.ToolTip = n + (_host != null && _host.Length > 0 ? " (" + _host + ")" : "") + " – Box wechseln oder umbenennen";
    }

    void Box_Click(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = BoxButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        string cur = AppEnv.Profile.Length == 0 ? "Standard" : AppEnv.Profile;
        m.Items.Add(new MenuItem { Header = "Aktuell: " + BoxDisplayName() + " (" + _host + ")", IsEnabled = false });
        var ren = new MenuItem { Header = "Box umbenennen …" };
        ren.Click += (_, _) =>
        {
            var nn = Prompt.Ask(this, "Box umbenennen", "Anzeigename dieser FRITZ!Box (leer = automatisch):", AppSettingsStore.Current.BoxName);
            if (nn == null) return;
            AppSettingsStore.Current.BoxName = nn.Trim(); AppSettingsStore.Save(); UpdateBoxButton();
        };
        m.Items.Add(ren);
        var ov = new MenuItem { Header = "Alle Boxen im Überblick …" };
        ov.Click += (_, _) => BoxOverview.Show(this);
        m.Items.Add(ov);
        m.Items.Add(new Separator());
        if (AppEnv.Profile.Length > 0)
        { var mi = new MenuItem { Header = "Standard-Box öffnen" }; mi.Click += (_, _) => Profiles.Open(""); m.Items.Add(mi); }
        foreach (var p in Profiles.Load().Where(x => !x.Equals(AppEnv.Profile, StringComparison.OrdinalIgnoreCase)))
        { var name = p; var mi = new MenuItem { Header = name + " öffnen" }; mi.Click += (_, _) => Profiles.Open(name); m.Items.Add(mi); }
        m.Items.Add(new Separator());
        var add = new MenuItem { Header = "Weitere FRITZ!Box hinzufügen …" };
        add.Click += (_, _) =>
        {
            var name = Prompt.Ask(this, "Weitere FRITZ!Box", "Name für die neue Box (z. B. Büro oder Ferienhaus):", "");
            if (string.IsNullOrWhiteSpace(name)) return;
            name = new string(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').ToArray()).Trim();
            if (name.Length == 0) return;
            Profiles.Add(name); Profiles.Open(name);
        };
        m.Items.Add(add);
        if (AppEnv.Profile.Length > 0)
        {
            var rm = new MenuItem { Header = "Dieses Profil aus der Liste entfernen" };
            rm.Click += (_, _) =>
            {
                if (!Confirm($"Profil „{AppEnv.Profile}“ aus der Liste entfernen?\n\nDie gespeicherten Daten bleiben auf dem PC erhalten und können im Ordner %AppData%\\FritzNetMonitor\\profiles gelöscht werden.")) return;
                Profiles.Remove(AppEnv.Profile);
            };
            m.Items.Add(rm);
        }
        m.Items.Add(new Separator());
        var wd = new MenuItem { Header = _widget != null ? "Desktop-Widget ausblenden" : "Desktop-Widget anzeigen" };
        wd.Click += (_, _) => Widget_Click(this, new RoutedEventArgs());
        m.Items.Add(wd);
        var sec = new MenuItem { Header = SecretStore.MasterEnabled ? "🔒 Sicherheit: Master-Kennwort aktiv …" : "🔓 Sicherheit: Master-Kennwort …" };
        sec.Click += (_, _) => Security_Click(this, new RoutedEventArgs());
        m.Items.Add(sec);
        m.Items.Add(new Separator());
        var lo = new MenuItem { Header = "⎋ Abmelden" };
        lo.Click += (_, _) => Logout_Click(this, new RoutedEventArgs());
        m.Items.Add(lo);
        m.IsOpen = true;
    }
}
