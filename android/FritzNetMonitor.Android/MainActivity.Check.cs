using Android.Graphics;
using Android.Views;
using Android.Widget;

namespace FritzNetMonitor.Droid;

/// <summary>Seite „Prüfen“: FRITZ!Box-Einstellungen auf typische Fehler prüfen (gleiche Regeln wie am PC) plus Schnellprüfung. Liest nur, ändert nichts an der Box.</summary>
public partial class MainActivity
{
    SecurityInfo? _secInfo; DateTime _secAt; bool _secBusy;

    static readonly Dictionary<string, string> PageHints = new()
    {
        ["home"] = "Überblick: Internet, Geräte, Heizung und Smart Home auf einen Blick. Tippen Sie eine Kachel an, um Details zu sehen.",
        ["devices"] = "Alle Geräte im Heimnetz: online/offline, Verbindung und Adresse. Tippen Sie ein Gerät an für Details und Aktionen (z. B. aufwecken).",
        ["heat"] = "Heizkörperregler: Ist- und Solltemperatur je Raum. Die Solltemperatur können Sie ändern (mit Rückfrage).",
        ["plugs"] = "Steckdosen mit Leistung in Watt; unten der Verbrauch je Monat mit Kosten. Mit dem Schalter schalten Sie ein oder aus (mit Rückfrage).",
        ["history"] = "Verlauf der letzten Stunden: Internet, Geräte online, Temperaturen. Damit erkennen Sie Ausfälle und Trends.",
        ["cams"] = "Kameras: Erreichbarkeit und Live-Bild im Heimnetz. Hier fügen Sie Kameras hinzu, bearbeiten oder entfernen sie.",
        ["check"] = "Meldungen der Dauerüberwachung (Handy und NAS-Dienst) und Prüfung der FRITZ!Box-Einstellungen auf typische Fehler (Updates, Fernzugriff, Portfreigaben, WLAN-Schutz). Die App liest nur und ändert nichts.",
    };

    void AddPageHint()
    {
        if (!PageHints.TryGetValue(_page, out var h)) return;
        var t = Tv(h, 12, Muted, false); t.SetPadding(Dp(6), 0, Dp(6), Dp(4)); _content.AddView(t);
    }

    Dictionary<string, string> LoadAcks()
    {
        var d = new Dictionary<string, string>();
        foreach (var l in SecureStore.Get(this, "acks").Split('\n', StringSplitOptions.RemoveEmptyEntries)) { var i = l.IndexOf('='); if (i > 0) d[l[..i]] = l[(i + 1)..]; }
        return d;
    }
    void SaveAcks(Dictionary<string, string> d) => SecureStore.Put(this, "acks", string.Join("\n", d.Select(k => k.Key + "=" + k.Value.Replace('\n', ' '))));

    async Task LoadSecurityAsync()
    {
        if (_client == null || _secBusy) return;
        _secBusy = true; Render();
        try { _secInfo = await _client.GetSecurityAsync(); _secAt = DateTime.Now; }
        catch (Exception ex) { AppEnv.Log("Einstellungen prüfen: " + ex.Message); Toast("Abfrage fehlgeschlagen: " + ex.Message); }
        finally { _secBusy = false; }
        Render();
    }

