using System.Windows;
using System.Windows.Ink;
using WifiSignalOptimizer.Models;

namespace WifiSignalOptimizer.Services;

/// <summary>
/// result of the local measurement correction (step 2a of the optimization, v2.9).
/// a residual is measured - simulated at one survey point, for the current router.
/// </summary>
public sealed record MeasurementCorrection(
    int    PointsUsed,           // survey points that produced a residual
    double MeanAbsResidualDb,    // average |measured - simulated| before the correction
    Point  WeakerPos,            // point where the real signal is furthest below the model
    double WeakerResidualDb,     // its residual (negative = weaker than the model)
    Point  StrongerPos,          // point where the real signal is furthest above the model
    double StrongerResidualDb,   // its residual (positive = stronger than the model)
    string? Note);               // warning shown in the explanations, null when nothing stands out

/// <summary>
/// local measurement correction (v2.9).
///
/// the calibrated model (TX + n) fits the home as a whole, but not every room: a closed door,
/// a wardrobe or a wall missing from the sketch makes one area weaker than predicted, a doorway
/// makes another one stronger. before v2.9 these errors were thrown away after the calibration,
/// so the search only saw the geometry and always drifted towards the middle of the surveyed area.
///
/// now the residual of each measured point is spread around it (gaussian, σ = 1.5 m) and a part of it
/// (CORRECTION_WEIGHT) is added to the simulated signal there, for every candidate router position.
/// only a part, because some of the error belongs to the path from the current router
/// (e.g. a wall between router and point) and does not move with the router.
///
/// this is not the "consistency with measurements" term removed in v2.2: that term rewarded the
/// position that best explains the measurements (= the current router). the correction does not
/// favour any router position, it corrects the predicted signal at a place in the home.
/// </summary>
public partial class RouterOptimizationService
{
    private const double CORRECTION_WEIGHT     = 0.5;   // share of the residual carried over to other positions
    private const double CORRECTION_SIGMA_M    = 1.5;   // influence radius of one measurement (gaussian σ)
    private const double CORRECTION_MAX_DB     = 15.0;  // residuals are clamped (one bad reading must not dominate)
    private const double CORRECTION_MIN_DIST_M = 1.0;   // points this close to the router are skipped (near field)
    private const int    CORRECTION_MIN_POINTS = 5;     // fewer residuals: no correction
    private const int    CORRECTION_GRID_STEP  = 5;     // px, resolution of the precomputed correction map
    private const double CORRECTION_NOTE_DB    = 8.0;   // residual worth telling the user about

    // with the correction active the measurements already describe the home, so the "prefer the center"
    // prior weighs less (the remaining weight goes proportionally to the signal criteria)
    private const double WEIGHT_POSITION_CORRECTED = 0.05;

    private float[,]? _correctionGrid;
    private string?   _correctionNote; // only read while _correctionGrid is set

    /// <summary>true when a local measurement correction is applied to the simulated signal.</summary>
    public bool HasMeasurementCorrection => _correctionGrid != null;

