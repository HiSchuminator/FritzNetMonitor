namespace FritzNetMonitor;

public class WanInfo
{
    public bool Connected;
    public string Status = "", LastError = "", ExternalIp = "", AccessType = "", LinkStatus = "", Error = "";
    public long? UptimeSec, MaxDown, MaxUp, RateDown, RateUp, TotalDown, TotalUp;   // Bit/s bzw. Byte/s
    public DocsisInfo? Docsis;
}

public class DocsisChannel
{
    public string Type = "", Frequency = "", Modulation = "";
    public double? Power, Quality;
    public long? CorrErr, NonCorrErr;
}

public class DocsisInfo
{
    public bool Available;
    public string Error = "";
    public List<DocsisChannel> Ds = new(), Us = new();
}

public class WlanClient
{
    public string Mac = "", Ssid = "", Band = "", Speed = "", SpeedMax = "";
    public int? Signal;
}
