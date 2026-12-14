using Android.Content;
using Android.Graphics;
using Android.Views;

namespace FritzNetMonitor.Droid;

/// <summary>Einfaches Liniendiagramm der letzten Stunden (Zeit nach rechts).</summary>
public class ChartView : View
{
    public record Series(string Label, Color Color, List<(DateTime T, double V)> Points, bool Step = false);
    readonly List<Series> _s = new(); DateTime _from, _to; string _unit = ""; double? _fixMin, _fixMax;

    public ChartView(Context c) : base(c) { }

    public void Set(DateTime from, DateTime to, string unit, IEnumerable<Series> series, double? min = null, double? max = null)
    { _from = from; _to = to; _unit = unit; _s.Clear(); _s.AddRange(series); _fixMin = min; _fixMax = max; Invalidate(); }

    protected override void OnMeasure(int w, int h) => SetMeasuredDimension(MeasureSpec.GetSize(w), (int)(150 * Resources!.DisplayMetrics!.Density));

    protected override void OnDraw(Canvas? cv)
    {
        base.OnDraw(cv); if (cv == null) return;
        float d = Resources!.DisplayMetrics!.Density; float l = 38 * d, r = 6 * d, t = 6 * d, b = 20 * d; float W = Width - l - r, H = Height - t - b;
        var txt = new Paint(PaintFlags.AntiAlias) { TextSize = 10 * d, Color = Color.ParseColor("#6B7280") };
        var grid = new Paint { Color = Color.ParseColor("#E5E7EB"), StrokeWidth = 1 };
        var all = _s.SelectMany(s => s.Points).ToList();
        if (all.Count < 2) { cv.DrawText("Noch zu wenige Messpunkte", l, t + H / 2, txt); return; }
        double min = _fixMin ?? all.Min(p => p.V), max = _fixMax ?? all.Max(p => p.V);
        if (max - min < 1e-6) { max += 1; min -= 1; } else { double pad = (max - min) * 0.1; if (_fixMin == null) min -= pad; if (_fixMax == null) max += pad; }
        float X(DateTime x) => l + (float)((x - _from).TotalSeconds / Math.Max(1, (_to - _from).TotalSeconds)) * W;
        float Y(double v) => t + (float)((max - v) / (max - min)) * H;
        for (int i = 0; i <= 2; i++) { double v = min + (max - min) * i / 2; float y = Y(v); cv.DrawLine(l, y, l + W, y, grid); cv.DrawText(v.ToString(max - min < 5 ? "0.#" : "0"), 2 * d, y + 3 * d, txt); }
        cv.DrawText((_to - _from).TotalHours >= 2 ? $"vor {(int)(_to - _from).TotalHours} h" : "früher", l, Height - 4 * d, txt);
        cv.DrawText("jetzt", l + W - txt.MeasureText("jetzt"), Height - 4 * d, txt);
        foreach (var s in _s)
        {
            var p = new Paint(PaintFlags.AntiAlias) { Color = s.Color, StrokeWidth = 2 * d }; p.SetStyle(Paint.Style.Stroke);
            var path = new Android.Graphics.Path(); bool first = true; float lastY = 0; DateTime lastT = default;
            foreach (var pt in s.Points.OrderBy(x => x.T))
            {
                float x = X(pt.T), y = Y(pt.V);
                if (first || (pt.T - lastT).TotalMinutes > 40) path.MoveTo(x, y); else { if (s.Step) path.LineTo(x, lastY); path.LineTo(x, y); }
                first = false; lastY = y; lastT = pt.T;
            }
            cv.DrawPath(path, p);
        }
        var lg = _s.Where(s => s.Label.Length > 0).ToList(); float lx = l;
        foreach (var s in lg) { var dot = new Paint { Color = s.Color }; cv.DrawCircle(lx + 4 * d, t + 4 * d, 3 * d, dot); cv.DrawText(s.Label + (_unit.Length > 0 ? "" : ""), lx + 10 * d, t + 8 * d, txt); lx += txt.MeasureText(s.Label) + 24 * d; }
    }
}

