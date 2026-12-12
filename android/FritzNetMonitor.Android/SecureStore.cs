using Android.Content;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace FritzNetMonitor.Droid;

/// <summary>Speichert Zugangsdaten verschlüsselt: AES-GCM mit einem Schlüssel im Android-Keystore (verlässt das Gerät nie).</summary>
public static class SecureStore
{
    const string Alias = "fritznetmonitor-key";
    static ISharedPreferences Prefs(Context c) => c.GetSharedPreferences("fnm", FileCreationMode.Private)!;

    static IKey Key()
    {
        var ks = KeyStore.GetInstance("AndroidKeyStore")!; ks.Load(null);
        if (ks.GetKey(Alias, null) is IKey k) return k;
        var gen = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")!;
        gen.Init(new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)!.SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!.SetKeySize(256)!.Build());
        return gen.GenerateKey()!;
    }

    public static void Put(Context c, string name, string value)
    {
        var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!; cipher.Init(CipherMode.EncryptMode, Key());
        var enc = cipher.DoFinal(System.Text.Encoding.UTF8.GetBytes(value))!;
        var all = cipher.GetIV()!.Concat(enc).ToArray();
        Prefs(c).Edit()!.PutString(name, Convert.ToBase64String(all))!.Apply();
    }

    public static string Get(Context c, string name)
    {
        var s = Prefs(c).GetString(name, null); if (s == null) return "";
        try
        {
            var all = Convert.FromBase64String(s);
            var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
            cipher.Init(CipherMode.DecryptMode, Key(), new GCMParameterSpec(128, all, 0, 12));
            return System.Text.Encoding.UTF8.GetString(cipher.DoFinal(all, 12, all.Length - 12)!);
        }
        catch { return ""; }
    }

    public static void Clear(Context c) => Prefs(c).Edit()!.Clear()!.Apply();
}
