using System.Windows;
using System.Windows.Ink;
using WifiSignalOptimizer.Models;

namespace WifiSignalOptimizer.Services;

/// <summary>
/// physical parameters of a WiFi band, used by every signal calculation in the app.
/// values calibrated against typical residential 802.11 measurements (IEEE 802.11-2020 table B.3):
///   PathLossExponent  -> LDPL exponent n (indoor, light interior walls)
///   WallPenaltyDb     -> attenuation of one drawn interior wall (drywall/brick)
///   AirLossDbPerMeter -> simplified free space loss used by the IDW heatmap
///   MaxRangeM         -> realistic indoor range, beyond it the signal is treated as absent
/// </summary>
public sealed record BandProfile(
    WifiBand Band,
    string   Label,
    double   FrequencyGHz,
    double   DefaultTxDbm,
    double   PathLossExponent,
    double   WallPenaltyDb,
    double   AirLossDbPerMeter,
    double   MaxRangeM);

/// <summary>
/// one segment of a drawn wall. LossFactor scales the band wall penalty by the material the wall
/// was drawn with (v2.6): 1.0 = standard interior wall, 2.4 = concrete (12 dB at 2.4 GHz), etc.
/// </summary>
public readonly record struct WallSegment(double X1, double Y1, double X2, double Y2, double LossFactor = 1.0);

/// <summary>
/// single source of truth for signal propagation: geometry (raycasting), attenuation,
/// Log-Distance Path Loss and the physics-informed IDW interpolation.
/// before v2.2 every service had its own copy of these formulas with different constants
/// (10 dB vs 5/8/12 dB per wall, full vs partial obstacle loss), so the Before/After
/// comparison was computed with two different physical models.
/// </summary>
public static class PropagationModel
{
    public const double ReferenceDistanceM = 1.0;
    public const double ShadowingStdDev    = 8.0;   // log-normal shadowing σ (dB), σ/2 used as safety margin
    public const double ObstacleRadiusPx   = 20.0;  // stamp obstacles are modelled as circles
    public const double IdwPower           = 3.0;
    public const double DefaultPixelsPerMeter = 50.0;

    public static readonly BandProfile Band24 = new(WifiBand.Band24, "2.4 GHz", 2.4, 20.0, 2.8, 5.0,  2.5, 28.0);
    public static readonly BandProfile Band5  = new(WifiBand.Band5,  "5 GHz",   5.0, 23.0, 3.3, 8.0,  4.0, 18.0);
    public static readonly BandProfile Band6  = new(WifiBand.Band6,  "6 GHz",   6.0, 23.0, 3.7, 12.0, 5.5, 10.0);

    public static BandProfile ProfileFor(WifiBand band) => band switch
    {
        WifiBand.Band5 => Band5,
        WifiBand.Band6 => Band6,
        _              => Band24
    };

    /// <summary>
    /// uncalibrated maps use a default scale, so distances in meters stay plausible.
    /// </summary>
    public static double NormalizeScale(double pixelsPerMeter) =>
        pixelsPerMeter > 1.0 ? pixelsPerMeter : DefaultPixelsPerMeter;

    // geometry (raycasting)

    /// <summary>
    /// pen colors of the materials offered in the sketch toolbox, with their loss relative to a
    /// standard wall (the band WallPenaltyDb, 5 dB at 2.4 GHz). the ratios follow the stamp
    /// penalties of MapElement: concrete 12 dB, brick 6 dB, wood door 3 dB, fridge 15 dB ...
    /// before v2.6 every drawn stroke counted as a standard wall, whatever material was selected.
    /// </summary>
    public static readonly IReadOnlyDictionary<System.Windows.Media.Color, double> WallMaterialFactors =
        new Dictionary<System.Windows.Media.Color, double>
        {
            [System.Windows.Media.Color.FromRgb(47, 79, 79)]   = 2.4,  // concrete
            [System.Windows.Media.Color.FromRgb(139, 69, 19)]  = 1.2,  // brick
            [System.Windows.Media.Color.FromRgb(205, 133, 63)] = 0.6,  // wood door
            [System.Windows.Media.Color.FromRgb(0, 100, 200)]  = 3.0,  // fridge
            [System.Windows.Media.Color.FromRgb(200, 50, 50)]  = 1.6,  // microwave
            [System.Windows.Media.Color.FromRgb(150, 0, 200)]  = 1.0   // TV
        };

    /// <summary>
    /// loss factor of a stroke from its pen color (alpha ignored); unknown colors are standard walls.
    /// also works for projects saved before v2.6, since the ISF sketch keeps the stroke colors.
    /// </summary>
    public static double WallLossFactor(System.Windows.Media.Color color) =>
        WallMaterialFactors.TryGetValue(System.Windows.Media.Color.FromRgb(color.R, color.G, color.B), out double f) ? f : 1.0;

