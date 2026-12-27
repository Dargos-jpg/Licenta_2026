namespace WifiSignalOptimizer.Models;

/// <summary>
/// the WiFi frequency band of a network.
/// 6 GHz channels are numbered 1-233 (same numbers as 2.4/5 GHz), so the band
/// must be derived from the real frequency, not only from the channel number.
/// </summary>
public enum WifiBand
{
    Band24 = 0,
    Band5  = 1,
    Band6  = 2
}

public static class WifiBandHelper
{
    /// <summary>
    /// detects the band from the center frequency (MHz).
    /// returns null if the frequency is unknown (0), e.g. projects saved before v2.2.
    /// </summary>
    public static WifiBand? FromFrequency(int frequencyMhz) => frequencyMhz switch
    {
        >= 2400 and < 2500 => WifiBand.Band24,
        >= 5150 and < 5925 => WifiBand.Band5,
        >= 5925 and < 7200 => WifiBand.Band6,
        _                  => null
    };

    /// <summary>
    /// fallback detection from the channel number only (legacy behaviour).
    /// correct for 2.4 and 5 GHz; 6 GHz cannot be detected reliably this way.
    /// </summary>
    public static WifiBand FromChannel(int channel) =>
        channel > 177 ? WifiBand.Band6 :
        channel > 14  ? WifiBand.Band5 :
                        WifiBand.Band24;

    public static string ShortLabel(this WifiBand band) => band switch
    {
        WifiBand.Band6 => "6G",
        WifiBand.Band5 => "5G",
        _              => "2.4G"
    };

    public static string Label(this WifiBand band) => band switch
    {
        WifiBand.Band6 => "6 GHz",
        WifiBand.Band5 => "5 GHz",
        _              => "2.4 GHz"
    };
}
