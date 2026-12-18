using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Provider;
using Android.Widget;

namespace FritzNetMonitor.Droid;

/// <summary>Selbst-Update der App: sucht in den GitHub-Releases (Marke „android-v…“) nach einer neueren Version, lädt die APK und startet die Installation über den Android-Installer (Bestätigung durch den Nutzer bleibt Pflicht).</summary>
public partial class MainActivity
{
    const string UpdRepo = "HiSchuminator/FritzNetMonitor", UpdAction = "de.fritznetmonitor.android.INSTALL_STATUS";
    record UpdInfo(Version Version, string Notes, string Url, long Size);
    UpdInfo? _upd; string _updMsg = ""; bool _updBusy; BroadcastReceiver? _updRx;

    Version InstalledVersion() { try { var n = PackageManager!.GetPackageInfo(PackageName!, 0)!.VersionName ?? "0"; return Version.TryParse(n, out var v) ? v : new Version(0, 0); } catch { return new Version(0, 0); } }

    /// <summary>Beim Start höchstens einmal am Tag still prüfen; ein Fund erscheint als Karte oben auf „Übersicht“ und „Prüfen“.</summary>
    void AutoUpdateCheck()
    {
        if (SecureStore.Get(this, "updoff") == "1") return;
        if (DateTime.TryParse(SecureStore.Get(this, "updlast"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var last) && (DateTime.Now - last).TotalHours < 20) return;
        _ = CheckUpdateAsync(false);
    }

    async Task CheckUpdateAsync(bool manual)
    {
        if (_updBusy) return; _updBusy = true; if (manual) { _updMsg = "Suche …"; if (_page == "check") Render(); }
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("FritzNetMonitor-Android");
            var json = await http.GetStringAsync($"https://api.github.com/repos/{UpdRepo}/releases?per_page=20");
            using var doc = JsonDocument.Parse(json);
            UpdInfo? best = null;
            foreach (var r in doc.RootElement.EnumerateArray())
            {
                var tag = r.GetProperty("tag_name").GetString() ?? ""; if (!tag.StartsWith("android-v", StringComparison.OrdinalIgnoreCase) || (r.TryGetProperty("draft", out var dr) && dr.GetBoolean())) continue;
                if (!Version.TryParse(tag.Substring(9), out var v)) continue;
                foreach (var a in r.GetProperty("assets").EnumerateArray())
                {
                    var name = a.GetProperty("name").GetString() ?? ""; if (!name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)) continue;
                    if (best == null || v > best.Version) best = new UpdInfo(v, (r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "").Replace("#", "").Replace("*", "").Trim(), a.GetProperty("browser_download_url").GetString() ?? "", a.GetProperty("size").GetInt64());
                }
            }
            SecureStore.Put(this, "updlast", DateTime.Now.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _upd = best != null && best.Version > InstalledVersion() ? best : null;
            _updMsg = _upd != null ? "" : manual ? $"Sie haben die neueste Version ({InstalledVersion().ToString(3)})." : "";
            AppEnv.Log(_upd != null ? "Update verfügbar: " + _upd.Version : "Kein Update (installiert " + InstalledVersion().ToString(3) + ")");
        }
        catch (Exception ex) { AppEnv.Log("Update-Suche: " + ex.Message); if (manual) _updMsg = "Update-Suche nicht möglich: " + (ex is TaskCanceledException ? "keine Antwort" : ex.Message); }
        finally { _updBusy = false; }
        if (_page == "check" || _page == "home") Render();
    }

    /// <summary>Karte mit Hinweis, Knopf zum Installieren und manueller Suche. forced = auch ohne Fund zeigen (Seite „Prüfen“).</summary>
    void UpdateCard(bool forced)
    {
        if (_upd == null && !forced) return;
        var c = NewCard(); c.AddView(Tv(_upd != null ? $"⬆ Update {_upd.Version.ToString(3)} verfügbar" : "App-Update", 15, Ink, true));
        c.AddView(Tv($"Installiert: {InstalledVersion().ToString(3)}. Die App sucht beim Start einmal am Tag in den GitHub-Releases nach einer neuen Version.", 12, Muted, false));
        if (_upd != null)
        {
            if (_upd.Notes.Length > 0) c.AddView(Tv(_upd.Notes.Length > 500 ? _upd.Notes[..500] + " …" : _upd.Notes, 12, Ink, false));
            c.AddView(Btn($"Herunterladen und installieren ({_upd.Size / 1048576.0:0.#} MB)", () => _ = InstallUpdateAsync()));
        }
        if (_updMsg.Length > 0) c.AddView(Tv(_updMsg, 13, _updMsg.StartsWith("Update-Suche nicht") ? Bad : Muted, false));
        c.AddView(Btn(_updBusy ? "Suche …" : "Jetzt nach Updates suchen", () => _ = CheckUpdateAsync(true), true));
    }

