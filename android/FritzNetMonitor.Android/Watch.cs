using Android.App;
using Android.Content;
using Android.OS;

namespace FritzNetMonitor.Droid;

/// <summary>Prüfung im Hintergrund: alle ca. 15 Minuten (wenn eingeschaltet) wird die FRITZ!Box im Heimnetz abgefragt, ein Messpunkt gespeichert
/// und bei Störungen eine Benachrichtigung gezeigt. Außerhalb des Heimnetzes passiert nichts.</summary>
public static class Watch
{
    const string Channel = "fnm-alerts";
    static ISharedPreferences St(Context c) => c.GetSharedPreferences("fnm-state", FileCreationMode.Private)!;
    public static bool Enabled(Context c) => St(c).GetBoolean("enabled", false);
    public static DateTime? LastRun(Context c) => St(c).GetLong("last", 0) is long l and > 0 ? new DateTime(l) : null;

    public static void SetEnabled(Context c, bool on)
    {
        St(c).Edit()!.PutBoolean("enabled", on)!.Apply();
        Schedule(c, on);
    }

    public static void Schedule(Context c, bool on)
    {
        var am = (AlarmManager)c.GetSystemService(Context.AlarmService)!;
        var pi = PendingIntent.GetBroadcast(c, 1, new Intent(c, typeof(MonitorReceiver)), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
        if (on) am.SetInexactRepeating(AlarmType.ElapsedRealtimeWakeup, SystemClock.ElapsedRealtime() + 5 * 60_000, AlarmManager.IntervalFifteenMinutes, pi);
        else am.Cancel(pi);
    }

    /// <summary>Ein Durchlauf. Gibt die erzeugten Meldungen zurück (leer = alles in Ordnung oder Box nicht erreichbar).</summary>
    public static async Task<List<string>> RunAsync(Context c, bool notify = true)
    {
        var alerts = new List<string>();
        FritzClient.HandlerFactory = cr => new SocketsHttpHandler { Credentials = cr };
        var host = SecureStore.Get(c, "host"); var user = SecureStore.Get(c, "user"); var pw = SecureStore.Get(c, "pw");
        if (host.Length == 0 || pw.Length == 0) return alerts;
        var st = St(c); var ed = st.Edit()!;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var work = Task.Run(async () =>
            {
                if (user.Length == 0) user = await FritzClient.GetFirstUserAsync(host);
                using var cl = new FritzClient(host, user, pw);
                var net = await cl.GetNetworkDevicesAsync();            // schlägt außerhalb des Heimnetzes fehl → keine Meldung
                List<SmartDevice> smart = new(); WanInfo? wan = null;
                try { smart = await cl.GetSmartDevicesAsync(); } catch { }
                try { wan = await cl.GetWanAsync(); } catch { }
                return (net, smart, wan);
            });
            if (await Task.WhenAny(work, Task.Delay(Timeout.Infinite, cts.Token)) != work) return alerts;
            var (net, smart, wan) = await work;
            Hist.Record(c, net, smart, wan);
            ed.PutLong("last", DateTime.Now.Ticks);

            // Gerätewächter (gemeinsame Logik mit Windows und NAS-Dienst): Dauergeräte, die länger als 2 Stunden fehlen. „Neues Gerät“ meldet der Block weiter unten.
            try
            {
                var dir = c.FilesDir!.AbsolutePath; var evs = new DeviceWatch(dir).Update(net, DateTime.Now);
                new WatchLog(dir).Add(evs);
                foreach (var e in evs.Where(e => e.Warn && !e.Title.StartsWith("Neues Gerät"))) alerts.Add(e.Title + "|" + e.Text);
            }
            catch (Exception ex) { AppEnv.Log("Gerätewächter: " + ex.Message); }

            // Internet
            bool wasDown = st.GetBoolean("inet-down", false);
            if (wan != null && !wan.Connected) { if (!wasDown) alerts.Add("Internet getrennt|Die FRITZ!Box meldet keine Internetverbindung."); ed.PutBoolean("inet-down", true); }
            else if (wan != null && wasDown) { alerts.Add("Internet wieder verbunden|Die Verbindung steht wieder."); ed.PutBoolean("inet-down", false); }

            // Neue Geräte (beim ersten Durchlauf nur merken)
            var known = (st.GetStringSet("macs", null) ?? new List<string>()).ToHashSet();
            var seen = net.Where(d => d.Mac.Length > 0).Select(d => d.Mac).ToHashSet();
            if (known.Count > 0)
            {
                var fresh = net.Where(d => d.IsOnline && d.Mac.Length > 0 && !known.Contains(d.Mac)).ToList();
                if (fresh.Count == 1) alerts.Add($"Neues Gerät im Netz|{fresh[0].DisplayName} ({fresh[0].Ip}) – kennen Sie dieses Gerät?");
                else if (fresh.Count > 1) alerts.Add($"{fresh.Count} neue Geräte im Netz|{string.Join(", ", fresh.Take(4).Select(d => d.DisplayName))}{(fresh.Count > 4 ? " …" : "")}");
            }
            ed.PutStringSet("macs", known.Concat(seen).Distinct().ToList());

            // Heizkörperregler: nicht erreichbar / Batterie schwach (je Zustand nur einmal melden)
            var flagged = (st.GetStringSet("th-flags", null) ?? new List<string>()).ToHashSet(); var flagsNow = new HashSet<string>();
            foreach (var d in smart.Where(d => d.HasThermostat))
            {
                if (!d.IsPresent) { flagsNow.Add("off:" + d.Ain); if (!flagged.Contains("off:" + d.Ain)) alerts.Add($"Heizkörperregler nicht erreichbar|{d.DisplayName} meldet sich nicht mehr."); }
                else if (d.BatteryLow) { flagsNow.Add("bat:" + d.Ain); if (!flagged.Contains("bat:" + d.Ain)) alerts.Add($"Batterie schwach|Heizkörperregler {d.DisplayName}: bitte Batterien wechseln."); }
            }
            ed.PutStringSet("th-flags", flagsNow.ToList());
        }
        catch (Exception ex) { AppEnv.Log("Hintergrundprüfung: " + ex.Message); }
        finally { ed.Apply(); }
        if (notify) { int i = 0; foreach (var a in alerts) { var p = a.Split('|', 2); Notify(c, 100 + i++, p[0], p.Length > 1 ? p[1] : ""); } }
        return alerts;
    }