    void CheckPage()
    {
        if (_client == null) { NewCard().AddView(Tv("Noch nicht verbunden. Tippen Sie auf ⚙, um die FRITZ!Box einzutragen.", 14, Ink, false)); return; }
        if (_secInfo == null && !_secBusy) { _ = LoadSecurityAsync(); }

        // Schnellprüfung
        UpdateCard(true); NasCard(); LocalEventsCard();
        var q = NewCard(); q.AddView(Tv("Schnellprüfung", 15, Ink, true));
        void Line(string ok, bool? good, string text) { var t = Tv((good == true ? "✔  " : good == false ? "⚠  " : "ℹ  ") + text, 13, good == true ? Good : good == false ? Bad : Muted, false); t.SetPadding(0, Dp(4), 0, 0); q.AddView(t); }
        Line("box", _loaded != default, _loaded != default ? "FRITZ!Box erreichbar (Stand " + _loaded.ToString("HH:mm") + ")" : "FRITZ!Box nicht abgefragt");
        Line("inet", _wan?.Connected, _wan == null ? "Internet: unbekannt" : _wan.Connected ? "Internet verbunden" : "Internet GETRENNT – Router prüfen, Anbieter-Störung?");
        int off = _smart.Count(d => !d.IsPresent), bat = _smart.Count(d => d.BatteryLow);
        Line("sh", off == 0 && bat == 0, off == 0 && bat == 0 ? $"Smart Home: alle {_smart.Count} Geräte erreichbar, Batterien ok" : $"Smart Home: {off} nicht erreichbar, {bat} Batterie schwach");
        var cams = LoadCams(); if (cams.Count > 0) { int up = cams.Count(c => _camUp.TryGetValue(c.Name, out var v) && v == true); Line("cam", up == cams.Count, $"Kameras: {up} von {cams.Count} erreichbar (Kameras-Seite öffnen zum Aktualisieren)"); }

        var head = NewCard(); var row = new LinearLayout(this) { Orientation = Orientation.Horizontal }; row.SetGravity(GravityFlags.CenterVertical);
        row.AddView(Btn(_secBusy ? "Prüfe …" : "↻ Neu prüfen", () => { if (!_secBusy) _ = LoadSecurityAsync(); }));
        row.AddView(Tv(_secBusy ? "  Frage die FRITZ!Box ab …" : _secAt == default ? "" : "  Geprüft um " + _secAt.ToString("HH:mm:ss") + " Uhr", 12, Muted, false));
        head.AddView(row);
        if (_secInfo == null) { if (!_secBusy) head.AddView(Tv("Noch keine Daten.", 13, Muted, false)); return; }

        var acks = LoadAcks();
        var res = SettingsCheck.Run(_secInfo, _net, LoadCams().Select(c => (c.Ip, "", c.Name)));
        bool Acked(SettingCheck c) => acks.TryGetValue(c.Id, out var s) && s == c.Sig;
        int warn = res.Count(c => c.Sev == 2 && !Acked(c)), hint = res.Count(c => c.Sev == 1 && !Acked(c));
        head.AddView(Tv(warn > 0 ? $"{warn} Warnung(en), {hint} Hinweis(e)" : hint > 0 ? $"Keine Warnung, aber {hint} Punkt(e) zum Prüfen" : "Alles in Ordnung", 16, warn > 0 ? Bad : hint > 0 ? Warn : Good, true));
        foreach (var c in res.OrderByDescending(c => Acked(c) ? -1 : c.Sev))
        {
            bool ack = Acked(c); int sev = ack ? 0 : c.Sev; var col = sev == 2 ? Bad : sev == 1 ? Warn : Good;
            var card = NewCard();
            var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            var title = Tv(c.Title, 15, Ink, true); top.AddView(title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            var pr = PillRow(); AddPill(pr, ack ? "gewollt" : sev == 2 ? "Warnung" : sev == 1 ? "prüfen" : "in Ordnung", col); top.AddView(pr); card.AddView(top);
            card.AddView(Tv(c.Text, 13, Ink, false));
            if (c.Sev > 0 && c.Hint.Length > 0) { var h = Tv("So ändern: " + c.Hint, 12, Muted, false); h.SetPadding(0, Dp(4), 0, 0); card.AddView(h); }
            if (c.Sev > 0)
            {
                var cc = c; var b = Btn(ack ? "Markierung aufheben" : "Als gewollt markieren", () => { if (ack) acks.Remove(cc.Id); else acks[cc.Id] = cc.Sig; SaveAcks(acks); Render(); });
                card.AddView(b, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(8) });
            }
        }
        var foot = Tv("Richtwerte, keine Garantie. „Als gewollt markieren“ merkt sich den aktuellen Stand; ändert er sich, kommt die Warnung wieder.", 11, Muted, false); foot.SetPadding(Dp(6), Dp(6), Dp(6), 0); _content.AddView(foot);
    }
}
