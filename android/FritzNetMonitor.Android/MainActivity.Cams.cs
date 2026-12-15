using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Widget;
using System.Net.Sockets;
using System.Text.Json;

namespace FritzNetMonitor.Droid;

/// <summary>Kameras (Tapo & Co.): Liste, Erreichbarkeit, Live-Bild über RTSP. Zugangsdaten verschlüsselt im Android-Keystore, nur im Heimnetz nutzbar.</summary>
public class CamItem { public string Name { get; set; } = ""; public string Ip { get; set; } = ""; public string User { get; set; } = ""; public string Pw { get; set; } = ""; }

public partial class MainActivity
{
    readonly Dictionary<string, bool?> _camUp = new();

    List<CamItem> LoadCams()
    {
        try { var s = SecureStore.Get(this, "cams"); return s.Length == 0 ? new() : JsonSerializer.Deserialize<List<CamItem>>(s) ?? new(); }
        catch (Exception ex) { AppEnv.Log("Kamera: Liste nicht lesbar: " + ex.Message); return new(); }
    }
    void SaveCams(List<CamItem> l) => SecureStore.Put(this, "cams", JsonSerializer.Serialize(l));

    static async Task<bool> PortOpen(string ip, int port)
    {
        try { using var t = new TcpClient(); using var cts = new CancellationTokenSource(2500); await t.ConnectAsync(ip, port, cts.Token); return true; } catch { return false; }
    }

    void CamsPage()
    {
        var cams = LoadCams();
        var head = NewCard();
        head.AddView(Tv("Kameras", 16, Ink, true));
        var info = Tv("Live-Bild von Kameras im Heimnetz (z. B. Tapo C200/C230). Dafür braucht jede Kamera ein Kamerakonto aus der Tapo-App (Kamera → Einstellungen → Erweiterte Einstellungen → Kamerakonto). Das Handy muss im WLAN zu Hause sein.", 12.5f, Muted, false); info.SetPadding(0, Dp(4), 0, Dp(8)); head.AddView(info);
        head.AddView(Btn("Kamera hinzufügen", () => EditCam(null)));
        if (cams.Count == 0) { NewCard().AddView(Tv("Noch keine Kamera eingerichtet.", 14, Muted, false)); return; }
        foreach (var c in cams)
        {
            var cc = c; var card = NewCard();
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal }; row.SetGravity(GravityFlags.CenterVertical);
            bool? up = _camUp.TryGetValue(c.Ip, out var u) ? u : null;
            var dot = Tv("●  ", 16, up == true ? Good : up == false ? Bad : Muted, false); row.AddView(dot);
            var nm = Tv(c.Name.Length > 0 ? c.Name : c.Ip, 16, Ink, true); row.AddView(nm, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            card.AddView(row);
            card.AddView(Tv(c.Ip + (up == true ? " · erreichbar" : up == false ? " · nicht erreichbar (Strom, WLAN, Kamerakonto?)" : ""), 12, Muted, false));
            var btns = new LinearLayout(this) { Orientation = Orientation.Horizontal }; btns.SetPadding(0, Dp(8), 0, 0);
            btns.AddView(Btn("▶ Live", () => LiveCam(cc))); btns.AddView(Btn("Bearbeiten", () => EditCam(cc), true)); btns.AddView(Btn("Entfernen", () => Ask($"Kamera „{cc.Name}“ aus der App entfernen?", () => { var l = LoadCams(); l.RemoveAll(x => x.Ip == cc.Ip); SaveCams(l); AppEnv.Log("Kamera entfernt: " + cc.Ip); Render(); }), true));
            card.AddView(btns);
            _ = CheckCam(c);
        }
    }

    async Task CheckCam(CamItem c)
    {
        bool ok = await PortOpen(c.Ip, 554);
        bool changed = !_camUp.TryGetValue(c.Ip, out var o) || o != ok; _camUp[c.Ip] = ok;
        if (changed) { AppEnv.Log($"Kamera {c.Name} ({c.Ip}): {(ok ? "erreichbar" : "nicht erreichbar (Port 554)")}"); if (_page == "cams") RunOnUiThread(() => { try { Render(); } catch { } }); }
    }

