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
    // ---------- Heizkörperregler: Soll-Temperatur (Detailbereich und Rechtsklick auf der Karte) ----------
    void SetTemperature(SmartDevice s) => _ = Safe(async () =>
    {
        if (!NeedClient()) return;
        var txt = Prompt.Ask(this, "Soll-Temperatur", $"Soll-Temperatur für „{s.DisplayName}“ in °C (8 – 28):", s.TSoll?.ToString("0.0") ?? "20");
        if (txt == null) return;
        if (!double.TryParse(txt.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) || t < 8 || t > 28)
        { MessageBox.Show(this, "Bitte einen Wert zwischen 8 und 28 °C eingeben."); return; }
        if (!Confirm($"Soll-Temperatur von „{s.DisplayName}“ auf {t:0.0} °C setzen?")) return;
        await _client!.SetThermostatAsync(s.Ain, t);
        EventLog.Add("Smart Home", $"{s.DisplayName}: Soll-Temperatur auf {t:0.0} °C gesetzt", false);
        await Task.Delay(1500);
        await RefreshAsync();
    });

    void ThermostatOff(SmartDevice s) => _ = Safe(async () =>
    {
        if (!NeedClient()) return;
        if (!Confirm($"Heizung „{s.DisplayName}“ ausschalten (Frostschutz)?\n\nDer Raum kühlt dann aus; zum Heizen die Soll-Temperatur wieder setzen.")) return;
        await _client!.SetThermostatAsync(s.Ain, null);
        EventLog.Add("Smart Home", $"{s.DisplayName}: Heizung ausgeschaltet", false);
        await Task.Delay(1500);
        await RefreshAsync();
    });
}