/// <summary>Kleine Verlaufskurve ohne Achsen (für Kacheln) mit getönter Fläche.</summary>
public class SparkView : View
{
    List<double> _v = new(); Color _c; static bool _once;
    public SparkView(Context c) : base(c) { }
    public void Set(List<double> v, Color c) { _v = v; _c = c; Invalidate(); }
    protected override void OnDraw(Canvas? cv)
    {
        base.OnDraw(cv); if (cv == null || _v.Count < 2) return;
        if (!_once) { _once = true; Crumb.Mark("zeichne Kurve"); }
        float d = Resources!.DisplayMetrics!.Density; double min = _v.Min(), max = _v.Max(); if (max - min < 1e-9) { min -= 1; max += 1; }
        float W = Width, H = Height, pad = 3 * d;
        float X(int i) => W * i / (_v.Count - 1); float Y(double y) => H - pad - (H - 2 * pad) * (float)((y - min) / (max - min));
        var line = new Android.Graphics.Path(); var area = new Android.Graphics.Path();
        line.MoveTo(X(0), Y(_v[0])); area.MoveTo(0, H); area.LineTo(X(0), Y(_v[0]));
        for (int i = 1; i < _v.Count; i++) { line.LineTo(X(i), Y(_v[i])); area.LineTo(X(i), Y(_v[i])); }
        area.LineTo(W, H); area.Close();
        var fill = new Paint(PaintFlags.AntiAlias) { Color = Color.Argb(32, _c.R, _c.G, _c.B) }; fill.SetStyle(Paint.Style.Fill); cv.DrawPath(area, fill);
        var p = new Paint(PaintFlags.AntiAlias) { Color = _c, StrokeWidth = 2 * d, StrokeJoin = Paint.Join.Round, StrokeCap = Paint.Cap.Round }; p.SetStyle(Paint.Style.Stroke); cv.DrawPath(line, p);
    }
}

/// <summary>Thermostat-Ring: Ist-Temperatur als Bogen und in der Mitte, Soll als Markierung.</summary>
public class RingView : View
{
    static bool _once; double? _ist, _soll; Color _ink, _muted, _arc, _track;
    public RingView(Context c) : base(c) { }
    public void Set(double? ist, double? soll, Color ink, Color muted, Color arc, Color track) { _ist = ist; _soll = soll; _ink = ink; _muted = muted; _arc = arc; _track = track; Invalidate(); }
    protected override void OnDraw(Canvas? cv)
    {
        base.OnDraw(cv); if (cv == null) return;
        if (!_once) { _once = true; Crumb.Mark("zeichne Ring"); }
        float d = Resources!.DisplayMetrics!.Density; float size = Math.Min(Width, Height) - 16 * d, cx = Width / 2f, cy = Height / 2f, r = size / 2f - 8 * d;
        var rect = new RectF(cx - r, cy - r, cx + r, cy + r);
        double Frac(double v) => Math.Max(0, Math.Min(1, (v - 8) / 20.0));
        var tr = new Paint(PaintFlags.AntiAlias) { Color = _track, StrokeWidth = 12 * d, StrokeCap = Paint.Cap.Round }; tr.SetStyle(Paint.Style.Stroke); cv.DrawArc(rect, 135, 270, false, tr);
        if (_ist is double i) { var a = new Paint(PaintFlags.AntiAlias) { Color = _arc, StrokeWidth = 12 * d, StrokeCap = Paint.Cap.Round }; a.SetStyle(Paint.Style.Stroke); cv.DrawArc(rect, 135, (float)(270 * Frac(i)), false, a); }
        if (_soll is double s)
        {
            double ang = (135 + 270 * Frac(s)) * Math.PI / 180; float x = cx + r * (float)Math.Cos(ang), y = cy + r * (float)Math.Sin(ang);
            var w = new Paint(PaintFlags.AntiAlias) { Color = Color.White }; cv.DrawCircle(x, y, 9 * d, w);
            var o = new Paint(PaintFlags.AntiAlias) { Color = _ink, StrokeWidth = 2.5f * d }; o.SetStyle(Paint.Style.Stroke); cv.DrawCircle(x, y, 8 * d, o);
        }
        var big = new Paint(PaintFlags.AntiAlias) { Color = _ink, TextSize = 36 * d, TextAlign = Paint.Align.Center }; big.SetTypeface(Typeface.DefaultBold);
        cv.DrawText(_ist is double v ? v.ToString("0.0") + "°" : "–", cx, cy + 8 * d, big);
        var sm = new Paint(PaintFlags.AntiAlias) { Color = _muted, TextSize = 13 * d, TextAlign = Paint.Align.Center };
        cv.DrawText(_soll is double so ? "Soll " + so.ToString("0.0") + "°" : "Soll aus", cx, cy + 30 * d, sm);
    }
}