    void EditCam(CamItem? c)
    {
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical }; box.SetPadding(Dp(20), Dp(8), Dp(20), 0);
        EditText F(string hint, string v, bool pw = false) { var e = new EditText(this) { Hint = hint, Text = v }; e.SetSingleLine(true); e.InputType = pw ? InputTypes.ClassText | InputTypes.TextVariationPassword : InputTypes.ClassText | InputTypes.TextVariationUri; box.AddView(e); return e; }
        var name = F("Name (z. B. Wohnzimmer)", c?.Name ?? ""); var ip = F("IP-Adresse (z. B. 192.168.178.121)", c?.Ip ?? ""); var user = F("Benutzer des Kamerakontos", c?.User ?? ""); var pw = F(c == null ? "Kennwort des Kamerakontos" : "Kennwort (leer = unverändert)", "", true);
        box.AddView(Tv("Das ist das Kamerakonto aus der Tapo-App, nicht Ihr Tapo-Cloud-Login. Die Daten werden verschlüsselt auf diesem Handy gespeichert.", 12, Muted, false));
        new AlertDialog.Builder(this)!.SetTitle(c == null ? "Kamera hinzufügen" : "Kamera bearbeiten")!.SetView(box)!
            .SetPositiveButton("Speichern", (_, _) =>
            {
                var a = ip.Text!.Trim();
                if (!System.Net.IPAddress.TryParse(a, out var addr) || addr.AddressFamily != AddressFamily.InterNetwork) { Toast("Bitte eine IPv4-Adresse eingeben, z. B. 192.168.178.121."); return; }
                var l = LoadCams();
                if (c == null) { if (l.Any(x => x.Ip == a)) { Toast("Diese Kamera gibt es schon."); return; } if (pw.Text!.Length == 0 || user.Text!.Trim().Length == 0) { Toast("Benutzer und Kennwort fehlen."); return; } l.Add(new CamItem { Name = name.Text!.Trim(), Ip = a, User = user.Text.Trim(), Pw = pw.Text }); }
                else { var x = l.First(k => k.Ip == c.Ip); x.Name = name.Text!.Trim(); x.Ip = a; x.User = user.Text!.Trim(); if (pw.Text!.Length > 0) x.Pw = pw.Text; }
                SaveCams(l); AppEnv.Log($"Kamera gespeichert: {name.Text} ({a}), Benutzer {(user.Text!.Trim().Length > 0 ? "gesetzt" : "leer")}"); Render();
            })!.SetNegativeButton("Abbrechen", (_, _) => { })!.Show();
    }

    void LiveCam(CamItem c)
    {
        string url = $"rtsp://{Uri.EscapeDataString(c.User)}:{Uri.EscapeDataString(c.Pw)}@{c.Ip}:554/stream2";
        AppEnv.Log($"Kamera {c.Name} ({c.Ip}): Live-Bild startet (stream2)");
        var root = new FrameLayout(this); root.SetBackgroundColor(Color.Black);
        var vv = new VideoView(this); root.AddView(vv, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent, GravityFlags.Center));
        var msg = Tv("Verbinde …", 14, Color.White, false); msg.Gravity = GravityFlags.Center; root.AddView(msg, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Center));
        var dlg = new AlertDialog.Builder(this, global::Android.Resource.Style.ThemeBlackNoTitleBarFullScreen)!.SetView(root)!.SetCancelable(true)!.Create()!;
        vv.Prepared += (_, _) => { msg.Visibility = ViewStates.Gone; AppEnv.Log($"Kamera {c.Name}: Live-Bild läuft"); };
        vv.Error += (_, e) => { msg.Visibility = ViewStates.Visible; msg.Text = "Kein Live-Bild.\nPrüfen: Kamerakonto (Benutzer/Kennwort), Kamera erreichbar, Handy im selben WLAN."; AppEnv.Log($"Kamera {c.Name} ({c.Ip}): Live-Bild fehlgeschlagen (Fehler {e.What}/{e.Extra})"); e.Handled = true; };
        root.Click += (_, _) => dlg.Dismiss();
        dlg.DismissEvent += (_, _) => { try { vv.StopPlayback(); } catch { } };
        dlg.Show(); vv.SetVideoURI(global::Android.Net.Uri.Parse(url)); vv.Start();
        Toast("Zum Schließen tippen");
    }
}
