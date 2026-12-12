using System.Windows;
using System.IO;
using System.Text;

namespace FritzNetMonitor;

/// <summary>Vollständiger Schreibtest am echten Heizkörperregler. Aufruf per Heizung-Seite („Vollständiger Schreibtest …“, mit Rückfrage)
/// oder per --heat-write-test (nur auf ausdrückliche Anweisung; Ergebnis in heat-write-test.txt).
/// Geprüft werden Soll setzen, Heizung aus, Boost, Lüften und ein Heizprofil samt „Zurück“, jeweils über die Box. Am Ende wird der Ausgangszustand wiederhergestellt.</summary>
public partial class MainWindow
{
    async Task<(bool ok, string log)> HeatWriteTestCoreAsync()
    {
        var sb = new StringBuilder(); bool ok = true;
        void L(string s) => sb.AppendLine(s);
        void Step(string t, bool good) { L((good ? "✔ " : "✘ ") + t); ok &= good; }
        string T(double? v) => v is double x ? x.ToString("0.#") + " °C" : "aus";
        SmartDevice? dev = null;
        async Task<SmartDevice?> Fresh() { await Task.Delay(5000); return (await _client!.GetSmartDevicesAsync()).FirstOrDefault(x => x.Ain == dev!.Ain); }
        var s = AppSettingsStore.Current; var prevMap = s.HeatPrevious; var prevAt = s.HeatPreviousAt;
        try
        {
            var all = await _client!.GetSmartDevicesAsync();
            dev = all.FirstOrDefault(d => d.IsPresent && d.HasThermostat);
            if (dev == null) { L("Kein erreichbarer Regler gefunden."); return (false, sb.ToString()); }
            var oldSoll = dev.TSoll; bool oldBoost = dev.Boost, oldWin = dev.WindowOpen;
            L($"Ausgangszustand: Soll {T(oldSoll)}, Ist {dev.TIst?.ToString("0.0")} °C, Boost {oldBoost}, Fenster offen {oldWin}");
            if (oldBoost || oldWin) { L("Boost oder Lüften ist bereits aktiv – Test abgebrochen, um nichts zu stören."); return (false, sb.ToString()); }
            try
            {
                double test = oldSoll == 18 ? 19 : 18;
                await _client.SetThermostatAsync(dev.Ain, test); var a = await Fresh();
                Step($"Soll {T(test)} setzen → Box meldet {T(a?.TSoll)}", a?.TSoll == test);

                await _client.SetThermostatAsync(dev.Ain, null); a = await Fresh();
                Step($"Heizung aus (Frostschutz) → Box meldet {T(a?.TSoll)}", a != null && a.TSoll == null);

                await _client.SetBoostAsync(dev.Ain, 5); a = await Fresh();
                Step($"Boost 5 min an → Box meldet Boost {(a?.Boost == true ? "aktiv" : "nicht aktiv")}", a?.Boost == true);
                await _client.SetBoostAsync(dev.Ain, 0); a = await Fresh();
                Step($"Boost beenden → Box meldet Boost {(a?.Boost == true ? "aktiv" : "nicht aktiv")}", a?.Boost == false);

                await _client.SetWindowOpenAsync(dev.Ain, 5); a = await Fresh();
                Step($"Lüften 5 min an → Box meldet Fenster {(a?.WindowOpen == true ? "offen" : "nicht offen")}", a?.WindowOpen == true);
                await _client.SetWindowOpenAsync(dev.Ain, 0); a = await Fresh();
                Step($"Lüften beenden → Box meldet Fenster {(a?.WindowOpen == true ? "offen" : "nicht offen")}", a?.WindowOpen == false);

                // Heizprofil wie in der App: Stand merken, Profiltemperatur setzen, mit „Zurück“ wiederherstellen
                await _client.SetThermostatAsync(dev.Ain, oldSoll);   // zunächst Ausgangsstand (Basis für „Zurück“)
                var cur = (await _client.GetSmartDevicesAsync()).Where(x => x.Ain == dev.Ain).ToList();
                HeatProfile.Remember(cur);
                double pt = HeatProfile.Temp("Abwesend"); if (pt == oldSoll) pt += 1;
                await _client.SetThermostatAsync(dev.Ain, pt); a = await Fresh();
                Step($"Heizprofil „Abwesend“ ({T(pt)}) anwenden → Box meldet {T(a?.TSoll)}", a?.TSoll == pt);
                await _client.SetThermostatAsync(dev.Ain, s.HeatPrevious.TryGetValue(dev.Ain, out var pv) ? pv : oldSoll); a = await Fresh();
                Step($"Profil „Zurück“ → Box meldet {T(a?.TSoll)}", a?.TSoll == oldSoll);
            }
            catch (Exception ex) { Step("Ausnahme: " + ex.Message, false); }
            finally
            {
                try
                {
                    try { await _client!.SetBoostAsync(dev.Ain, 0); } catch { }
                    try { await _client!.SetWindowOpenAsync(dev.Ain, 0); } catch { }
                    await _client!.SetThermostatAsync(dev.Ain, oldSoll); var b = await Fresh();
                    Step($"Ausgangszustand {T(oldSoll)} wiederhergestellt → Box meldet {T(b?.TSoll)}, Boost {(b?.Boost == true ? "an" : "aus")}, Fenster {(b?.WindowOpen == true ? "offen" : "zu")}", b?.TSoll == oldSoll && b?.Boost == false && b?.WindowOpen == false);
                }
                catch (Exception ex) { Step("WIEDERHERSTELLEN FEHLGESCHLAGEN: " + ex.Message + " – bitte die Soll-Temperatur am Regler prüfen!", false); }
            }
        }
        catch (Exception ex) { L("Fehler: " + ex.Message); ok = false; }
        finally { s.HeatPrevious = prevMap; s.HeatPreviousAt = prevAt; AppSettingsStore.Save(); }
        L(ok ? "Ergebnis: bestanden" : "Ergebnis: NICHT bestanden");
        return (ok, sb.ToString());
    }

    /// <summary>Per Knopf auf der Heizung-Seite.</summary>
    void FullHeatTest() => _ = Safe(async () =>
    {
        if (!NeedClient()) return;
        if (!Confirm("Vollständiger Schreibtest am ersten erreichbaren Heizkörperregler:\n\n• Soll-Temperatur setzen, Heizung aus, Boost, Lüften und ein Heizprofil werden nacheinander kurz geschaltet und über die FRITZ!Box geprüft\n• danach wird der alte Zustand wiederhergestellt\n\nDer Test dauert etwa 1 Minute; der Raum kann dabei kurz aufheizen oder auskühlen. Starten?")) return;
        var (ok, log) = await HeatWriteTestCoreAsync();
        EventLog.Add("Smart Home", "Schreibtest Heizung: " + (ok ? "bestanden" : "FEHLGESCHLAGEN"), !ok);
        MessageBox.Show(this, log, "Vollständiger Schreibtest");
        await RefreshAsync();
    });

    /// <summary>Per Startparameter --heat-write-test.</summary>
    async Task HeatWriteTestAsync()
    {
        var (_, log) = await HeatWriteTestCoreAsync();
        File.WriteAllText(Path.Combine(AppEnv.Dir, "heat-write-test.txt"), $"Heizungs-Schreibtest {DateTime.Now:dd.MM.yyyy HH:mm}\r\n" + log, new UTF8Encoding(true));
        Tray.Exiting = true; System.Windows.Application.Current.Shutdown();
    }
}
