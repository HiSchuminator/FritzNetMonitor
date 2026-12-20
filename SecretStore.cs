using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace FritzNetMonitor;

/// <summary>
/// Kennwörter liegen im Windows-Tresor (Anmeldeinformationsverwaltung).
/// Optional zusätzlich mit AES-GCM unter einem Master-Kennwort verschlüsselt.
/// </summary>
public static class SecretStore
{
    const string Prefix = "M1:";
    static byte[]? _key;

    public static string FritzTarget => AppEnv.ProfilePrefix + "fritz";
    public static string DeviceTarget(string key) => AppEnv.ProfilePrefix + "dev:" + key;

    public static bool MasterEnabled => CredentialStore.Load().MasterEnabled;
    public static bool IsLocked => MasterEnabled && _key == null;

    // ---------- Lesen / Schreiben ----------
    public static string? Read(string target)
    {
        var stored = CredRead(target);
        return stored == null ? null : Unwrap(stored);
    }

    public static void Write(string target, string secret) => CredWrite(target, Wrap(secret));
    public static void Delete(string target) => CredDelete(target);

    // ---------- Master-Kennwort ----------
    public static bool Unlock(string masterPassword)
    {
        var s = CredentialStore.Load();
        if (!s.MasterEnabled) return true;
        _key = Derive(masterPassword, Convert.FromBase64String(s.MasterSalt));
        if (Unwrap(s.MasterCheck) == "ok") return true;
        _key = null;
        return false;
    }

    public static void EnableOrChange(string newPassword)
    {
        var s = CredentialStore.Load();
        var values = Targets(s).Select(t => (t, Read(t))).ToList();   // mit aktuellem Schlüssel lesen
        var salt = RandomNumberGenerator.GetBytes(16);
        _key = Derive(newPassword, salt);
        s.MasterSalt = Convert.ToBase64String(salt);
        s.MasterCheck = Wrap("ok");
        s.MasterEnabled = true;
        CredentialStore.Save(s);
        foreach (var (t, v) in values) if (v != null) Write(t, v);
    }

    public static void Disable()
    {
        var s = CredentialStore.Load();
        var values = Targets(s).Select(t => (t, Read(t))).ToList();
        _key = null;
        s.MasterEnabled = false; s.MasterSalt = ""; s.MasterCheck = "";
        CredentialStore.Save(s);
        foreach (var (t, v) in values) if (v != null) Write(t, v);
    }

    /// <summary>Master-Kennwort vergessen: alle gespeicherten Kennwörter löschen.</summary>
    public static void ResetAll()
    {
        var s = CredentialStore.Load();
        foreach (var t in Targets(s)) Delete(t);
        s.DeviceCreds.Clear();
        s.MasterEnabled = false; s.MasterSalt = ""; s.MasterCheck = "";
        CredentialStore.Save(s);
        _key = null;
    }

    /// <summary>Übernimmt Kennwörter aus der alten settings.json (DPAPI) in den Tresor.</summary>
    public static void MigrateLegacy()
    {
        var s = CredentialStore.Load();
        if (s.MasterEnabled) return;
        bool changed = false;
        if (!string.IsNullOrEmpty(s.PasswordProtected))
        {
            var pw = CredentialStore.Unprotect(s.PasswordProtected);
            if (pw.Length > 0) Write(FritzTarget, pw);
            s.PasswordProtected = ""; changed = true;
        }
        foreach (var (key, c) in s.DeviceCreds)
        {
            if (string.IsNullOrEmpty(c.PasswordProtected)) continue;
            var pw = CredentialStore.Unprotect(c.PasswordProtected);
            if (pw.Length > 0) Write(DeviceTarget(key), pw);
            c.PasswordProtected = ""; changed = true;
        }
        if (changed) CredentialStore.Save(s);
    }

