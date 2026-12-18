using Microsoft.Win32;

namespace FritzNetMonitor;

/// <summary>Infobereich-Symbol, Windows-Hinweise und Autostart.</summary>
public static class Tray
{
    static System.Windows.Forms.NotifyIcon? _icon;
    public static bool Exiting;
    public static Func<List<string>>? OnlineProvider;
    public static Func<bool?>? GuestState;
    public static Action? ToggleGuest, ToggleWidget;

    public static void Init(System.Windows.Window win, Action refresh)
    {
        if (_icon != null || AppEnv.Demo) return;
        var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"))?.Stream;
        _icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = stream != null ? new System.Drawing.Icon(stream) : System.Drawing.SystemIcons.Application,
            Text = "FritzNetMonitor " + Updater.Current.ToString(3), Visible = true
        };
        void Show() { win.Show(); if (win.WindowState == System.Windows.WindowState.Minimized) win.WindowState = System.Windows.WindowState.Maximized; win.Activate(); }
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add("Öffnen", null, (_, _) => Show());
            menu.Items.Add("Jetzt aktualisieren", null, (_, _) => refresh());
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            var names = OnlineProvider?.Invoke() ?? new List<string>();
            var sub = new System.Windows.Forms.ToolStripMenuItem($"Wer ist online? ({names.Count})");
            foreach (var n in names.Take(30)) sub.DropDownItems.Add(new System.Windows.Forms.ToolStripMenuItem(n) { Enabled = false });
            if (names.Count > 30) sub.DropDownItems.Add(new System.Windows.Forms.ToolStripMenuItem($"… und {names.Count - 30} weitere") { Enabled = false });
            if (names.Count == 0) sub.Enabled = false;
            menu.Items.Add(sub);
            var g = GuestState?.Invoke();
            if (g != null && ToggleGuest != null)
                menu.Items.Add(g.Value ? "Gastzugang ist AN – ausschalten …" : "Gastzugang ist AUS – einschalten …", null, (_, _) => ToggleGuest());
            if (ToggleWidget != null) menu.Items.Add("Widget ein/aus", null, (_, _) => ToggleWidget());
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("Beenden", null, (_, _) => { Exiting = true; Dispose(); System.Windows.Application.Current.Shutdown(); });
        };
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => Show();
        _icon.BalloonTipClicked += (_, _) => { Show(); var p = _clickPage; if (p != null) try { GoToPage?.Invoke(p); } catch { } };
    }

    public static void SetTooltip(string text)
    {
        if (_icon != null) _icon.Text = text.Length > 63 ? text[..63] : text;
    }

    /// <summary>Wird von der Hauptseite gesetzt: wechselt auf die angegebene Seite (Tab-Name).</summary>
    public static Action<string>? GoToPage;
    static string? _clickPage;

    /// <summary>Seite, die ein Klick auf die Windows-Meldung öffnen soll – nach Art der Meldung.</summary>
    static string? PageFor(string title) =>
        title.StartsWith("Problem erkannt") || title.StartsWith("Update verfügbar") || title.StartsWith("Verbindung") || title.StartsWith("Internet-Aussetzer") || title.StartsWith("Keine Verbindung") ? "AnalysisTab"
        : title.StartsWith("FRITZ!Box-Einstellung") ? "SetCheckTab"
        : title.StartsWith("Internet") ? "InetTab"
        : title.StartsWith("Gerät") || title.StartsWith("Neues Gerät") ? "NetTab"
        : title.StartsWith("Batterie") || title.StartsWith("Smart-Home") ? "ZigTab"
        : title.StartsWith("Heizung") ? "HeatTab"
        : null;

    public static void Notify(string title, string text, bool warn = false, string? page = null)
    {
        _clickPage = page ?? PageFor(title);
        _icon?.ShowBalloonTip(8000, title, text, warn ? System.Windows.Forms.ToolTipIcon.Warning : System.Windows.Forms.ToolTipIcon.Info);
        if (warn) PhoneAlert.Send(title, text, true);
    }

    public static void Dispose() { if (_icon != null) { _icon.Visible = false; _icon.Dispose(); _icon = null; } }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void ApplyAutostart(bool on)
    {
        if (AppEnv.Portable) return;   // portabel: keine Einträge in der Registry
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (k == null) return;
            if (on) k.SetValue("FritzNetMonitor", "\"" + Environment.ProcessPath + "\" --tray");
            else k.DeleteValue("FritzNetMonitor", false);
        }
        catch { }
    }
}

