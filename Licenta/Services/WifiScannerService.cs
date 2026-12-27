using ManagedNativeWifi;
using WifiSignalOptimizer.Models;
using System.Net.NetworkInformation;

namespace WifiSignalOptimizer.Services;

/// <summary>
/// wifi scanner implementation using ManagedNativeWifi for real network scanning.
/// requires Windows with a WiFi adapter.
/// </summary>
public sealed class WifiScannerService : IWifiScannerService
{
    private List<WifiNetwork> _lastScanResults = [];
    private readonly bool _useRealScanning;

    public WifiScannerService(bool useRealScanning = true)
    {
        _useRealScanning = useRealScanning;

        // check if a WiFi adapter is available
        if (useRealScanning)
        {
            try
            {
                var interfaces = NativeWifi.EnumerateInterfaces().ToList();
                if (interfaces.Count == 0)
                {
                    System.Diagnostics.Debug.WriteLine("No WiFi adapter found. Falling back to simulation.");
                    _useRealScanning = false;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"WiFi adapter check failed: {ex.Message}. Using simulation.");
                _useRealScanning = false;
            }
        }
    }

    public bool IsSimulated => !_useRealScanning;

    public async Task<IReadOnlyList<WifiNetwork>> ScanNetworksAsync()
    {
        if (_useRealScanning)
        {
            return await ScanRealNetworksAsync();
        }
        else
        {
            return await ScanSimulatedNetworksAsync();
        }
    }

    /// <summary>
    /// scans real WiFi networks using ManagedNativeWifi.
    /// triggers an active scan first, then reads the BSS cache.
    /// </summary>
    private async Task<IReadOnlyList<WifiNetwork>> ScanRealNetworksAsync()
    {
        try
        {
            // step 1+2: trigger an active scan and wait for completion
            // ScanNetworksAsync sends wlan_scan on all interfaces and
            // blocks until all of them report a result (up to the timeout).
            try
            {
                await NativeWifi.ScanNetworksAsync(TimeSpan.FromSeconds(4));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ScanNetworksAsync failed: {ex.Message}");
                // continue anyway, there may be cached data
            }

            // step 3: read the updated BSS list
            var networks = new List<WifiNetwork>();

            await Task.Run(() =>
            {
                var bssNetworks = NativeWifi.EnumerateBssNetworks()
                    .Where(n => !string.IsNullOrWhiteSpace(n.Ssid.ToString()))
                    .ToList();

                foreach (var network in bssNetworks)
                {
                    try
                    {
                        networks.Add(new WifiNetwork
                        {
                            SSID            = network.Ssid.ToString(),
                            BSSID           = network.Bssid?.ToString() ?? "00:00:00:00:00:00",
                            SignalStrength   = network.SignalStrength,
                            Channel         = GetChannelFromFrequency(network.Frequency),
                            FrequencyMhz    = network.Frequency / 1000   // kHz -> MHz, needed for 6 GHz detection
                        });
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Error parsing BSS network: {ex.Message}");
                    }
                }
            });

            // keep every access point (one entry per BSSID).
            // a building with several routers/extenders broadcasting the same SSID shows
            // each AP separately; the heatmap later picks the strongest AP per point.
            // only exact duplicates of the same BSSID (reported twice by the driver) are merged.
            var deduped = networks
                .GroupBy(n => n.BSSID)
                .Select(g => g.OrderByDescending(n => n.SignalStrength).First())
                .OrderByDescending(n => n.SignalStrength)
                .ToList();

            // an empty list is a real result (adapter off, no networks nearby).
            // before v2.6 the scanner then returned random simulated networks while IsSimulated
            // stayed false, so fake readings were recorded as real measurements
            if (deduped.Count == 0)
                System.Diagnostics.Debug.WriteLine(
                    "BSS list empty after active scan — adapter may be disabled or no networks nearby.");

            _lastScanResults = deduped;
            return _lastScanResults.AsReadOnly();
        }
        catch (Exception ex)
        {
            // same reason: report the error (the view model shows "Eroare la scanare: ...")
            // instead of silently switching to simulated data
            System.Diagnostics.Debug.WriteLine($"Real scan failed: {ex.Message}.");
            throw;
        }
    }

    /// <summary>
    /// simulated WiFi scanner for development and testing (fallback).
    /// </summary>
    private async Task<IReadOnlyList<WifiNetwork>> ScanSimulatedNetworksAsync()
    {
        var random = new Random();

        // simulate scan delay
        await Task.Delay(random.Next(200, 800));

        var simulatedSSIDs = new[]
        {
            "CorporateNetwork",
            "GuestWiFi",
            "SmartHome_5G",
            "NeighborNetwork",
            "IoT_Devices",
            "HomeOffice",
            "Building_Main",
            "Conference_Room_A",
            "Lab_Network",
            "Mobile_Hotspot"
        };

        var networkCount = random.Next(5, 11);
        var networks = new List<WifiNetwork>();

        for (int i = 0; i < networkCount; i++)
        {
            // generate a realistic channel
            var is5GHz = random.Next(0, 2) == 0;
            int channel;

            if (is5GHz)
            {
                var channels5G = new[] { 36, 40, 44, 48, 149, 153, 157, 161, 165 };
                channel = channels5G[random.Next(channels5G.Length)];
            }
            else
            {
                var channels24G = new[] { 1, 6, 11 };
                channel = channels24G[random.Next(channels24G.Length)];
            }

            // generate a realistic BSSID
            var bssid = string.Join(":",
                Enumerable.Range(0, 6)
                    .Select(_ => random.Next(0, 256).ToString("X2")));

            var network = new WifiNetwork
            {
                SSID = simulatedSSIDs[random.Next(simulatedSSIDs.Length)] +
                       (i > 7 ? $"_{i}" : ""),
                BSSID = bssid,
                SignalStrength = random.Next(-90, -30),
                Channel = channel,
                FrequencyMhz = is5GHz ? 5000 + channel * 5 : 2407 + channel * 5
            };

            networks.Add(network);
        }

        _lastScanResults = [.. networks.OrderByDescending(n => n.SignalStrength)];

        return _lastScanResults.AsReadOnly();
    }

    public IReadOnlyList<WifiNetwork> GetLastScanResults() =>
        _lastScanResults.AsReadOnly();

    /// <summary>
    /// converts a frequency (kHz) to a channel number
    /// </summary>
    private static int GetChannelFromFrequency(int frequencyKhz)
    {
        // convert kHz to MHz
        int frequencyMhz = frequencyKhz / 1000;

        // 2.4 GHz band (channels 1-14)
        if (frequencyMhz >= 2412 && frequencyMhz <= 2484)
        {
            if (frequencyMhz == 2484)
                return 14;
            return (frequencyMhz - 2412) / 5 + 1;
        }

        // 5 GHz band (channels 32-177; 169-177 are the newer UNII-4 channels, up to 5885 MHz)
        if (frequencyMhz >= 5160 && frequencyMhz <= 5885)
        {
            return (frequencyMhz - 5000) / 5;
        }

        // 6 GHz band (channels 1-233)
        if (frequencyMhz >= 5955 && frequencyMhz <= 7115)
        {
            return (frequencyMhz - 5955) / 5 + 1;
        }

        // unknown frequency
        return 0;
    }
}