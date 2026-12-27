using WifiSignalOptimizer.Models;

namespace WifiSignalOptimizer.Services;

/// <summary>
/// how much the measurements of one network on one band can be trusted to locate the router (v2.10).
///
/// Windows keeps the access points that are not the connected one in a cache and does not always
/// refresh them at every scan. a laptop connected on 5 GHz can then report the 2.4 GHz access point of
/// the same router at the same value for minutes, while the user walks through the whole home
/// (BUG-2026-041). such readings are not wrong numbers, they are old ones: the router cannot be
/// located from them, since a nearly constant signal is best "explained" by a router very far away.
/// </summary>
public sealed record MeasurementQuality(
    int    Points,
    double SpreadDb,       // standard deviation of the readings
    int    LongestRepeat,  // longest run of identical consecutive readings (recording order)
    int    RepeatValue)    // the value of that run
{
    public const int    MinPoints      = 5;    // fewer points: not enough to judge, treated as reliable
    public const double FlatSpreadDb   = 2.5;  // below this the signal barely changes across the home
    public const int    FrozenRunCount = 5;    // this many identical readings in a row = cached value

    public bool IsFlat   => Points >= MinPoints && SpreadDb < FlatSpreadDb;
    public bool IsFrozen => Points >= MinPoints && LongestRepeat >= FrozenRunCount;
    public bool IsReliable => !IsFlat && !IsFrozen;

    /// <summary>
    /// short explanation for the user, e.g. "7 puncte la rând cu -56 dBm"; null when reliable.
    /// </summary>
    public string? Problem =>
        IsFrozen ? $"{LongestRepeat} puncte la rând cu exact {RepeatValue} dBm — valori din cache-ul Windows, nu măsurători noi"
      : IsFlat   ? $"semnalul variază doar ±{SpreadDb:F1} dB în toată casa — prea puțin ca să se poată afla unde e routerul"
      : null;

    /// <summary>
    /// judges the readings in recording order (the order of the survey points).
    /// </summary>
    public static MeasurementQuality Assess(IReadOnlyList<int> signalsInOrder)
    {
        int n = signalsInOrder.Count;
        if (n == 0) return new MeasurementQuality(0, 0, 0, 0);

        double mean   = signalsInOrder.Average();
        double spread = Math.Sqrt(signalsInOrder.Sum(s => (s - mean) * (s - mean)) / n);

        int bestRun = 1, bestValue = signalsInOrder[0], run = 1;
        for (int i = 1; i < n; i++)
        {
            run = signalsInOrder[i] == signalsInOrder[i - 1] ? run + 1 : 1;
            if (run > bestRun) { bestRun = run; bestValue = signalsInOrder[i]; }
        }

        return new MeasurementQuality(n, spread, bestRun, bestValue);
    }

    /// <summary>
    /// the access point (BSSID) of `ssid` on `band` that was the strongest at most survey points.
    /// </summary>
    public static string? DominantBssid(IReadOnlyList<SurveyPoint> surveyPoints, string? ssid, WifiBand band) =>
        surveyPoints
            .Select(p => p.DetectedNetworks
                .Where(n => n.SSID == ssid && n.Band == band)
                .OrderByDescending(n => n.SignalStrength)
                .FirstOrDefault()?.BSSID)
            .Where(b => !string.IsNullOrEmpty(b))
            .GroupBy(b => b!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();
}
