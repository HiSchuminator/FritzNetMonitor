namespace FritzNetMonitor;

/// <summary>Namen der Tresor-Einträge für MQTT-Kennwort und OBI-Konto (Windows).</summary>
public static class ExtraSecrets
{
    public static string Mqtt => AppEnv.ProfilePrefix + "mqtt";
    public static string Obi => AppEnv.ProfilePrefix + "obi";
}
