using System.Text.Json;
using Android.App;
using Android.Graphics;
using Android.Views;
using Android.Widget;

namespace FritzNetMonitor.Droid;

/// <summary>Ansicht des NAS-Dienstes (Dauerüberwachung rund um die Uhr) und der Meldungen der Hintergrundprüfung auf dem Handy.</summary>
public partial class MainActivity
{
    JsonDocument? _nas; string _nasErr = ""; DateTime _nasAt; bool _nasBusy;
    string NasUrl() { var u = SecureStore.Get(this, "nas").Trim(); if (u.Length > 0 && !u.StartsWith("http")) u = "http://" + u; return u.TrimEnd('/'); }

    async Task LoadNasAsync()
    {
        var u = NasUrl(); if (u.Length == 0 || _nasBusy) return;
        _nasBusy = true;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            var json = await http.GetStringAsync(u + "/api");
            _nas?.Dispose(); _nas = JsonDocument.Parse(json); _nasErr = ""; _nasAt = DateTime.Now;
        }
        catch (Exception ex) { _nasErr = ex is TaskCanceledException ? "keine Antwort (nur im Heimnetz erreichbar)" : ex.Message; _nas = null; }
        finally { _nasBusy = false; }
        if (_page == "check") Render();
    }

    void NasCard()
    {
        var c = NewCard(); c.AddView(Tv("NAS-Dienst (Dauerüberwachung)", 15, Ink, true));
        var u = NasUrl();
        if (u.Length == 0)
        {
            c.AddView(Tv("Läuft der FritzNetMonitor-Dienst auf Ihrem NAS, zeigt diese Karte seinen Zustand: Verbindungsqualität, Aussetzer, Gerätemeldungen und den Wochenbericht. Tragen Sie dafür seine Adresse ein, z. B. 192.168.178.50:8484.", 13, Muted, false));
        }
        else
        {
            if (_nas == null && !_nasBusy && _nasAt == default) _ = LoadNasAsync();
            if (_nasBusy && _nas == null) c.AddView(Tv("Frage den Dienst ab …", 13, Muted, false));
            else if (_nas == null) c.AddView(Tv("Nicht erreichbar: " + _nasErr, 13, Bad, false));
            else
            {
                var r = _nas.RootElement;
                string err = r.GetProperty("error").GetString() ?? "";
                bool? inet = r.GetProperty("internet").ValueKind == JsonValueKind.Null ? null : r.GetProperty("internet").GetBoolean();
                var l1 = Tv(err.Length > 0 ? "⚠ Der Dienst erreicht die FRITZ!Box nicht: " + err : $"✔ Dienst läuft · {r.GetProperty("online").GetInt32()} von {r.GetProperty("devices").GetInt32()} Geräten online · Internet: {(inet == null ? "unbekannt" : inet == true ? "verbunden" : "GETRENNT")}", 13, err.Length > 0 || inet == false ? Bad : Good, false); c.AddView(l1);
                var q = r.GetProperty("quality");
                if (q.GetProperty("samples").GetInt32() >= 5)
                {
                    int outs = q.GetProperty("outages").GetInt32();
                    var tq = Tv((outs == 0 ? "Verbindung, 24 Std.: keine Aussetzer" : $"Verbindung, 24 Std.: {outs} Aussetzer, zusammen {q.GetProperty("outageMinutes").GetDouble():0} Min.") + $" · Antwortzeit Ø {q.GetProperty("avgMs").GetDouble():0} ms · Verlust {q.GetProperty("lossNetPct").GetDouble():0.0} %", 13, outs == 0 ? Ink : Bad, false); tq.SetPadding(0, Dp(4), 0, 0); c.AddView(tq);
                }
                foreach (var e in r.GetProperty("events").EnumerateArray().Take(6))
                {
                    var t = DateTime.TryParse(e.GetProperty("t").GetString(), out var dt) ? dt : default; bool w = e.GetProperty("warn").GetBoolean();
                    var line = Tv($"{t:dd.MM. HH:mm}  {e.GetProperty("title").GetString()}", 12, w ? Warn : Muted, false); line.SetPadding(0, Dp(3), 0, 0); c.AddView(line);
                }
                var st = Tv("Abgefragt " + _nasAt.ToString("HH:mm:ss"), 11, Muted, false); st.SetPadding(0, Dp(6), 0, 0); c.AddView(st);
                var weekly = r.GetProperty("weekly").GetString() ?? "";
                c.AddView(Btn("Wochenbericht ansehen", () => new AlertDialog.Builder(this)!.SetTitle("Wochenbericht")!.SetMessage(weekly)!.SetPositiveButton("Schließen", (_, _) => { })!.Show()), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(8) });
            }
        }
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.AddView(Btn(u.Length == 0 ? "Adresse eintragen" : "Adresse ändern", () =>
        {
            var et = new EditText(this) { Text = SecureStore.Get(this, "nas"), Hint = "192.168.178.50:8484" }; et.SetSingleLine(true); et.SetPadding(Dp(20), Dp(12), Dp(20), Dp(12));
            new AlertDialog.Builder(this)!.SetTitle("Adresse des NAS-Dienstes")!.SetMessage("Statusseite des Dienstes, im Heimnetz erreichbar (Port 8484). Leer lassen zum Entfernen.")!.SetView(et)!
                .SetPositiveButton("Speichern", (_, _) => { SecureStore.Put(this, "nas", et.Text!.Trim()); _nas = null; _nasAt = default; _nasErr = ""; Render(); })!.SetNegativeButton("Abbrechen", (_, _) => { })!.Show();
        }), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(8) });
        if (u.Length > 0) row.AddView(Btn("↻", () => { _nasAt = default; _ = LoadNasAsync(); }), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(8), LeftMargin = Dp(8) });
        c.AddView(row);
    }

    /// <summary>Meldungen der Hintergrundprüfung (Gerätewächter: fehlende Dauergeräte, Rückkehr, neue Geräte) der letzten 7 Tage.</summary>
    void LocalEventsCard()
    {
        List<WatchEvent> ev;
        try { ev = new WatchLog(FilesDir!.AbsolutePath).All.Where(e => e.T >= DateTime.Now.AddDays(-7)).OrderByDescending(e => e.T).Take(10).ToList(); } catch { ev = new(); }
        var c = NewCard(); c.AddView(Tv("Meldungen auf diesem Handy", 15, Ink, true));
        var sub = Tv("Die Hintergrundprüfung (alle 15 Min., wenn eingeschaltet) merkt sich, welche Geräte sonst immer online sind, und meldet, wenn eines länger als 2 Stunden fehlt.", 11, Muted, false); sub.SetPadding(0, 0, 0, Dp(6)); c.AddView(sub);
        if (ev.Count == 0) { c.AddView(Tv("Keine Meldungen in den letzten 7 Tagen.", 13, Good, false)); return; }
        foreach (var e in ev) { var t = Tv($"{e.T:dd.MM. HH:mm}  {e.Title}", 13, e.Warn ? Warn : Ink, false); t.SetPadding(0, Dp(3), 0, 0); c.AddView(t); }
    }
}
