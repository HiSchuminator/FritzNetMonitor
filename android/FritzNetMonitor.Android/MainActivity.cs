using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Widget;

namespace FritzNetMonitor.Droid;

/// <summary>Spur der letzten Schritte: wird bei jedem Schritt sofort in eine Datei geschrieben, damit nach einem harten Absturz erkennbar ist, wo er passierte.</summary>
public static class Crumb
{
    static string? _path;
    public static string? Init(Context c)
    {
        _path = System.IO.Path.Combine(c.FilesDir!.AbsolutePath, "spur.txt"); string? prev = null;
        try { if (System.IO.File.Exists(_path)) { var t = System.IO.File.ReadAllText(_path); if (!t.Contains("STABLE")) prev = t.Length > 1200 ? t[^1200..] : t; System.IO.File.Delete(_path); } } catch { }
        return prev;
    }
    public static void Mark(string s) { try { if (_path != null) System.IO.File.AppendAllText(_path, DateTime.Now.ToString("HH:mm:ss.fff") + " " + s + "\n"); } catch { } }
}

[Activity(Label = "FritzNetMonitor", MainLauncher = true, Exported = true, ConfigurationChanges = global::Android.Content.PM.ConfigChanges.Orientation | global::Android.Content.PM.ConfigChanges.ScreenSize)]
public class MainActivity : Activity
{
    FritzClient? _client;
    LinearLayout _content = null!, _nav = null!;
    TextView _status = null!;
    string _page = "home";
    List<NetDevice> _net = new(); List<SmartDevice> _smart = new(); WanInfo? _wan;
    DateTime _loaded;

    int Dp(float v) => (int)(v * Resources!.DisplayMetrics!.Density + 0.5f);
    static readonly Color Bg = Color.ParseColor("#F4F6F9"), Card = Color.White, Line = Color.ParseColor("#E4E9F0"), Ink = Color.ParseColor("#1B2430"), Muted = Color.ParseColor("#6B7788"), Accent = Color.ParseColor("#0A84FF"), AccentBg = Color.ParseColor("#E3F1FF"), Good = Color.ParseColor("#1F9D63"), Warn = Color.ParseColor("#C27C0E"), Bad = Color.ParseColor("#E5484D"), Hot = Color.ParseColor("#FF8A3D");

