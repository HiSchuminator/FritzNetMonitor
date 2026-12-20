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
public partial class MainActivity : Activity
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
        AppEnv.LogPath = System.IO.Path.Combine(FilesDir!.AbsolutePath, "app.log"); AppEnv.Log("Start v" + AppVersion() + " · Android " + global::Android.OS.Build.VERSION.Release + " · " + global::Android.OS.Build.Model);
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
        AutoUpdateCheck();
    }

    string CrashFile => System.IO.Path.Combine(FilesDir!.AbsolutePath, "crash.txt");
    string AppVersion() { try { return PackageManager!.GetPackageInfo(PackageName!, 0)?.VersionName ?? "?"; } catch { return "?"; } }
    void SaveCrash(Exception? ex) { try { if (ex != null) System.IO.File.WriteAllText(CrashFile, $"{DateTime.Now:dd.MM. HH:mm:ss} v{AppVersion()}\n{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}"); } catch { } }
    string? ReadCrash() { try { if (!System.IO.File.Exists(CrashFile)) return null; var t = System.IO.File.ReadAllText(CrashFile); System.IO.File.Delete(CrashFile); return t.Length > 1500 ? t[..1500] : t; } catch { return null; } }

    protected override void OnResume() { base.OnResume(); if (_client != null && (DateTime.Now - _loaded).TotalSeconds > 60) _ = LoadAsync(); }

    // ---------- Grundgerüst ----------
    void Build()
    {
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical }; root.SetBackgroundColor(Bg);
        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal }; head.SetPadding(Dp(16), Dp(36), Dp(16), Dp(8));
        var tbox = new LinearLayout(this) { Orientation = Orientation.Vertical };
        tbox.AddView(Tv("FritzNetMonitor", 22, Ink, true)); tbox.AddView(Tv("Version " + AppVersion(), 11, Muted, false));
        head.AddView(tbox, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        var help = Btn("?", () => { _page = "help"; Render(); }, true); head.AddView(help);
        var refresh = Btn("⟳", () => _ = LoadAsync(), true); head.AddView(refresh);
        var gear = Btn("⚙", () => ShowLogin(), true); head.AddView(gear);
        root.AddView(head);
        _status = Tv("", 12, Muted); _status.SetPadding(Dp(16), 0, Dp(16), Dp(6)); root.AddView(_status);
        var sv = new ScrollView(this); _content = new LinearLayout(this) { Orientation = Orientation.Vertical }; _content.SetPadding(Dp(12), Dp(4), Dp(12), Dp(12));
        sv.AddView(_content); root.AddView(sv, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        _nav = new LinearLayout(this) { Orientation = Orientation.Horizontal }; _nav.SetBackgroundColor(Card); _nav.SetPadding(Dp(6), Dp(6), Dp(6), Dp(12));
        foreach (var (id, label) in new[] { ("home", "Übersicht"), ("devices", "Geräte"), ("heat", "Heizung"), ("plugs", "Steckdosen"), ("history", "Verlauf"), ("cams", "Kameras"), ("check", "Prüfen") })
        {
            var t = Tv(label, 11, Muted, false); t.Gravity = GravityFlags.Center; t.Tag = id; t.SetPadding(0, Dp(10), 0, Dp(10));
            t.Click += (_, _) => { _page = id; _heatSel = null; Render(); };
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
        var scroll = new ScrollView(this);
        EditText Field(string hint, string value, bool pw = false) { var e = new EditText(this) { Hint = hint, Text = value }; e.SetSingleLine(true); if (pw) e.InputType = InputTypes.ClassText | InputTypes.TextVariationPassword; else e.InputType = InputTypes.ClassText | InputTypes.TextVariationUri; box.AddView(e); return e; }
        var host = Field("Adresse der FRITZ!Box", SecureStore.Get(this, "host") is { Length: > 0 } h ? h : "fritz.box");
        var user = Field("Benutzername (leer lassen = automatisch erkennen)", SecureStore.Get(this, "user"));
        var pass = Field("Kennwort", "", true);
        var price = Field("Strompreis in € je kWh (Arbeitspreis brutto, z. B. 0,32)", PowerPrice().ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        price.InputType = InputTypes.ClassNumber | InputTypes.NumberFlagDecimal;
        var tapoU = Field("Tapo: E-Mail des TP-Link-Kontos (optional)", SecureStore.Get(this, "tapouser"));
        var tapoP = Field("Tapo: Kennwort des TP-Link-Kontos", "", true); if (SecureStore.Get(this, "tapopw").Length > 0) tapoP.Hint = "Tapo-Kennwort gespeichert (leer lassen = behalten)";
        var tapoI = Field("Tapo: weitere Adressen (optional, mit Komma)", SecureStore.Get(this, "tapoips"));
        var meterI = Field("Stromzähler (Shelly/Tasmota): Adressen (optional)", SecureStore.Get(this, "meterips"));
        var obiU = Field("OBI Energy Tracker: E-Mail des OBI-Kontos (optional)", SecureStore.Get(this, "obiuser"));
        var obiP = Field("OBI-Konto: Kennwort", "", true); if (SecureStore.Get(this, "obipw").Length > 0) obiP.Hint = "OBI-Kennwort gespeichert (leer lassen = behalten)";
        var mqS = Field("MQTT-Server (optional, z. B. 192.168.178.40)", SecureStore.Get(this, "mqttserver"));
        var mqU = Field("MQTT: Benutzername (optional)", SecureStore.Get(this, "mqttuser"));
        var mqP = Field("MQTT: Kennwort (optional)", "", true); if (SecureStore.Get(this, "mqttpw").Length > 0) mqP.Hint = "MQTT-Kennwort gespeichert (leer lassen = behalten)";
        var mqT = Field("MQTT: Themen", SecureStore.Get(this, "mqtttopics") is { Length: > 0 } mt ? mt : "obi/#, tele/+/SENSOR");
        box.AddView(Tv("Alle Kennwörter werden verschlüsselt auf diesem Gerät gespeichert (Android-Keystore). Das FRITZ!Box-Kennwort geht nur an die FRITZ!Box, das Tapo-Kennwort nur an Ihre Tapo-Geräte im Heimnetz. Das Handy muss im Heimnetz sein. Der Strompreis ist der Arbeitspreis von der Stromrechnung (Preis je kWh); der Grundpreis wird nicht gebraucht.", 12, Muted, false));
        scroll.AddView(box);
        new AlertDialog.Builder(this)!.SetTitle("Einstellungen")!.SetView(scroll)!
            .SetPositiveButton("Verbinden", (_, _) =>
            {
                SecureStore.Put(this, "host", host.Text!.Trim()); SecureStore.Put(this, "user", user.Text!.Trim());
                if (pass.Text!.Length > 0) SecureStore.Put(this, "pw", pass.Text);
                if (double.TryParse(price.Text!.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pv) && pv > 0) { if (pv >= 5) pv /= 100; if (pv < 5) SecureStore.Put(this, "price", pv.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
                SecureStore.Put(this, "tapouser", tapoU.Text!.Trim()); if (tapoP.Text!.Length > 0) SecureStore.Put(this, "tapopw", tapoP.Text);
                SecureStore.Put(this, "tapoips", tapoI.Text!.Trim()); SecureStore.Put(this, "meterips", meterI.Text!.Trim());
                SecureStore.Put(this, "obiuser", obiU.Text!.Trim()); if (obiP.Text!.Length > 0) SecureStore.Put(this, "obipw", obiP.Text);
                SecureStore.Put(this, "mqttserver", mqS.Text!.Trim()); SecureStore.Put(this, "mqttuser", mqU.Text!.Trim()); SecureStore.Put(this, "mqtttopics", mqT.Text!.Trim()); if (mqP.Text!.Length > 0) SecureStore.Put(this, "mqttpw", mqP.Text);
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
        TapoPlugs.UserFn = () => SecureStore.Get(this, "tapouser"); TapoPlugs.PasswordFn = () => SecureStore.Get(this, "tapopw") is { Length: > 0 } tp ? tp : null; TapoPlugs.IpsFn = () => SecureStore.Get(this, "tapoips");
        MeterSources.IpsFn = () => SecureStore.Get(this, "meterips"); FritzClient.ExternalSwitch = TapoPlugs.SetAsync;
        { var ms = SecureStore.Get(this, "mqttserver").Trim(); MqttMeters.Configure(ms.Length == 0 ? null : new MqttMeters.Config(ms, SecureStore.Get(this, "mqttuser"), SecureStore.Get(this, "mqttpw"), SecureStore.Get(this, "mqtttopics") is { Length: > 0 } tp ? tp : "obi/#, tele/+/SENSOR", false, 1)); }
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
            try { if (TapoPlugs.Configured) { _smart = _smart.Concat(await TapoPlugs.PollAsync(_net)).ToList(); if (TapoPlugs.LastError.Length > 0) AppEnv.Log("Tapo: " + TapoPlugs.LastError.Replace('\n', ' ')); } } catch (Exception ex) { AppEnv.Log("Tapo: " + ex.Message); }
            try { _smart = _smart.Concat(await MeterSources.PollAsync(_net)).Concat(MqttMeters.Devices()).Concat(await ObiCloud.PollAsync(SecureStore.Get(this, "obiuser"), SecureStore.Get(this, "obipw"))).ToList(); } catch (Exception ex) { AppEnv.Log("Zähler: " + ex.Message); }
            try { _wan = await _client.GetWanAsync(); } catch (Exception ex) { _wan = null; AppEnv.Log("WAN: " + ex.Message); }
            try { PowerLog.Record(this, _smart); } catch (Exception ex) { AppEnv.Log("Stromverlauf: " + ex.Message); }
            try { Hist.Record(this, _net, _smart, _wan); } catch (Exception ex) { AppEnv.Log("Verlauf: " + ex.Message); }
            AppEnv.Log($"Geladen: {_net.Count} Geräte ({_net.Count(d => d.IsOnline)} online), {_smart.Count} Smart-Home-Geräte, Internet {(_wan?.Connected == true ? "ok" : "?")}");
            Crumb.Mark("Daten geladen"); _loaded = DateTime.Now; _status.Text = "Stand: " + _loaded.ToString("HH:mm:ss");
        }
        catch (Exception ex) { _status.Text = "Keine Verbindung: " + ex.Message; AppEnv.Log("Laden fehlgeschlagen: " + ex.GetType().Name + ": " + ex.Message); }
        finally { _busy = false; }
        Render();
    }

    async Task Act(string ok, Func<FritzClient, Task> a)
    {
        try { await a(_client!); AppEnv.Log("Aktion ok: " + ok); Toast(ok); await Task.Delay(1500); await LoadAsync(); }
        catch (Exception ex) { AppEnv.Log("Aktion fehlgeschlagen: " + ex.GetType().Name + ": " + ex.Message); Toast("Fehlgeschlagen: " + ex.Message); }
    }

    // ---------- Seiten ----------
    void Render()
    {
        for (int i = 0; i < _nav.ChildCount; i++) { var t = (TextView)_nav.GetChildAt(i)!; bool on = (string?)t.Tag == _page; t.SetTextColor(on ? Accent : Muted); t.SetTypeface(on ? Typeface.DefaultBold : Typeface.Default, on ? TypefaceStyle.Bold : TypefaceStyle.Normal); var pill = new GradientDrawable(); pill.SetCornerRadius(Dp(20)); pill.SetColor(on ? AccentBg : Color.Transparent); t.Background = pill; }
        try { UpdateNavBadges(); } catch (Exception ex) { AppEnv.Log("Badges: " + ex.Message); }
        for (int i = 0; i < _nav.ChildCount; i++) { var t = (TextView)_nav.GetChildAt(i)!; bool on = (string?)t.Tag == _page; t.SetTextColor(on ? Accent : Muted); t.SetTypeface(on ? Typeface.DefaultBold : Typeface.Default, on ? TypefaceStyle.Bold : TypefaceStyle.Normal); }
        Crumb.Mark("Render " + _page); _content.RemoveAllViews();
        AddPageHint();
        if (_page == "check") { try { CheckPage(); } catch (Exception ex) { SaveCrash(ex); NewCard().AddView(Tv("Die Prüfung konnte nicht angezeigt werden: " + ex.Message, 13, Bad, false)); } return; }
        if (_page == "log") { try { LogPage(); } catch (Exception ex) { NewCard().AddView(Tv("Protokoll nicht lesbar: " + ex.Message, 13, Bad, false)); } return; }
        if (_page == "cams") { try { CamsPage(); } catch (Exception ex) { SaveCrash(ex); NewCard().AddView(Tv("Die Kameras konnten nicht angezeigt werden: " + ex.Message, 13, Bad, false)); } return; }
        if (_page == "help") { try { HelpPage(); } catch (Exception ex) { SaveCrash(ex); NewCard().AddView(Tv("Die Hilfe konnte nicht angezeigt werden: " + ex.Message, 13, Bad, false)); } return; }
        if (_client == null) { var c = NewCard(); c.AddView(Tv("Noch nicht verbunden. Tippen Sie auf ⚙, um die FRITZ!Box einzutragen.", 14, Ink, false)); return; }
        try { switch (_page) { case "devices": Devices2(); break; case "heat": Heat(); break; case "plugs": Plugs2(); break; case "history": HistoryPage(); break; default: Home(); break; } }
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
        UpdateCard(false);
        Crumb.Mark("Home: Verlauf lesen"); var pts = Hist.Load(this, TimeSpan.FromHours(24)); Crumb.Mark("Home: Verlauf gelesen " + pts.Count);
        List<double>? Spark(Func<Pt, double?> f) { var l = pts.Select(f).Where(x => x.HasValue).Select(x => x!.Value).ToList(); if (l.Count > 60) { int st = (int)Math.Ceiling(l.Count / 60.0); l = l.Where((_, i) => i % st == 0).ToList(); } return l; }
        bool inet = _wan?.Connected == true; var th = _smart.Where(d => d.HasThermostat && d.IsPresent).ToList();
        int bad = _smart.Count(d => !d.IsPresent || d.BatteryLow), on = _net.Count(d => d.IsOnline);
        bool ok = inet && bad == 0;
        var hour = DateTime.Now.Hour; var hello = Tv(hour < 11 ? "Guten Morgen" : hour < 18 ? "Guten Tag" : "Guten Abend", 20, Ink, true); hello.SetPadding(Dp(4), 0, 0, Dp(6)); _content.AddView(hello);
        StatusHero(ok, inet, bad, on);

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
        Crumb.Mark("Home: fertig"); NasSection();
        var off = _net.Where(d => !d.IsOnline).ToList();
        if (off.Count > 0) { var n = NewCard(); n.AddView(Tv("Offline", 13, Muted, false)); n.AddView(Tv(string.Join(", ", off.Take(6).Select(d => d.DisplayName)) + (off.Count > 6 ? " …" : ""), 14, Ink, false)); }
    }

    static readonly System.Text.RegularExpressions.Regex NasRx = new(@"nas|synology|diskstation|qnap|truenas|storage", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Wake-on-LAN: nach Rückfrage über die FRITZ!Box und direkt vom Handy senden, danach nachsehen, ob das Gerät online kommt.</summary>
    void Wake(NetDevice d) => Ask($"Wake-on-LAN-Signal an „{d.DisplayName}“ senden?\n\nDas Gerät muss Wake-on-LAN unterstützen und aktiviert haben.", () => _ = WakeAsync(d));

    async Task WakeAsync(NetDevice d)
    {
        if (_client == null) return;
        bool viaBox = false, viaPhone = false; string err = "";
        try { await _client.WakeByBoxAsync(d.Mac); viaBox = true; } catch (Exception ex) { err = "Box: " + ex.Message; AppEnv.Log("WoL Box: " + ex.Message); }
        try { await Wol.SendAsync(d.Mac, d.Ip); viaPhone = true; } catch (Exception ex) { err += (err.Length > 0 ? " · " : "") + "Handy: " + ex.Message; AppEnv.Log("WoL Handy: " + ex.Message); }
        if (!viaBox && !viaPhone) { Toast("Aufwecken fehlgeschlagen – " + err); return; }
        Toast($"Aufwecken gesendet ({(viaBox && viaPhone ? "Box und Handy" : viaBox ? "über die Box" : "vom Handy")}). Ich prüfe gleich, ob „{d.DisplayName}“ online kommt.");
        _waking.Add(NasKey(d)); Render();
        try
        {
            for (int i = 0; i < 3; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(i == 0 ? 30 : 45));
                await LoadAsync();
                var nd = _net.FirstOrDefault(x => string.Equals(x.Mac, d.Mac, StringComparison.OrdinalIgnoreCase));
                if (nd?.IsOnline == true) { Toast($"„{d.DisplayName}“ ist jetzt online."); return; }
            }
        }
        finally { _waking.Remove(NasKey(d)); Render(); }
        Toast($"„{d.DisplayName}“ ist nach dem Aufwecken nicht online. Ist Wake-on-LAN im Gerät (BIOS/Netzwerkkarte, bei Synology: Einstellungen → Hardware & Energie) aktiviert?");
    }

    // ---------- NAS: erkennen, markieren, Status, aufwecken ----------
    readonly HashSet<string> _waking = new();
    static string NasKey(NetDevice d) => d.Mac.Length > 0 ? d.Mac.ToLowerInvariant() : d.Ip;
    HashSet<string> NasSet(string k) => new(SecureStore.Get(this, k).Split(';', StringSplitOptions.RemoveEmptyEntries));
    void NasSave(string k, HashSet<string> s) => SecureStore.Put(this, k, string.Join(";", s));
    bool IsNas(NetDevice d)
    {
        var key = NasKey(d); if (key.Length == 0) return false;
        if (NasSet("nas_yes").Contains(key)) return true;
        if (NasSet("nas_no").Contains(key)) return false;
        return NasRx.IsMatch(d.DisplayName + " " + d.Model);
    }
    void ToggleNas(NetDevice d)
    {
        var key = NasKey(d); if (key.Length == 0) return; bool now = IsNas(d);
        Ask(now ? $"„{d.DisplayName}“ nicht mehr als NAS anzeigen?" : $"„{d.DisplayName}“ als NAS markieren? Es erscheint dann mit Statusanzeige und Aufwecken-Knopf oben.", () =>
        {
            var yes = NasSet("nas_yes"); var no = NasSet("nas_no");
            if (now) { yes.Remove(key); no.Add(key); } else { no.Remove(key); yes.Add(key); }
            NasSave("nas_yes", yes); NasSave("nas_no", no); Render();
        });
    }

    /// <summary>Eine Karte mit allen NAS: je Zeile Statuspunkt (grün an / rot aus), Name, Adresse und – wenn aus – der Aufwecken-Knopf.</summary>
    void NasSection()
    {
        var list = _net.Where(IsNas).OrderBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return;
        var c = NewCard(); c.AddView(Tv(list.Count == 1 ? "NAS" : $"NAS ({list.Count})", 13, Muted, false));
        foreach (var d in list)
        {
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal }; row.SetGravity(GravityFlags.CenterVertical); row.SetPadding(0, Dp(8), 0, Dp(2));
            bool waking = _waking.Contains(NasKey(d));
            var dot = Tv("●", 20, waking ? Warn : d.IsOnline ? Good : Bad, false); dot.SetPadding(0, 0, Dp(10), 0); row.AddView(dot);
            var txt = new LinearLayout(this) { Orientation = Orientation.Vertical };
            txt.AddView(Tv(d.DisplayName, 15, Ink, true));
            txt.AddView(Tv((waking ? "wird aufgeweckt …" : d.IsOnline ? "An" : "Aus") + (d.Ip.Length > 0 ? " · " + d.Ip : ""), 12, waking ? Warn : d.IsOnline ? Good : Bad, false));
            row.AddView(txt, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            if (!d.IsOnline && !waking && d.Mac.Length > 0) row.AddView(Btn("⏻ Aufwecken", () => Wake(d)));
            row.LongClick += (_, _) => ToggleNas(d);
            c.AddView(row);
        }
    }

    void Devices()
    {
        NasSection();
        foreach (var grp in _net.GroupBy(d => d.IsOnline).OrderByDescending(g => g.Key))
        {
            var c = NewCard(); c.AddView(Tv(grp.Key ? $"Online ({grp.Count()})" : $"Offline ({grp.Count()})", 13, Muted, false));
            foreach (var d in grp.OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                var r = new LinearLayout(this) { Orientation = Orientation.Vertical }; r.SetPadding(0, Dp(8), 0, Dp(2));
                r.AddView(Tv(d.DisplayName, 15, Ink, true));
                var sub = string.Join(" · ", new[] { d.Ip, d.Connection, d.SignalText }.Where(x => !string.IsNullOrEmpty(x)));
                if (sub.Length > 0) r.AddView(Tv(sub, 12, Muted, false));
                r.LongClick += (_, _) => ToggleNas(d);
                if (d.Ip.Length > 0 && !d.IsGuest)
                    r.Click += (_, _) => Ask($"Internetzugang für „{d.DisplayName}“ {(d.WanAccess == "denied" ? "erlauben" : "sperren")}?", () => _ = Act("Gespeichert", c => c.SetWanAccessAsync(d.Ip, d.WanAccess == "denied")));
                if (!d.IsOnline && d.Mac.Length > 0)
                {
                    var wr = new LinearLayout(this) { Orientation = Orientation.Horizontal }; wr.SetPadding(0, Dp(6), 0, 0);
                    wr.AddView(Btn("⏻ Aufwecken (WoL)", () => Wake(d))); r.AddView(wr);
                }
                c.AddView(r);
            }
        }
        _content.AddView(Tv("Tippen auf ein Gerät: Internetzugang sperren oder erlauben (mit Rückfrage). Ausgeschaltete Geräte (z. B. das NAS) lassen sich mit „Aufwecken“ per Wake-on-LAN starten. Lange auf ein Gerät drücken: als NAS markieren oder die Markierung entfernen.", 12, Muted, false));
    }

    // ---------- Hilfe ----------
    void HelpPage()
    {
        void Section(string head, string body) { var c = NewCard(); c.AddView(Tv(head, 16, Ink, true)); var b = Tv(body, 13, Ink, false); b.SetPadding(0, Dp(4), 0, 0); b.SetLineSpacing(0, 1.15f); c.AddView(b); }
        var top = NewCard(); top.AddView(Tv("Hilfe", 20, Ink, true));
        top.AddView(Tv("Die App zeigt auf dem Handy, was Ihre FRITZ!Box im Heimnetz sieht, und steuert Heizkörperregler und Steckdosen. Sie spricht nur mit Ihrer FRITZ!Box – ohne Cloud und ohne Konto bei uns. Das Handy muss dafür im Heimnetz (WLAN) sein.", 13, Muted, false));
        var lg = Btn("📋 Protokoll anzeigen / teilen", () => { _page = "log"; Render(); }); top.AddView(lg);
        var back = Btn("Zurück zur Übersicht", () => { _page = "home"; Render(); }); var bl = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent); bl.TopMargin = Dp(8); top.AddView(back, bl);
        Section("Verbinden", "Tippen Sie auf ⚙ und tragen Sie die Adresse der FRITZ!Box (meist „fritz.box“), den Benutzernamen und das Kennwort ein. Lassen Sie den Benutzernamen leer, wird er automatisch erkannt. Das Kennwort wird verschlüsselt im Android-Keystore Ihres Handys gespeichert und nur an Ihre FRITZ!Box gesendet.\n\nTipp: Legen Sie in der FRITZ!Box einen eigenen Benutzer mit den Rechten „Smart Home“ und „FRITZ!Box Einstellungen“ an, statt Ihr Hauptkennwort zu verwenden.");
        Section("Übersicht", "Begrüßung und Gesamtzustand, vier Kacheln (Internet, Anschluss, Geräte online, Smart Home) mit Verlaufskurve der letzten 24 Stunden, Heizungsring und Liste der Geräte, die gerade nicht online sind. Mit ⟳ oben laden Sie neu; beim Öffnen der App passiert das automatisch, wenn die Daten älter als eine Minute sind.");
        Section("Geräte und Wake-on-LAN", "Alle Geräte im Heimnetz mit Name, Adresse, Verbindung (WLAN oder Kabel) und Online-Status. Tippen auf ein Gerät sperrt oder erlaubt seinen Internetzugang (mit Rückfrage).\n\nAusgeschaltete Geräte mit bekannter MAC-Adresse haben den Knopf „⏻ Aufwecken (WoL)“; NAS-Geräte stehen außerdem oben als eigene Karte (auch auf der Übersicht): pro NAS ein Statuspunkt (grün = an, rot = aus, orange = wird aufgeweckt) und bei „aus“ der Knopf „⏻ Aufwecken“. Mehrere NAS erscheinen untereinander, jedes mit eigenem Knopf. Wird ein NAS nicht erkannt (die Erkennung geht nach Namen wie NAS, Synology, QNAP), halten Sie die Zeile in der Geräteliste lange gedrückt und markieren es als NAS; dasselbe entfernt die Markierung wieder. Das Signal sendet die FRITZ!Box in ihr Heimnetz und das Handy zusätzlich selbst. Danach prüft die App bis zu zwei Minuten lang, ob das Gerät online kommt. Voraussetzung: Wake-on-LAN ist im Gerät eingeschaltet (bei Synology: Systemsteuerung → Hardware & Energie → „Wake on LAN aktivieren“).");
        Section("Heizung", "Jeder Heizkörperregler ist eine Kachel mit Ist-Temperatur, Status in Farbe (orange heizt, grün erreicht, rot-orange Boost, gelb Fenster offen, grau aus, rot nicht erreichbar), Balken bis zum Soll und Batterie. Oben stehen Durchschnitt und Warnungen. Mit − und + ändern Sie den Sollwert direkt in 0,5-Grad-Schritten; mehrere Klicks werden zu einem Befehl zusammengefasst. „Alle Komfort“, „Alle Absenken“ und „Frostschutz“ setzen alle erreichbaren Regler (mit Rückfrage; Komfort und Absenken nutzen die Werte des jeweiligen Reglers). Ein Tipp auf die Kachel öffnet das Detail: Drehregleranzeige, Komfort, Absenken, Aus, 30 Minuten Boost, Status und 24-Stunden-Verlauf. Den Heizplan selbst ändern Sie in der FRITZ!Box.");
        Section("Steckdosen", "Schaltbare Steckdosen mit Schalter, aktuellem Zustand und Leistung. Ein- und Ausschalten wird vorher bestätigt – angeschlossene Geräte verlieren dabei den Strom.");
        Section("Kacheln, Plaketten und Erklärungen", "Geräte, Heizung und Steckdosen sind Kacheln mit farbigem Rand: grün in Ordnung, gelb Hinweis, grau aus oder offline, rot Problem. Oben auf der Übersicht zeigt eine Statusleiste den Gesamtzustand. Unter den Menünamen stehen kleine Zahlen: Geräte online, Heizungswarnungen (⚠) und die Gesamtleistung der Steckdosen. Bei den Geräten filtern die Chips nach Online, Offline, WLAN und NAS. Die Heizungszahl heißt „gemessen“, darunter steht „Eingestellt“ (das Soll). Lange auf eine Kachel oder die Statusleiste drücken zeigt eine Erklärung dazu.");
        Section("Verlauf und Warnungen", "Der Verlauf zeigt Internet, Geräte und Heizung der letzten 24 Stunden. Unter „Warnungen im Hintergrund“ prüft das Handy etwa alle 15 Minuten im Heimnetz, ob das Internet getrennt ist, ein neues Gerät auftaucht oder ein Heizkörperregler ausfällt, und meldet es als Benachrichtigung. Außerhalb des Heimnetzes passiert nichts. Bei aktivem Energiesparmodus kann Android die Prüfung verzögern. Beim Einschalten fragt Android einmal nach der Erlaubnis für Benachrichtigungen.");
        Section("Von unterwegs: WireGuard-VPN", "Die App funktioniert nur im Heimnetz – auch Wake-on-LAN. Von unterwegs (mobile Daten, fremdes WLAN) brauchen Sie dafür eine VPN-Verbindung ins Heimnetz. Die FRITZ!Box kann das selbst (WireGuard), ohne Cloud-Dienst. Einmal einrichten:\n\n1. In der FRITZ!Box (Browser, fritz.box): Internet → Freigaben → Reiter „VPN (WireGuard)“. Die Menünamen können je nach FRITZ!OS-Version leicht abweichen.\n2. „Verbindung hinzufügen“ → „Einzelnes Gerät mit dem FRITZ!Box-Heimnetz verbinden“ (Handy). Einen Namen vergeben, z. B. „Handy“. Eventuell die Einrichtung durch Tastendruck an der Box bestätigen.\n3. Die Box zeigt einen QR-Code. Er enthält den Schlüssel – nicht weitergeben und nicht fotografieren.\n4. Auf dem Handy die kostenlose App „WireGuard“ installieren (Play Store). Dort „+“ → „QR-Code scannen“ und den Code der Box scannen. Tunnel benennen und speichern.\n5. Unterwegs in der WireGuard-App den Tunnel einschalten. Das Handy ist dann wie zu Hause im Heimnetz: FritzNetMonitor wie gewohnt öffnen, auf ⟳ tippen, NAS aufwecken. Danach den Tunnel wieder ausschalten.\n\nHinweise:\n• Dafür muss die Box aus dem Internet erreichbar sein. Bei Kabelanschlüssen (z. B. Vodafone) gibt es oft nur „DS-Lite“ ohne öffentliche IPv4-Adresse; dann geht das VPN nur über IPv6. Das Handy braucht dann ebenfalls IPv6 (Mobilfunk hat das meist). Die Box zeigt unter Internet → Online-Monitor bzw. in der WireGuard-Einrichtung an, ob sie erreichbar ist; klappt es nicht, hilft ein Blick in die Box-Hilfe zu „MyFRITZ!“ und „IPv6“.\n• Die Verbindung zur Box funktioniert über „fritz.box“ oder die Box-Adresse (meist 192.168.178.1). Tragen Sie sie bei ⚙ ein.\n• Die Warnungen im Hintergrund arbeiten nur im Heimnetz, nicht über das VPN.\n• Verlieren Sie das Handy, löschen Sie die Verbindung in der Box (Freigaben → VPN) – dann ist der Zugang gesperrt.");
        Section("Wenn etwas nicht geht", "• „Keine Verbindung“: Ist das Handy im Heimnetz und stimmen Adresse, Benutzer und Kennwort (⚙)?\n• Stürzt die App ab, zeigt sie beim nächsten Start ein Fenster „Letzter Fehler“. Der Text darin hilft bei der Fehlersuche.\n• Heizung oder Steckdosen fehlen: Der Benutzer braucht das Recht „Smart Home“.");
        var info = NewCard(); info.AddView(Tv("Über die App", 16, Ink, true));
        var vt = Tv("FritzNetMonitor für Android · Version " + AppVersion() + "\nAndroid " + global::Android.OS.Build.VERSION.Release + " · " + global::Android.OS.Build.Manufacturer + " " + global::Android.OS.Build.Model + "\nNeue Versionen: github.com/HiSchuminator/FritzNetMonitor/releases", 13, Muted, false); vt.SetPadding(0, Dp(4), 0, 0); vt.SetLineSpacing(0, 1.15f); info.AddView(vt);
    }

    // ---------- Heizung: Kacheln wie in Home-Assistant-Apps ----------
    string _heatFilter = "all"; string? _heatSel;
    readonly Dictionary<string, CancellationTokenSource> _stepSend = new();
    static string F1(double v) => v.ToString("0.0").Replace('.', ',');
    static Color Tint(Color c, int a) => Color.Argb(255, 255 + (c.R - 255) * a / 255, 255 + (c.G - 255) * a / 255, 255 + (c.B - 255) * a / 255);
    static readonly Color BoostC = Color.ParseColor("#F2571D");

    (string Kind, Color Col, string Text) HeatState(SmartDevice d)
    {
        if (!d.IsPresent) return ("offline", Bad, "⚠  Nicht erreichbar");
        if (d.WindowOpen) return ("window", Warn, "🪟  Fenster offen – Regler pausiert");
        if (d.Boost) return ("boost", BoostC, "⚡  Boost" + (d.BoostEnd != null ? " bis " + d.BoostEnd.Value.ToString("HH:mm") : ""));
        if (d.TSoll == null) return ("off", Color.ParseColor("#3B7DD8"), "❄  Aus – Frostschutz");
        if (d.TIst is double i && i < d.TSoll - 0.3) return ("heat", Hot, "🔥  Heizt");
        return ("idle", Good, "✔  Temperatur erreicht");
    }

    TextView Pill(string text, Color c) { var t = Tv(text, 12, c, true); t.SetPadding(Dp(10), Dp(4), Dp(10), Dp(4)); var bg = new GradientDrawable(); bg.SetCornerRadius(Dp(14)); bg.SetColor(Tint(c, 38)); t.Background = bg; return t; }
    TextView Chip(string text, bool on, Action a, bool scene = false)
    {
        var t = Tv(text, 13, on ? Color.White : scene ? Accent : Ink, on || scene); t.SetPadding(Dp(14), Dp(8), Dp(14), Dp(8));
        var bg = new GradientDrawable(); bg.SetCornerRadius(Dp(18)); bg.SetColor(on ? Accent : scene ? AccentBg : Card); if (!on && !scene) bg.SetStroke(Dp(1), Line); t.Background = bg; t.Click += (_, _) => a(); return t;
    }
    TextView RoundBtn(string text, Action a, int size = 36, float sp = 20)
    {
        var t = Tv(text, sp, Ink, false); t.Gravity = GravityFlags.Center; var bg = new GradientDrawable(); bg.SetShape(ShapeType.Oval); bg.SetColor(Color.White); bg.SetStroke(Dp(1), Line); t.Background = bg;
        t.LayoutParameters = new LinearLayout.LayoutParams(Dp(size), Dp(size)); t.Click += (_, _) => a(); return t;
    }

    /// <summary>+/− auf Kachel und Detail: Anzeige springt sofort, an die Box geht nach kurzer Pause nur der Endwert.</summary>
    void Step(SmartDevice d, double delta)
    {
        double now = d.TSoll ?? (delta > 0 ? (d.Absenk ?? 17) - delta : 8);
        double t = Math.Round((now + delta) * 2) / 2;
        d.TSoll = t < 8 ? null : Math.Min(28, t); d.Boost = false;
        Render();
        _ = SendSollAsync(d);
    }
    async Task SendSollAsync(SmartDevice d)
    {
        if (_client == null) return;
        if (_stepSend.TryGetValue(d.Ain, out var old)) old.Cancel();
        var cts = new CancellationTokenSource(); _stepSend[d.Ain] = cts; var target = d.TSoll;
        try { await Task.Delay(700, cts.Token); } catch (TaskCanceledException) { return; }
        try { await _client.SetThermostatAsync(d.Ain, target); await Task.Delay(1500); await LoadAsync(); }
        catch (Exception ex) { Toast("Fehlgeschlagen: " + ex.Message); await LoadAsync(); }
    }

    void HeatScene(string name, Func<SmartDevice, double?> val)
    {
        var th = _smart.Where(d => d.HasThermostat && d.IsPresent).ToList();
        if (th.Count == 0) { Toast("Kein erreichbarer Regler."); return; }
        Ask($"„{name}“ auf {th.Count} Regler anwenden?\n\n" + string.Join("\n", th.Take(10).Select(d => $"• {d.DisplayName}: {(val(d) is double v ? F1(v) + " °C" : "aus")}")), () => _ = Act($"{name}: {th.Count} Regler gesetzt", async c => { foreach (var d in th) { await c.SetThermostatAsync(d.Ain, val(d)); await Task.Delay(250); } }));
    }

    void Heat()
    {
        if (_heatSel != null) { var sd = _smart.FirstOrDefault(x => x.Ain == _heatSel); if (sd != null) { HeatDetail(sd); return; } _heatSel = null; }
        var th = _smart.Where(d => d.HasThermostat).OrderBy(d => d.Room.Length == 0).ThenBy(d => d.Room).ThenBy(d => d.DisplayName).ToList();
        if (th.Count == 0) { NewCard().AddView(Tv("Keine Heizkörperregler gefunden.", 14, Ink, false)); return; }
        int heating = th.Count(d => HeatState(d).Kind is "heat" or "boost"), wins = th.Count(d => d.WindowOpen), low = th.Count(d => d.BatteryLow), offl = th.Count(d => !d.IsPresent);
        var live = th.Where(d => d.IsPresent && d.TIst != null).ToList();
        var sum = NewCard();
        var big = Tv(live.Count > 0 ? F1(live.Average(d => d.TIst!.Value)) + " °C" : "–", 32, Ink, true); sum.AddView(big);
        sum.AddView(Tv($"Ø in den Räumen · {th.Count} Regler · Stand {_loaded:HH:mm}", 12, Muted, false));
        var ps = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false }; var pr = new LinearLayout(this) { Orientation = Orientation.Horizontal }; pr.SetPadding(0, Dp(8), 0, 0);
        void AddPill(string tx, Color c) { var p = Pill(tx, c); var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent); lp.RightMargin = Dp(6); pr.AddView(p, lp); }
        AddPill($"{heating} von {th.Count - offl} heizen", Hot);
        if (wins > 0) AddPill($"{wins} Fenster offen", Warn); if (low > 0) AddPill($"{low} Batterie schwach", Bad); if (offl > 0) AddPill($"{offl} nicht erreichbar", Bad);
        if (wins + low + offl == 0) AddPill("keine Auffälligkeiten", Good);
        ps.AddView(pr); sum.AddView(ps);

        void ChipRow(params (string Text, bool On, Action A, bool Scene)[] items)
        {
            var hs = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false }; var row = new LinearLayout(this) { Orientation = Orientation.Horizontal }; row.SetPadding(Dp(2), Dp(4), Dp(2), Dp(4));
            foreach (var it in items) { var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent); lp.RightMargin = Dp(8); row.AddView(Chip(it.Text, it.On, it.A, it.Scene), lp); }
            hs.AddView(row); _content.AddView(hs);
        }
        ChipRow(("Alle Komfort", false, () => HeatScene("Alle Komfort", d => d.Komfort ?? 21), true), ("Alle Absenken", false, () => HeatScene("Alle Absenken", d => d.Absenk ?? 17), true), ("Frostschutz", false, () => HeatScene("Frostschutz", d => null), true));
        ChipRow(new[] { ("all", "Alle"), ("heat", "Heizt"), ("off", "Aus"), ("warn", "Warnungen") }.Select(f => (f.Item2, _heatFilter == f.Item1, (Action)(() => { _heatFilter = f.Item1; Render(); }), false)).ToArray());

        var list = th.Where(d => { var k = HeatState(d).Kind; return _heatFilter switch { "heat" => k is "heat" or "boost", "off" => k == "off", "warn" => k is "window" or "offline" || d.BatteryLow, _ => true }; }).ToList();
        if (list.Count == 0) { _content.AddView(Tv("Keine Räume in dieser Auswahl.", 13, Muted, false)); return; }
        for (int i = 0; i < list.Count; i += 2)
        {
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal }; row.SetPadding(0, Dp(4), 0, Dp(4));
            for (int k = 0; k < 2; k++)
            {
                var lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1); lp.SetMargins(k == 0 ? 0 : Dp(5), 0, k == 0 ? Dp(5) : 0, 0);
                if (i + k < list.Count) row.AddView(HeatTile(list[i + k]), lp); else row.AddView(new Android.Views.View(this), lp);
            }
            _content.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        }
        _content.AddView(Tv("Tippen auf eine Kachel öffnet die Details. − und + ändern den Sollwert um 0,5 °C.", 12, Muted, false));
    }

    LinearLayout HeatTile(SmartDevice d)
    {
        var (hkind, col, text) = HeatState(d);
        var t = new LinearLayout(this) { Orientation = Orientation.Vertical }; t.SetPadding(Dp(12), Dp(12), Dp(12), Dp(10));
        var bg = new GradientDrawable(); bg.SetCornerRadius(Dp(20)); bg.SetColor(Tint(col, 34)); bg.SetStroke(Dp(1), Tint(col, 70)); t.Background = bg;
        var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        var nm = Tv(d.DisplayName, 13, Ink, true); nm.SetSingleLine(true); nm.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End; top.AddView(nm, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        if (d.Battery.Length > 0) top.AddView(Tv((d.BatteryLow ? "⚠ " : "") + d.Battery, 11, d.BatteryLow ? Bad : Muted, d.BatteryLow));
        t.AddView(top);
        if (d.Room.Length > 0) t.AddView(Tv(d.Room, 11, Muted, false));
        var ist = Tv(d.TIst is double i ? F1(i) + " °C" : "–", 28, Ink, true); ist.SetPadding(0, Dp(4), 0, 0); t.AddView(ist);
        if (d.TIst != null) t.AddView(Tv("gemessen", 11, Muted, false));
        var ban = Tv(text, 12, Color.White, true); ban.SetPadding(Dp(9), Dp(3), Dp(9), Dp(3)); var bgb = new GradientDrawable(); bgb.SetCornerRadius(Dp(10)); bgb.SetColor(col); ban.Background = bgb;
        t.AddView(ban, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(3) });
        var bar = new HeatBar(this); bar.Set(d.TIst, d.TSoll, col); var blp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(12)); blp.TopMargin = Dp(8); blp.BottomMargin = Dp(6); t.AddView(bar, blp);
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal }; row.SetGravity(GravityFlags.CenterVertical);
        var sl = new LinearLayout(this) { Orientation = Orientation.Vertical }; sl.AddView(Tv("Eingestellt", 11, Muted, false)); sl.AddView(Tv(d.TSoll is double s ? F1(s) + " °C" : "aus", 14, Ink, true));
        row.AddView(sl, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        if (d.IsPresent)
        {
            var m = RoundBtn("−", () => Step(d, -0.5)); var p = RoundBtn("+", () => Step(d, 0.5));
            ((LinearLayout.LayoutParams)m.LayoutParameters!).RightMargin = Dp(6); row.AddView(m); row.AddView(p);
        }
        t.AddView(row);
        t.Click += (_, _) => { _heatSel = d.Ain; Render(); };
        t.LongClick += (_, _) => Explain(text.TrimStart(' ', '\u00A0'), HeatExplain(hkind) + "\n\nDie große Zahl ist die gemessene Temperatur am Regler. „Eingestellt“ ist das Soll, das Sie mit − und + ändern.");
        return t;
    }

    void HeatDetail(SmartDevice d)
    {
        var (kind, col, text) = HeatState(d);
        var top = NewCard();
        var back = Btn("← Alle Räume", () => { _heatSel = null; Render(); }); top.AddView(back);
        var h = Tv(d.DisplayName, 20, Ink, true); h.SetPadding(0, Dp(8), 0, 0); top.AddView(h);
        top.AddView(Tv((d.Room.Length > 0 ? d.Room + " · " : "") + text, 13, col, true));
        if (d.IsPresent)
        {
            var dial = new DialView(this); dial.Set(d.TIst, d.TSoll, col, Ink, Muted, Line); top.AddView(dial, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
            var sr = new LinearLayout(this) { Orientation = Orientation.Horizontal }; sr.SetGravity(GravityFlags.Center);
            var m = RoundBtn("−", () => Step(d, -0.5), 52, 26); var p = RoundBtn("+", () => Step(d, 0.5), 52, 26); ((LinearLayout.LayoutParams)m.LayoutParameters!).RightMargin = Dp(28); sr.AddView(m); sr.AddView(p); top.AddView(sr);
            var pr = new LinearLayout(this) { Orientation = Orientation.Horizontal }; pr.SetPadding(0, Dp(14), 0, 0);
            void Pre(string big, string small, Action a, bool on) { var t = Tv(big + "\n" + small, 12, on ? Accent : Ink, on); t.Gravity = GravityFlags.Center; t.SetPadding(Dp(2), Dp(10), Dp(2), Dp(10)); var bg = new GradientDrawable(); bg.SetCornerRadius(Dp(16)); bg.SetColor(on ? AccentBg : Card); bg.SetStroke(Dp(1), on ? Accent : Line); t.Background = bg; t.Click += (_, _) => a(); var lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1); lp.SetMargins(Dp(3), 0, Dp(3), 0); pr.AddView(t, lp); }
            var kom = d.Komfort ?? 21; var abs = d.Absenk ?? 17;
            Pre(F1(kom) + "°", "Komfort", () => _ = Act("Komfort gesetzt", c => c.SetThermostatAsync(d.Ain, kom)), !d.Boost && d.TSoll == kom);
            Pre(F1(abs) + "°", "Absenken", () => _ = Act("Abgesenkt", c => c.SetThermostatAsync(d.Ain, abs)), !d.Boost && d.TSoll == abs);
            Pre("Aus", "Frostschutz", () => Ask($"Heizung „{d.DisplayName}“ ausschalten (Frostschutz)?", () => _ = Act("Heizung aus", c => c.SetThermostatAsync(d.Ain, null))), !d.Boost && d.TSoll == null);
            Pre("30", "Min. Boost", () => Ask($"Boost für „{d.DisplayName}“ 30 Minuten starten?", () => _ = Act("Boost gestartet", c => c.SetBoostAsync(d.Ain, 30))), d.Boost);
            top.AddView(pr);
            var eb = Btn("Temperatur eingeben …", () => AskTemp(d)); var elp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent); elp.TopMargin = Dp(10); top.AddView(eb, elp);
        }
        else top.AddView(Tv("Der Regler meldet sich nicht. Batterie prüfen oder näher an die FRITZ!Box bringen.", 13, Muted, false));

        var st = NewCard(); st.AddView(Tv("Status", 13, Muted, false));
        void Kv(string k, string v, Color c) { var r = new LinearLayout(this) { Orientation = Orientation.Horizontal }; r.SetPadding(0, Dp(6), 0, Dp(2)); r.AddView(Tv(k, 14, Muted, false), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1)); r.AddView(Tv(v, 14, c, false)); st.AddView(r); }
        Kv("Fenster", d.WindowOpen ? "offen – Regler pausiert" : "geschlossen", d.WindowOpen ? Warn : Ink);
        Kv("Batterie", d.Battery.Length == 0 ? "–" : d.Battery + (d.BatteryLow ? " · bald wechseln" : ""), d.BatteryLow ? Bad : Ink);
        Kv("Nächster Wechsel", d.NextChange != null ? $"{d.NextChange:ddd HH:mm}" + (d.NextTemp != null ? $" auf {F1(d.NextTemp.Value)} °C" : "") : "–", Ink);
        if (d.Komfort != null || d.Absenk != null) Kv("Komfort / Absenk", $"{(d.Komfort != null ? F1(d.Komfort.Value) : "–")} / {(d.Absenk != null ? F1(d.Absenk.Value) : "–")} °C", Ink);

        var pts = Hist.Load(this, TimeSpan.FromHours(24)); var now = DateTime.Now;
        var ist = pts.Select(q => (q, t: q.Th.FirstOrDefault(x => x.Name == d.DisplayName))).Where(x => x.t.Name != null).Select(x => (x.q.T, x.t.Ist)).ToList();
        var soll = pts.Select(q => (q, t: q.Th.FirstOrDefault(x => x.Name == d.DisplayName))).Where(x => x.t.Name != null && x.t.Soll > 0).Select(x => (x.q.T, x.t.Soll)).ToList();
        var ch = NewCard(); ch.AddView(Tv("Letzte 24 Stunden", 13, Muted, false));
        if (ist.Count < 2) ch.AddView(Tv("Der Verlauf füllt sich bei jeder Aktualisierung der App.", 13, Muted, false));
        else { var cv = new ChartView(this); cv.Set(now.AddHours(-24), now, "°C", new[] { new ChartView.Series("Ist", Hot, ist), new ChartView.Series("Soll", Accent, soll, true) }); ch.AddView(cv, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)); ch.AddView(Tv("Orange: Ist · Blau: Soll", 11, Muted, false)); }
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
