using Android.App;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;

namespace FritzNetMonitor.Droid;

public partial class MainActivity
{
    double PowerPrice() => double.TryParse(SecureStore.Get(this, "price"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p) && p > 0 ? p : 0.35;

    /// <summary>Karte „Stromverbrauch je Monat“: Balken der letzten 12 Monate mit kWh und Kosten nach eigenem Strompreis.</summary>
    void PowerMonthCard()
    {
        var months = PowerLog.Months(this); double price = PowerPrice(); double max = Math.Max(0.001, months.Max(m => m.Kwh));
        var c = NewCard(); c.AddView(Tv("Stromverbrauch je Monat", 15, Ink, true));
        var sub = Tv($"Summe aller messenden Steckdosen, 12 Monate. Preis {price:0.00} € je kWh. Die App rechnet nur, solange sie Daten abruft – Lücken zählen nicht.", 11, Muted, false); sub.SetPadding(0, 0, 0, Dp(6)); c.AddView(sub);
        double year = months.Sum(m => m.Kwh);
        foreach (var (m, k) in months)
        {
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal }; row.SetGravity(GravityFlags.CenterVertical); row.SetPadding(0, Dp(2), 0, Dp(2));
            var lab = Tv(m.ToString("MMM yy", new System.Globalization.CultureInfo("de-DE")), 11, Muted, false); row.AddView(lab, new LinearLayout.LayoutParams(Dp(52), ViewGroup.LayoutParams.WrapContent));
            var track = new FrameLayout(this); var tbg = new GradientDrawable(); tbg.SetCornerRadius(Dp(4)); tbg.SetColor(Line); track.Background = tbg;
            var fill = new View(this); var fbg = new GradientDrawable(); fbg.SetCornerRadius(Dp(4)); fbg.SetColor(m.Month == DateTime.Now.Month && m.Year == DateTime.Now.Year ? Accent : Color.ParseColor("#7FB8FF")); fill.Background = fbg;
            track.AddView(fill, new FrameLayout.LayoutParams(0, Dp(10)));
            var kk = k; track.LayoutChange += (_, _) => { var lp = (FrameLayout.LayoutParams)fill.LayoutParameters!; int w = (int)(track.Width * (kk / max)); if (kk > 0) w = Math.Max(w, Dp(3)); if (lp.Width != w) { lp.Width = w; fill.LayoutParameters = lp; } };
            row.AddView(track, new LinearLayout.LayoutParams(0, Dp(10), 1) { LeftMargin = Dp(4), RightMargin = Dp(8) });
            var val = Tv(k <= 0 ? "–" : $"{k:0.0} kWh · {k * price:0.00} €", 11, Ink, false); row.AddView(val, new LinearLayout.LayoutParams(Dp(104), ViewGroup.LayoutParams.WrapContent) { }); val.Gravity = GravityFlags.Right;
            c.AddView(row);
        }
        var tot = Tv($"12 Monate: {year:0.0} kWh · {year * price:0.00} €", 13, Ink, true); tot.SetPadding(0, Dp(8), 0, 0); c.AddView(tot);
        c.AddView(Btn("Strompreis ändern", () =>
        {
            var et = new EditText(this) { Text = price.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) }; et.InputType = Android.Text.InputTypes.ClassNumber | Android.Text.InputTypes.NumberFlagDecimal; et.SetPadding(Dp(20), Dp(12), Dp(20), Dp(12));
            new AlertDialog.Builder(this)!.SetTitle("Arbeitspreis in € je kWh (brutto)")!.SetMessage("Gemeint ist der Arbeitspreis auf Ihrer Stromrechnung (Preis je Kilowattstunde, mit Mehrwertsteuer), z. B. 0,32 oder 32 ct. Der Grundpreis wird nicht gebraucht: Er fällt unabhängig vom Verbrauch an und gehört nicht zu einzelnen Geräten.")!.SetView(et)!.SetPositiveButton("Speichern", (_, _) =>
            {
                if (double.TryParse(et.Text!.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p) && p > 0 && (p = p >= 5 ? p / 100 : p) < 5) { SecureStore.Put(this, "price", p.ToString(System.Globalization.CultureInfo.InvariantCulture)); Render(); }
                else Toast("Bitte einen Preis zwischen 0 und 5 eingeben.");
            })!.SetNegativeButton("Abbrechen", (_, _) => { })!.Show();
        }), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(8) });
    }
}
