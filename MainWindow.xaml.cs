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
        InitPlan(); InitViews();
        GroupRoom.IsChecked = AppSettingsStore.Current.GroupByRoom; ApplyColumnVisibility();
        MapRenderer.NodeClicked += n => ShowDetail(DetailBuilder.FromMap(n, _shareAll));
        MapRenderer.WakeRequested += n => Dispatcher.BeginInvoke(new Action(() => { if (n.Net != null) WakeDevice(n.Net); }));
        MapRenderer.ThermostatRequested += (n, set) => Dispatcher.BeginInvoke(new Action(() => { if (n.Smart != null) { if (set) SetTemperature(n.Smart); else ThermostatOff(n.Smart); } }));
        MapRenderer.BlockRequested += n => Dispatcher.BeginInvoke(new Action(() => { if (n.Net != null) ToggleBlock(n.Net); }));
        MapRenderer.HistoryRequested += n => Dispatcher.BeginInvoke(new Action(() => { if (n.Net != null) ShowDeviceHistory(n.Net); }));
        MapRenderer.AssignRequested += n => Dispatcher.BeginInvoke(new Action(() => AssignToAdapter(n)));
        MapRenderer.Toggled += () => Dispatcher.BeginInvoke(new Action(() => RenderMap()));
        _demo = Environment.GetCommandLineArgs().Contains("--demo");
        AppEnv.Demo = _demo;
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
        ZigGrid.ItemsSource = smart;
        var z = smart.Where(s => s.Radio != "DECT").ToList();
        StatZigOk.Text = z.Count(s => s.IsPresent && !s.BatteryLow).ToString();
        StatZigBad.Text = z.Count(s => !s.IsPresent || s.BatteryLow).ToString();
        RenderMap(true);
        UpdatePlan(); LoadDemoPlan(); RenderInet();
        { var a = Environment.GetCommandLineArgs(); int ti = Array.IndexOf(a, "--tab"); if (ti >= 0 && ti + 1 < a.Length) SelectTab(a[ti + 1]); else ApplyStartPage();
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

    // ---------- Detailfenster ----------
    List<ShareEntry> _shareAll = new();
    MapNode? _mapRoot;
    DetailInfo? _detail;

    void ShowDetail(DetailInfo info)
    {
        _detail = info;
        DetailTitle.Text = info.Title;
        DetailSub.Text = info.Subtitle;
        DetailStatus.Text = info.Status;
        DetailPill.DataContext = info;
        DetailIcon.Content = IconSet.Badge(info.IconNode, 46);
        BuildActions(info);
        DetailBuilder.Render(DetailBody, info);
        DetailPanel.Visibility = Visibility.Visible;
    }

    void DetailClose_Click(object sender, RoutedEventArgs e) { DetailPanel.Visibility = Visibility.Collapsed; _detail = null; }

    void NetGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    { if (NetGrid.SelectedItem is NetDevice d) ShowDetail(DetailBuilder.FromNet(d, _shareAll)); }

    void ZigGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    { if (ZigGrid.SelectedItem is SmartDevice s) ShowDetail(DetailBuilder.FromSmart(s)); }

    static MapNode? FindNode(MapNode n, string id)
    {
        if (n.Id == id) return n;
        foreach (var c in n.Children) { var r = FindNode(c, id); if (r != null) return r; }
        return null;
    }

    /// <summary>Nach einer Aktualisierung: geöffnetes Detailfenster mit frischen Daten füllen.</summary>
    void RefreshDetail()
    {
        if (_detail == null || DetailPanel.Visibility != Visibility.Visible) return;
        if (_detail.Kind == "map" && _mapRoot != null)
        { var n = FindNode(_mapRoot, _detail.Key); if (n != null) ShowDetail(DetailBuilder.FromMap(n, _shareAll)); }
        else if (_detail.Kind == "net")
        { var d = _netAll.FirstOrDefault(x => x.Key == _detail.Key); if (d != null) ShowDetail(DetailBuilder.FromNet(d, _shareAll)); }
        else if (_detail.Kind == "smart")
        { var s = _zigAll.FirstOrDefault(x => x.Ain == _detail.Key); if (s != null) ShowDetail(DetailBuilder.FromSmart(s)); }
    }

    // ---------- Vollbild / Größenänderung ----------
    readonly DispatcherTimer _resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    bool _resizeHooked;

    void MapScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_resizeHooked)
        {
            _resizeHooked = true;
            _resizeTimer.Tick += (_, _) => { _resizeTimer.Stop(); RenderMap(true); };
        }
        _resizeTimer.Stop(); _resizeTimer.Start();     // entprellt: Neuzeichnen erst nach Ende der Größenänderung
    }

    bool _fullscreen;
    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F1) { ShowHelp(); e.Handled = true; return; }
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control) { OpenSearch(); e.Handled = true; return; }
        if (e.Key == Key.F11 || (e.Key == Key.Escape && _fullscreen))
        {
            _fullscreen = e.Key == Key.F11 && !_fullscreen;
            if (_fullscreen) { WindowStyle = WindowStyle.None; WindowState = WindowState.Normal; WindowState = WindowState.Maximized; }
            else { WindowStyle = WindowStyle.SingleBorderWindow; WindowState = WindowState.Maximized; }
            e.Handled = true;
        }
    }

    // ---------- Netzwerk-Karte ----------
    void RenderMap(bool fit = false)
    {
        if (!IsLoaded) return;
        var (root, note) = MeshBuilder.Build(_meshJson, _netAll, _zigAll, MapOffline.IsChecked == true);
        MapNote.Text = note;
        _mapRoot = root;
        MapLegend.Children.Clear();
        foreach (var c in MapRenderer.UsedConnections(root))
            MapLegend.Children.Add(new TextBlock
            {
                Text = ConnTypes.Glyph(c) + " " + c, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 16, 0),
                Foreground = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(ConnTypes.ColorHex(c))!
            });
        MapRenderer.Render(MapCanvas, root);
        if (fit || _firstMap) { _firstMap = false; Dispatcher.BeginInvoke(MapFit, DispatcherPriority.Loaded); }
    }
    bool _firstMap = true;

    void MapOffline_Changed(object sender, RoutedEventArgs e) => RenderMap();
    void SetZoom(double z) { z = Math.Clamp(z, 0.25, 2.0); MapScale.ScaleX = MapScale.ScaleY = z; }
    void MapZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(MapScale.ScaleX * 1.2);
    void MapZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(MapScale.ScaleX / 1.2);
    void MapFit_Click(object sender, RoutedEventArgs e) => MapFit();
    void MapFit()
    {
        if (MapCanvas.Width <= 0 || MapScroll.ViewportWidth <= 0) return;
        SetZoom(Math.Min(1.0, Math.Min((MapScroll.ViewportWidth - 4) / MapCanvas.Width, (MapScroll.ViewportHeight - 4) / MapCanvas.Height)));
    }
    void MapScroll_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        SetZoom(MapScale.ScaleX * (e.Delta > 0 ? 1.1 : 1 / 1.1));
        e.Handled = true;
    }

    async Task StartupAsync()
    {
        SecretStore.MigrateLegacy();                       // alte DPAPI-Kennwörter in den Windows-Tresor übernehmen
        if (SecretStore.MasterEnabled) MasterDialog.ShowUnlock(this);
        var s = CredentialStore.Load();
        var args = Environment.GetCommandLineArgs();
        bool force = args.Contains("--wizard");
        if (!AppEnv.Demo && !args.Contains("--tray") && (force || (!AppSettingsStore.Current.SetupDone && s.User.Length == 0)))
        {
            var r = FirstRunWizard.Run(this);
            if (r != null)
            {
                HostBox.Text = r.Host; UserBox.Text = r.User; PwBox.Password = r.Password; RememberBox.IsChecked = r.Remember;
                await ConnectAsync(false);
                return;
            }
        }
        else if (!AppSettingsStore.Current.SetupDone) { AppSettingsStore.Current.SetupDone = true; AppSettingsStore.Save(); }
        s = CredentialStore.Load();
        HostBox.Text = s.Host;
        UserBox.Text = s.User;
        if (string.IsNullOrEmpty(UserBox.Text))
            UserBox.Text = await FritzClient.GetFirstUserAsync(HostBox.Text);
        var pw = SecretStore.Read(SecretStore.FritzTarget) ?? "";
        if (pw.Length > 0 && s.User.Length > 0)
        {
            PwBox.Password = pw;
            await ConnectAsync(false);
        }
    }

    /// <summary>Wählt die in den Einstellungen festgelegte Startseite (Standard: Netzwerk-Karte); ein Startparameter --tab hat Vorrang.</summary>
    void ApplyStartPage()
    {
        if (Environment.GetCommandLineArgs().Contains("--tab")) return;
        var sp = AppSettingsStore.Current.StartPage; if (sp == "last") sp = AppSettingsStore.Current.LastPage;
        SelectTab(PageTitles.ContainsKey(sp) ? sp : "MapTab");
    }

    void PwBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) Login_Click(sender, e); }
    async void Login_Click(object sender, RoutedEventArgs e) => await ConnectAsync(true);

    async Task ConnectAsync(bool interactive)
    {
        LoginError.Text = "";
        LoginButton.IsEnabled = false;
        try
        {
            _host = HostBox.Text.Trim();
            _client?.Dispose();
            _client = new FritzClient(_host, UserBox.Text.Trim(), PwBox.Password);
            // Netzwerkliste ist Pflicht: prüft Zugangsdaten + TR-064
            var devices = await _client.GetNetworkDevicesAsync();

            if (RememberBox.IsChecked == true)
            {
                _settings = CredentialStore.Load();
                _settings.Host = _host;
                _settings.User = UserBox.Text.Trim();
                CredentialStore.Save(_settings);
                if (AppEnv.Portable && !SecretStore.MasterEnabled && MessageBox.Show(this,
                        "Portabler Modus: Kennwörter werden nur gespeichert, wenn sie mit einem Master-Kennwort verschlüsselt sind (der Datenträger kann verloren gehen).\n\nJetzt ein Master-Kennwort festlegen?",
                        "Kennwort speichern", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    MasterDialog.ShowSetup(this, false);
                if (!SecretStore.IsLocked) SecretStore.Write(SecretStore.FritzTarget, PwBox.Password);
            }

            LoginView.Visibility = Visibility.Collapsed;
            MainView.Visibility = Visibility.Visible;
            SubText.Text = $"Verbunden mit {_host}";
            if (AppEnv.Profile.Length > 0) { TitleText.Text = "Netzwerkübersicht · " + AppEnv.Profile; Title = "FritzNetMonitor – " + AppEnv.Profile; }
            if (AppSettingsStore.Current.WidgetOpen && _widget == null) OpenWidget();
            ApplyStartPage();
            AutoUpdateCheck();
            SecurityButton.Content = SecretStore.MasterEnabled ? "🔒  Master aktiv" : "🔓  Sicherheit";
            _tick.Start();
            await RefreshAsync();
            if (Environment.GetCommandLineArgs().Contains("--selftest")) await SelfTestAsync();
        }
        catch (Exception ex)
        {
            LoginView.Visibility = Visibility.Visible;
            MainView.Visibility = Visibility.Collapsed;
            if (interactive || true) LoginError.Text = ex.Message;
        }
        finally { LoginButton.IsEnabled = true; }
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    async Task RefreshAsync()
    {
        if (_busy || _client == null) return;
        _busy = true;
        RefreshButton.IsEnabled = false;
        ErrorText.Text = "";
        NextUpdate.Text = "Aktualisiere …";
        try
        {
            var netTask = _client.GetNetworkDevicesAsync();
            var zigTask = _client.GetSmartDevicesAsync();

            try
            {
                _netAll = await netTask;
                _meshJson = await _client.GetMeshJsonAsync();
                if (Environment.GetCommandLineArgs().Contains("--dump-mesh") && _meshJson != null) System.IO.File.WriteAllText(System.IO.Path.Combine(AppEnv.Dir, "mesh-debug.json"), _meshJson); if (Environment.GetCommandLineArgs().Contains("--dump-mesh")) System.IO.File.WriteAllText(System.IO.Path.Combine(AppEnv.Dir, "devices-debug.json"), System.Text.Json.JsonSerializer.Serialize(_netAll.Select(d => new { d.Name, d.Alias, d.Room, d.Connection, d.Detail, d.Model, d.IsOnline })));
                _settings = CredentialStore.Load();
                foreach (var d in _netAll) d.HasLogin = _settings.DeviceCreds.ContainsKey(CredentialStore.DeviceKey(d));
                ApplyNetFilter();
            }
            catch (Exception ex) { ErrorText.Text = "Netzwerk: " + ex.Message; }

            try
            {
                var zig = await zigTask;
                _zigAll = zig;
                ZigGrid.ItemsSource = zig;
                ZigMessage.Visibility = zig.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                ZigMessage.Foreground = System.Windows.Media.Brushes.Gray;
                ZigMessage.Text = zig.Count == 0 ? "Keine Smart-Home-Geräte an der FRITZ!Box angelernt." : "";
                var z = zig.Where(d => d.Radio != "DECT").ToList();
                StatZigOk.Text = z.Count(d => d.IsPresent && !d.BatteryLow).ToString();
                StatZigBad.Text = z.Count(d => !d.IsPresent || d.BatteryLow).ToString();
            }
            catch (Exception ex)
            {
                ZigGrid.ItemsSource = null;
                ZigMessage.Foreground = System.Windows.Media.Brushes.Firebrick;
                ZigMessage.Text = "Smart Home: " + ex.Message;
                ZigMessage.Visibility = Visibility.Visible;
                StatZigOk.Text = StatZigBad.Text = "–";
            }
            // Laufwerke: lokale Netzlaufwerke + SMB-Freigaben der Online-Geräte
            try
            {
                var localTask = DriveChecker.GetLocalNetworkDrivesAsync();
                var online = _netAll.Where(d => d.IsOnline && d.Ip.Length > 0).ToList();
                using var gate = new SemaphoreSlim(8);
                var shareLists = await Task.WhenAll(online.Select(async d =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        d.Smb = await DriveChecker.SmbOpenAsync(d.Ip);
                        if (d.Smb != true) return new List<ShareEntry>();
                        if (_settings.DeviceCreds.TryGetValue(CredentialStore.DeviceKey(d), out var c))
                        {
                            var devPw = SecretStore.Read(SecretStore.DeviceTarget(CredentialStore.DeviceKey(d)));
                            if (devPw != null) return await DriveChecker.GetSharesAsync(d, c.User, devPw);
                        }
                        return await DriveChecker.GetSharesAsync(d);
                    }
                    finally { gate.Release(); }
                }));
                DriveGrid.ItemsSource = await localTask;
                _shareAll = shareLists.SelectMany(l => l)
                    .OrderBy(s => s.Computer, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Share).ToList();
                ShareGrid.ItemsSource = _shareAll;
                ApplyNetFilter();
            }
            catch (Exception ex) { ErrorText.Text = "Laufwerke: " + ex.Message; }
            await RefreshExtrasAsync();
            FinishRefresh();
            RenderMap();
            RefreshDetail();
            AutoReportIfDue(); AutoProviderReportIfDue(); PostUpdateCheck();
            UpdateWidget(); UpdatePlan();
            LastUpdate.Text = "Letzte Aktualisierung: " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss");
        }
        finally
        {
            _busy = false;
            RefreshButton.IsEnabled = true;
            _nextRun = DateTime.Now + Interval;
            Tick(null, EventArgs.Empty);
        }
    }

    void Tick(object? s, EventArgs e)
    {
        CheckScheduledSpeed();
        CheckAutoBackup();
        if (_busy) return;
        var rest = _nextRun - DateTime.Now;
        if (rest <= TimeSpan.Zero) { _ = RefreshAsync(); return; }
        NextUpdate.Text = $"· nächste automatische Aktualisierung in {(int)rest.TotalMinutes}:{rest.Seconds:00}";
    }

    void Filter_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) { SaveGroupFlag(); ApplyNetFilter(); } }

    void ApplyNetFilter()
    {
        AssignUplinks();
        IEnumerable<NetDevice> q = _netAll;
        if (OnlyOnline.IsChecked == true) q = q.Where(d => d.IsOnline);
        switch (NetStatus.SelectedIndex)
        {
            case 1: q = q.Where(d => !d.IsOnline); break;
            case 2: q = q.Where(d => d.IsNew); break;
            case 3: q = q.Where(d => d.IsImportant); break;
            case 4: q = q.Where(d => DeviceHistory.Changes(d.Key, 7) >= 6); break;
        }
        FillGroupFilter();
        if (NetGroup.SelectedItem is string grp && grp != "Alle Gruppen") q = q.Where(d => d.Group.Equals(grp, StringComparison.OrdinalIgnoreCase));
        var f = NetFilter.Text.Trim();
        if (f.Length > 0)
            q = q.Where(d => d.Uplink.Contains(f, StringComparison.OrdinalIgnoreCase) || d.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || d.Alias.Contains(f, StringComparison.OrdinalIgnoreCase)
                          || d.Room.Contains(f, StringComparison.OrdinalIgnoreCase)
                          || d.Ip.Contains(f) || d.Mac.Contains(f, StringComparison.OrdinalIgnoreCase));
        var list = q.ToList();
        if (GroupRoom.IsChecked == true)
        {
            var v = new System.Windows.Data.ListCollectionView(list);
            v.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("RoomGroup"));
            v.SortDescriptions.Add(new System.ComponentModel.SortDescription("RoomGroup", System.ComponentModel.ListSortDirection.Ascending));
            v.SortDescriptions.Add(new System.ComponentModel.SortDescription("DisplayName", System.ComponentModel.ListSortDirection.Ascending));
            NetGrid.ItemsSource = v;
        }
        else NetGrid.ItemsSource = list;
        StatOnline.Text = _netAll.Count(d => d.IsOnline).ToString();
        StatOffline.Text = _netAll.Count(d => !d.IsOnline).ToString();
    }

    void DeviceWake_Click(object sender, RoutedEventArgs e) { if (NetGrid.SelectedItem is NetDevice d) WakeDevice(d); }

    void NetGrid_DoubleClick(object sender, MouseButtonEventArgs e) => EditDeviceCred();
    void DeviceCred_Click(object sender, RoutedEventArgs e) => EditDeviceCred();

    async void EditDeviceCred()
    {
        if (NetGrid.SelectedItem is not NetDevice dev) return;
        var key = CredentialStore.DeviceKey(dev);
        _settings = CredentialStore.Load();
        _settings.DeviceCreds.TryGetValue(key, out var existing);
        var dlg = new CredDialog(string.IsNullOrEmpty(dev.Name) ? dev.Ip : dev.Name, existing?.User ?? "", existing != null) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (dlg.Deleted) { _settings.DeviceCreds.Remove(key); SecretStore.Delete(SecretStore.DeviceTarget(key)); }
        else
        {
            if (SecretStore.IsLocked) { MessageBox.Show(this, "Die gespeicherten Zugangsdaten sind gesperrt. Bitte die App neu starten und entsperren."); return; }
            _settings.DeviceCreds[key] = new DeviceCred { User = dlg.User };
            SecretStore.Write(SecretStore.DeviceTarget(key), dlg.Password);
        }
        CredentialStore.Save(_settings);
        await RefreshAsync();
    }

    void Security_Click(object sender, RoutedEventArgs e)
    {
        if (SecretStore.IsLocked) { MessageBox.Show(this, "Bitte zuerst mit dem Master-Kennwort entsperren (App neu starten)."); return; }
        var r = MasterDialog.ShowSetup(this, SecretStore.MasterEnabled);
        if (r == MasterResult.Set) ErrorText.Text = "";
        SecurityButton.Content = SecretStore.MasterEnabled ? "🔒  Master aktiv" : "🔓  Sicherheit";
    }

    void Logout_Click(object sender, RoutedEventArgs e)
    {
        _tick.Stop();
        _client?.Dispose(); _client = null;
        CredentialStore.ClearFritzLogin();
        SecretStore.Delete(SecretStore.FritzTarget);
        PwBox.Password = "";
        MainView.Visibility = Visibility.Collapsed;
        LoginView.Visibility = Visibility.Visible;
    }
}