    /// <summary>
    /// computes the residuals of the calibrated model at the measured points (router at `routerPos`)
    /// and turns them into a correction map used by every simulated signal afterwards.
    /// call after CalibrateModel. returns null (no correction) in WiFi 7 MLO mode, where the simulated
    /// combination of bands is not the measured band, or with fewer than CORRECTION_MIN_POINTS residuals.
    /// </summary>
    public MeasurementCorrection? ApplyMeasurementCorrection(
        Point routerPos,
        IReadOnlyList<(Point Pos, int Signal)> measurements,
        IReadOnlyList<MapElement> elements,
        StrokeCollection drawnWalls,
        double mapWidth, double mapHeight,
        double pixelsPerMeter)
    {
        _correctionGrid = null;
        if (_isMlo) return null;

        double ppm = PropagationModel.NormalizeScale(pixelsPerMeter);
        var wallSegments = PropagationModel.ExtractWallSegments(drawnWalls);
        var obstacles = elements.Where(e => e.Type != ElementType.Router).ToList();

        // 1. residual of the calibrated model at each measured point
        var residuals = new List<(Point Pos, double R)>();
        double absSum = 0;
        foreach (var (pos, measured) in measurements)
        {
            if (Distance(routerPos, pos) / ppm < CORRECTION_MIN_DIST_M) continue;
            double model = ModelSignalAt(routerPos, pos, obstacles, wallSegments, ppm);
            if (model <= -100) continue; // out of range: no model value to correct

            double r = measured - model;
            absSum += Math.Abs(r);
            residuals.Add((pos, Math.Clamp(r, -CORRECTION_MAX_DB, CORRECTION_MAX_DB)));
        }

        if (residuals.Count < CORRECTION_MIN_POINTS) return null;

        // 2. correction map: gaussian-weighted mean of the nearby residuals. dividing by max(Σw, 1)
        //    fades the correction out away from the measurements (no data there = trust the model)
        double sigmaPx  = CORRECTION_SIGMA_M * ppm;
        double twoSigma2 = 2 * sigmaPx * sigmaPx;
        double cutoff2  = 9 * sigmaPx * sigmaPx; // beyond 3σ the weight is negligible
        int cols = (int)Math.Ceiling(Math.Max(mapWidth, 1) / CORRECTION_GRID_STEP) + 1;
        int rows = (int)Math.Ceiling(Math.Max(mapHeight, 1) / CORRECTION_GRID_STEP) + 1;
        var grid = new float[cols, rows];

        for (int i = 0; i < cols; i++)
        for (int j = 0; j < rows; j++)
        {
            double x = i * CORRECTION_GRID_STEP, y = j * CORRECTION_GRID_STEP;
            double sumW = 0, sumWr = 0;
            foreach (var (p, r) in residuals)
            {
                double d2 = (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y);
                if (d2 > cutoff2) continue;
                double w = Math.Exp(-d2 / twoSigma2);
                sumW  += w;
                sumWr += w * r;
            }
            grid[i, j] = sumW > 0 ? (float)(CORRECTION_WEIGHT * sumWr / Math.Max(sumW, 1.0)) : 0f;
        }
        _correctionGrid = grid;

        // 3. summary for the user: the areas where reality and model disagree the most
        var weaker   = residuals.MinBy(r => r.R);
        var stronger = residuals.MaxBy(r => r.R);
        string? note = weaker.R <= -CORRECTION_NOTE_DB
            ? $"Măsurătorile arată că zona {DescribeArea(weaker.Pos, measurements)} are semnal cu {-weaker.R:F0} dB " +
              "mai slab decât prezice modelul — poate lipsește din schiță un perete, o ușă sau o mobilă mare. " +
              "Optimizarea ține cont de asta."
            : null;
        _correctionNote = note;

        return new MeasurementCorrection(residuals.Count, absSum / residuals.Count,
                                         weaker.Pos, weaker.R, stronger.Pos, stronger.R, note);
    }

    /// <summary>
    /// correction (dB) added to the simulated signal at `p`; 0 without a correction map.
    /// </summary>
    private double CorrectionAt(Point p)
    {
        var g = _correctionGrid;
        if (g == null) return 0;
        int i = Math.Clamp((int)Math.Round(p.X / CORRECTION_GRID_STEP), 0, g.GetLength(0) - 1);
        int j = Math.Clamp((int)Math.Round(p.Y / CORRECTION_GRID_STEP), 0, g.GetLength(1) - 1);
        return g[i, j];
    }

    /// <summary>
    /// where a point lies inside the surveyed area, in words ("din stânga-sus", "din centru", ...),
    /// so the user can find it on the map.
    /// </summary>
    private static string DescribeArea(Point p, IReadOnlyList<(Point Pos, int Signal)> measurements)
    {
        double minX = measurements.Min(m => m.Pos.X), maxX = measurements.Max(m => m.Pos.X);
        double minY = measurements.Min(m => m.Pos.Y), maxY = measurements.Max(m => m.Pos.Y);

        // 0 / 1 / 2 = first, middle, last third of each axis (a flat axis counts as middle)
        static int Third(double v, double min, double max) =>
            max - min < 1 ? 1 : Math.Clamp((int)((v - min) / (max - min) * 3), 0, 2);

        int h = Third(p.X, minX, maxX), v = Third(p.Y, minY, maxY);
        return (v, h) switch
        {
            (0, 0) => "din stânga-sus",  (0, 1) => "de sus",    (0, 2) => "din dreapta-sus",
            (1, 0) => "din stânga",      (1, 1) => "din centru", (1, 2) => "din dreapta",
            (2, 0) => "din stânga-jos",  (2, 1) => "de jos",    _      => "din dreapta-jos"
        };
    }
}
