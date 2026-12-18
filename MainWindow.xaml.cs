using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FritzNetMonitor;

public partial class MainWindow : Window
{
    static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    FritzClient? _client;
    string _host = "fritz.box";
    List<NetDevice> _netAll = new();
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    DateTime _nextRun = DateTime.MaxValue;
    bool _busy;
    Settings _settings = CredentialStore.Load();

    string? _meshJson;
    List<SmartDevice> _zigAll = new();
    bool _demo;

    public MainWindow()
    {
        InitializeComponent();
        _tick.Tick += Tick;
        InitPlan(); InitViews(); InitTiles(); VersionText.Text = "·  Version " + ((System.Diagnostics.FileVersionInfo.GetVersionInfo(Environment.ProcessPath ?? "").ProductVersion ?? "").Split('+')[0]); AppEnv.Log("Start v" + (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?") + " · " + Environment.OSVersion.VersionString);
        GroupRoom.IsChecked = AppSettingsStore.Current.GroupByRoom; ApplyColumnVisibility();
        MapRenderer.NodeClicked += n => ShowDetail(DetailBuilder.FromMap(n, _shareAll));
        MapRenderer.WakeRequested += n => Dispatcher.BeginInvoke(new Action(() => { if (n.Net != null) WakeDevice(n.Net); }));
        MapRenderer.ThermostatRequested += (n, set) => Dispatcher.BeginInvoke(new Action(() => { if (n.Smart != null) { if (set) SetTemperature(n.Smart); else ThermostatOff(n.Smart); } }));
        MapRenderer.BlockRequested += n => Dispatcher.BeginInvoke(new Action(() => { if (n.Net != null) ToggleBlock(n.Net); }));
        MapRenderer.HistoryRequested += n => Dispatcher.BeginInvoke(new Action(() => { if (n.Net != null) ShowDeviceHistory(n.Net); }));
        MapRenderer.AssignRequested += n => Dispatcher.BeginInvoke(new Action(() => AssignToAdapter(n)));
        MapRenderer.Toggled += () => Dispatcher.BeginInvoke(new Action(() => RenderMap()));
        _demo = Environment.GetCommandLineArgs().Contains("--demo");
        AppEnv.Demo = _demo; FritzClient.ExternalSwitch = TapoPlugs.SetAsync; Tray.GoToPage = p => Dispatcher.Invoke(() => SelectTab(p)); InitWatch();
        Application.Current.SessionEnding += (_, _) => Tray.Exiting = true;      // Windows-Abmeldung nie blockieren
        Closing += Window_Closing;
        Loaded += async (_, _) =>
        {
            if (_demo) { LoadDemo(); return; }
            InitQuickAccess();
            Tray.Init(this, () => Dispatcher.Invoke(() => _ = RefreshAsync()));
            if (Environment.GetCommandLineArgs().Contains("--tray")) Hide();      // Autostart: still im Infobereich starten
            await StartupAsync();
        };
    }

    /// <summary>Schließen = in den Infobereich minimieren (Überwachung läuft weiter), außer bei „Beenden“.</summary>
    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_demo || Tray.Exiting || !AppSettingsStore.Current.CloseToTray || _client == null) { Tray.Dispose(); return; }
        e.Cancel = true;
        Hide();
        if (!_trayHintShown) { _trayHintShown = true; Tray.Notify("FritzNetMonitor", "Die Überwachung läuft im Infobereich weiter. Beenden über Rechtsklick auf das Symbol."); }
    }

}