    /// <summary>
    /// extracts wall segments from the InkCanvas strokes (each stroke = polyline of segments).
    /// </summary>
    public static List<WallSegment> ExtractWallSegments(StrokeCollection? strokes)
    {
        var list = new List<WallSegment>();
        if (strokes == null) return list;

        foreach (var stroke in strokes)
        {
            double factor = WallLossFactor(stroke.DrawingAttributes.Color);
            var pts = stroke.StylusPoints;
            for (int i = 0; i < pts.Count - 1; i++)
                list.Add(new WallSegment(pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y, factor));
        }
        return list;
    }

    /// <summary>
    /// line-line intersection (parametric form). the ray (t) must cross strictly inside,
    /// the wall segment (u) is half-open [0, 1): a ray passing exactly through the vertex shared by
    /// two consecutive segments of a polyline counts that wall once. before v2.6 both ends were
    /// excluded, so such a ray crossed the wall without any loss (frequent with freehand walls,
    /// whose vertices sit on whole pixels, and horizontal/vertical rays).
    /// </summary>
    public static bool LinesIntersect(
        double x1, double y1, double x2, double y2,
        double x3, double y3, double x4, double y4)
    {
        double d = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4);
        if (Math.Abs(d) < 1e-10) return false;

        double t =  ((x1 - x3) * (y3 - y4) - (y1 - y3) * (x3 - x4)) / d;
        double u = -((x1 - x2) * (y1 - y3) - (y1 - y2) * (x1 - x3)) / d;