    public static void Notify(Context c, int id, string title, string text)
    {
        var nm = (NotificationManager)c.GetSystemService(Context.NotificationService)!;
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O && nm.GetNotificationChannel(Channel) == null)
            nm.CreateNotificationChannel(new NotificationChannel(Channel, "Warnungen", NotificationImportance.High) { Description = "Störungen im Heimnetz" });
        var tap = PendingIntent.GetActivity(c, 0, new Intent(c, typeof(MainActivity)), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var b = Build.VERSION.SdkInt >= BuildVersionCodes.O ? new Notification.Builder(c, Channel) : new Notification.Builder(c);
        b.SetSmallIcon(global::Android.Resource.Drawable.StatSysWarning)!.SetContentTitle(title)!.SetContentText(text)!.SetStyle(new Notification.BigTextStyle().BigText(text))!.SetContentIntent(tap)!.SetAutoCancel(true);
        try { nm.Notify(id, b.Build()); } catch (Exception ex) { AppEnv.Log("Benachrichtigung: " + ex.Message); }
    }
}

[BroadcastReceiver(Exported = false)]
public class MonitorReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null) return; var pr = GoAsync(); var app = context.ApplicationContext!;
        Task.Run(async () => { try { if (Watch.Enabled(app)) await Watch.RunAsync(app); } finally { pr?.Finish(); } });
    }
}

[BroadcastReceiver(Exported = true, Enabled = true)]
[IntentFilter(new[] { Intent.ActionBootCompleted })]
public class BootReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent) { if (context != null && Watch.Enabled(context)) Watch.Schedule(context, true); }
}
