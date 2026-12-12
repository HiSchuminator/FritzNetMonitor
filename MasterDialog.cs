using System.Windows;
using System.Windows.Controls;

namespace FritzNetMonitor;

public enum MasterResult { Cancel, Unlocked, Reset, Set, Removed }

/// <summary>Entsperren beim Start oder Master-Kennwort einrichten/entfernen.</summary>
public class MasterDialog : Window
{
    readonly PasswordBox _pw1 = new() { Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 4, 0, 10) };
    readonly PasswordBox _pw2 = new() { Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 4, 0, 10) };
    readonly TextBlock _error = new() { Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    public MasterResult Result { get; private set; } = MasterResult.Cancel;

    static Button Btn(string text, bool primary = true, bool def = false) =>
        new() { Content = text, Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(8, 0, 0, 0), IsDefault = def,
                Style = primary ? null : (Style)Application.Current.FindResource("Ghost") };

    MasterDialog(string title)
    {
        Title = title; Width = 400; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (System.Windows.Media.Brush)Application.Current.FindResource("Bg");
    }

    static StackPanel Header(string head, string text)
    {
        var p = new StackPanel { Margin = new Thickness(22) };
        p.Children.Add(new TextBlock { Text = head, FontSize = 18, FontWeight = FontWeights.SemiBold });
        p.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 4, 0, 14) });
        return p;
    }

    // ----- Entsperren -----
    public static MasterResult ShowUnlock(Window? owner)
    {
        var d = new MasterDialog("Entsperren") { Owner = owner };
        var p = Header("Gespeicherte Zugangsdaten entsperren", "Bitte das Master-Kennwort eingeben.");
        p.Children.Add(d._pw1); p.Children.Add(d._error);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var forgot = Btn("Vergessen …", false);
        forgot.Click += (_, _) =>
        {
            if (MessageBox.Show(d, "Alle gespeicherten Kennwörter (FRITZ!Box und Geräte) werden gelöscht. Fortfahren?",
                "Master-Kennwort vergessen", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            SecretStore.ResetAll(); d.Result = MasterResult.Reset; d.DialogResult = true;
        };
        var cancel = Btn("Überspringen", false); cancel.IsCancel = true;
        var ok = Btn("Entsperren", true, true);
        ok.Click += (_, _) =>
        {
            if (SecretStore.Unlock(d._pw1.Password)) { d.Result = MasterResult.Unlocked; d.DialogResult = true; }
            else { d._error.Text = "Falsches Master-Kennwort."; d._pw1.Clear(); d._pw1.Focus(); }
        };
        row.Children.Add(forgot); row.Children.Add(cancel); row.Children.Add(ok);
        p.Children.Add(row); d.Content = p;
        d.Loaded += (_, _) => d._pw1.Focus();
        d.ShowDialog();
        return d.Result;
    }

    // ----- Einrichten / Ändern / Entfernen -----
    public static MasterResult ShowSetup(Window owner, bool enabled)
    {
        var d = new MasterDialog("Sicherheit") { Owner = owner };
        var p = Header(enabled ? "Master-Kennwort ändern" : "Master-Kennwort einrichten",
            "Gespeicherte Kennwörter werden zusätzlich verschlüsselt und beim Start erst nach Eingabe freigegeben. " +
            "Ohne das Master-Kennwort sind sie nicht wiederherstellbar.");
        p.Children.Add(new TextBlock { Text = enabled ? "Neues Master-Kennwort (mind. 8 Zeichen)" : "Master-Kennwort (mind. 8 Zeichen)", FontSize = 12, Foreground = System.Windows.Media.Brushes.Gray });
        p.Children.Add(d._pw1);
        p.Children.Add(new TextBlock { Text = "Wiederholen", FontSize = 12, Foreground = System.Windows.Media.Brushes.Gray });
        p.Children.Add(d._pw2); p.Children.Add(d._error);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (enabled)
        {
            var remove = Btn("Entfernen", false);
            remove.Click += (_, _) => { d.Result = MasterResult.Removed; d.DialogResult = true; };
            row.Children.Add(remove);
        }
        var cancel = Btn("Abbrechen", false); cancel.IsCancel = true;
        var save = Btn("Speichern", true, true);
        save.Click += (_, _) =>
        {
            if (d._pw1.Password.Length < 8) { d._error.Text = "Mindestens 8 Zeichen."; return; }
            if (d._pw1.Password != d._pw2.Password) { d._error.Text = "Die Kennwörter stimmen nicht überein."; return; }
            d.Result = MasterResult.Set; d.DialogResult = true;
        };
        row.Children.Add(cancel); row.Children.Add(save);
        p.Children.Add(row); d.Content = p;
        d.Loaded += (_, _) => d._pw1.Focus();
        d.ShowDialog();
        if (d.Result == MasterResult.Set) SecretStore.EnableOrChange(d._pw1.Password);
        else if (d.Result == MasterResult.Removed) SecretStore.Disable();
        return d.Result;
    }
}