    protected override void OnCreate(Bundle? b)
    {
        base.OnCreate(b);
        var prevTrace = Crumb.Init(this); Crumb.Mark("OnCreate");
        new Handler(Looper.MainLooper!).PostDelayed(() => Crumb.Mark("STABLE"), 7000);
        // Fehlerprotokoll: unbehandelte Fehler landen in einer Datei und werden beim nächsten Start angezeigt (zum Weitergeben)
        AppDomain.CurrentDomain.UnhandledException += (_, e) => SaveCrash(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { SaveCrash(e.Exception); e.SetObserved(); };
        global::Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => { SaveCrash(e.Exception); e.Handled = true; };
        // Digest-Anmeldung (TR-064): verwalteter Handler statt Android-Handler
        FritzClient.HandlerFactory = c => new SocketsHttpHandler { Credentials = c };
        Window!.SetStatusBarColor(Bg); Window.DecorView.SystemUiVisibility = (StatusBarVisibility)SystemUiFlags.LightStatusBar;
        Build(); Crumb.Mark("Build fertig");
        if (Watch.Enabled(this)) Watch.Schedule(this, true);
        var crash = ReadCrash();
        if (prevTrace != null) crash = (crash ?? "") + "\n\nLetzte Schritte vor dem Ende:\n" + prevTrace;
        if (crash != null) { new AlertDialog.Builder(this)!.SetTitle("Letzter Fehler")!.SetMessage(crash)!.SetPositiveButton("OK", (_, _) => { })!.Show(); }
        if (SecureStore.Get(this, "pw").Length == 0) ShowLogin(); else Connect();
    }

    string CrashFile => System.IO.Path.Combine(FilesDir!.AbsolutePath, "crash.txt");
    void SaveCrash(Exception? ex) { try { if (ex != null) System.IO.File.WriteAllText(CrashFile, $"{DateTime.Now:dd.MM. HH:mm:ss} v0.3.2\n{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}"); } catch { } }
    string? ReadCrash() { try { if (!System.IO.File.Exists(CrashFile)) return null; var t = System.IO.File.ReadAllText(CrashFile); System.IO.File.Delete(CrashFile); return t.Length > 1500 ? t[..1500] : t; } catch { return null; } }

    protected override void OnResume() { base.OnResume(); if (_client != null && (DateTime.Now - _loaded).TotalSeconds > 60) _ = LoadAsync(); }

    // ---------- Grundgerüst ----------
    void Build()
    {
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical }; root.SetBackgroundColor(Bg);
        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal }; head.SetPadding(Dp(16), Dp(36), Dp(16), Dp(8));
        var title = Tv("FritzNetMonitor", 22, Ink, true); head.AddView(title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        var refresh = Btn("⟳", () => _ = LoadAsync(), true); head.AddView(refresh);
        var gear = Btn("⚙", () => ShowLogin(), true); head.AddView(gear);
        root.AddView(head);
        _status = Tv("", 12, Muted); _status.SetPadding(Dp(16), 0, Dp(16), Dp(6)); root.AddView(_status);
        var sv = new ScrollView(this); _content = new LinearLayout(this) { Orientation = Orientation.Vertical }; _content.SetPadding(Dp(12), Dp(4), Dp(12), Dp(12));
        sv.AddView(_content); root.AddView(sv, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        _nav = new LinearLayout(this) { Orientation = Orientation.Horizontal }; _nav.SetBackgroundColor(Card); _nav.SetPadding(Dp(6), Dp(6), Dp(6), Dp(12));
        foreach (var (id, label) in new[] { ("home", "Übersicht"), ("devices", "Geräte"), ("heat", "Heizung"), ("plugs", "Steckdosen"), ("history", "Verlauf") })
        {
            var t = Tv(label, 12, Muted, false); t.Gravity = GravityFlags.Center; t.Tag = id; t.SetPadding(0, Dp(10), 0, Dp(10));
            t.Click += (_, _) => { _page = id; Render(); };
            var nlp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1); nlp.SetMargins(Dp(2), 0, Dp(2), 0); _nav.AddView(t, nlp);
        }
        root.AddView(_nav);
        SetContentView(root);
    }

