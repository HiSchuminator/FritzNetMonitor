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