/// <summary>Balken von 8 bis 28 °C: gefüllt bis zur Ist-Temperatur, senkrechte Marke beim Soll (Kachel der Heizungsseite).</summary>
public class HeatBar : View
{
    double? _ist, _soll; Color _c;
    public HeatBar(Context c) : base(c) { }
    public void Set(double? ist, double? soll, Color c) { _ist = ist; _soll = soll; _c = c; Invalidate(); }
    protected override void OnDraw(Canvas? cv)
    {
        base.OnDraw(cv); if (cv == null) return;
        float d = Resources!.DisplayMetrics!.Density; float W = Width, H = Height, bh = 6 * d, y0 = (H - bh) / 2f;
        float X(double v) => W * (float)Math.Max(0, Math.Min(1, (v - 8) / 20.0));
        var track = new Paint(PaintFlags.AntiAlias) { Color = Color.Argb(48, 128, 128, 128) }; cv.DrawRoundRect(new RectF(0, y0, W, y0 + bh), bh / 2, bh / 2, track);
        if (_ist is double i) { var f = new Paint(PaintFlags.AntiAlias) { Color = _c }; cv.DrawRoundRect(new RectF(0, y0, Math.Max(bh, X(i)), y0 + bh), bh / 2, bh / 2, f); }
        if (_soll is double s) { var m = new Paint(PaintFlags.AntiAlias) { Color = Color.ParseColor("#1B2430") }; float x = Math.Min(W - 1.5f * d, Math.Max(1.5f * d, X(s))); cv.DrawRoundRect(new RectF(x - 1.5f * d, 0, x + 1.5f * d, H), 1.5f * d, 1.5f * d, m); }
    }
}

/// <summary>Drehregler-Anzeige für das Detail eines Raums: Bogen bis zum Soll, Punkt für die Ist-Temperatur, Zahlen in der Mitte.</summary>
public class DialView : View
{
    double? _ist, _soll; Color _c, _ink, _muted, _track;
    public DialView(Context c) : base(c) { }
    public void Set(double? ist, double? soll, Color c, Color ink, Color muted, Color track) { _ist = ist; _soll = soll; _c = c; _ink = ink; _muted = muted; _track = track; Invalidate(); }
    protected override void OnMeasure(int w, int h) { int s = Math.Min(MeasureSpec.GetSize(w), (int)(270 * Resources!.DisplayMetrics!.Density)); SetMeasuredDimension(MeasureSpec.GetSize(w), s); }
    protected override void OnDraw(Canvas? cv)
    {
        base.OnDraw(cv); if (cv == null) return;
        float d = Resources!.DisplayMetrics!.Density; float cx = Width / 2f, cy = Height / 2f, r = Math.Min(Width, Height) / 2f - 22 * d;
        var rect = new RectF(cx - r, cy - r, cx + r, cy + r);
        double Frac(double v) => Math.Max(0, Math.Min(1, (v - 8) / 20.0));
        var tr = new Paint(PaintFlags.AntiAlias) { Color = _track, StrokeWidth = 14 * d, StrokeCap = Paint.Cap.Round }; tr.SetStyle(Paint.Style.Stroke); cv.DrawArc(rect, 135, 270, false, tr);
        if (_soll is double s) { var a = new Paint(PaintFlags.AntiAlias) { Color = _c, StrokeWidth = 14 * d, StrokeCap = Paint.Cap.Round }; a.SetStyle(Paint.Style.Stroke); cv.DrawArc(rect, 135, (float)(270 * Frac(s)), false, a); }
        void Dot(double v, float rad, Color ring)
        {
            double ang = (135 + 270 * Frac(v)) * Math.PI / 180; float x = cx + r * (float)Math.Cos(ang), y = cy + r * (float)Math.Sin(ang);
            cv.DrawCircle(x, y, rad, new Paint(PaintFlags.AntiAlias) { Color = Color.White });
            var o = new Paint(PaintFlags.AntiAlias) { Color = ring, StrokeWidth = 3 * d }; o.SetStyle(Paint.Style.Stroke); cv.DrawCircle(x, y, rad - 1.5f * d, o);
        }
        if (_ist is double i) Dot(i, 6 * d, _ink);
        if (_soll is double s2) Dot(s2, 12 * d, _c);
        var lab = new Paint(PaintFlags.AntiAlias) { Color = _muted, TextSize = 13 * d, TextAlign = Paint.Align.Center };
        cv.DrawText("Soll", cx, cy - 34 * d, lab);
        var big = new Paint(PaintFlags.AntiAlias) { Color = _ink, TextSize = 46 * d, TextAlign = Paint.Align.Center }; big.SetTypeface(Typeface.DefaultBold);
        cv.DrawText(_soll is double so ? so.ToString("0.0").Replace('.', ',') : "Aus", cx, cy + 14 * d, big);
        if (_soll != null) cv.DrawText("°C", cx, cy + 36 * d, lab);
        cv.DrawText("Ist " + (_ist is double iv ? iv.ToString("0.0").Replace('.', ',') + " °C" : "–"), cx, cy + 62 * d, lab);
        var sm = new Paint(PaintFlags.AntiAlias) { Color = _muted, TextSize = 11 * d, TextAlign = Paint.Align.Center };
        cv.DrawText("8°", cx - r * 0.72f, cy + r * 0.98f + 14 * d, sm); cv.DrawText("28°", cx + r * 0.72f, cy + r * 0.98f + 14 * d, sm);
    }
}
