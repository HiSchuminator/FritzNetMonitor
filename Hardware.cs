using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FritzNetMonitor;

public record HwInfo(double RamGb, double FreeRamGb, int Cores, string Gpu, double VramGb, bool GpuUsable)
{
    public string Text => $"{RamGb:0.#} GB Arbeitsspeicher ({FreeRamGb:0.#} GB frei), {Cores} Prozessorkerne, " +
        (Gpu.Length == 0 ? "keine Grafikkarte erkannt" : GpuUsable ? $"Grafikkarte {Gpu} ({VramGb:0.#} GB)" : $"nur integrierte Grafik ({Gpu}) – wird von Ollama kaum genutzt");
}

public record ModelRating(string Label, int Rank, double Tps, bool Fits);   // Rank: 3 schnell, 2 gut, 1 langsam, 0 zu groß/zu langsam

/// <summary>Erkennt die Leistung dieses PCs und schätzt, wie gut ein Ollama-Modell darauf läuft (grobe Schätzung, keine Messung).</summary>
public static class Hardware
{
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    static string _lastGpuName = "";

    public static HwInfo Detect()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        double ram = 8, free = 4;
        try { if (GlobalMemoryStatusEx(ref m)) { ram = m.ullTotalPhys / 1073741824.0; free = m.ullAvailPhys / 1073741824.0; } } catch { }
        string gpu = ""; double vram = 0;
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11cd-bfc1-08002be10318}");
            foreach (var n in cls?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                if (!n.All(char.IsDigit)) continue;
                using var k = cls!.OpenSubKey(n);
                var name = k?.GetValue("DriverDesc") as string ?? "";
                double v = k?.GetValue("HardwareInformation.qwMemorySize") switch { long l => l / 1073741824.0, ulong u => u / 1073741824.0, byte[] b when b.Length >= 8 => BitConverter.ToUInt64(b, 0) / 1073741824.0, _ => 0 };
                if (name.Length > 0 && (v > vram || gpu.Length == 0)) { gpu = name; vram = v; }
            }
        }
        catch { }
        _lastGpuName = gpu;
        bool usable = vram >= 2 && System.Text.RegularExpressions.Regex.IsMatch(gpu, @"NVIDIA|GeForce|RTX|GTX|Radeon RX|Radeon Pro|Arc A", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return new HwInfo(ram, free, Environment.ProcessorCount, gpu, vram, usable);
    }

    static HwInfo? _hw;
    public static HwInfo Current => _hw ??= Detect();
    public static void Refresh() => _hw = Detect();

    public static ModelRating Rate(long sizeBytes)
    {
        var hw = Current;
        double gb = Math.Max(sizeBytes / 1e9, 0.1), need = gb * 1.25 + 0.8;   // Modell + Kontext/Arbeitsspeicher
        double tps; bool fits;
        if (hw.GpuUsable && need <= hw.VramGb) { fits = true; tps = Math.Min(90, 220 / gb); }
        else
        {
            fits = need <= Math.Max(hw.FreeRamGb, hw.RamGb * 0.5) * 0.9;
            tps = 22 / gb * (hw.Cores >= 12 ? 1.2 : hw.Cores >= 8 ? 1.0 : 0.65);   // CPU: Speicherbandbreite begrenzt
            if (hw.GpuUsable) tps *= 1.4;                                         // teilweise Auslagerung auf die Grafikkarte
        }
        if (!fits) return new("✖ zu groß für diesen PC", 0, 0, false);
        if (tps >= 15) return new($"✔ schnell (~{tps:0} Wörter/s)", 3, tps, true);
        if (tps >= 6) return new($"✔ gut (~{tps:0} Wörter/s)", 2, tps, true);
        if (tps >= 2.5) return new($"⚠ langsam (~{tps:0.#} Wörter/s)", 1, tps, true);
        return new("✖ sehr langsam", 0, tps, true);
    }

    // Kandidaten, nach Qualität aufsteigend (Download-Größe in GB, ungefähr)
    static readonly (string name, double gb)[] Candidates =
    {
        ("llama3.2:1b", 1.3), ("llama3.2:3b", 2.0), ("gemma3:4b", 3.3), ("qwen2.5:7b", 4.7),
        ("llama3.1:8b", 4.9), ("gemma3:12b", 8.1), ("qwen2.5:14b", 9.0), ("gemma3:27b", 17.0),
    };

    /// <summary>Bestes Modell, das auf diesem PC noch "gut" läuft (Qualität steigt mit der Größe).</summary>
    public static (string name, double gb) Best()
    {
        var best = Candidates[0];
        foreach (var c in Candidates) if (Rate((long)(c.gb * 1e9)).Rank >= 2) best = c;
        return best;
    }
}
