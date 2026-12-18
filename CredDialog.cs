using System.Windows;
using System.Windows.Controls;

namespace FritzNetMonitor;

/// <summary>Kleiner Dialog für Benutzer/Kennwort eines Geräts. Result: Save, Delete oder Cancel.</summary>
public class CredDialog : Window
{
    readonly TextBox _user = new() { Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 2, 0, 8) };
    readonly PasswordBox _pw = new() { Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 2, 0, 12) };
    public string User => _user.Text.Trim();
    public string Password => SecretDots.Val(_pw);     // leer = bisheriges Kennwort behalten
    readonly bool _had;
    public bool Deleted { get; private set; }

    public CredDialog(string deviceName, string existingUser, bool hasExisting)
    {
        Title = "Zugangsdaten für Freigaben";
        Width = 380; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _user.Text = existingUser; _had = hasExisting; SecretDots.Mark(_pw, hasExisting);

        var save = new Button { Content = "Speichern", Padding = new Thickness(14, 5, 14, 5), IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
        save.Click += (_, _) =>
        {
            if (User.Length == 0 || (Password.Length == 0 && !_had)) { MessageBox.Show(this, "Benutzer und Kennwort angeben."); return; }
            DialogResult = true;
        };
        var cancel = new Button { Content = "Abbrechen", Padding = new Thickness(14, 5, 14, 5), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = deviceName, FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 2) });
        panel.Children.Add(new TextBlock
        {
            Text = "Diese Anmeldung wird nur für die Dateifreigaben dieses Geräts verwendet (z. B. NAS). Das Kennwort wird Windows-verschlüsselt gespeichert.",
            TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 0, 0, 10)
        });
        panel.Children.Add(new TextBlock { Text = "Benutzer" });
        panel.Children.Add(_user);
        panel.Children.Add(new TextBlock { Text = "Kennwort" });
        panel.Children.Add(_pw);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (hasExisting)
        {
            var del = new Button { Content = "Löschen", Padding = new Thickness(14, 5, 14, 5) };
            del.Click += (_, _) => { Deleted = true; DialogResult = true; };
            buttons.Children.Add(del);
        }
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => _user.Focus();
    }
}