    TextView Tv(string text, float sp, Color c, bool bold = false)
    {
        var t = new TextView(this) { Text = text, TextSize = sp }; t.SetTextColor(c); if (bold) t.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold); return t;
    }

    Button Btn(string text, Action a, bool flat = false)
    {
        var b = new Button(this) { Text = text, TextSize = flat ? 18 : 13 }; b.SetAllCaps(false);
        b.SetTextColor(flat ? Ink : Color.White);
        var bg = new GradientDrawable(); bg.SetCornerRadius(Dp(22)); bg.SetColor(flat ? Color.Transparent : Accent); b.Background = bg; b.StateListAnimator = null;
        b.SetPadding(Dp(14), Dp(4), Dp(14), Dp(4)); b.SetMinHeight(0); b.SetMinimumHeight(Dp(40)); b.SetMinWidth(0); b.SetMinimumWidth(Dp(40));
        b.Click += (_, _) => a(); return b;
    }

    LinearLayout NewCard()
    {
        var c = new LinearLayout(this) { Orientation = Orientation.Vertical }; c.Background = CardBg();
        c.SetPadding(Dp(16), Dp(14), Dp(16), Dp(14));
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent); lp.SetMargins(0, Dp(6), 0, Dp(6)); _content.AddView(c, lp); return c;
    }

    GradientDrawable CardBg() { var bg = new GradientDrawable(); bg.SetCornerRadius(Dp(18)); bg.SetColor(Card); bg.SetStroke(Dp(1), Line); return bg; }

    void Toast(string s) => Android.Widget.Toast.MakeText(this, s, ToastLength.Long)!.Show();

    void Ask(string message, Action yes) =>
        new AlertDialog.Builder(this)!.SetTitle("Bitte bestätigen")!.SetMessage(message)!.SetPositiveButton("Ja", (_, _) => yes())!.SetNegativeButton("Abbrechen", (_, _) => { })!.Show();

    // ---------- Anmeldung ----------
    void ShowLogin()
    {
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical }; box.SetPadding(Dp(20), Dp(8), Dp(20), 0);
        EditText Field(string hint, string value, bool pw = false) { var e = new EditText(this) { Hint = hint, Text = value }; e.SetSingleLine(true); if (pw) e.InputType = InputTypes.ClassText | InputTypes.TextVariationPassword; else e.InputType = InputTypes.ClassText | InputTypes.TextVariationUri; box.AddView(e); return e; }
        var host = Field("Adresse der FRITZ!Box", SecureStore.Get(this, "host") is { Length: > 0 } h ? h : "fritz.box");
        var user = Field("Benutzername (leer lassen = automatisch erkennen)", SecureStore.Get(this, "user"));
        var pass = Field("Kennwort", "", true);
        box.AddView(Tv("Das Kennwort wird verschlüsselt auf diesem Gerät gespeichert (Android-Keystore) und nur an Ihre FRITZ!Box gesendet. Das Handy muss im Heimnetz sein.", 12, Muted, false));
        new AlertDialog.Builder(this)!.SetTitle("Verbindung zur FRITZ!Box")!.SetView(box)!
            .SetPositiveButton("Verbinden", (_, _) =>
            {
                SecureStore.Put(this, "host", host.Text!.Trim()); SecureStore.Put(this, "user", user.Text!.Trim());
                if (pass.Text!.Length > 0) SecureStore.Put(this, "pw", pass.Text);
                Connect();
            })!.SetNegativeButton("Abbrechen", (_, _) => { })!.Show();
    }

    async void Connect()
    {
        _client?.Dispose();
        var host = SecureStore.Get(this, "host"); var user = SecureStore.Get(this, "user"); var pw = SecureStore.Get(this, "pw");
        if (host.Length == 0 || pw.Length == 0) { ShowLogin(); return; }
        // Die FRITZ!Box meldet den (ersten) Benutzernamen selbst – wie im Einrichtungsassistenten der Windows-App
        if (user.Length == 0) { _status.Text = "Suche Benutzer …"; user = await FritzClient.GetFirstUserAsync(host); }
        _client = new FritzClient(host, user, pw);
        _ = LoadAsync();
    }

    // ---------- Daten ----------
    bool _busy;
    async Task LoadAsync()
    {
        if (_client == null || _busy) return;
        Crumb.Mark("Laden beginnt"); _busy = true; _status.Text = "Lade …";
        try
        {
            _net = await _client.GetNetworkDevicesAsync();
            try { _smart = await _client.GetSmartDevicesAsync(); } catch (Exception ex) { _smart = new(); AppEnv.Log("Smart Home: " + ex.Message); }
            try { _wan = await _client.GetWanAsync(); } catch (Exception ex) { _wan = null; AppEnv.Log("WAN: " + ex.Message); }
            try { Hist.Record(this, _net, _smart, _wan); } catch (Exception ex) { AppEnv.Log("Verlauf: " + ex.Message); }
            Crumb.Mark("Daten geladen"); _loaded = DateTime.Now; _status.Text = "Stand: " + _loaded.ToString("HH:mm:ss");
        }
        catch (Exception ex) { _status.Text = "Keine Verbindung: " + ex.Message; }
        finally { _busy = false; }
        Render();
    }

    async Task Act(string ok, Func<FritzClient, Task> a)
    {
        try { await a(_client!); Toast(ok); await Task.Delay(1500); await LoadAsync(); }
        catch (Exception ex) { Toast("Fehlgeschlagen: " + ex.Message); }
    }

    // ---------- Seiten ----------
    void Render()
    {
        for (int i = 0; i < _nav.ChildCount; i++) { var t = (TextView)_nav.GetChildAt(i)!; bool on = (string?)t.Tag == _page; t.SetTextColor(on ? Accent : Muted); t.SetTypeface(on ? Typeface.DefaultBold : Typeface.Default, on ? TypefaceStyle.Bold : TypefaceStyle.Normal); var pill = new GradientDrawable(); pill.SetCornerRadius(Dp(20)); pill.SetColor(on ? AccentBg : Color.Transparent); t.Background = pill; }
        Crumb.Mark("Render " + _page); _content.RemoveAllViews();
        if (_client == null) { var c = NewCard(); c.AddView(Tv("Noch nicht verbunden. Tippen Sie auf ⚙, um die FRITZ!Box einzutragen.", 14, Ink, false)); return; }
        try { switch (_page) { case "devices": Devices(); break; case "heat": Heat(); break; case "plugs": Plugs(); break; case "history": HistoryPage(); break; default: Home(); break; } }
        catch (Exception ex) { SaveCrash(ex); var c = NewCard(); c.AddView(Tv("Diese Seite konnte nicht angezeigt werden:\n" + ex.GetType().Name + ": " + ex.Message, 13, Bad, false)); }
    }

    static string Rate(long? bps) => bps == null ? "–" : bps >= 1_000_000 ? $"{bps / 1_000_000.0:0.#} Mbit/s" : $"{bps / 1000.0:0} kbit/s";

    LinearLayout Tile(string label, string value, string sub, Color color, List<double>? spark)
    {
        var c = new LinearLayout(this) { Orientation = Orientation.Vertical }; c.Background = CardBg(); c.SetPadding(Dp(14), Dp(12), Dp(14), Dp(12));
        var dot = new LinearLayout(this) { Orientation = Orientation.Horizontal }; dot.SetGravity(GravityFlags.CenterVertical);
        var d = new View(this); var dg = new GradientDrawable(); dg.SetShape(ShapeType.Oval); dg.SetColor(color); dot.AddView(d, new LinearLayout.LayoutParams(Dp(8), Dp(8)) { RightMargin = Dp(6) });
        dot.AddView(Tv(label, 12, Muted, false)); d.Background = dg; c.AddView(dot);
        var v = Tv(value, 24, Ink, true); v.SetPadding(0, Dp(6), 0, 0); c.AddView(v);
        c.AddView(Tv(sub, 12, Muted, false));
        if (spark != null && spark.Count >= 2) { var sv = new SparkView(this); sv.Set(spark, color); c.AddView(sv, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(34)) { TopMargin = Dp(8) }); }
        return c;
    }

    void TileRow(LinearLayout a, LinearLayout b)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        var la = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1); la.SetMargins(0, 0, Dp(5), 0);
        var lb = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1); lb.SetMargins(Dp(5), 0, 0, 0);
        row.AddView(a, la); row.AddView(b, lb);
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent); lp.SetMargins(0, Dp(5), 0, Dp(5)); _content.AddView(row, lp);
    }

    void Home()
    {
        Crumb.Mark("Home: Verlauf lesen"); var pts = Hist.Load(this, TimeSpan.FromHours(24)); Crumb.Mark("Home: Verlauf gelesen " + pts.Count);
        List<double>? Spark(Func<Pt, double?> f) { var l = pts.Select(f).Where(x => x.HasValue).Select(x => x!.Value).ToList(); if (l.Count > 60) { int st = (int)Math.Ceiling(l.Count / 60.0); l = l.Where((_, i) => i % st == 0).ToList(); } return l; }
        bool inet = _wan?.Connected == true; var th = _smart.Where(d => d.HasThermostat && d.IsPresent).ToList();
        int bad = _smart.Count(d => !d.IsPresent || d.BatteryLow), on = _net.Count(d => d.IsOnline);
        bool ok = inet && bad == 0;
        var hour = DateTime.Now.Hour; var hello = Tv(hour < 11 ? "Guten Morgen" : hour < 18 ? "Guten Tag" : "Guten Abend", 20, Ink, true); hello.SetPadding(Dp(4), 0, 0, Dp(6)); _content.AddView(hello);
        var pill = Tv(ok ? "●  Alles in Ordnung" : !inet ? "●  Kein Internet" : $"●  {bad} Gerät(e) brauchen Aufmerksamkeit", 13, ok ? Good : inet ? Warn : Bad, true);
        var pg = new GradientDrawable(); pg.SetCornerRadius(Dp(18)); pg.SetColor(Color.Argb(36, ok ? 0x2F : inet ? 0xF5 : 0xE5, ok ? 0xB1 : inet ? 0xA5 : 0x48, ok ? 0x71 : inet ? 0x24 : 0x4D)); pill.Background = pg; pill.SetPadding(Dp(14), Dp(6), Dp(14), Dp(6));
        _content.AddView(pill, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(6) });

        var l1 = new List<string>(); if (_wan?.UptimeSec is long u) l1.Add($"seit {TimeSpan.FromSeconds(u).TotalHours:0.#} h");
        Crumb.Mark("Home: Kopf fertig");
        var t1 = Tile("Internet", _wan == null ? "–" : inet ? "Online" : "Getrennt", l1.Count > 0 ? string.Join(" · ", l1) : (_wan?.ExternalIp ?? ""), inet ? Good : Bad, Spark(p => p.Down == null ? null : p.Down * 8 / 1_000_000.0));
        var t2 = Tile("Geräte online", on.ToString(), "von " + _net.Count, Accent, Spark(p => p.Online));
        Crumb.Mark("Home: Kachel 1+2 gebaut"); TileRow(t1, t2); Crumb.Mark("Home: Kachelreihe 1 eingefügt");
        var t3 = Tile("Tempo", _wan?.RateDown != null ? Rate(_wan.RateDown * 8) : "–", _wan?.RateUp != null ? "↑ " + Rate(_wan.RateUp * 8) : "", Accent, null);
        var t4 = Tile("Smart Home", _smart.Count(d => d.IsPresent).ToString(), bad == 0 ? "keine Probleme" : bad + " mit Problem", bad == 0 ? Good : Warn, null);
        TileRow(t3, t4); Crumb.Mark("Home: Kachelreihe 2 eingefügt");

        if (th.Count > 0)
        {
            var h = NewCard(); h.AddView(Tv("Heizung", 15, Ink, true));
            var ist = th.Where(d => d.TIst.HasValue).Select(d => d.TIst!.Value).ToList(); var soll = th.Where(d => d.TSoll.HasValue && d.TSoll < 100).Select(d => d.TSoll!.Value).ToList();
            var ring = new RingView(this); ring.Set(ist.Count > 0 ? ist.Average() : null, soll.Count > 0 ? soll.Average() : null, Ink, Muted, Hot, Line);
            Crumb.Mark("Home: Ring"); h.AddView(ring, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(190)));
            h.AddView(Tv(th.Count == 1 ? th[0].DisplayName : th.Count + " Heizkörperregler (Durchschnitt)", 12, Muted, false));
        }
        Crumb.Mark("Home: fertig");
        var off = _net.Where(d => !d.IsOnline).ToList();
        if (off.Count > 0) { var n = NewCard(); n.AddView(Tv("Offline", 13, Muted, false)); n.AddView(Tv(string.Join(", ", off.Take(6).Select(d => d.DisplayName)) + (off.Count > 6 ? " …" : ""), 14, Ink, false)); }
    }

    void Devices()
    {
        foreach (var grp in _net.GroupBy(d => d.IsOnline).OrderByDescending(g => g.Key))
        {
            var c = NewCard(); c.AddView(Tv(grp.Key ? $"Online ({grp.Count()})" : $"Offline ({grp.Count()})", 13, Muted, false));
            foreach (var d in grp.OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                var r = new LinearLayout(this) { Orientation = Orientation.Vertical }; r.SetPadding(0, Dp(8), 0, Dp(2));
                r.AddView(Tv(d.DisplayName, 15, Ink, true));
                var sub = string.Join(" · ", new[] { d.Ip, d.Connection, d.SignalText }.Where(x => !string.IsNullOrEmpty(x)));
                if (sub.Length > 0) r.AddView(Tv(sub, 12, Muted, false));
                if (d.Ip.Length > 0 && !d.IsGuest)
                    r.Click += (_, _) => Ask($"Internetzugang für „{d.DisplayName}“ {(d.WanAccess == "denied" ? "erlauben" : "sperren")}?", () => _ = Act("Gespeichert", c => c.SetWanAccessAsync(d.Ip, d.WanAccess == "denied")));
                c.AddView(r);
            }
        }
        _content.AddView(Tv("Tippen auf ein Gerät: Internetzugang sperren oder erlauben (mit Rückfrage).", 12, Muted, false));
    }

    void Heat()
    {
        var th = _smart.Where(d => d.HasThermostat).OrderBy(d => d.DisplayName).ToList();
        if (th.Count == 0) { NewCard().AddView(Tv("Keine Heizkörperregler gefunden.", 14, Ink, false)); return; }
        foreach (var d in th)
        {
            var c = NewCard();
            c.AddView(Tv(d.DisplayName, 16, Ink, true));
            c.AddView(Tv($"Ist {(d.TIst is double i ? i.ToString("0.0") + " °C" : "–")}   ·   Soll {(d.TSoll is double s ? s.ToString("0.0") + " °C" : "aus")}" + (d.WindowOpen ? "   ·   Fenster offen" : d.Boost ? "   ·   Boost" : ""), 14, d.IsPresent ? Ink : Bad, false));
            var sub = string.Join(" · ", new[] { d.Battery.Length > 0 ? "Batterie " + d.Battery : "", d.NextChange != null ? $"nächster Wechsel {d.NextChange:ddd HH:mm}" + (d.NextTemp != null ? $" auf {d.NextTemp:0.#} °C" : "") : "" }.Where(x => x.Length > 0));
            if (sub.Length > 0) c.AddView(Tv(sub, 12, Muted, false));
            if (!d.IsPresent) { c.AddView(Tv("nicht erreichbar", 12, Bad, false)); continue; }
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal }; row.SetPadding(0, Dp(8), 0, 0);
            row.AddView(Btn("Temperatur …", () => AskTemp(d))); var sp = new Android.Views.View(this); row.AddView(sp, new LinearLayout.LayoutParams(Dp(8), 1));
            row.AddView(Btn("Aus", () => Ask($"Heizung „{d.DisplayName}“ ausschalten (Frostschutz)?", () => _ = Act("Heizung aus", c => c.SetThermostatAsync(d.Ain, null)))));
            row.AddView(new Android.Views.View(this), new LinearLayout.LayoutParams(Dp(8), 1));
            row.AddView(Btn("Boost", () => Ask($"Boost für „{d.DisplayName}“ 30 Minuten starten?", () => _ = Act("Boost gestartet", c => c.SetBoostAsync(d.Ain, 30)))));
            c.AddView(row);
        }
    }

    void AskTemp(SmartDevice d)
    {
        var e = new EditText(this) { Text = (d.TSoll ?? 20).ToString("0.0") }; e.InputType = InputTypes.ClassNumber | InputTypes.NumberFlagDecimal; var box = new LinearLayout(this); box.SetPadding(Dp(20), Dp(8), Dp(20), 0); box.AddView(e, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        new AlertDialog.Builder(this)!.SetTitle($"Soll-Temperatur · {d.DisplayName}")!.SetMessage("Wert in °C (8 – 28). Mit „Setzen“ wird er an den Regler gesendet.")!.SetView(box)!
            .SetPositiveButton("Setzen", (_, _) =>
            {
                if (!double.TryParse(e.Text!.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) || t < 8 || t > 28) { Toast("Bitte einen Wert zwischen 8 und 28 °C eingeben."); return; }
                _ = Act($"Soll auf {t:0.#} °C gesetzt", c => c.SetThermostatAsync(d.Ain, t));
            })!.SetNegativeButton("Abbrechen", (_, _) => { })!.Show();
    }

    // ---------- Verlauf und Warnungen ----------
    void HistoryPage()
    {
        var wc = NewCard(); wc.AddView(Tv("Warnungen im Hintergrund", 16, Ink, true));
        wc.AddView(Tv("Etwa alle 15 Minuten prüft das Handy im Heimnetz, ob das Internet getrennt ist, ein neues Gerät auftaucht oder ein Heizkörperregler ausfällt, und meldet es als Benachrichtigung. Außerhalb des Heimnetzes passiert nichts. Android kann die Prüfung bei Energiesparmodus verzögern.", 12, Muted, false));
        var sw = new Switch(this) { Text = "Warnungen einschalten", Checked = Watch.Enabled(this) }; sw.SetPadding(0, Dp(8), 0, Dp(4));
        sw.CheckedChange += (_, e) =>
        {
            if (e.IsChecked && global::Android.OS.Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu && CheckSelfPermission("android.permission.POST_NOTIFICATIONS") != global::Android.Content.PM.Permission.Granted)
                RequestPermissions(new[] { "android.permission.POST_NOTIFICATIONS" }, 7);
            Watch.SetEnabled(this, e.IsChecked);
        };
        wc.AddView(sw);
        var last = Watch.LastRun(this);
        wc.AddView(Tv(last == null ? "Noch keine Hintergrundprüfung." : "Letzte Prüfung: " + last.Value.ToString("dd.MM. HH:mm"), 12, Muted, false));
        var row0 = new LinearLayout(this) { Orientation = Orientation.Horizontal }; row0.SetPadding(0, Dp(8), 0, 0);
        row0.AddView(Btn("Jetzt prüfen", async () =>
        {
            Toast("Prüfe …"); var a = await Watch.RunAsync(this, true);
            Toast(a.Count == 0 ? "Keine Auffälligkeiten (oder Box nicht erreichbar)." : a.Count + " Meldung(en)"); Render();
        }));
        wc.AddView(row0);

        var pts = Hist.Load(this, TimeSpan.FromHours(24)); var now = DateTime.Now; var from = now.AddHours(-24);
        if (pts.Count < 2) { NewCard().AddView(Tv("Der Verlauf füllt sich bei jeder Aktualisierung der App und, wenn die Warnungen an sind, alle 15 Minuten im Hintergrund.", 13, Muted, false)); return; }
        void Chart(string title, string note, string unit, IEnumerable<ChartView.Series> s, double? min = null, double? max = null)
        {
            var c = NewCard(); c.AddView(Tv(title, 15, Ink, true)); if (note.Length > 0) c.AddView(Tv(note, 12, Muted, false));
            var cv = new ChartView(this); cv.Set(from, now, unit, s, min, max); c.AddView(cv, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        }
        var down = pts.Where(p => p.Down != null).Select(p => (p.T, p.Down!.Value * 8 / 1_000_000.0)).ToList();
        var outs = pts.Where(p => p.Inet == false).ToList();
        Chart("Internet (letzte 24 Stunden)", outs.Count == 0 ? "Keine Ausfälle erkannt." : $"{outs.Count} Messpunkt(e) ohne Internet, zuletzt {outs[^1].T:dd.MM. HH:mm}.", "Mbit/s", new[] { new ChartView.Series("Download Mbit/s", Accent, down) }, 0);
        Chart("Geräte online", "", "", new[] { new ChartView.Series("Geräte online", Good, pts.Select(p => (p.T, (double)p.Online)).ToList(), true) }, 0);
        foreach (var name in pts.SelectMany(p => p.Th.Select(t => t.Name)).Distinct())
        {
            var ist = pts.Select(p => (p, t: p.Th.FirstOrDefault(x => x.Name == name))).Where(x => x.t.Name != null).Select(x => (x.p.T, x.t.Ist)).ToList();
            var soll = pts.Select(p => (p, t: p.Th.FirstOrDefault(x => x.Name == name))).Where(x => x.t.Name != null && x.t.Soll > 0).Select(x => (x.p.T, x.t.Soll)).ToList();
            Chart("Heizung · " + name, "Ist und Soll in °C", "°C", new[] { new ChartView.Series("Ist", Accent, ist), new ChartView.Series("Soll", Warn, soll, true) });
        }
    }

    void Plugs()
    {
        var sw = _smart.Where(d => d.HasSwitch).OrderBy(d => d.DisplayName).ToList();
        if (sw.Count == 0) { NewCard().AddView(Tv("Keine schaltbaren Steckdosen gefunden.", 14, Ink, false)); return; }
        foreach (var d in sw)
        {
            var c = NewCard(); bool on = d.SwitchOn == true;
            c.AddView(Tv(d.DisplayName, 16, Ink, true));
            c.AddView(Tv((d.IsPresent ? (on ? "An" : "Aus") : "nicht erreichbar") + (d.PowerW is double w ? $"  ·  {w:0.#} W" : ""), 14, d.IsPresent ? (on ? Good : Muted) : Bad, false));
            if (d.IsPresent)
            {
                var row = new LinearLayout(this) { Orientation = Orientation.Horizontal }; row.SetPadding(0, Dp(8), 0, 0);
                row.AddView(Btn(on ? "Ausschalten" : "Einschalten", () => Ask($"„{d.DisplayName}“ {(on ? "ausschalten" : "einschalten")}?\n\nAngeschlossene Geräte werden {(on ? "vom Strom getrennt" : "mit Strom versorgt")}.", () => _ = Act(on ? "Ausgeschaltet" : "Eingeschaltet", c => c.SetSwitchAsync(d.Ain, !on)))));
                c.AddView(row);
            }
        }
    }
}
