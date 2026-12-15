using System.Windows;

namespace FritzNetMonitor;

public partial class MainWindow
{
    SettingsCheckView? _setCheck; DiagView? _diag;

    void InitCheckPages()
    {
        _setCheck = new SettingsCheckView(RunSettingsCheck, AskAi, async () => { if (!AppEnv.Demo && _client != null) { _secAt = default; await RefreshSecurityAsync(); await Task.Delay(400); } });
        SetCheckHost.Content = _setCheck;
        _diag = new DiagView(DiagnoseAsync); DiagHost.Content = _diag;
    }

    List<SettingCheck> RunSettingsCheck() => Extras.Security == null ? new() : SettingsCheck.Run(Extras.Security, _netAll, AppSettingsStore.Current.Cameras);

    /// <summary>Lokale KI (Ollama): erklärt die Prüfergebnisse. Es werden nur die Prüftexte übergeben.</summary>
    async Task AskAi(string facts, Action<string> onText)
    {
        var s = AppSettingsStore.Current;
        if (s.OllamaModel.Length == 0) { onText("Es ist noch kein KI-Modell gewählt. Unter „Analyse → KI-Auswertung“ eines auswählen (Ollama muss installiert sein)."); return; }
        if (!Ollama.IsLocal && MessageBox.Show(this, "Die Ollama-Adresse liegt nicht auf diesem PC. Die Prüftexte (mit Gerätenamen und Adressen) würden dorthin gesendet. Fortfahren?", "KI", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        await Task.Run(() => Ollama.ChatAsync(s.OllamaModel, facts, "Erkläre die Warnungen und Hinweise in Alltagssprache: warum ist es ein Risiko, und was soll ich zuerst tun? Punkte, die als „gewollt markiert“ sind, nur kurz erwähnen. Gib Pfade in der FRITZ!Box nur an, wenn sie in den Daten stehen.", onText, CancellationToken.None, !Hardware.Current.GpuUsable));
    }

    /// <summary>Meldet neu aufgetretene Warnungen (neue Portfreigabe, Fernzugriff an, schwaches WLAN …) einmalig; beim ersten Lauf wird nur der Stand gemerkt.</summary>
    void NotifySettingChanges()
    {
        if (AppEnv.Demo) return;
        try
        {
            foreach (var c in SettingsCheck.NewWarnings(RunSettingsCheck()))
            {
                var first = c.Text.Split('\n')[0];
                EventLog.Add("Sicherheit", $"{c.Title}: {first}", c.Sev == 2);
                Tray.Notify("FRITZ!Box-Einstellung prüfen", $"{c.Title}: {first}", c.Sev == 2);
                AppEnv.Log($"Einstellungen prüfen: neu – {c.Title} (Stufe {c.Sev})");
            }
        }
        catch (Exception ex) { AppEnv.Log("Einstellungen prüfen: " + ex.Message); }
    }
}
