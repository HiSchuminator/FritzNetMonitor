using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Widget;

namespace FritzNetMonitor.Droid;

/// <summary>Kachel-Design: Statusleiste, Plaketten in der Navigation, Geräte- und Steckdosenkacheln, Erklärungen per langem Drücken.</summary>
public partial class MainActivity
{
    string _devFilter = "all";

    void Explain(string title, string text) =>
        new AlertDialog.Builder(this)!.SetTitle(title)!.SetMessage(text)!.SetPositiveButton("OK", (_, _) => { })!.Show();

    /// <summary>Langes Drücken zeigt die Erklärung (am Handy gibt es kein Hovern).</summary>
    void WithTip(Android.Views.View v, string title, string text) => v.LongClick += (_, e) => { Explain(title, text); };

    GradientDrawable EdgeBg(Color edge, Color? fill = null, int stroke = 2)
    { var g = new GradientDrawable(); g.SetCornerRadius(Dp(18)); g.SetColor(fill ?? Card); g.SetStroke(Dp(stroke), edge); return g; }

    LinearLayout TileCard(Color edge, Color? fill = null)
    {
        var c = new LinearLayout(this) { Orientation = Orientation.Horizontal }; c.SetGravity(GravityFlags.CenterVertical);
        c.Background = EdgeBg(edge, fill); c.SetPadding(Dp(12), Dp(11), Dp(12), Dp(11));
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent); lp.SetMargins(0, Dp(5), 0, Dp(5)); _content.AddView(c, lp); return c;
    }

    TextView IconBox(string glyph, Color c)
    {
        var t = Tv(glyph, 18, Ink, false); t.Gravity = GravityFlags.Center; var g = new GradientDrawable(); g.SetCornerRadius(Dp(11)); g.SetColor(Tint(c, 40)); t.Background = g;
        t.LayoutParameters = new LinearLayout.LayoutParams(Dp(40), Dp(40)) { RightMargin = Dp(10) }; return t;
    }

    LinearLayout PillRow() => new(this) { Orientation = Orientation.Horizontal };
    void AddPill(LinearLayout row, string text, Color c) { var p = Pill(text, c); p.TextSize = 11; var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent); lp.RightMargin = Dp(5); lp.TopMargin = Dp(4); row.AddView(p, lp); }

    /// <summary>Große Statusleiste oben (grün/gelb/rot) mit Chips.</summary>
    void StatusHero(bool ok, bool inet, int bad, int on)
    {
        var col = ok ? Color.ParseColor("#1F9D63") : inet ? Color.ParseColor("#D9820F") : Color.ParseColor("#D23B3B");
        var h = new LinearLayout(this) { Orientation = Orientation.Vertical }; h.SetPadding(Dp(16), Dp(14), Dp(16), Dp(14));
        var g = new GradientDrawable(GradientDrawable.Orientation.LeftRight, new[] { col.ToArgb(), Color.Argb(255, (int)(col.R * .72), (int)(col.G * .72), (int)(col.B * .72)) }); g.SetCornerRadius(Dp(18)); h.Background = g;
        h.AddView(Tv(ok ? "✔  Alles in Ordnung" : !inet ? "⛔  Kein Internet" : $"⚠  {bad} Gerät(e) brauchen Aufmerksamkeit", 17, Color.White, true));
        var sub = _wan?.UptimeSec is long u && inet ? $"Online seit {TimeSpan.FromSeconds(u).TotalHours:0.#} h" : "";
        if (sub.Length > 0) h.AddView(Tv(sub, 12, Color.Argb(230, 255, 255, 255), false));
        var ch = PillRow(); ch.SetPadding(0, Dp(8), 0, 0);
        foreach (var s in new[] { inet ? "FRITZ!Box online" : "FRITZ!Box ohne Internet", $"{on} Geräte online", "Stand " + _loaded.ToString("HH:mm") })
        {
            var t = Tv(s, 11, Color.White, false); t.SetPadding(Dp(9), Dp(2), Dp(9), Dp(2)); var bg = new GradientDrawable(); bg.SetCornerRadius(Dp(12)); bg.SetColor(Color.Argb(56, 255, 255, 255)); t.Background = bg;
            ch.AddView(t, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { RightMargin = Dp(5) });
        }
        h.AddView(ch);
        WithTip(h, "Gesamtzustand", "Grün: Internet läuft und alle Smart-Home-Geräte sind erreichbar. Gelb: Internet läuft, aber Geräte sind nicht erreichbar oder haben eine schwache Batterie. Rot: kein Internet.");
        _content.AddView(h, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(6) });
    }

    /// <summary>Kleine Zahlen unter den Menünamen: Geräte online, Heizungswarnungen, Gesamtleistung der Steckdosen.</summary>
    void UpdateNavBadges()
    {
        var th = _smart.Where(d => d.HasThermostat).ToList();
        int warn = th.Count(d => d.WindowOpen || d.BatteryLow || !d.IsPresent);
        var w = _smart.Where(d => d.HasSwitch && d.PowerW != null).Sum(d => d.PowerW!.Value);
        var badge = new Dictionary<string, (string Text, Color C)>();
        if (_net.Count > 0) badge["devices"] = ($"{_net.Count(d => d.IsOnline)} online", Good);
        if (warn > 0) badge["heat"] = ($"{warn} ⚠", Warn);
        if (_smart.Any(d => d.HasSwitch && d.PowerW != null)) badge["plugs"] = ($"{w:0} W", Accent);
        var names = new Dictionary<string, string> { ["home"] = "Übersicht", ["devices"] = "Geräte", ["heat"] = "Heizung", ["plugs"] = "Steckdosen", ["history"] = "Verlauf", ["cams"] = "Kameras" };
        for (int i = 0; i < _nav.ChildCount; i++)
        {
            var t = (TextView)_nav.GetChildAt(i)!; var id = (string)t.Tag!; if (!names.TryGetValue(id, out var nm)) continue;
            var sb = new SpannableStringBuilder(nm);
            if (badge.TryGetValue(id, out var b)) { int s = sb.Length() + 1; sb.Append("\n" + b.Text); sb.SetSpan(new ForegroundColorSpan(b.C), s, sb.Length(), SpanTypes.ExclusiveExclusive); sb.SetSpan(new RelativeSizeSpan(.85f), s, sb.Length(), SpanTypes.ExclusiveExclusive); }
            t.SetText(sb, TextView.BufferType.Normal);
        }
    }

    static string DevGlyph(NetDevice d)
    {
        var s = (d.Name + " " + d.Model + " " + d.Alias).ToLowerInvariant();
        if (s.Contains("tv") || s.Contains("fernseh")) return "📺";
        if (s.Contains("nas") || s.Contains("synology") || s.Contains("diskstation") || s.Contains("sicherung")) return "💾";
        if (s.Contains("drucker") || s.Contains("printer")) return "🖨";
        if (s.Contains("iphone") || s.Contains("galaxy") || s.Contains("phone") || s.Contains("handy") || s.Contains("pixel") || s.Contains("ipad")) return "📱";
        if (s.Contains("laptop") || s.Contains("notebook") || s.Contains("pc") || s.Contains("desktop")) return "💻";
        if (s.Contains("repeater") || s.Contains("powerline") || s.Contains("fritz")) return "📡";
        if (s.Contains("kamera") || s.Contains("cam") || s.Contains("tapo")) return "📷";
        return d.Connection.Contains("WLAN", StringComparison.OrdinalIgnoreCase) ? "📶" : "🖧";
    }

    void Devices2()
    {
        NasSection();
        // Filter
        var hs = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false }; var fr = new LinearLayout(this) { Orientation = Orientation.Horizontal }; fr.SetPadding(Dp(2), Dp(4), Dp(2), Dp(4));
        void F(string id, string text) { var c = Chip(text, _devFilter == id, () => { _devFilter = id; Render(); }); fr.AddView(c, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { RightMargin = Dp(8) }); }
        F("all", $"Alle {_net.Count}"); F("online", $"Online {_net.Count(d => d.IsOnline)}"); F("offline", $"Offline {_net.Count(d => !d.IsOnline)}");
        F("wlan", "WLAN"); if (_net.Any(IsNas)) F("nas", "NAS");
        hs.AddView(fr); _content.AddView(hs);
        var list = _net.Where(d => _devFilter switch { "online" => d.IsOnline, "offline" => !d.IsOnline, "wlan" => d.Connection.Contains("WLAN", StringComparison.OrdinalIgnoreCase), "nas" => IsNas(d), _ => true })
            .OrderByDescending(d => d.IsOnline).ThenBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var d in list)
        {
            bool weak = d.IsOnline && d.Signal != null && d.Signal < 40;
            var edge = !d.IsOnline ? Muted : weak ? Warn : Good;
            var c = TileCard(edge); if (!d.IsOnline) c.Alpha = .8f;
            c.AddView(IconBox(DevGlyph(d), edge));
            var col = new LinearLayout(this) { Orientation = Orientation.Vertical };
            var nm = Tv(d.DisplayName, 15, Ink, true); nm.SetSingleLine(true); nm.Ellipsize = TextUtils.TruncateAt.End; col.AddView(nm);
            var sub = string.Join(" · ", new[] { d.Room, d.Ip }.Where(x => !string.IsNullOrEmpty(x))); if (sub.Length > 0) col.AddView(Tv(sub, 12, Muted, false));
            var pr = PillRow(); AddPill(pr, d.IsOnline ? "online" : "offline", d.IsOnline ? Good : Muted);
            if (d.IsOnline && d.SignalText.Length > 0) AddPill(pr, (d.Band.Length > 0 ? d.Band + " · " : "") + d.SignalText, weak ? Warn : Accent);
            else if (d.IsOnline && d.Connection.Length > 0) AddPill(pr, d.Connection, Accent);
            if (d.IsNew) AddPill(pr, "neu", Accent); if (d.IsGuest) AddPill(pr, "Gast", Muted); if (d.WanAccess == "denied") AddPill(pr, "Internet gesperrt", Bad);
            col.AddView(pr);
            c.AddView(col, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            if (!d.IsOnline && d.Mac.Length > 0) c.AddView(Btn("⏻", () => Wake(d)));
            var dev = d;
            if (d.Ip.Length > 0 && !d.IsGuest)
                c.Click += (_, _) => Ask($"Internetzugang für „{dev.DisplayName}“ {(dev.WanAccess == "denied" ? "erlauben" : "sperren")}?", () => _ = Act("Gespeichert", cl => cl.SetWanAccessAsync(dev.Ip, dev.WanAccess == "denied")));
            c.LongClick += (_, _) => new AlertDialog.Builder(this)!.SetTitle(dev.DisplayName)!.SetItems(new[] { "Was bedeuten die Angaben?", IsNas(dev) ? "Nicht mehr als NAS anzeigen" : "Als NAS markieren" }, (_, e) =>
            {
                if (e.Which == 0) Explain("Gerätekachel", "Der farbige Rand zeigt den Zustand: grün = online, gelb = schwaches WLAN (unter 40 %), grau = offline.\n\nDie Plaketten zeigen Funkband und Empfangsstärke, mit der die FRITZ!Box das Gerät hört, oder die Art des Anschlusses. „neu“ heißt: zum ersten Mal im Netz gesehen. „Gast“ = Gastnetz.\n\nTippen sperrt oder erlaubt den Internetzugang (mit Rückfrage). ⏻ weckt ausgeschaltete Geräte per Wake-on-LAN.");
                else ToggleNas(dev);
            })!.Show();
        }
        if (list.Count == 0) NewCard().AddView(Tv("Keine Geräte für diesen Filter.", 14, Muted, false));
        _content.AddView(Tv("Tippen: Internetzugang sperren oder erlauben. Lange drücken: Erklärung oder als NAS markieren.", 12, Muted, false));
    }

    void Plugs2()
    {
        var sw = _smart.Where(d => d.HasSwitch).OrderBy(d => d.DisplayName).ToList();
        var meters = _smart.Where(d => d.Type == "Stromzähler").OrderBy(d => d.DisplayName).ToList();
        if (meters.Count > 0)
        {
            var mc = NewCard(); mc.AddView(Tv("Stromzähler (nur Anzeige, nicht in der Summe unten)", 12, Muted, false));
            foreach (var m in meters) mc.AddView(Tv($"{m.DisplayName}: {(m.IsPresent && m.PowerW != null ? m.PowerW.Value.ToString("0.#") + " W" : "nicht erreichbar")}", 15, Ink, true));
        }
        if (sw.Count == 0) { NewCard().AddView(Tv("Keine schaltbaren Steckdosen gefunden.", 14, Ink, false)); return; }
        var tot = sw.Where(d => d.PowerW != null).Sum(d => d.PowerW!.Value); double max = Math.Max(1, sw.Max(d => d.PowerW ?? 0));
        var s = NewCard(); s.AddView(Tv("⚡ Gesamt jetzt", 12, Muted, false)); var big = Tv($"{tot:0.#} W", 26, Ink, true); s.AddView(big);
        s.AddView(Tv($"{sw.Count(d => d.SwitchOn == true)} von {sw.Count} Steckdosen an", 12, Muted, false));
        double price = PowerPrice();
        if (tot > 0) s.AddView(Tv($"≈ {tot * price / 10:0.0#} ct/Std · hochgerechnet {tot / 1000 * price * 24 * 30:0.00} € im Monat bei gleicher Last", 12, Muted, false));
        WithTip(s, "Gesamtleistung", "Leistung, die alle Steckdosen mit Messfunktion in diesem Moment zusammen ziehen. 1000 W = 1 kW.");
        foreach (var d in sw)
        {
            bool on = d.SwitchOn == true; var edge = !d.IsPresent ? Bad : on ? Accent : Muted;
            var c = TileCard(edge); if (!d.IsPresent || !on) c.Alpha = .9f;
            c.AddView(IconBox("🔌", edge));
            var col = new LinearLayout(this) { Orientation = Orientation.Vertical };
            col.AddView(Tv(d.DisplayName, 15, Ink, true));
            var wv = new LinearLayout(this) { Orientation = Orientation.Horizontal }; wv.SetGravity(GravityFlags.Bottom);
            wv.AddView(Tv(d.PowerW is double w ? $"{w:0.#}" : "–", 24, Ink, true)); var u = Tv(d.PowerW != null ? "  W aktuell" : "", 12, Muted, false); wv.AddView(u); col.AddView(wv);
            if (d.KwhToday is double kt && price > 0) col.AddView(Tv($"heute {kt:0.0#} kWh · {(kt * price < 0.1 ? $"{kt * price * 100:0.0#} ct" : $"{kt * price:0.00} €")}" + (d.KwhMonth is double km ? $" · Monat {km:0.0#} kWh · {(km * price < 0.1 ? $"{km * price * 100:0.0#} ct" : $"{km * price:0.00} €")}" : ""), 11, Muted, false));
            if (d.PowerW is double cw && cw > 0) col.AddView(Tv($"≈ {cw * price / 10:0.0#} ct/Std · {cw / 1000 * price * 24:0.00} € am Tag bei gleicher Last", 11, Muted, false));
            var pr = PillRow(); AddPill(pr, !d.IsPresent ? "nicht erreichbar" : on ? "an" : "aus", !d.IsPresent ? Bad : on ? Good : Muted); col.AddView(pr);
            if (d.PowerW != null) { var bar = new HeatBar(this); bar.Set(d.PowerW, null, edge); col.AddView(bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(8)) { TopMargin = Dp(6) }); }
            c.AddView(col, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            if (d.IsPresent)
            {
                var sv = new Switch(this) { Checked = on };
                var dev = d; bool target = !on;
                sv.Click += (_, _) => { sv.Checked = !target; Ask($"„{dev.DisplayName}“ {(target ? "einschalten" : "ausschalten")}?\n\nAngeschlossene Geräte werden {(target ? "mit Strom versorgt" : "vom Strom getrennt")}.", () => _ = Act(target ? "Eingeschaltet" : "Ausgeschaltet", cl => cl.SetSwitchAsync(dev.Ain, target))); };
                c.AddView(sv);
            }
            WithTip(c, "Steckdosenkachel", "Der Schalter schaltet die Steckdose (mit Rückfrage). Die große Zahl ist die Leistung in Watt, der Balken vergleicht mit der stärksten Steckdose. Blau = an, grau = aus, rot = nicht erreichbar.");
        }
        PowerMonthCard();
    }

    static string HeatExplain(string kind) => kind switch
    {
        "heat" => "Die gemessene Temperatur liegt unter dem eingestellten Soll: das Ventil ist offen und der Raum wird aufgeheizt.",
        "idle" => "Das Soll ist erreicht, das Ventil ist zu. Die Heizung wärmt erst wieder, wenn es abkühlt.",
        "window" => "Der Regler hat ein offenes Fenster erkannt und heizt solange nicht, um Energie zu sparen.",
        "boost" => "Boost: der Regler heizt kurzzeitig mit voller Leistung und fällt danach auf den Heizplan zurück.",
        "off" => "Der Regler ist aus: er hält nur Frostschutz (etwa 8 °C). Zum Heizen ein Soll einstellen oder + drücken.",
        _ => "Der Regler antwortet nicht: Batterie, Funkreichweite zur FRITZ!Box oder Anlernen prüfen."
    };
}

public partial class MainActivity
{
    void LogPage()
    {
        var path = AppEnv.LogPath; string text = "";
        try { if (path != null && System.IO.File.Exists(path)) text = System.IO.File.ReadAllText(path); } catch (Exception ex) { text = "Lesefehler: " + ex.Message; }
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries); var tail = string.Join("\n", lines.Skip(Math.Max(0, lines.Length - 150)));
        var top = NewCard(); top.AddView(Tv("Protokoll", 20, Ink, true));
        top.AddView(Tv($"{lines.Length} Zeilen (hier die letzten 150). Enthält Starts, Ladevorgänge, Aktionen und Fehler – keine Kennwörter. „Teilen“ schickt den Text z. B. per Mail oder Messenger, damit er ausgewertet werden kann.", 12, Muted, false));
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.AddView(Btn("Teilen", () => { var i = new Intent(Intent.ActionSend); i.SetType("text/plain"); i.PutExtra(Intent.ExtraSubject, "FritzNetMonitor Protokoll"); i.PutExtra(Intent.ExtraText, "FritzNetMonitor " + AppVersion() + "\n" + text); StartActivity(Intent.CreateChooser(i, "Protokoll teilen")); }));
        row.AddView(Btn("Kopieren", () => { ((Android.Content.ClipboardManager)GetSystemService(ClipboardService)!).PrimaryClip = Android.Content.ClipData.NewPlainText("Protokoll", text); Toast("Kopiert"); }));
        row.AddView(Btn("Leeren", () => Ask("Protokoll löschen?", () => { try { if (path != null) System.IO.File.Delete(path); } catch { } Render(); })));
        top.AddView(row);
        var c = NewCard(); var t = Tv(tail.Length > 0 ? tail : "Noch keine Einträge.", 11, Ink, false); t.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal); t.SetTextIsSelectable(true); c.AddView(t);
        var back = Btn("Zurück zur Hilfe", () => { _page = "help"; Render(); }); top.AddView(back);
    }
}
