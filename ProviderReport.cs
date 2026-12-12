using System.Globalization;
using System.Net;
using System.Text;

namespace FritzNetMonitor;

/// <summary>Monatsbericht über die Internetverbindung (Ausfälle, Geschwindigkeit, Kabelsignal) – als Beleg für Rückfragen oder Reklamationen beim Provider.</summary>
public static class ProviderReport
{
    static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
    static string Dur(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s" : $"{(int)t.TotalSeconds} s";

    public record Outage(DateTime From, DateTime To) { public TimeSpan Length => To - From; }

    /// <summary>Internetausfälle im Zeitraum aus dem Störungsprotokoll (getrennt → wieder verbunden).</summary>
    public static List<Outage> Outages(DateTime from, DateTime to)
    {
        var res = new List<Outage>();
        DateTime? open = null;
        foreach (var e in EventLog.All.Where(e => e.Kind == "Internet" && e.T < to).OrderBy(e => e.T))
        {
            if (e.Bad) { open ??= e.T; }
            else if (open != null) { if (e.T > from) res.Add(new Outage(open.Value < from ? from : open.Value, e.T)); open = null; }
        }
        if (open != null) res.Add(new Outage(open.Value < from ? from : open.Value, DateTime.Now < to ? DateTime.Now : to));
        return res;
    }

    public static string Build(int year, int month, string host)
    {
        var s = AppSettingsStore.Current;
        var from = new DateTime(year, month, 1); var to = from.AddMonths(1); var end = DateTime.Now < to ? DateTime.Now : to;
        var span = end - from;
        var outs = Outages(from, to);
        var total = TimeSpan.FromTicks(outs.Sum(o => o.Length.Ticks));
        var speeds = SpeedTest.All.Where(r => r.T >= from && r.T < to).OrderBy(r => r.T).ToList();
        var snaps = History.All.Where(x => x.T >= from && x.T < to).OrderBy(x => x.T).ToList();
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"de\"><head><meta charset=\"utf-8\"><title>Internetbericht</title><style>");
        sb.Append("body{font-family:Segoe UI,Arial,sans-serif;margin:32px;color:#111827;max-width:980px}h1{margin:0 0 4px}h2{margin:28px 0 8px;font-size:18px;border-bottom:1px solid #E5E7EB;padding-bottom:4px}");
        sb.Append(".m{color:#6B7280;margin-bottom:18px}.k{display:flex;gap:14px;flex-wrap:wrap;margin:14px 0}.k div{border:1px solid #E5E7EB;border-radius:10px;padding:10px 18px}.k b{display:block;font-size:22px}");
        sb.Append("table{border-collapse:collapse;width:100%}th,td{padding:6px 10px;border-bottom:1px solid #E5E7EB;text-align:left;font-size:14px}th{background:#F3F4F6}.bad{color:#B91C1C}.ok{color:#15803D}.n{color:#6B7280;font-size:12.5px}</style></head><body>");
        sb.Append($"<h1>Internetbericht {from.ToString("MMMM yyyy", De)}</h1>");
        sb.Append($"<div class=\"m\">Anschluss: {H(s.Provider.Length > 0 ? s.Provider : "–")} · FRITZ!Box {H(host)} · erstellt am {DateTime.Now:dd.MM.yyyy HH:mm}"
                  + (s.BookedDown > 0 ? $" · gebucht: {s.BookedDown:0.#} Mbit/s Download / {s.BookedUp:0.#} Mbit/s Upload" : "") + "</div>");

        // Kennzahlen
        double avail = span.TotalSeconds > 0 ? 100.0 * (1 - Math.Min(1.0, total.TotalSeconds / span.TotalSeconds)) : 100;
        sb.Append("<div class=\"k\">");
        sb.Append($"<div><b class=\"{(outs.Count == 0 ? "ok" : "bad")}\">{outs.Count}</b>Ausfälle</div>");
        sb.Append($"<div><b>{Dur(total)}</b>Ausfallzeit gesamt</div>");
        sb.Append($"<div><b>{avail.ToString("0.00", De)} %</b>Verfügbarkeit*</div>");
        if (speeds.Count > 0)
        {
            sb.Append($"<div><b>{speeds.Average(r => r.Down).ToString("0.#", De)} Mbit/s</b>Ø Download ({speeds.Count} Tests)</div>");
            sb.Append($"<div><b>{speeds.Average(r => r.Up).ToString("0.#", De)} Mbit/s</b>Ø Upload</div>");
        }
        sb.Append("</div>");

        // Ausfälle
        sb.Append("<h2>Ausfälle der Internetverbindung</h2>");
        if (outs.Count == 0) sb.Append("<p class=\"ok\">Im Berichtszeitraum wurden keine Ausfälle aufgezeichnet.</p>");
        else
        {
            sb.Append("<table><tr><th>Beginn</th><th>Ende</th><th>Dauer</th></tr>");
            foreach (var o in outs) sb.Append($"<tr><td>{o.From:dd.MM.yyyy HH:mm:ss}</td><td>{o.To:dd.MM.yyyy HH:mm:ss}</td><td class=\"bad\">{Dur(o.Length)}</td></tr>");
            sb.Append($"</table><p class=\"n\">Längster Ausfall: {Dur(outs.Max(o => o.Length))}</p>");
        }

        sb.Append(OutageLog.Html(Math.Max(1, (int)Math.Ceiling((DateTime.Now - from).TotalDays))));

        // Geschwindigkeit
        sb.Append("<h2>Geschwindigkeitstests</h2>");
        if (speeds.Count == 0) sb.Append("<p>Im Berichtszeitraum wurden keine Geschwindigkeitstests durchgeführt (Seite „Internet &amp; Kabel“ → Geschwindigkeitstest).</p>");
        else
        {
            if (s.BookedDown > 0)
            {
                int u90 = speeds.Count(r => r.Down < s.BookedDown * 0.9), u50 = speeds.Count(r => r.Down < s.BookedDown * 0.5);
                sb.Append($"<p>Von {speeds.Count} Tests lagen <b>{u90}</b> unter 90 % und <b>{u50}</b> unter 50 % der gebuchten Download-Geschwindigkeit ({s.BookedDown:0.#} Mbit/s). Schnellster / langsamster Download: {speeds.Max(r => r.Down):0.#} / {speeds.Min(r => r.Down):0.#} Mbit/s.</p>");
            }
            sb.Append("<table><tr><th>Zeitpunkt</th><th>Download</th><th>Upload</th><th>Ping</th>" + (s.BookedDown > 0 ? "<th>Anteil der Buchung</th>" : "") + "</tr>");
            foreach (var r in speeds.TakeLast(80))
            {
                double pct = s.BookedDown > 0 ? 100 * r.Down / s.BookedDown : 0;
                sb.Append($"<tr><td>{r.T:dd.MM.yyyy HH:mm}</td><td>{r.Down.ToString("0.0", De)} Mbit/s</td><td>{r.Up.ToString("0.0", De)} Mbit/s</td><td>{r.PingMs:0} ms</td>"
                          + (s.BookedDown > 0 ? $"<td class=\"{(pct < 50 ? "bad" : pct < 90 ? "" : "ok")}\">{pct:0} %</td>" : "") + "</tr>");
            }
            sb.Append("</table>");
        }

        // Kabelsignal
        var cab = snaps.Where(x => x.DsMin != null || x.Mer != null).ToList();
        sb.Append("<h2>Kabelsignal (DOCSIS)</h2>");
        if (cab.Count == 0) sb.Append("<p>Keine Kabelsignal-Daten im Berichtszeitraum (kein Kabelanschluss oder die App war nicht aktiv).</p>");
        else
        {
            var up = cab.Where(x => x.Uncorr != null).ToList();
            long? uncorr = up.Count >= 2 && up.Last().Uncorr >= up.First().Uncorr ? up.Last().Uncorr - up.First().Uncorr : null;
            sb.Append("<table><tr><th>Messwert</th><th>Bereich im Zeitraum</th><th>Richtwert</th></tr>");
            if (cab.Any(x => x.DsMin != null)) sb.Append($"<tr><td>Downstream-Pegel</td><td>{cab.Min(x => x.DsMin ?? 99):0.#} … {cab.Max(x => x.DsMax ?? -99):0.#} dBmV</td><td>−7 … +7 dBmV (ideal)</td></tr>");
            if (cab.Any(x => x.UsMax != null)) sb.Append($"<tr><td>Upstream-Pegel (max.)</td><td>bis {cab.Max(x => x.UsMax ?? -99):0.#} dBmV</td><td>bis ca. 50 dBmV</td></tr>");
            if (cab.Any(x => x.Mer != null)) sb.Append($"<tr><td>Signalqualität (schlechtester Kanal)</td><td>{cab.Min(x => x.Mer ?? 99):0.#} dB</td><td>ab ca. 33 dB (256-QAM)</td></tr>");
            if (uncorr != null) sb.Append($"<tr><td>Nicht korrigierbare Fehler</td><td class=\"{(uncorr > 1000 ? "bad" : "")}\">{uncorr:N0}</td><td>möglichst nahe 0</td></tr>");
            sb.Append($"</table><p class=\"n\">Basis: {cab.Count} Messpunkte (der Verlauf wird 30 Tage vorgehalten).</p>");
        }

        sb.Append("<p class=\"n\" style=\"margin-top:30px\">* Verfügbarkeit nach den Aufzeichnungen von FritzNetMonitor; Zeiten, in denen die App oder der PC nicht lief, sind nicht erfasst. "
                  + "Geschwindigkeitstests laufen gegen einen öffentlichen Testserver (Cloudflare) und sind keine amtliche Messung; für eine verbindliche Messung bietet die Bundesnetzagentur die Breitbandmessung an (breitbandmessung.de).</p>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    /// <summary>Speichert den Bericht im Berichtsordner und liefert den Pfad.</summary>
    public static string Save(int year, int month, string host)
    {
        var s = AppSettingsStore.Current;
        var dir = s.ReportDir.Length > 0 ? s.ReportDir : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FritzNetMonitor-Berichte");
        System.IO.Directory.CreateDirectory(dir);
        var file = System.IO.Path.Combine(dir, $"Internetbericht_{(AppEnv.Profile.Length > 0 ? AppEnv.Profile + "_" : "")}{year}-{month:00}.html");
        System.IO.File.WriteAllText(file, Build(year, month, host), new UTF8Encoding(true));
        return file;
    }
}
