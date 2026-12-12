using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace FritzNetMonitor;

public class LocalDrive
{
    public string Letter { get; set; } = "";
    public string Path { get; set; } = "";
    public bool Available { get; set; }
    public string Free { get; set; } = "";
    public string Total { get; set; } = "";
    public string Latency { get; set; } = "";
    public string StatusText => Available ? "Verfügbar" : "Nicht erreichbar";
    public string Level => Available ? "ok" : "bad";
}

public class ShareEntry
{
    public string Computer { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Share { get; set; } = "";
    public string Remark { get; set; } = "";
    public bool Available { get; set; }
    public string Latency { get; set; } = "";
    public string StatusText => Available ? "Erreichbar" : "Kein Zugriff / nicht erreichbar";
    public string Level => Available ? "ok" : "bad";
}

public static class DriveChecker
{
    const int Timeout = 5000;

    // ---------- Variante 1: eingebundene Netzlaufwerke dieses PCs ----------
    public static async Task<List<LocalDrive>> GetLocalNetworkDrivesAsync()
    {
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Network).ToList();
        var tasks = drives.Select(async d =>
        {
            var letter = d.Name.TrimEnd('\\');
            var res = new LocalDrive { Letter = letter, Path = GetUnc(letter) };
            var sw = Stopwatch.StartNew();
            var work = Task.Run(() =>
            {
                if (!d.IsReady) return (false, 0L, 0L);
                return (true, d.AvailableFreeSpace, d.TotalSize);
            });
            if (await Task.WhenAny(work, Task.Delay(Timeout)) == work)
            {
                try
                {
                    var (ok, free, total) = await work;
                    sw.Stop();
                    res.Available = ok;
                    if (ok) { res.Free = Fmt(free); res.Total = Fmt(total); res.Latency = sw.ElapsedMilliseconds + " ms"; }
                }
                catch { }
            }
            return res;
        }).ToList();
        return (await Task.WhenAll(tasks)).OrderBy(d => d.Letter).ToList();
    }

    // ---------- Variante 2: Freigaben anderer Computer ----------
    public static async Task<bool> SmbOpenAsync(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return false;
        try
        {
            using var c = new TcpClient();
            using var cts = new CancellationTokenSource(1500);
            await c.ConnectAsync(ip, 445, cts.Token);
            return c.Connected;
        }
        catch { return false; }
    }

    public static async Task<List<ShareEntry>> GetSharesAsync(NetDevice dev, string? user = null, string? password = null)
    {
        var result = new List<ShareEntry>();
        string ipc = $@"\\{dev.Ip}\IPC$";
        bool connected = false;
        try
        {
            if (user != null)
            {
                var connTask = Task.Run(() => Connect(ipc, user, password ?? ""));
                if (await Task.WhenAny(connTask, Task.Delay(8000)) != connTask)
                { result.Add(Err(dev, "Anmeldung: Zeitüberschreitung")); return result; }
                int rc = await connTask;
                if (rc != 0)
                {
                    result.Add(Err(dev, rc == 1326 ? "Anmeldung fehlgeschlagen (Benutzer/Kennwort falsch)"
                        : rc == 1219 ? "Anmeldung nicht möglich: bestehende Verbindung mit anderem Benutzer"
                        : $"Anmeldung fehlgeschlagen (Fehler {rc})"));
                    return result;
                }
                connected = true;
            }

            var enumTask = Task.Run(() => EnumShares(dev.Ip));
            if (await Task.WhenAny(enumTask, Task.Delay(8000)) != enumTask)
            { result.Add(Err(dev, "Zeitüberschreitung beim Auflisten der Freigaben")); return result; }
            var (shares, enumRc) = await enumTask;
            if (enumRc != 0)
            {
                result.Add(Err(dev, enumRc == 5 ? "Zugriff verweigert – Zugangsdaten für dieses Gerät hinterlegen (Doppelklick in „Netzwerkgeräte“)"
                    : enumRc == 53 ? "Freigaben nicht abrufbar (Netzwerkpfad nicht gefunden)"
                    : $"Freigaben nicht abrufbar (Fehler {enumRc})"));
                return result;
            }
            await CheckSharesAsync(dev, shares, result);
        }
        finally { if (connected) WNetCancelConnection2(ipc, 0, true); }
        return result;
    }

    static ShareEntry Err(NetDevice dev, string msg) =>
        new() { Computer = dev.Name, Ip = dev.Ip, Share = "(Freigaben nicht lesbar)", Remark = msg, Available = false };

    static async Task CheckSharesAsync(NetDevice dev, List<(string, string)> shares, List<ShareEntry> result)
    {
        foreach (var (name, remark) in shares)
        {
            var e = new ShareEntry { Computer = dev.Name, Ip = dev.Ip, Share = name, Remark = remark };
            var sw = Stopwatch.StartNew();
            var t = Task.Run(() => Directory.Exists($@"\\{dev.Ip}\{name}"));
            if (await Task.WhenAny(t, Task.Delay(Timeout)) == t)
            {
                sw.Stop();
                e.Available = await t;
                if (e.Available) e.Latency = sw.ElapsedMilliseconds + " ms";
            }
            result.Add(e);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NETRESOURCE
    {
        public uint dwScope, dwType, dwDisplayType, dwUsage;
        public string? lpLocalName, lpRemoteName, lpComment, lpProvider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetAddConnection2(ref NETRESOURCE nr, string? password, string? user, uint flags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetCancelConnection2(string name, uint flags, bool force);

    static int Connect(string remote, string user, string password)
    {
        var nr = new NETRESOURCE { dwType = 0, lpRemoteName = remote };
        int rc = WNetAddConnection2(ref nr, password, user, 0);
        if (rc == 1219)   // bestehende Sitzung mit anderen Daten → einmal trennen und neu versuchen
        {
            WNetCancelConnection2(remote, 0, true);
            rc = WNetAddConnection2(ref nr, password, user, 0);
        }
        return rc;
    }

    static string Fmt(long b)
    {
        double g = b / 1024.0 / 1024 / 1024;
        return g >= 1024 ? (g / 1024).ToString("0.0") + " TB" : g.ToString("0.0") + " GB";
    }

    // ---------- Win32 ----------
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);

    static string GetUnc(string letter)
    {
        var sb = new StringBuilder(512); int len = sb.Capacity;
        return WNetGetConnection(letter, sb, ref len) == 0 ? sb.ToString() : "";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHARE_INFO_1 { public string netname; public uint type; public string remark; }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    static extern int NetShareEnum(string server, int level, out IntPtr buf, int prefMax,
        out int read, out int total, ref int resume);

    [DllImport("netapi32.dll")]
    static extern int NetApiBufferFree(IntPtr buf);

    static (List<(string, string)> list, int rc) EnumShares(string ip)
    {
        var list = new List<(string, string)>();
        int resume = 0;
        int rc = NetShareEnum(@"\\" + ip, 1, out var buf, -1, out var read, out _, ref resume);
        if (rc != 0) return (list, rc);
        try
        {
            int size = Marshal.SizeOf<SHARE_INFO_1>();
            for (int i = 0; i < read; i++)
            {
                var s = Marshal.PtrToStructure<SHARE_INFO_1>(IntPtr.Add(buf, i * size));
                if ((s.type & 0xFFFF) == 0 && !s.netname.EndsWith("$"))   // nur Datenträger, keine Admin-Freigaben
                    list.Add((s.netname, s.remark ?? ""));
            }
        }
        finally { NetApiBufferFree(buf); }
        return (list, 0);
    }
}
