using System.Text.Json;

namespace FritzNetMonitor;

public enum NodeKind { Box, Repeater, Powerline, Client, Zigbee, Dect }

public class MapNode
{
    public string Id = "", Name = "", Model = "", Ip = "", Mac = "", Conn = "", Detail = "";
    public NodeKind Kind;
    public bool Online = true, Warn;
    // Details
    public NetDevice? Net;
    public SmartDevice? Smart;
    public string ParentName = "", LinkInfo = "", Firmware = "";
    public string Room = "";
    public bool IsNew;
    public List<MapNode> Children = new();
    // Layout
    public double X, Y;
    public List<MapBlock> Blocks = new();
    public List<MapNode> Branches = new();
}

public class MapBlock
{
    public string Conn = "";
    public List<MapNode> Items = new();
    public double X, Y, W, H;
    public int Cols;
}

/// <summary>Baut aus Mesh-Liste (falls vorhanden), Hosts und Smart-Home-Geräten einen Baum.</summary>
public static class MeshBuilder
{
    static string NormMac(string? m) => (m ?? "").Replace(":", "").Replace("-", "").ToUpperInvariant();

    static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString()) : "";

    static readonly System.Text.RegularExpressions.Regex PlcRx =
        new("powerline|powerlan|dlan|devolo|\\bplc\\b|1260|1240|1000e|600e", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    static bool IsPlc(string model, string name, string linkType, bool meshed) =>
        PlcRx.IsMatch(model + " " + name) || (meshed && linkType == "Powerline");

    /// <summary>Datenrate/Zustand eines Mesh-Links (Felder je nach Firmware optional).</summary>
    static string LinkText(JsonElement l)
    {
        var parts = new List<string>();
        string rx = Str(l, "cur_data_rate_rx"), tx = Str(l, "cur_data_rate_tx");
        if (double.TryParse(rx, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var r) &&
            double.TryParse(tx, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var t) && (r > 0 || t > 0))
            parts.Add($"{r / 1000:0} / {t / 1000:0} Mbit/s (Empfang / Senden)");
        var state = l.ValueKind == JsonValueKind.Object && l.TryGetProperty("state", out var st)
            ? (st.ValueKind == JsonValueKind.String ? st.GetString() : Str(st, "state")) : "";
        if (!string.IsNullOrEmpty(state)) parts.Add("Zustand: " + state);
        return string.Join(" · ", parts);
    }

    static string NormType(string t) => ConnTypes.Normalize(t);

    public static (MapNode root, string note) Build(string? meshJson, List<NetDevice> net, List<SmartDevice> smart, bool showOffline)
    {
        var byMac = net.Where(d => d.Mac.Length > 0).GroupBy(d => NormMac(d.Mac)).ToDictionary(g => g.Key, g => g.First());
        var byName = net.Where(d => d.Name.Length > 0).GroupBy(d => d.Name.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
        var used = new HashSet<NetDevice>();
        MapNode? root = null;
        string note = "";

        if (meshJson != null)
        {
            try { root = FromMesh(meshJson, byMac, byName, used); }
            catch { root = null; }
        }
        if (root == null)
        {
            note = "Mesh-Topologie nicht verfügbar – vereinfachte Darstellung (alle Geräte direkt an der FRITZ!Box).";
            root = new MapNode { Id = "box", Name = "FRITZ!Box", Kind = NodeKind.Box };
        }

        // Geräte, die in der Mesh-Liste fehlen
        foreach (var d in net)
        {
            if (used.Contains(d)) continue;
            if (!d.IsOnline && !showOffline && !(d.ViaKey.Length > 0 && d.ViaKey != "-")) continue;   // einem Adapter zugeordnete Geräte bleiben sichtbar (z. B. NAS offline)
            root.Children.Add(new MapNode
            {
                Id = "h" + d.Mac + d.Ip, Name = d.Name.Length > 0 ? d.Name : d.Ip, Ip = d.Ip, Mac = d.Mac,
                Conn = d.IsOnline ? d.Connection : "Offline", Detail = d.Detail, Online = d.IsOnline,
                Kind = PlcRx.IsMatch(d.Name + " " + d.Model) || d.Connection == "Powerline" ? NodeKind.Powerline : NodeKind.Client,
                Net = d
            });
        }
        if (!showOffline) PruneOffline(root);

        // Zigbee / DECT
        foreach (var s in smart)
            root.Children.Add(new MapNode
            {
                Id = "s" + s.Ain, Name = s.Name, Kind = s.Radio == "DECT" ? NodeKind.Dect : NodeKind.Zigbee,
                Conn = s.Radio == "DECT" ? "DECT" : "Zigbee", Online = s.IsPresent, Warn = s.BatteryLow,
                Detail = string.Join(" · ", new[] { s.Type, s.HasThermostat ? (s.TSoll is double ts ? $"Soll {ts:0.#} °C" : "Soll: Aus") : "", s.Battery.Length > 0 ? "Batterie " + s.Battery : "", s.Values }.Where(x => x.Length > 0)),
                Smart = s
            });
        ApplyMeta(root);
        ApplyVia(root);
        AssignParents(root);
        return (root, note);
    }

    /// <summary>Eigene Namen/Räume/„Neu“-Markierung auf die Karten-Knoten übertragen.</summary>
    static void ApplyMeta(MapNode n)
    {
        if (n.Net != null)
        {
            if (n.Net.Alias.Length > 0) n.Name = n.Net.Alias;
            n.Room = n.Net.Room; n.IsNew = n.Net.IsNew;
        }
        else if (n.Smart != null)
        {
            if (n.Smart.Alias.Length > 0) n.Name = n.Smart.Alias;
            n.Room = n.Smart.Room; n.IsNew = n.Smart.IsNew;
        }
        foreach (var c in n.Children) ApplyMeta(c);
    }

    /// <summary>
    /// Geräte hinter Powerline-Adaptern: manuelle Zuordnung (Gerät bearbeiten, "Angeschlossen an") hat Vorrang.
    /// Automatisch gilt: Ein LAN-Gerät am selben Port der FRITZ!Box wie ein Powerline-Adapter hängt hinter diesem Adapter.
    /// </summary>
    static void ApplyVia(MapNode root)
    {
        var all = new List<MapNode>(); var parent = new Dictionary<MapNode, MapNode>();
        void C(MapNode n) { all.Add(n); foreach (var c in n.Children) { parent[c] = n; C(c); } }
        C(root);
        bool IsUnder(MapNode n, MapNode anc) { for (var p = n; parent.TryGetValue(p, out var q); p = q) if (q == anc) return true; return false; }
        void Move(MapNode n, MapNode target)
        {
            if (n == target || n == root || IsUnder(target, n) || parent.GetValueOrDefault(n) == target) return;
            if (parent.TryGetValue(n, out var old)) old.Children.Remove(n);
            target.Children.Add(n); parent[n] = target;
        }
        foreach (var n in all.Where(n => n.Net != null && n.Net.ViaKey.Length > 0 && n.Net.ViaKey != "-").ToList())
        {
            var target = all.FirstOrDefault(x => x.Net != null && x.Net.Key == n.Net!.ViaKey);
            if (target != null) Move(n, target);
        }
        var port = new System.Text.RegularExpressions.Regex(@"LAN\s*Port\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        string? PortOf(MapNode n) { var m = port.Match(n.Detail ?? ""); return m.Success ? m.Groups[1].Value : null; }
        foreach (var ad in root.Children.Where(c => c.Kind == NodeKind.Powerline && c.Net != null).ToList())
        {
            var p = PortOf(ad); if (p == null) continue;
            var end = ad; while (end.Children.FirstOrDefault(c => c.Kind == NodeKind.Powerline) is { } nx) end = nx;   // entferntester Adapter der Kette
            foreach (var n in root.Children.Where(c => c != ad && c.Kind == NodeKind.Client && c.Net != null && c.Net.ViaKey.Length == 0 && PortOf(c) == p).ToList())
                Move(n, end);
        }
    }

    static void AssignParents(MapNode n)
    {
        foreach (var c in n.Children) { c.ParentName = n.Name; AssignParents(c); }
    }

    static void PruneOffline(MapNode n)
    {
        n.Children.RemoveAll(c => !c.Online && c.Children.Count == 0 && !(c.Net != null && c.Net.ViaKey.Length > 0 && c.Net.ViaKey != "-") &&
            (c.Kind == NodeKind.Client || c.Kind == NodeKind.Powerline || c.Kind == NodeKind.Repeater));   // Zigbee/DECT bleiben sichtbar (Problemanzeige)
        foreach (var c in n.Children) PruneOffline(c);
    }

    static MapNode FromMesh(string json, Dictionary<string, NetDevice> byMac, Dictionary<string, NetDevice> byName, HashSet<NetDevice> used)
    {
        using var doc = JsonDocument.Parse(json);
        var nodes = new Dictionary<string, MapNode>();
        var meta = new Dictionary<string, (string role, bool meshed, string model)>();
        var adj = new Dictionary<string, List<(string to, string type, string info)>>();

        foreach (var n in doc.RootElement.GetProperty("nodes").EnumerateArray())
        {
            var uid = Str(n, "uid");
            if (uid.Length == 0) continue;
            bool meshed = n.TryGetProperty("is_meshed", out var m) && m.ValueKind == JsonValueKind.True;
            var model = Str(n, "device_model");
            meta[uid] = (Str(n, "meshd_role"), meshed, model);
            var mac = Str(n, "device_mac_address");
            var name = Str(n, "device_name");

            NetDevice? dev = null;
            if (mac.Length > 0) byMac.TryGetValue(NormMac(mac), out dev);
            if (dev == null && name.Length > 0) byName.TryGetValue(name.ToLowerInvariant(), out dev);
            if (dev != null) used.Add(dev);

            nodes[uid] = new MapNode
            {
                Id = uid, Name = name.Length > 0 ? name : (dev?.Name ?? uid), Model = model,
                Mac = mac.Length > 0 ? mac : dev?.Mac ?? "", Ip = dev?.Ip ?? "",
                Online = dev?.IsOnline ?? true, Detail = dev?.Detail ?? "",
                Net = dev, Firmware = Str(n, "device_firmware_version")
            };

            if (n.TryGetProperty("node_interfaces", out var ifs))
                foreach (var itf in ifs.EnumerateArray())
                {
                    var type = NormType(Str(itf, "type"));
                    if (!itf.TryGetProperty("node_links", out var links)) continue;
                    foreach (var l in links.EnumerateArray())
                    {
                        string a = Str(l, "node_1_uid"), b = Str(l, "node_2_uid");
                        if (a.Length == 0 || b.Length == 0) continue;
                        if (!adj.TryGetValue(a, out var la)) adj[a] = la = new();
                        if (!adj.TryGetValue(b, out var lb)) adj[b] = lb = new();
                        var info = LinkText(l);
                        la.Add((b, type, info)); lb.Add((a, type, info));
                    }
                }
        }
        if (nodes.Count == 0) throw new InvalidOperationException("leer");

        string rootId = meta.FirstOrDefault(kv => kv.Value.role.Equals("master", StringComparison.OrdinalIgnoreCase)).Key
            ?? meta.FirstOrDefault(kv => kv.Value.model.Contains("FRITZ!Box", StringComparison.OrdinalIgnoreCase)).Key
            ?? nodes.Keys.OrderByDescending(k => adj.TryGetValue(k, out var l) ? l.Count : 0).First();
        if (string.IsNullOrEmpty(rootId)) rootId = nodes.Keys.First();

        var root = nodes[rootId]; root.Kind = NodeKind.Box;
        var seen = new HashSet<string> { rootId };
        var queue = new Queue<string>(); queue.Enqueue(rootId);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!adj.TryGetValue(cur, out var nbrs)) continue;
            foreach (var (to, type, info) in nbrs)
            {
                if (!nodes.ContainsKey(to) || !seen.Add(to)) continue;
                var child = nodes[to];
                child.Conn = type;
                child.LinkInfo = info;
                child.Kind = IsPlc(meta[to].model, child.Name, type, meta[to].meshed) ? NodeKind.Powerline
                    : meta[to].meshed ? NodeKind.Repeater : NodeKind.Client;
                nodes[cur].Children.Add(child);
                queue.Enqueue(to);
            }
        }
        foreach (var kv in nodes.Where(kv => !seen.Contains(kv.Key)))   // ohne Verbindung
        {
            kv.Value.Kind = IsPlc(meta[kv.Key].model, kv.Value.Name, "", meta[kv.Key].meshed) ? NodeKind.Powerline
                : meta[kv.Key].meshed ? NodeKind.Repeater : NodeKind.Client;
            if (!kv.Value.Online) kv.Value.Conn = "Offline";      // Gerät steht in der Mesh-Liste, ist aber nicht verbunden
            root.Children.Add(kv.Value);
        }
        return root;
    }
}
