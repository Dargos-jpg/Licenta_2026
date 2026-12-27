namespace WifiSignalOptimizer.Models;

/// <summary>
/// WiFi generation of a router, chosen (or suggested) when the router is placed on the plan (v2.10).
/// the scanner library does not report the PHY type, so the standard is suggested from the bands
/// the router broadcasts on and can be changed by the user.
/// </summary>
public enum WifiStandard
{
    Unknown,
    WiFi4,   // 802.11n,  2.4 / 5 GHz
    WiFi5,   // 802.11ac, 5 GHz
    WiFi6,   // 802.11ax, 2.4 / 5 GHz
    WiFi6E,  // 802.11ax, + 6 GHz
    WiFi7    // 802.11be, 2.4 + 5 + 6 GHz with MLO
}

/// <summary>
/// the network of a router placed on the plan (v2.10): which scanned network it broadcasts,
/// on which bands and with which WiFi standard. saved with the router in the project file.
/// a placed router without a link still works as "the current router" (as before v2.10).
/// </summary>
public sealed class RouterLink
{
    public string Ssid { get; set; } = "";

    /// <summary>access points of this router (one per radio / band), from the scan.</summary>
    public List<string> Bssids { get; set; } = [];

    /// <summary>bands the router broadcasts on.</summary>
    public List<WifiBand> Bands { get; set; } = [];

    public WifiStandard Standard { get; set; } = WifiStandard.Unknown;

    /// <summary>WiFi 7 on more than one band: the client can use the best band (MLO).</summary>
    public bool SupportsMlo => Standard == WifiStandard.WiFi7 && Bands.Count > 1;

    /// <summary>
    /// band simulated for this router: the requested one if the router has it,
    /// otherwise 5 GHz, then 2.4 GHz, then whatever it has.
    /// </summary>
    public WifiBand PreferredBand(WifiBand? requested = null)
    {
        if (requested is WifiBand r && Bands.Contains(r)) return r;
        if (Bands.Contains(WifiBand.Band5)) return WifiBand.Band5;
        if (Bands.Contains(WifiBand.Band24)) return WifiBand.Band24;
        return Bands.Count > 0 ? Bands[0] : WifiBand.Band24;
    }

    /// <summary>e.g. "DIGI-JCn4 · 2.4G + 5G · WiFi 6".</summary>
    public string Summary =>
        $"{Ssid} · {(Bands.Count > 0 ? string.Join(" + ", Bands.OrderBy(b => b).Select(b => b.ShortLabel())) : "bandă necunoscută")} · {StandardLabel(Standard)}";

    public static string StandardLabel(WifiStandard s) => s switch
    {
        WifiStandard.WiFi4  => "WiFi 4 (802.11n)",
        WifiStandard.WiFi5  => "WiFi 5 (802.11ac)",
        WifiStandard.WiFi6  => "WiFi 6 (802.11ax)",
        WifiStandard.WiFi6E => "WiFi 6E (802.11ax, 6 GHz)",
        WifiStandard.WiFi7  => "WiFi 7 (802.11be, MLO)",
        _                   => "standard necunoscut"
    };

    /// <summary>
    /// groups scanned access points into routers: same SSID and BSSIDs of the same device
    /// (WifiNetwork.IsSameDevice), strongest router first. `Signal` = its strongest access point.
    /// </summary>
    public static List<(RouterLink Link, int Signal)> GroupDevices(IEnumerable<WifiNetwork> networks)
    {
        var groups = new List<(RouterLink Link, int Signal)>();
        foreach (var n in networks.Where(n => !string.IsNullOrWhiteSpace(n.SSID)).OrderByDescending(n => n.SignalStrength))
        {
            int i = groups.FindIndex(g => g.Link.Ssid == n.SSID && g.Link.Bssids.Any(b => WifiNetwork.IsSameDevice(b, n.BSSID)));
            if (i < 0)
            {
                groups.Add((new RouterLink { Ssid = n.SSID, Bssids = [n.BSSID], Bands = [n.Band] }, n.SignalStrength));
                continue;
            }

            var link = groups[i].Link;
            if (!link.Bssids.Contains(n.BSSID, StringComparer.OrdinalIgnoreCase)) link.Bssids.Add(n.BSSID);
            if (!link.Bands.Contains(n.Band)) link.Bands.Add(n.Band);
        }

        foreach (var (link, _) in groups)
        {
            link.Bands.Sort();
            link.Standard = SuggestStandard(link.Bands);
        }
        return groups;
    }

    /// <summary>
    /// standard suggested from the bands: 6 GHz means at least WiFi 6E, 5 GHz alone WiFi 5,
    /// otherwise WiFi 6 (the most common generation of current routers).
    /// </summary>
    public static WifiStandard SuggestStandard(IReadOnlyCollection<WifiBand> bands) =>
        bands.Contains(WifiBand.Band6) ? WifiStandard.WiFi6E
      : bands.Contains(WifiBand.Band5) && !bands.Contains(WifiBand.Band24) ? WifiStandard.WiFi5
      : WifiStandard.WiFi6;
}
