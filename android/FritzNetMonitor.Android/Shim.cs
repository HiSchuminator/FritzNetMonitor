namespace FritzNetMonitor;

/// <summary>Android-Gegenstück zu AppEnv der Windows-App (nur das, was der gemeinsame Client braucht).</summary>
public static class AppEnv
{
    public static string? LogPath;
    static readonly object LogLock = new();
    /// <summary>Protokoll: Logcat und Datei im App-Speicher (nur Meldungen, keine Kennwörter). Wird ab 200 KB auf die letzte Hälfte gekürzt.</summary>
    public static void Log(string text)
    {
        global::Android.Util.Log.Debug("FritzNetMonitor", text);
        try
        {
            if (LogPath == null) return;
            lock (LogLock)
            {
                var fi = new System.IO.FileInfo(LogPath);
                if (fi.Exists && fi.Length > 200_000) { var all = System.IO.File.ReadAllLines(LogPath); System.IO.File.WriteAllLines(LogPath, all.Skip(all.Length / 2)); }
                System.IO.File.AppendAllText(LogPath, DateTime.Now.ToString("dd.MM. HH:mm:ss") + " " + text.Replace('\n', ' ') + "\n");
            }
        }
        catch { }
    }
}

/// <summary>Kurzfassung von ConnTypes der Windows-App (die dortige Fassung hängt an WPF-Farben): nur die Namen.</summary>
public static class ConnTypes
{
    static readonly (string Name, System.Text.RegularExpressions.Regex Rx)[] Known =
    {
        ("WLAN", new(@"wlan|wi-?fi|802\.11|wireless|\b(2[.,]4|5|6) ?ghz", System.Text.RegularExpressions.RegexOptions.IgnoreCase)),
        ("Powerline", new(@"powerline|powerlan|homeplug|\bplc\b|g\.hn|dlan", System.Text.RegularExpressions.RegexOptions.IgnoreCase)),
        ("Zigbee", new(@"zigbee|han-?fun", System.Text.RegularExpressions.RegexOptions.IgnoreCase)),
        ("DECT", new(@"\bdect\b|\bule\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)),
        ("Kabel", new(@"docsis|cable|kabel|coax", System.Text.RegularExpressions.RegexOptions.IgnoreCase)),
        ("DSL", new(@"\bdsl\b|vdsl|adsl", System.Text.RegularExpressions.RegexOptions.IgnoreCase)),
        ("LAN", new(@"ethernet|\blan\b|\beth\d*\b|gbit|gigabit|wired|rj45", System.Text.RegularExpressions.RegexOptions.IgnoreCase)),
    };

    public static string Normalize(string? raw)
    {
        raw = (raw ?? "").Trim(); if (raw.Length == 0) return "";
        foreach (var k in Known) if (k.Rx.IsMatch(raw)) return k.Name;
        return raw;
    }
}
