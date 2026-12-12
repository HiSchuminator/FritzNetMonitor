using System.Windows;
using System.Windows.Media;
namespace FritzNetMonitor;

public partial class App : Application
{
    public static bool Dark { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains("--setup"))
        {
            // Installations-Assistent: ohne Hauptfenster (base.OnStartup würde MainWindow öffnen)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ApplyTheme(e.Args);
            if (e.Args.Contains("--silent")) SetupWizard.RunSilent();
            else SetupWizard.Run(e.Args.Contains("--dry"), e.Args.Contains("--fresh"));
            Shutdown(); return;
        }
        base.OnStartup(e);
        int ut = Array.IndexOf(e.Args, "--update-test");
        if (ut >= 0 && ut + 1 < e.Args.Length)
        {
            var (info, src, err) = Task.Run(() => Updater.CheckAsync(e.Args[ut + 1])).GetAwaiter().GetResult();
            var dl = Environment.GetEnvironmentVariable("FNM_UPDATE_DL") == "1" ? "; " + Task.Run(() => Updater.SelfTestDownloadAsync(e.Args[ut + 1])).GetAwaiter().GetResult() : "";
            System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "update-test.txt"), $"installed={Updater.Current}; new={(info?.Version ?? "none")}; source={src}; error={err}{dl}");
            Shutdown(); return;
        }
        ApplyTheme(e.Args);
    }

    void ApplyTheme(string[] args)
    {
        var e = new { Args = args };
        var t = AppSettingsStore.Current.Theme;
        Dark = t == "dark" || e.Args.Contains("--dark") || (t == "auto" && SystemUsesDark());
        if (!Dark) return;
        void S(string key, string hex) => Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        S("Bg", "#0F1623"); S("Card", "#182131"); S("Line", "#2A3446"); S("Text", "#E5E7EB"); S("Muted", "#9CA3AF");
        S("GhostBg", "#263247"); S("Hover", "#222E42"); S("Sel", "#1E3A6B"); S("RowHover", "#1F2A3D"); S("RowSel", "#1E3A6B"); S("RowLine", "#243044");
        S("Paper", "#121B2A"); S("InputBg", "#0F1623"); S("SideBg", "#141C2B"); S("Err", "#F87171");
    }

    static bool SystemUsesDark()
    {
        try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int v && v == 0; }
        catch { return false; }
    }
}
