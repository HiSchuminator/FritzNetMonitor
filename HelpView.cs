using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>Zeigt die eingebettete Hilfe (Hilfe.html) direkt in der App: Inhaltsverzeichnis links, Text rechts. Ohne Browser/WebView.</summary>
public class HelpView : Grid
{
    readonly FlowDocumentScrollViewer _viewer = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsToolBarVisible = false };
    readonly ListBox _toc = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    readonly Dictionary<string, Block> _anchors = new();
    readonly Dictionary<string, string> _titles = new();
    public Action? OpenInBrowser;

    static Brush B(string h) => (Brush)new BrushConverter().ConvertFromString(h)!;

    public HelpView()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new DockPanel { Margin = new Thickness(0, 4, 10, 4) };
        var btn = new Button { Content = "Im Browser öffnen", Style = (Style)Application.Current.FindResource("Ghost"), Margin = new Thickness(0, 6, 0, 0) };
        btn.Click += (_, _) => OpenInBrowser?.Invoke();
        DockPanel.SetDock(btn, Dock.Bottom);
        left.Children.Add(btn); left.Children.Add(_toc);
        Children.Add(left);
        SetColumn(_viewer, 1); Children.Add(_viewer);
        _toc.SelectionChanged += (_, _) => { if (_toc.SelectedItem is ListBoxItem li && li.Tag is string id) Goto(id, false); };
        ScrollViewer.SetHorizontalScrollBarVisibility(_toc, ScrollBarVisibility.Disabled);
        Build();
    }

    public void Goto(string id, bool selectToc = true)
    {
        if (!_anchors.TryGetValue(id, out var b)) return;
        if (selectToc)
            foreach (ListBoxItem li in _toc.Items) if ((string?)li.Tag == id && !li.IsSelected) { li.IsSelected = true; break; }
        _viewer.Dispatcher.BeginInvoke(new Action(() => b.BringIntoView()), System.Windows.Threading.DispatcherPriority.Background);
    }

    // ---------- HTML → FlowDocument ----------
    void Build()
    {
        string html;
        using (var s = typeof(HelpView).Assembly.GetManifestResourceStream("Hilfe.html"))
        {
            if (s == null) { _viewer.Document = new FlowDocument(new Paragraph(new Run("Die Hilfedatei ist in dieser Version nicht enthalten."))); return; }
            html = new StreamReader(s).ReadToEnd();
        }
        var a = html.IndexOf("<main>", StringComparison.OrdinalIgnoreCase); var z = html.LastIndexOf("</main>", StringComparison.OrdinalIgnoreCase);
        if (a >= 0 && z > a) html = html.Substring(a + 6, z - a - 6);

        var doc = new FlowDocument { FontFamily = new FontFamily("Segoe UI"), FontSize = 14, PagePadding = new Thickness(24, 10, 30, 30), ColumnWidth = 5000, Background = Brushes.White, TextAlignment = TextAlignment.Left };
        var ctxStack = new Stack<object>();           // aktueller Container: FlowDocument | List | ListItem | Section
        ctxStack.Push(doc);
        Paragraph? para = null; string tag = "";
        Table? table = null; TableRowGroup? rows = null; TableRow? row = null; bool header = false; TableCell? cell = null;
        bool bold = false, ital = false, code = false; string? pendingId = null; Brush? paraFg = null;
        var lists = new Stack<(List list, bool ordered)>();

        void Add(Block bl)
        {
            switch (ctxStack.Peek())
            {
                case FlowDocument d: d.Blocks.Add(bl); break;
                case Section s: s.Blocks.Add(bl); break;
                case ListItem li: li.Blocks.Add(bl); break;
            }
        }
        void StartPara(string t, string? id = null)
        {
            para = new Paragraph { Margin = new Thickness(0, 4, 0, 6), LineHeight = 21 };
            tag = t;
            switch (t)
            {
                case "h1": para.FontSize = 28; para.FontWeight = FontWeights.SemiBold; para.Margin = new Thickness(0, 0, 0, 2); break;
                case "h2": para.FontSize = 21; para.FontWeight = FontWeights.SemiBold; para.Margin = new Thickness(0, 28, 0, 6); para.BorderBrush = B("#E4E8F0"); para.BorderThickness = new Thickness(0, 1, 0, 0); para.Padding = new Thickness(0, 12, 0, 0); break;
                case "h3": para.FontSize = 16; para.FontWeight = FontWeights.SemiBold; para.Margin = new Thickness(0, 14, 0, 4); break;
            }
            if (id != null) { _anchors[id] = para; pendingId = id; }
            if (t == "p" && paraFg != null) para.Foreground = paraFg;
        }
        void EndPara()
        {
            if (para == null) return;
            if (para.Inlines.Count > 0)
            {
                if (tag == "td" || tag == "th") { }
                else if (tag == "li" && ctxStack.Peek() is ListItem) { para.Margin = new Thickness(0, 1, 0, 1); Add(para); }
                else Add(para);
                if (tag == "h2" && pendingId != null) _titles[pendingId] = new TextRange(para.ContentStart, para.ContentEnd).Text.Trim();
            }
            para = null; pendingId = null;
        }
        void Text(string t)
        {
            t = WebUtility.HtmlDecode(Regex.Replace(t, @"\s+", " "));
            if (t.Length == 0) return;
            if (para == null)
            {
                if (t.Trim().Length == 0) return;
                StartPara("p");
            }
            if (para!.Inlines.Count == 0) t = t.TrimStart();
            if (t.Length == 0) return;
            var r = new Run(t);
            if (bold) r.FontWeight = FontWeights.SemiBold;
            if (ital) r.FontStyle = FontStyles.Italic;
            if (code) { r.FontFamily = new FontFamily("Consolas"); r.Background = B("#F3F4F6"); r.FontSize = 13; }
            para.Inlines.Add(r);
        }

        foreach (Match m in Regex.Matches(html, @"<(/?)(\w+)([^>]*?)(/?)>|([^<]+)|<!--.*?-->", RegexOptions.Singleline))
        {
            if (m.Groups[5].Success) { Text(m.Groups[5].Value); continue; }
            if (!m.Groups[2].Success) continue;
            bool close = m.Groups[1].Value == "/"; string n = m.Groups[2].Value.ToLowerInvariant(); string attrs = m.Groups[3].Value;
            string? id = Regex.Match(attrs, "id=\"([^\"]+)\"").Groups[1].Value is { Length: > 0 } iv ? iv : null;
            string cls = Regex.Match(attrs, "class=\"([^\"]+)\"").Groups[1].Value;

            switch (n)
            {
                case "h1" or "h2" or "h3":
                    if (!close) { EndPara(); StartPara(n, id); } else EndPara();
                    break;
                case "p":
                    if (!close) { EndPara(); paraFg = cls == "lead" ? B("#6B7280") : null; StartPara("p"); } else { EndPara(); paraFg = null; }
                    break;
                case "b" or "strong": bold = !close; break;
                case "i" or "em": ital = !close; break;
                case "code" or "kbd": code = !close; break;
                case "br": if (para != null) para.Inlines.Add(new LineBreak()); break;
                case "div":
                    if (!close)
                    {
                        EndPara();
                        bool warn = cls.Contains("warn");
                        var sec = new Section { Background = B(warn ? "#FFFBEB" : "#EFF6FF"), BorderBrush = B(warn ? "#F59E0B" : "#2563EB"), BorderThickness = new Thickness(4, 0, 0, 0), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 8, 0, 8) };
                        Add(sec); ctxStack.Push(sec);
                    }
                    else { EndPara(); if (ctxStack.Peek() is Section) ctxStack.Pop(); }
                    break;
                case "ul" or "ol":
                    if (!close)
                    {
                        EndPara();
                        var l = new List { MarkerStyle = n == "ol" ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new Thickness(0, 4, 0, 8), Padding = new Thickness(22, 0, 0, 0) };
                        Add(l); lists.Push((l, n == "ol")); ctxStack.Push(l);
                    }
                    else { EndPara(); if (ctxStack.Peek() is ListItem) ctxStack.Pop(); if (ctxStack.Peek() is List) ctxStack.Pop(); if (lists.Count > 0) lists.Pop(); }
                    break;
                case "li":
                    if (!close)
                    {
                        EndPara(); if (ctxStack.Peek() is ListItem) ctxStack.Pop();
                        var li = new ListItem(); ((List)ctxStack.Peek()).ListItems.Add(li); ctxStack.Push(li); StartPara("li");
                    }
                    else { EndPara(); if (ctxStack.Peek() is ListItem) ctxStack.Pop(); }
                    break;
                case "table":
                    if (!close)
                    {
                        EndPara();
                        table = new Table { CellSpacing = 0, Margin = new Thickness(0, 6, 0, 10), BorderBrush = B("#E4E8F0"), BorderThickness = new Thickness(1) };
                        rows = new TableRowGroup(); table.RowGroups.Add(rows); Add(table);
                    }
                    else
                    {
                        if (table != null && table.RowGroups[0].Rows.Count > 0)
                        {
                            int cols = table.RowGroups[0].Rows.Max(r => r.Cells.Count);
                            for (int i = 0; i < cols; i++) table.Columns.Add(new TableColumn { Width = i == 0 && cols == 2 ? new GridLength(1, GridUnitType.Star) : new GridLength(1, GridUnitType.Star) });
                            if (cols == 2) { table.Columns[0].Width = new GridLength(0.8, GridUnitType.Star); table.Columns[1].Width = new GridLength(2.2, GridUnitType.Star); }
                        }
                        table = null; rows = null;
                    }
                    break;
                case "tr":
                    if (!close && rows != null) { row = new TableRow(); rows.Rows.Add(row); } else row = null;
                    break;
                case "th" or "td":
                    if (!close && row != null)
                    {
                        EndPara(); header = n == "th";
                        cell = new TableCell { Padding = new Thickness(8, 5, 8, 5), BorderBrush = B("#F0F1F4"), BorderThickness = new Thickness(0, 0, 0, 1) };
                        if (header) cell.Background = B("#F9FAFB");
                        row.Cells.Add(cell);
                        para = new Paragraph { Margin = new Thickness(0), FontSize = 13 }; tag = n;
                        if (header) para.FontWeight = FontWeights.SemiBold;
                    }
                    else if (close && cell != null)
                    {
                        if (para != null && para.Inlines.Count > 0) cell.Blocks.Add(para);
                        para = null; cell = null;
                    }
                    break;
            }
        }
        EndPara();
        _viewer.Document = doc;

        foreach (var (id, title) in _titles)
            _toc.Items.Add(new ListBoxItem { Content = title, Tag = id, Padding = new Thickness(8, 5, 8, 5) });
        // Reihenfolge wie im Dokument
        var order = _anchors.Keys.ToList();
        var sorted = _toc.Items.Cast<ListBoxItem>().OrderBy(i => order.IndexOf((string)i.Tag)).ToList();
        _toc.Items.Clear(); foreach (var i in sorted) _toc.Items.Add(i);
    }
}
