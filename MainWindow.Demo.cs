using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FritzNetMonitor;

public partial class MainWindow
{
    // ---------- Demo (--demo) ----------
    void LoadDemo()
    {
        var (net, smart, mesh) = DemoData.Create();
        _netAll = net; _zigAll = smart; _meshJson = mesh; _wlanEnv = WlanEnv.Demo();
        foreach (var d in _netAll) d.Smb = d.IsOnline ? true : null;
        DemoData.Enrich(_netAll, _zigAll, out _wan); History.SeedDemo(_netAll, _zigAll); Extras.Security = SecurityInfo.Demo(); Daily.SeedDemo(); EventLog.Demo(); SpeedTest.Demo();
        FinishRefresh();
        LoginView.Visibility = Visibility.Collapsed;
        MainView.Visibility = Visibility.Visible;
        SubText.Text = "Demo-Daten – keine Verbindung zur FRITZ!Box";
        LastUpdate.Text = "Demo";
        ApplyNetFilter();
        ZigGrid.ItemsSource = smart; _zigTiles?.Update(smart);
        var z = smart.Where(s => s.Radio != "DECT").ToList();
        StatZigOk.Text = z.Count(s => s.IsPresent && !s.BatteryLow).ToString();
        StatZigBad.Text = z.Count(s => !s.IsPresent || s.BatteryLow).ToString();
        RenderMap(true);
        UpdatePlan(); LoadDemoPlan(); RenderInet();
        { var a = Environment.GetCommandLineArgs(); int ti = Array.IndexOf(a, "--tab"); if (ti >= 0 && ti + 1 < a.Length) SelectTab(a[ti + 1]); else ApplyStartPage();
          if (a.Contains("--render-test")) Dispatcher.BeginInvoke(RenderTest, DispatcherPriority.ApplicationIdle);
          int hi = Array.IndexOf(a, "--helpat"); if (hi >= 0 && hi + 1 < a.Length) { var id = a[hi + 1]; Dispatcher.BeginInvoke(() => ShowHelp(id), DispatcherPriority.ApplicationIdle); } }

        // Testhilfe: --png <datei> rendert die Karte in eine Bilddatei und beendet die App
        var args = Environment.GetCommandLineArgs();
        int ex = Array.IndexOf(args, "--export-test");
        if (ex >= 0 && ex + 1 < args.Length)
        { var dir = args[ex + 1]; Dispatcher.BeginInvoke(() => ExportTest(dir), DispatcherPriority.ApplicationIdle); return; }
        int i = Array.IndexOf(args, "--png");
        if (i >= 0 && i + 1 < args.Length)
        {
            Dispatcher.BeginInvoke(() =>
            {
                var bytes = MapPngBytes();
                if (bytes != null) System.IO.File.WriteAllBytes(args[i + 1], bytes);
                Application.Current.Shutdown();
            }, DispatcherPriority.ApplicationIdle);
        }
    }
}