    static IEnumerable<string> Targets(Settings s) =>
        new[] { FritzTarget, TapoPlugs.Target, ExtraSecrets.Mqtt, ExtraSecrets.Obi }.Concat(s.DeviceCreds.Keys.Select(DeviceTarget));

    // ---------- Krypto ----------
    static byte[] Derive(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 200_000, HashAlgorithmName.SHA256, 32);

    static string Wrap(string plain)
    {
        if (_key == null) return plain;
        var nonce = RandomNumberGenerator.GetBytes(12);
        var pt = Encoding.UTF8.GetBytes(plain);
        var ct = new byte[pt.Length];
        var tag = new byte[16];
        using var g = new AesGcm(_key, 16);
        g.Encrypt(nonce, pt, ct, tag);
        return Prefix + Convert.ToBase64String(nonce.Concat(tag).Concat(ct).ToArray());
    }

    static string? Unwrap(string stored)
    {
        if (!stored.StartsWith(Prefix)) return stored;
        if (_key == null) return null;
        try
        {
            var all = Convert.FromBase64String(stored[Prefix.Length..]);
            var nonce = all[..12]; var tag = all[12..28]; var ct = all[28..];
            var pt = new byte[ct.Length];
            using var g = new AesGcm(_key, 16);
            g.Decrypt(nonce, ct, tag, pt);
            return Encoding.UTF8.GetString(pt);
        }
        catch { return null; }
    }

    // ---------- Windows-Anmeldeinformationsverwaltung ----------
    const uint CRED_TYPE_GENERIC = 1, CRED_PERSIST_LOCAL_MACHINE = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CREDENTIAL
    {
        public uint Flags, Type;
        public string TargetName, Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWriteW(ref CREDENTIAL c, uint flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredReadW(string target, uint type, uint flags, out IntPtr c);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDeleteW(string target, uint type, uint flags);
    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr p);

    // Portabler Modus: Kennwörter liegen nicht im Windows-Tresor, sondern verschlüsselt (Master-Kennwort) in Daten\secrets.json.
    static string PFile => System.IO.Path.Combine(AppEnv.BaseDir, "secrets.json");
    static Dictionary<string, string> PLoad()
    {
        try { if (System.IO.File.Exists(PFile)) return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(System.IO.File.ReadAllText(PFile)) ?? new(); } catch { }
        return new();
    }
    static void PSave(Dictionary<string, string> d) { try { System.IO.File.WriteAllText(PFile, System.Text.Json.JsonSerializer.Serialize(d)); } catch { } }

    static void CredWrite(string target, string value)
    {
        if (AppEnv.Portable)
        {
            if (!value.StartsWith(Prefix)) return;          // niemals Klartext auf den Datenträger schreiben
            var d = PLoad(); d[target] = value; PSave(d); return;
        }
        var bytes = Encoding.UTF8.GetBytes(value);
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            var c = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC, TargetName = target, UserName = "FritzNetMonitor",
                CredentialBlobSize = (uint)bytes.Length, CredentialBlob = ptr, Persist = CRED_PERSIST_LOCAL_MACHINE
            };
            if (!CredWriteW(ref c, 0))
                throw new InvalidOperationException("Windows-Tresor: Schreiben fehlgeschlagen (Fehler " + Marshal.GetLastWin32Error() + ")");
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    static string? CredRead(string target)
    {
        if (AppEnv.Portable) return PLoad().TryGetValue(target, out var pv) ? pv : null;
        if (!CredReadW(target, CRED_TYPE_GENERIC, 0, out var p)) return null;
        try
        {
            var c = Marshal.PtrToStructure<CREDENTIAL>(p);
            var bytes = new byte[c.CredentialBlobSize];
            Marshal.Copy(c.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally { CredFree(p); }
    }

    static void CredDelete(string target)
    {
        if (AppEnv.Portable) { var d = PLoad(); if (d.Remove(target)) PSave(d); return; }
        CredDeleteW(target, CRED_TYPE_GENERIC, 0);
    }
}
