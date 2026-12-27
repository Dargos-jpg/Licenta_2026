namespace WifiSignalOptimizer.Models;

/// <summary>
/// represents a WiFi network detected during scanning
/// </summary>
public sealed class WifiNetwork
{
    /// <summary>
    /// service Set Identifier - network name
    /// </summary>
    public required string SSID { get; init; }

    /// <summary>
    /// basic Service Set Identifier - MAC address of the access point
    /// </summary>
    public required string BSSID { get; init; }

    /// <summary>
    /// signal strength in dBm (typically -30 to -90)
    /// </summary>
    public required int SignalStrength { get; init; }

    /// <summary>
    /// WiFi channel number
    /// </summary>
    public required int Channel { get; init; }

    /// <summary>
    /// center frequency in MHz, as reported by the adapter.
    /// 0 = unknown (projects saved before v2.2 did not store it).
    /// </summary>
    public int FrequencyMhz { get; init; }

    /// <summary>
    /// frequency band, derived from the real frequency when available.
    /// falls back to the channel number for old projects (6 GHz is then not detectable).
    /// </summary>
    public WifiBand Band => WifiBandHelper.FromFrequency(FrequencyMhz) ?? WifiBandHelper.FromChannel(Channel);

    /// <summary>
    /// signal quality percentage for UI display
    /// </summary>
    public int SignalQuality => CalculateSignalQuality(SignalStrength);

    /// <summary>
    /// SNR estimated from RSSI + typical noise floor per band (IEEE 802.11-2020).
    /// 2.4 GHz: noise floor ~ -95 dBm, 5/6 GHz: noise floor ~ -98 dBm
    /// </summary>
    public int EstimatedSnr => Math.Max(0, Band != WifiBand.Band24
        ? SignalStrength + 98   // 5/6 GHz
        : SignalStrength + 95); // 2.4 GHz

    public string BandLabel  => Band.ShortLabel();

    /// <summary>last 8 characters of the BSSID (e.g. "DD:EE:FF"), enough to distinguish APs.</summary>
    public string ShortBssid => BSSID?.Length >= 8 ? BSSID[^8..] : BSSID ?? "—";

    public string SnrQuality => EstimatedSnr switch
    {
        >= 40 => "Excelent",
        >= 25 => "Bun",
        >= 15 => "Acceptabil",
        >= 10 => "Slab",
        _     => "Critic"
    };

    private static int CalculateSignalQuality(int dbm)
    {
        // convert dBm to percentage (0-100)
        // -30 dBm = 100%, -90 dBm = 0%
        return Math.Clamp((int)((dbm + 90) * 100.0 / 60.0), 0, 100);
    }

    /// <summary>
    /// true when two BSSIDs most likely belong to the same physical router (v2.10): a dual / tri-band
    /// router gives each radio its own MAC, usually differing only in the last bits
    /// (e.g. 98:BA:5F:65:C8:8D on 2.4 GHz and 98:BA:5F:65:C8:8F on 5 GHz). some vendors also set the
    /// "locally administered" bit (0x02) of the first byte on the extra radios, so that bit is ignored.
    /// </summary>
    public static bool IsSameDevice(string? bssidA, string? bssidB)
    {
        if (!TryParseMac(bssidA, out var a) || !TryParseMac(bssidB, out var b)) return false;
        if ((a[0] | 0x02) != (b[0] | 0x02)) return false;

        // bytes 1..5 as one number: the radios of one router are a few addresses apart
        long va = 0, vb = 0;
        for (int i = 1; i < 6; i++) { va = (va << 8) | a[i]; vb = (vb << 8) | b[i]; }
        return Math.Abs(va - vb) <= 16;
    }

    private static bool TryParseMac(string? text, out byte[] mac)
    {
        mac = new byte[6];
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split(':', '-');
        if (parts.Length != 6) return false;
        for (int i = 0; i < 6; i++)
            if (!byte.TryParse(parts[i], System.Globalization.NumberStyles.HexNumber, null, out mac[i])) return false;
        return true;
    }

    public override string ToString() =>
        $"{SSID} ({BSSID}) - {SignalStrength} dBm (Ch {Channel})";
}