/// <summary>Vergleicht zwei Aktualisierungen und meldet Änderungen.</summary>
public class ChangeWatcher
{
    Dictionary<string, bool>? _net;
    Dictionary<string, (bool present, bool batt)>? _smart;
    bool? _inet;
    readonly HashSet<string> _batteryNotified = new();
    readonly Dictionary<string, int> _missing = new();
    readonly HashSet<string> _wasOfflineLogged = new();
    readonly HashSet<string> _urgentOff = new();

    /// <summary>Stille Zeiten (z. B. 22:00–07:00, auch über Mitternacht).</summary>
    public static bool Quiet(AppSettings s)
    {
        if (!s.QuietEnabled || !TimeSpan.TryParse(s.QuietFrom, out var a) || !TimeSpan.TryParse(s.QuietTo, out var b)) return false;
        var n = DateTime.Now.TimeOfDay;
        return a <= b ? n >= a && n < b : n >= a || n < b;
    }

    public void Check(List<NetDevice> net, List<SmartDevice> smart, WanInfo? wan, List<string> fresh)
    {
        var s = AppSettingsStore.Current;
        var nowNet = net.Where(d => d.Key.Length > 0).GroupBy(d => d.Key).ToDictionary(g => g.Key, g => g.Any(x => x.IsOnline));
        var nowSmart = smart.ToDictionary(d => d.Key, d => (d.IsPresent, d.BatteryLow));
        var lines = new List<(string t, string x, bool warn)>();
        var urgentLines = new List<(string t, string x, bool warn)>();

        if (_net != null)          // erster Durchlauf = Ausgangsbasis, keine Meldungen
        {
            if (s.NotifyOffline)
            {
                // Wenn Geräte als „wichtig“ markiert sind, gelten die Meldungen nur für diese.
                bool onlyImportant = net.Any(d => d.IsImportant);
                int need = s.OfflineConfirm ? 2 : 1;
                var went = new List<string>(); var urgent = new List<string>(); var confirmed = new List<NetDevice>(); var wentDev = new List<NetDevice>(); var urgentDev = new List<NetDevice>();
                foreach (var d in net)
                {
                    if (d.Key.Length == 0 || d.IsGuest) continue;
                    if (d.IsOnline) { _missing.Remove(d.Key); continue; }
                    bool wasOn = _net.TryGetValue(d.Key, out var was) && was;
                    if (!wasOn && !_missing.ContainsKey(d.Key)) continue;
                    _missing[d.Key] = _missing.GetValueOrDefault(d.Key) + 1;
                    if (_missing[d.Key] == need)
                    {
                        bool isUrgent = s.ImportantAlarm && (d.IsImportant || (d.Group.Length > 0 && s.AlarmGroups.Contains(d.Group, StringComparer.OrdinalIgnoreCase)));
                        confirmed.Add(d);
                        if (isUrgent) { urgent.Add(d.DisplayName); urgentDev.Add(d); _urgentOff.Add(d.Key); }
                        else if (!onlyImportant || d.IsImportant) { went.Add(d.DisplayName); wentDev.Add(d); }
                    }
                }
                // Mehrere Geräte hinter demselben Adapter/Repeater (oder fast alle auf einmal): als eine Ursache melden
                var causeKeys = new HashSet<string>();
                foreach (var g in Cause.Find(confirmed, net))
                {
                    if (!g.Devices.Any(d => d.IsImportant || !onlyImportant)) continue;
                    var line = ("Gerät offline", Cause.Text(g), true); lines.Add(line);
                    if (g.Devices.Any(d => urgentDev.Contains(d))) urgentLines.Add(line);
                    foreach (var d in g.Devices) causeKeys.Add(d.Key);
                }
                int onlineBefore = _net.Count(kv => kv.Value);
                if (confirmed.Count >= 4 && onlineBefore > 0 && confirmed.Count >= 0.6 * onlineBefore)
                {
                    var line = ("Gerät offline", $"{confirmed.Count} von {onlineBefore} Geräten gleichzeitig ausgefallen – vermutlich ein gemeinsames Problem (Switch, Stromversorgung oder FRITZ!Box), nicht die einzelnen Geräte.", true);
                    lines.Add(line); urgentLines.Add(line);
                    foreach (var d in confirmed) causeKeys.Add(d.Key);
                }
                went = wentDev.Where(d => !causeKeys.Contains(d.Key)).Select(d => d.DisplayName).ToList();
                urgent = urgentDev.Where(d => !causeKeys.Contains(d.Key)).Select(d => d.DisplayName).ToList();
                if (went.Count > 0) lines.Add(("Gerät offline", Join(went), false));
                if (urgent.Count > 0) { var l = ("Gerät offline", "★ Wichtig: " + Join(urgent), true); lines.Add(l); urgentLines.Add(l); }
                foreach (var d in net)
                    if (d.IsOnline && _urgentOff.Remove(d.Key)) { var l = ("Gerät wieder online", "★ " + d.DisplayName, false); lines.Add(l); urgentLines.Add(l); }
            }
            if (s.NotifyNew && fresh.Count > 0) lines.Add(("Neues Gerät im Netz", Join(fresh), true));
            if (s.NotifyBattery)
            {
                foreach (var d in smart)
                {
                    if (d.BatteryLow && _batteryNotified.Add(d.Key)) lines.Add(("Batterie schwach", d.DisplayName, true));
                    if (!d.BatteryLow) _batteryNotified.Remove(d.Key);
                    if (!d.IsPresent && _smart != null && _smart.TryGetValue(d.Key, out var was) && was.present) lines.Add(("Smart-Home-Gerät nicht erreichbar", d.DisplayName, true));
                }
            }
            if (s.NotifyInternet && wan != null && _inet != null && _inet != wan.Connected)
                lines.Add((wan.Connected ? "Internet wieder verbunden" : "Internetverbindung getrennt", wan.Connected ? "Die FRITZ!Box ist wieder online." : (wan.LastError is { Length: > 0 } e && e != "ERROR_NONE" ? e : "Die FRITZ!Box hat keine Verbindung zum Internet."), !wan.Connected));
        }
        // Probleme aus der Analyse (nur neue; dieselbe Meldung höchstens alle 3 Tage)
        var problems = new List<(string t, string x, bool warn)>();
        if (_net != null && s.NotifyProblems)
        {
            try
            {
                var now = DateTime.Now;
                foreach (var k in s.ProblemSeen.Where(kv => now - kv.Value > TimeSpan.FromDays(20)).Select(kv => kv.Key).ToList()) s.ProblemSeen.Remove(k);
                foreach (var f in Diagnose.Rules(wan, net, smart).Where(f => f.Sev >= 2 || (f.Sev >= 1 && f.Area == "Updates" && s.NotifyUpdates)))
                {
                    var key = f.Area + "|" + System.Text.RegularExpressions.Regex.Replace(f.Text, @"[\d.,]+", "#");
                    if (s.ProblemSeen.TryGetValue(key, out var seen) && now - seen < TimeSpan.FromDays(f.Area == "Updates" ? 14 : 3)) continue;
                    s.ProblemSeen[key] = now;
                    problems.Add((f.Area == "Updates" ? "Update verfügbar" : "Problem erkannt: " + f.Area, f.Text, f.Sev >= 2));
                }
                if (problems.Count > 0) AppSettingsStore.Save();
            }
            catch (Exception ex) { AppEnv.Log("Problemhinweis: " + ex.Message); }
        }
        // Störungsprotokoll: unabhängig von Benachrichtigungen und Stillen Zeiten
        if (_net != null)
        {
            foreach (var (t, x, w) in lines)
                EventLog.Add(t.StartsWith("Internet") ? "Internet" : t.StartsWith("Gerät") ? "Gerät" : t.StartsWith("Neues") ? "Neu" : "Smart Home", t.StartsWith("Gerät") || t.StartsWith("Neues") || t.StartsWith("Batterie") ? $"{t}: {x}" : t.StartsWith("Smart") ? $"{x}: nicht erreichbar" : (t.Contains("getrennt") ? $"{t} ({x})" : t), w, t.Contains("getrennt") ? OutageLog.Snapshot(wan) : null);
            foreach (var d in net)
                if (d.IsOnline && !d.IsGuest && d.Key.Length > 0 && _net.TryGetValue(d.Key, out var was0) && !was0 && (_wasOfflineLogged.Remove(d.Key)))
                    EventLog.Add("Gerät", $"{d.DisplayName} ist wieder online", false);
            int need2 = s.OfflineConfirm ? 2 : 1;
            foreach (var d in net) if (!d.IsOnline && _missing.GetValueOrDefault(d.Key) >= need2) _wasOfflineLogged.Add(d.Key);
        }
        if (!Quiet(s)) foreach (var (t, x, w) in lines.Concat(problems.Take(3))) Tray.Notify(t, x, w);
        else foreach (var (t, x, w) in urgentLines) Tray.Notify(t, x, w);   // wichtige Geräte: auch in den stillen Zeiten
        _net = nowNet; _smart = nowSmart; if (wan != null) _inet = wan.Connected;
    }

    static string Join(List<string> l) => l.Count <= 4 ? string.Join(", ", l) : string.Join(", ", l.Take(4)) + $" und {l.Count - 4} weitere";
}