        return t > 0 && t < 1 && u >= 0 && u < 1;
    }

    /// <summary>
    /// shortest distance from a point to a segment (a zero-length segment is treated as a point).
    /// </summary>
    public static double DistanceToSegment(
        double px, double py,
        double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double lenSq = dx * dx + dy * dy;

        if (lenSq == 0)
            return Math.Sqrt((px - x1) * (px - x1) + (py - y1) * (py - y1));

        double t = Math.Clamp(((px - x1) * dx + (py - y1) * dy) / lenSq, 0.0, 1.0);
        double cx = x1 + t * dx, cy = y1 + t * dy;
        return Math.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
    }

    /// <summary>
    /// total attenuation along the ray (x1,y1) -> (x2,y2):
    ///   1. drawn walls: wallPenaltyDb × material factor per crossed segment (band dependent)
    ///   2. stamp obstacles: penalty scaled by how centrally the ray crosses the circle,
    ///      at least 50% (a ray grazing the edge of a fridge loses less than one through its middle)
    /// also returns the number of crossed walls (drawn walls + wall stamps) for the statistics.
    /// </summary>
    public static (double LossDb, int WallsCrossed) PathAttenuation(
        double x1, double y1, double x2, double y2,
        IReadOnlyList<MapElement>? obstacles,
        List<WallSegment>? wallSegments,
        double wallPenaltyDb)
    {
        double loss  = 0;
        int    walls = 0;

        if (wallSegments != null)
        {
            foreach (var w in wallSegments)
            {
                if (LinesIntersect(x1, y1, x2, y2, w.X1, w.Y1, w.X2, w.Y2))
                {
                    loss += wallPenaltyDb * w.LossFactor;
                    walls++;
                }
            }
        }

        if (obstacles != null)
        {
            const double r = ObstacleRadiusPx;
            foreach (var obs in obstacles)
            {
                int penalty = obs.SignalPenalty;
                if (penalty <= 0) continue; // the router itself does not attenuate

                double cx = obs.X + r, cy = obs.Y + r;
                double dist = DistanceToSegment(cx, cy, x1, y1, x2, y2);
                if (dist > r) continue;

                double attenuationFactor = Math.Max(0.5, 1.0 - dist / r);
                loss += penalty * attenuationFactor;

                if (obs.Type is ElementType.ConcreteWall or ElementType.BrickWall)
                    walls++;
            }
        }

        return (loss, walls);
    }

    // Log-Distance Path Loss

    /// <summary>
    /// LDPL: PL(d) = PL(d0) + 10·n·log10(d/d0), with PL(d0) = free space loss at d0 = 1 m.
    /// </summary>
    public static double PathLossDb(double distM, double frequencyGHz, double pathLossExp)
    {
        distM = Math.Max(distM, ReferenceDistanceM);
        double wavelength = 3e8 / (frequencyGHz * 1e9);
        double pl_d0 = 20 * Math.Log10(4 * Math.PI * ReferenceDistanceM / wavelength);
        return pl_d0 + 10 * pathLossExp * Math.Log10(distM / ReferenceDistanceM);
    }

    // physics-informed IDW (measured heatmap)

    /// <summary>
    /// estimates the signal at (x, y) from the measured points, exactly as the heatmap draws it:
    ///   effective signal = measured - wall/obstacle loss - air loss (per band)
    ///   weight           = 1 / (dist^β · exp(wallLoss / 30))  -> walls also reduce influence
    /// used by the heatmap, the dead zone overlay and the "Before" statistics,
    /// so the numbers in the comparison match what the user sees on the map.
    /// </summary>
    public static double EstimateIdw(
        double x, double y,
        IReadOnlyList<HeatmapPoint> points,
        IReadOnlyList<MapElement>? obstacles,
        List<WallSegment>? wallSegments,
        double pixelsPerMeter,
        BandProfile profile)
    {
        double numerator = 0.0, denominator = 0.0;

        foreach (var p in points)
        {
            double dx = x - p.X, dy = y - p.Y;
            double distPx = Math.Sqrt(dx * dx + dy * dy);
            if (distPx < 1.0) distPx = 1.0;

            var (wallLoss, _) = PathAttenuation(x, y, p.X, p.Y, obstacles, wallSegments, profile.WallPenaltyDb);
            double airLoss = distPx / pixelsPerMeter * profile.AirLossDbPerMeter;
            double effectiveSignal = p.SignalStrength - wallLoss - airLoss;

            // skip exp() when no attenuation — the common case, saves millions of calls.
            double wallFactor = wallLoss > 0.0 ? Math.Exp(wallLoss / 30.0) : 1.0;
            double weight = 1.0 / (distPx * distPx * distPx * wallFactor); // dist^IdwPower (β = 3)

            numerator   += weight * effectiveSignal;
            denominator += weight;
        }

        return denominator > 0 ? numerator / denominator : -100;
    }

    // coverage area shared by the Before/After statistics

    /// <summary>
    /// sample grid of the area of interest (see AreaOfInterest), clamped to the map.
    /// before v2.2 "Before" counted only pixels above -95 dBm while "After" counted the whole
    /// router range circle (even outside the house), so the two percentages described different areas.
    /// v2.10: `wallSegments` (the drawn walls) limit the area to the home and allow it without survey points.
    /// </summary>
    public static List<Point> CoverageSamples(
        IReadOnlyList<SurveyPoint> surveyPoints,
        int width, int height,
        double pixelsPerMeter,
        int step = 8,
        IReadOnlyList<OptimizationZone>? zones = null,
        IReadOnlyList<WallSegment>? wallSegments = null)
    {
        var samples = new List<Point>();
        if (width <= 0 || height <= 0 || !HasArea(surveyPoints, wallSegments, pixelsPerMeter))
            return samples;

        var (minX, minY, maxX, maxY) = AreaOfInterest(surveyPoints, zones, width, height, pixelsPerMeter, wallSegments);

        // ignored zones (balcony, garage) do not count in the coverage statistics (v2.3)
        var ignored = zones?.Where(z => z.Kind == ZoneKind.Ignored).ToList();

        for (double y = minY; y <= maxY; y += step)
            for (double x = minX; x <= maxX; x += step)
            {
                var p = new Point(x, y);
                if (ignored != null && ignored.Any(z => z.Contains(p))) continue;
                samples.Add(p);
            }

        return samples;
    }

    /// <summary>
    /// bounding box of the area that matters, extended to include priority zones drawn outside it,
    /// clamped to the map:
    ///   walls drawn (v2.10) -> the outline of the home (box of the walls), extended to the survey points
    ///                          measured outside it (e.g. a balcony that was not drawn)
    ///   no walls            -> the box of the survey points + 1 m margin
    /// before v2.10 the 1 m margin was used even with walls: survey points taken close to the
    /// exterior walls pushed the area up to 1 m outside the home, and that strip counted in the
    /// statistics and in the score (BUG-2026-042).
    /// </summary>
    public static (double MinX, double MinY, double MaxX, double MaxY) AreaOfInterest(
        IReadOnlyList<SurveyPoint> surveyPoints,
        IReadOnlyList<OptimizationZone>? zones,
        int width, int height,
        double pixelsPerMeter,
        IReadOnlyList<WallSegment>? wallSegments = null)
    {
        double minX, maxX, minY, maxY;
        var house = HouseBounds(wallSegments, pixelsPerMeter);

        if (house is { } h)
        {
            (minX, minY, maxX, maxY) = h;
            if (surveyPoints.Count > 0)
            {
                minX = Math.Min(minX, surveyPoints.Min(p => p.X));
                maxX = Math.Max(maxX, surveyPoints.Max(p => p.X));
                minY = Math.Min(minY, surveyPoints.Min(p => p.Y));
                maxY = Math.Max(maxY, surveyPoints.Max(p => p.Y));
            }
        }
        else if (surveyPoints.Count > 0)
        {
            double margin = pixelsPerMeter; // 1 m
            minX = surveyPoints.Min(p => p.X) - margin;
            maxX = surveyPoints.Max(p => p.X) + margin;
            minY = surveyPoints.Min(p => p.Y) - margin;
            maxY = surveyPoints.Max(p => p.Y) + margin;
        }
        else
        {
            // nothing to describe the home: the whole map
            (minX, minY, maxX, maxY) = (0, 0, width - 1, height - 1);
        }

        if (zones != null)
            foreach (var z in zones.Where(z => z.Kind == ZoneKind.Priority))
            {
                minX = Math.Min(minX, z.X);
                minY = Math.Min(minY, z.Y);
                maxX = Math.Max(maxX, z.X + z.Width);
                maxY = Math.Max(maxY, z.Y + z.Height);
            }

        return (Math.Max(0, minX), Math.Max(0, minY), Math.Min(width - 1, maxX), Math.Min(height - 1, maxY));
    }

    /// <summary>
    /// outline of the home: the bounding box of the drawn walls (v2.10).
    /// null without walls, or when they span less than 2 m on either axis
    /// (a single interior wall does not describe the home).
    /// </summary>
    public static (double MinX, double MinY, double MaxX, double MaxY)? HouseBounds(
        IReadOnlyList<WallSegment>? wallSegments,
        double pixelsPerMeter)
    {
        if (wallSegments == null || wallSegments.Count == 0) return null;

        double minX = wallSegments.Min(w => Math.Min(w.X1, w.X2));
        double maxX = wallSegments.Max(w => Math.Max(w.X1, w.X2));
        double minY = wallSegments.Min(w => Math.Min(w.Y1, w.Y2));
        double maxY = wallSegments.Max(w => Math.Max(w.Y1, w.Y2));

        double minSpan = 2 * NormalizeScale(pixelsPerMeter);
        if (maxX - minX < minSpan || maxY - minY < minSpan) return null;

        return (minX, minY, maxX, maxY);
    }

    /// <summary>
    /// true when there is something to define the area of interest: survey points or the walls of the home.
    /// </summary>
    public static bool HasArea(
        IReadOnlyList<SurveyPoint>? surveyPoints,
        IReadOnlyList<WallSegment>? wallSegments,
        double pixelsPerMeter) =>
        (surveyPoints != null && surveyPoints.Count > 0) || HouseBounds(wallSegments, pixelsPerMeter) != null;

    /// <summary>
    /// regular sample grid inside a zone (at least the center point, for very small zones).
    /// </summary>
    public static List<Point> ZoneSamples(OptimizationZone zone, double step)
    {
        var samples = new List<Point>();
        for (double y = zone.Y + step / 2; y < zone.Y + zone.Height; y += step)
            for (double x = zone.X + step / 2; x < zone.X + zone.Width; x += step)
                samples.Add(new Point(x, y));

        if (samples.Count == 0) samples.Add(zone.Center);
        return samples;
    }

    /// <summary>
    /// builds the coverage statistics from a list of (signal, walls crossed) samples.
    /// thresholds: excellent > -55, good > -70, fair > -80, poor > -90, dead <= -90 dBm.
    /// </summary>
    public static CoverageStats BuildStats(IReadOnlyList<(double Signal, int Walls)> samples, bool hasWallCount)
    {
        if (samples.Count == 0) return new CoverageStats(0, 0, 0, 0, 0, -100, 0, 0, 0);

        int excellent = 0, good = 0, fair = 0, poor = 0, dead = 0;
        double sum = 0, sumSq = 0, wallSum = 0;

        foreach (var (signal, walls) in samples)
        {
            sum     += signal;
            sumSq   += signal * signal;
            wallSum += walls;

            if      (signal > -55) excellent++;
            else if (signal > -70) good++;
            else if (signal > -80) fair++;
            else if (signal > -90) poor++;
            else                   dead++;
        }

        int total = samples.Count;
        double avg    = sum / total;
        double stdDev = Math.Sqrt(Math.Max(0, sumSq / total - avg * avg));
        // uniformity: 100% means 0 std dev (perfect), drops as variance increases
        double uniformity = Math.Max(0, 100.0 - stdDev * 3.0);

        return new CoverageStats(
            ExcellentPercent: excellent * 100.0 / total,
            GoodPercent:      good      * 100.0 / total,
            FairPercent:      fair      * 100.0 / total,
            PoorPercent:      poor      * 100.0 / total,
            DeadZonePercent:  dead      * 100.0 / total,
            AverageSignal:    avg,
            UniformityScore:  uniformity,
            AvgWallCount:     hasWallCount ? wallSum / total : 0,
            TotalSamples:     total);
    }
}
