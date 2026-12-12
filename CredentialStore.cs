using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FritzNetMonitor;

public class DeviceCred
{
    public string User { get; set; } = "";
    public string PasswordProtected { get; set; } = "";
}

public class Settings
{
    public string Host { get; set; } = "fritz.box";
    public string User { get; set; } = "";
    public string PasswordProtected { get; set; } = "";   // veraltet: nur Migration, Kennwort liegt jetzt im Windows-Tresor
    public bool MasterEnabled { get; set; }
    public string MasterSalt { get; set; } = "";
    public string MasterCheck { get; set; } = "";
    // Zugangsdaten für Dateifreigaben, Schlüssel = MAC (oder IP)
    public Dictionary<string, DeviceCred> DeviceCreds { get; set; } = new();
}

public static class CredentialStore
{
    static string FilePath => Path.Combine(AppEnv.Dir, "settings.json");

    public static Settings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { }
        return new Settings();
    }

    public static void Save(Settings s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(s));
    }

    /// <summary>Löscht nur die FRITZ!Box-Anmeldung, Gerätezugangsdaten bleiben erhalten.</summary>
    public static void ClearFritzLogin()
    {
        var s = Load();
        s.User = ""; s.PasswordProtected = "";
        Save(s);
    }

    public static string DeviceKey(NetDevice d) => (d.Mac.Length > 0 ? d.Mac.ToUpperInvariant() : d.Ip);

    public static string Protect(string plain) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));

    public static string Unprotect(string cipher)
    {
        if (string.IsNullOrEmpty(cipher)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(cipher), null, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }
}
