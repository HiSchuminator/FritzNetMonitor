using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FritzNetMonitor;

public partial class MainWindow
{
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
        if (e.Key == Key.Escape && !_fullscreen && DetailPanel.Visibility == Visibility.Visible && Keyboard.FocusedElement is not TextBox) { DetailClose_Click(sender, e); e.Handled = true; return; }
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
}
