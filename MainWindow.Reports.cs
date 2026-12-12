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
    // ================= Provider-Bericht =================
    void ProviderReport_Click()
    {
        var prev = DateTime.Now.AddMonths(-1);
        var a = MessageBox.Show(this, $"Provider-Bericht für {prev:MMMM yyyy} (Vormonat) erstellen?\n\nJa = Vormonat, Nein = laufender Monat ({DateTime.Now:MMMM yyyy}).", "Provider-Bericht", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (a == MessageBoxResult.Cancel) return;
        var d = a == MessageBoxResult.Yes ? prev : DateTime.Now;
        try
        {
            var file = ProviderReport.Save(d.Year, d.Month, _host);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
            _ = OfferPdfAsync(file);
        }
        catch (Exception ex) { MessageBox.Show(this, "Der Bericht konnte nicht erstellt werden: " + ex.Message); }
    }

    /// <summary>Zum Monatswechsel den Bericht des Vormonats automatisch speichern.</summary>
    void AutoProviderReportIfDue()
    {
        var s = AppSettingsStore.Current;
        if (_demo || !s.AutoProviderReport) return;
        var prev = DateTime.Now.AddMonths(-1); var key = prev.ToString("yyyy-MM");
        if (s.LastProviderReport.Length == 0) { s.LastProviderReport = key; AppSettingsStore.Save(); return; }   // erster Start: ab dem nächsten Monatswechsel
        if (string.CompareOrdinal(s.LastProviderReport, key) >= 0) return;
        try
        {
            var file = ProviderReport.Save(prev.Year, prev.Month, _host);
            s.LastProviderReport = key; AppSettingsStore.Save();
            Tray.Notify("Provider-Bericht gespeichert", $"{prev:MMMM yyyy}: {file}");
        }
        catch (Exception ex) { AppEnv.Log("Provider-Bericht: " + ex.Message); }
    }

    // ================= Wochenbericht =================
    void AutoReportIfDue()
    {
        var s = AppSettingsStore.Current;
        if (_demo || !s.AutoReport) return;
        if (s.LastReport == default) { s.LastReport = DateTime.Now; AppSettingsStore.Save(); return; }   // erster Start: Zeitraum beginnt jetzt
        if (DateTime.Now - s.LastReport < TimeSpan.FromDays(7)) return;
        try
        {
            var dir = s.ReportDir.Length > 0 ? s.ReportDir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FritzNetMonitor-Berichte");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"Netzwerkbericht_{(AppEnv.Profile.Length > 0 ? AppEnv.Profile + "_" : "")}{DateTime.Now:yyyyMMdd}.html");
            WriteHtml(file);
            s.LastReport = DateTime.Now; AppSettingsStore.Save();
            Tray.Notify("Wochenbericht gespeichert", file);
        }
        catch (Exception ex) { AppEnv.Log("Wochenbericht: " + ex.Message); }
    }
}
