using System.Xml.Linq;

namespace FritzNetMonitor;

/// <summary>Werte eines Heizkörperreglers aus dem AHA-XML (&lt;hkr&gt;).</summary>
public record HkrData(double? Ist, double? Soll, double? Komfort, double? Absenk, bool WindowOpen, DateTime? NextAt, double? NextTemp, bool Boost = false, DateTime? BoostEnd = null);

public static class Hkr
{
    // AHA: Temperaturen in 0,5-°C-Schritten; 253 = aus, 254 = an (Dauerheizen)
    static double? T(string? v) => int.TryParse(v, out var x) ? (x is >= 16 and <= 56 ? x / 2.0 : x == 254 ? 28.0 : null) : null;   // 253 = aus (null), 254 = dauerhaft an (≈ 28 °C)

    public static HkrData Parse(XElement hkr)
    {
        DateTime? at = null; double? nt = null;
        var nc = hkr.Element("nextchange");
        if (nc != null)
        {
            if (long.TryParse(nc.Element("endperiod")?.Value, out var ep) && ep > 0) at = DateTimeOffset.FromUnixTimeSeconds(ep).LocalDateTime;
            nt = T(nc.Element("tchange")?.Value);
        }
        return new HkrData(T(hkr.Element("tist")?.Value), T(hkr.Element("tsoll")?.Value), T(hkr.Element("komfort")?.Value), T(hkr.Element("absenk")?.Value),
            hkr.Element("windowopenactiv")?.Value == "1", at, nt,
            hkr.Element("boostactive")?.Value == "1",
            long.TryParse(hkr.Element("boostactiveendtime")?.Value, out var be) && be > 0 ? DateTimeOffset.FromUnixTimeSeconds(be).LocalDateTime : null);
    }
}
