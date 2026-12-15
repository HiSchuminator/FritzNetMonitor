using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FritzNetMonitor;

public partial class MainWindow
{
    // ================= Navigation & Raumplan =================
    PlanView? _plan;

    void InitPlan()
    {
        _plan = new PlanView { OwnerWindow = this };
        _plan.ShowKey = key =>
        {
            var d = _netAll.FirstOrDefault(x => x.Key == key);
            if (d != null) { ShowDetail(DetailBuilder.FromNet(d, _shareAll)); return; }
            var s = _zigAll.FirstOrDefault(x => x.Key == key);
            if (s != null) ShowDetail(DetailBuilder.FromSmart(s));
        };
        PlanHost.Content = _plan;
    }

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string name && FindName(name) is TabItem t && Tabs != null) Tabs.SelectedItem = t;
    }

    void SelectTab(string name)
    {
        if (FindName(name) is TabItem t) Tabs.SelectedItem = t;
    }

    void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Tabs) return;                    // nur das TabControl selbst, nicht Combos/Listen darin
        var name = (Tabs.SelectedItem as TabItem)?.Name;
        if (name != null && name != "HelpTab" && name != "SettingsTab" && PageTitles.ContainsKey(name) && AppSettingsStore.Current.LastPage != name) { AppSettingsStore.Current.LastPage = name; AppSettingsStore.Save(); }
        foreach (var rb in new[] { NavHome, NavMap, NavPlan, NavNet, NavZig, NavHeat, NavCam, NavPower, NavInet, NavHist, NavAna, NavLog, NavDrive })
        {
            bool on = (string?)rb.Tag == name;
            if (rb.IsChecked != on) rb.IsChecked = on;
        }
        // Kennzahlen nur dort, wo sie nützen; mehr Platz für Plan, Diagramme und Analyse
        StatRow.Visibility = name is "MapTab" or "NetTab" or "ZigTab" ? Visibility.Visible : Visibility.Collapsed;
        if (name == "PlanTab") _plan?.Redraw();
        if (name == "HelpTab") EnsureHelp();
        if (name == "SettingsTab") EnsureSettings().Rebuild();
        SetPageTitle(name);
    }

    LogView? _log; PowerView? _power; HomeView? _home;

    void InitViews()
    {
        _log = new LogView { OwnerWindow = this }; LogHost.Content = _log;
        _power = new PowerView(); PowerHost.Content = _power;
        InitHeat();
        InitCameras();
        _home = new HomeView { Go = SelectTab, Greeting = () => AppEnv.Profile.Length > 0 ? AppEnv.Profile : "FRITZ!Box" }; HomeHost.Content = _home;
    }

    void UpdatePlan() { _plan?.Update(_netAll, _zigAll, _mapRoot); _power?.Update(_zigAll); UpdateHeat(); UpdateCameras(); UpdateHome(); _log?.Refresh(); UpdateNavBadges(); }

    void UpdateHome() => _home?.Update(_wan, _netAll, _zigAll, AppSettingsStore.Current.Cameras, _cam?.Images ?? new(), c => _netAll.FirstOrDefault(d => d.Ip == c.Ip) is { } d ? d.IsOnline : (bool?)null);

    /// <summary>Demo: einfachen Grundriss zeichnen und mit Beispielpositionen laden.</summary>
    void LoadDemoPlan()
    {
        var path = Path.Combine(Path.GetTempPath(), "FritzNetMonitor-demoplan.png");
        const int W = 1400, H = 840;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, W, H));
            var wall = new Pen(new SolidColorBrush(Color.FromRgb(55, 65, 81)), 7);
            var thin = new Pen(new SolidColorBrush(Color.FromRgb(107, 114, 128)), 4);
            dc.DrawRectangle(null, wall, new Rect(30, 30, W - 60, H - 60));
            dc.DrawLine(thin, new Point(560, 30), new Point(560, 330)); dc.DrawLine(thin, new Point(560, 420), new Point(560, H - 30));
            dc.DrawLine(thin, new Point(30, 440), new Point(380, 440)); dc.DrawLine(thin, new Point(450, 440), new Point(560, 440));
            dc.DrawLine(thin, new Point(900, 30), new Point(900, 250)); dc.DrawLine(thin, new Point(900, 340), new Point(900, 560));
            dc.DrawLine(thin, new Point(560, 560), new Point(W - 30, 560));
            void Lbl(string t, double x, double y) => dc.DrawText(new FormattedText(t, System.Globalization.CultureInfo.GetCultureInfo("de-DE"), FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 22, new SolidColorBrush(Color.FromRgb(156, 163, 175)), 1.0), new Point(x, y));
            Lbl("Büro", 1100, 60); Lbl("Küche", 640, 60); Lbl("Wohnzimmer", 150, 60); Lbl("Flur", 640, 590); Lbl("Schlafen", 150, 480); Lbl("Bad", 1060, 600);
        }
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32); rtb.Render(dv);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(path)) enc.Save(fs);
        _plan?.LoadDemoFloor(path);
    }

    // ================= Mini-Widget =================
    WidgetWindow? _widget;

    void Widget_Click(object sender, RoutedEventArgs e)
    {
        if (_widget != null) { _widget.Close(); return; }
        OpenWidget();
    }

    void OpenWidget()
    {
        _widget = new WidgetWindow
        {
            OpenMain = () => { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Maximized; Activate(); },
        };
        _widget.Closed2 = () => { _widget = null; AppSettingsStore.Current.WidgetOpen = false; AppSettingsStore.Save(); UpdateWidgetButton(); };
        AppSettingsStore.Current.WidgetOpen = true; AppSettingsStore.Save();
        _widget.Show();
        UpdateWidget(); UpdateWidgetButton();
    }

    void UpdateWidgetButton() { WidgetButton.Content = _widget != null ? "🖼  Widget · angezeigt" : "🖼  Widget · aus"; }

    void UpdateWidget()
    {
        _widget?.UpdateData(_netAll.Count(d => d.IsOnline), _netAll.Count(d => !d.IsOnline), _wan,
            _netAll.Where(d => !d.IsOnline && d.IsImportant).Select(d => d.DisplayName).ToList(), DateTime.Now);
    }

    // ================= Hilfe =================
    void Help_Click(object sender, RoutedEventArgs e) => ShowHelp();

    HelpView? _help;
    string _tabBeforeHelp = "";

    /// <summary>Hilfe in der App anzeigen, passend zum aktuellen Bereich (F1 / Hilfe-Button).</summary>
    void ShowHelp(string anchor = "")
    {
        if (MainView.Visibility != Visibility.Visible) { ShowHelpInBrowser(anchor); return; }
        EnsureHelp();
        var cur = (Tabs.SelectedItem as TabItem)?.Name ?? "";
        if (anchor.Length == 0)
            anchor = cur switch
            {
                "MapTab" => "karte", "PlanTab" => "raumplan", "NetTab" => "geraete", "ZigTab" => "smart", "InetTab" => "internet",
                "HistTab" => "verlauf", "AnalysisTab" => "analyse", "DriveTab" => "laufwerke", _ => ""
            };
        if (cur != "HelpTab") _tabBeforeHelp = cur;
        Tabs.SelectedItem = HelpTab;
        if (anchor.Length > 0) _help.Goto(anchor);
    }

    /// <summary>Protokolldatei (debug.log) im Editor öffnen.</summary>
    void Log_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var f = Path.Combine(AppEnv.Dir, "debug.log");
            if (!File.Exists(f)) File.WriteAllText(f, "");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", "\"" + f + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, "Protokoll konnte nicht geöffnet werden: " + ex.Message); }
    }

    /// <summary>Hilfe-Seite aus der Exe in den Temp-Ordner schreiben und im Standardbrowser öffnen.</summary>
    void ShowHelpInBrowser(string anchor = "")
    {
        try
        {
            using var s = typeof(MainWindow).Assembly.GetManifestResourceStream("Hilfe.html");
            if (s == null) { MessageBox.Show(this, "Die Hilfedatei ist in dieser Version nicht enthalten."); return; }
            var dir = Path.Combine(Path.GetTempPath(), "FritzNetMonitor"); Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "Hilfe.html");
            using (var f = File.Create(file)) s.CopyTo(f);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file + (anchor.Length > 0 ? "#" + anchor : "")) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, "Hilfe konnte nicht geöffnet werden: " + ex.Message); }
    }
}