    async Task InstallUpdateAsync()
    {
        var u = _upd; if (u == null || _updBusy) return;
        if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.O && !PackageManager!.CanRequestPackageInstalls())
        {
            Toast("Bitte erlauben Sie dieser App einmalig, Apps zu installieren – danach nochmal tippen.");
            StartActivity(new Intent("android.settings.MANAGE_UNKNOWN_APP_SOURCES", global::Android.Net.Uri.Parse("package:" + PackageName))); return;
        }
        _updBusy = true; _updMsg = "Lade herunter …"; if (_page == "check" || _page == "home") Render();
        try
        {
            var file = System.IO.Path.Combine(CacheDir!.AbsolutePath, "update.apk");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("FritzNetMonitor-Android");
                using var resp = await http.GetAsync(u.Url, HttpCompletionOption.ResponseHeadersRead); resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(); await using var dst = System.IO.File.Create(file); await src.CopyToAsync(dst);
            }
            if (new System.IO.FileInfo(file).Length != u.Size) throw new Exception("Der Download ist unvollständig.");
            var pi = PackageManager!.GetPackageArchiveInfo(file, 0);
            if (pi == null || pi.PackageName != PackageName) throw new Exception("Die Datei ist keine Version dieser App.");
            EnsureInstallReceiver();
            var inst = PackageManager.PackageInstaller!;
            var p = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
            int id = inst.CreateSession(p);
            using (var s = inst.OpenSession(id)!)
            {
                await using (var o = s.OpenWrite("app", 0, new System.IO.FileInfo(file).Length)!) { await using var f = System.IO.File.OpenRead(file); await f.CopyToAsync(o); s.Fsync(o); }
                var pend = PendingIntent.GetBroadcast(this, id, new Intent(UpdAction).SetPackage(PackageName), PendingIntentFlags.Mutable | PendingIntentFlags.UpdateCurrent)!;
                s.Commit(pend.IntentSender!);
            }
            _updMsg = "Installation gestartet – bestätigen Sie bitte im Android-Fenster.";
        }
        catch (Exception ex) { AppEnv.Log("Update-Installation: " + ex.Message); _updMsg = "Update-Suche nicht möglich: " + ex.Message; }
        finally { _updBusy = false; }
        if (_page == "check" || _page == "home") Render();
    }

    void EnsureInstallReceiver()
    {
        if (_updRx != null) return;
        _updRx = new InstallStatusReceiver(this);
        if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.Tiramisu) RegisterReceiver(_updRx, new IntentFilter(UpdAction), ReceiverFlags.NotExported); else RegisterReceiver(_updRx, new IntentFilter(UpdAction));
    }

    sealed class InstallStatusReceiver : BroadcastReceiver
    {
        readonly MainActivity _a; public InstallStatusReceiver(MainActivity a) { _a = a; }
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent == null) return;
            var status = (PackageInstallStatus)intent.GetIntExtra(PackageInstaller.ExtraStatus, -1);
            if (status == PackageInstallStatus.PendingUserAction)
            {
                var confirm = (Intent?)intent.GetParcelableExtra(Intent.ExtraIntent);
                if (confirm != null) { confirm.AddFlags(ActivityFlags.NewTask); _a.StartActivity(confirm); }
            }
            else if (status != PackageInstallStatus.Success)
            {
                var msg = intent.GetStringExtra(PackageInstaller.ExtraStatusMessage) ?? status.ToString();
                AppEnv.Log("Update-Installation: " + msg); _a._updMsg = "Installation nicht möglich: " + msg; _a.RunOnUiThread(() => { if (_a._page == "check" || _a._page == "home") _a.Render(); });
            }
        }
    }
}
