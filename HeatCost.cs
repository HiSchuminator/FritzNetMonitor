namespace FritzNetMonitor;

/// <summary>
/// Verteilt Heizkosten auf Räume. Die Regler melden keinen Verbrauch; deshalb wird der Anteil aus den Gradstunden geschätzt
/// (Soll-Temperatur über der Grundtemperatur × Zeit) und auf einen vom Anwender eingetragenen Betrag verteilt. Das ist eine Schätzung, keine Messung.
/// </summary>
public static class HeatCost
{
    public const double BaseTemp = 15;

    public record Room(string Name, double DegreeHours, double Hours, double AvgSoll, double Share);

    public static List<Room> Shares(IEnumerable<Snap> snaps, IReadOnlyDictionary<string, string> keyToRoom, DateTime from, DateTime to)
    {
        var deg = new Dictionary<string, double>(); var hrs = new Dictionary<string, double>(); var sollSum = new Dictionary<string, double>();
        Snap? prev = null;
        foreach (var s in snaps.Where(x => x.T >= from && x.T <= to).OrderBy(x => x.T))
        {
            if (prev?.Th != null && s.T - prev.T <= History.MaxGap && s.T > prev.T)
            {
                var dt = (s.T - prev.T).TotalHours;
                foreach (var (key, v) in prev.Th)
                {
                    if (!keyToRoom.TryGetValue(key, out var room)) continue;
                    double soll = v.Length > 1 ? v[1] : -1;
                    hrs[room] = hrs.GetValueOrDefault(room) + dt;
                    if (soll > 0) { deg[room] = deg.GetValueOrDefault(room) + Math.Max(0, soll - BaseTemp) * dt; sollSum[room] = sollSum.GetValueOrDefault(room) + soll * dt; }
                }
            }
            prev = s;
        }
        double total = deg.Values.Sum();
        return hrs.Keys.Select(r => new Room(r, deg.GetValueOrDefault(r), hrs[r], sollSum.GetValueOrDefault(r) > 0 ? sollSum[r] / Math.Max(0.0001, hrs[r]) : 0, total > 0 ? deg.GetValueOrDefault(r) / total : 0))
            .OrderByDescending(r => r.Share).ThenBy(r => r.Name).ToList();
    }
}
