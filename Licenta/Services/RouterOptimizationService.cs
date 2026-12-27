using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WifiSignalOptimizer.Models;

namespace WifiSignalOptimizer.Services;

/// <summary>
/// result of the environment calibration (step 2 of the optimization).
/// </summary>
public sealed record CalibrationResult(
    double TxPowerDbm,        // calibrated transmit power of the router
    double PathLossExponent,  // calibrated LDPL exponent n (how "absorbent" the home is)
    double MeanAbsErrorDb,    // average |measured - simulated| after calibration
    int    PointsUsed,        // measurements used in the fit
    bool   ExponentFitted);   // false = too few / too clustered points, only TX was fitted

/// <summary>
/// router position optimization service.
/// uses Log-Distance Path Loss + raycasting through drawn walls and obstacles.
///
/// pipeline (v2.2, constraints and band choice in v2.4):
///   1. locate the current router  -> the Router placed by the user, or estimated from measurements
///   2. calibrate the environment  -> TX power + path loss exponent n (least squares on measurements)
///   3. optimize the position      -> hierarchical grid search on the calibrated model
///                                    (or only the possible spots marked by the user, inside the relocation limit)
///
/// before v2.2 the measurements were used inside the score itself (30% "consistency with
/// measurements"). that term rewards the position that best explains the measured signals,
/// i.e. the place where the router already is, so the "optimal" position was pulled back
/// towards the current router. now the measurements only teach the model (steps 1-2).
///
/// v2.9 adds step 2a, the local measurement correction (RouterOptimizationService.Correction.cs):
/// where the calibrated model is off at a measured point, part of that error is kept around the point
/// for every simulated position, so the search no longer sees only the geometry of the home.
/// </summary>
public partial class RouterOptimizationService
{
    // WiFi physical parameters, adapted per band (and calibrated in step 2)
    private BandProfile _profile    = PropagationModel.Band24;
    private double _txPowerDbm      = PropagationModel.Band24.DefaultTxDbm;
    private double _pathLossExp     = PropagationModel.Band24.PathLossExponent;
    private string _bandLabel       = "2.4 GHz (WiFi 6)";

    // algorithm parameters — hierarchical grid search (coarse → fine)
    private const int    COARSE_STEP           = 40;  // phase 1: wide scan
    private const int    FINE_STEP             = 5;   // phase 2: precision refinement
    private const int    FINE_RADIUS           = 60;  // px radius around top candidates for phase 2
    private const int    TOP_K                 = 8;   // best coarse candidates refined in phase 2
    private const double EDGE_PENALTY_DISTANCE = 50.0;
    private const double CORNER_PENALTY_RADIUS = 80.0;

    // multi-criteria weights (the measurement-fit term was removed in v2.2, see class summary)
    private const double WEIGHT_MIN_SIGNAL  = 0.50;
    private const double WEIGHT_UNIFORMITY  = 0.35;
    private const double WEIGHT_POSITION    = 0.15;

    // router localization grid (step 1)
    private const int LOCATE_COARSE_STEP = 20;
    private const int LOCATE_FINE_STEP   = 4;
    private const int LOCATE_FINE_RADIUS = 30;

    // realistic physical limits for the calibration
    private const double MIN_TX = 10.0, MAX_TX = 33.0;
    private const double MIN_N  = 2.0,  MAX_N  = 5.0;

    // indicates whether the simulation should use WiFi 7 MLO (Multi-Link Operation)
    // in MLO mode, the combined 2.4 + 5 + 6 GHz coverage is simulated simultaneously.
    private bool _isMlo = false;
    private const double MLO_TX_5_6_GHZ = 26.0; // WiFi 7 allows up to 26 dBm (4x4 MIMO, 320 MHz)

    // v2.10: false until CalibrateModel learned TX and n from measurements (prediction mode otherwise)
    private bool _isCalibrated = false;

    /// <summary>
    /// typical error of the uncalibrated model (prediction mode, v2.10), shown to the user: the σ of the
    /// log-normal shadowing the model assumes. on the real apartment data the default 5 GHz model was off
    /// by 4.5 dB on average, so the value is a cautious one (TEST_RESULTS §13).
    /// </summary>
    public const double PredictionTypicalErrorDb = PropagationModel.ShadowingStdDev;

    /// <summary>true after CalibrateModel; false = default band parameters (prediction).</summary>
    public bool IsCalibrated => _isCalibrated;

    /// <summary>
    /// configures the physical parameters for the band of the selected network.
    /// attenuation parameters (wall penalty, path loss exponent) are calibrated against
    /// real IEEE 802.11 measurements for residential interior walls (drywall/brick),
    /// not reinforced concrete (the old values of 15-20 dBm/wall were for concrete).
    ///
    /// supported WiFi generations:
    ///   WiFi 5 (802.11ac)  -> 5 GHz
    ///   WiFi 6 (802.11ax)  -> 2.4 / 5 GHz
    ///   WiFi 6E (802.11ax) -> 6 GHz
    ///   WiFi 7 (802.11be)  -> MLO across 2.4 + 5 + 6 GHz simultaneously (useWifi7Mlo = true)
    ///   WiFi 8 (802.11bn)  -> draft, ~2028, not yet supported
    /// </summary>
    public string Configure(WifiBand band, bool useWifi7Mlo = false)
    {
        _profile     = PropagationModel.ProfileFor(band);
        _txPowerDbm  = _profile.DefaultTxDbm;
        _pathLossExp = _profile.PathLossExponent;
        _isMlo       = useWifi7Mlo;
        _correctionGrid = null; // the measurement correction belongs to the previous configuration
        _isCalibrated   = false;

        _bandLabel = useWifi7Mlo
            ? "WiFi 7 MLO (2.4+5+6 GHz)"
            : band switch
            {
                WifiBand.Band5 => "5 GHz (WiFi 6)",
                WifiBand.Band6 => "6 GHz (WiFi 6E/7)",
                _              => "2.4 GHz (WiFi 6)"
            };

        return _bandLabel;
    }

    public string BandLabel        => _bandLabel;
    public bool   IsMlo            => _isMlo;
    public double TxPowerDbm       => _txPowerDbm;
    public double PathLossExponent => _pathLossExp;

    // step 1: locate the current router

    /// <summary>
    /// picks the current router position used for calibration:
    ///   1. if the user placed one or more Router elements -> the one that best explains the measurements
    ///   2. otherwise -> estimated from the measurements (needs at least 3 points)
    /// returns null when there is not enough information; calibration is then skipped.
    /// </summary>
    public (Point Position, bool IsEstimated)? LocateCurrentRouter(
        IReadOnlyList<MapElement> elements,
        IReadOnlyList<(Point Pos, int Signal)> measurements,
        StrokeCollection drawnWalls,
        double mapWidth, double mapHeight,
        double pixelsPerMeter)
    {
        double ppm = PropagationModel.NormalizeScale(pixelsPerMeter);
        var wallSegments = PropagationModel.ExtractWallSegments(drawnWalls);
        var obstacles = elements.Where(e => e.Type != ElementType.Router).ToList();

        // 1. routers placed by the user (MapElement.X/Y is the top-left corner of the 40px icon)
        var placed = elements
            .Where(e => e.Type == ElementType.Router)
            .Select(e => new Point(e.X + PropagationModel.ObstacleRadiusPx, e.Y + PropagationModel.ObstacleRadiusPx))
            .ToList();

        if (placed.Count == 1)
            return (placed[0], false);

        if (placed.Count > 1)
        {
            if (measurements.Count == 0) return (placed[0], false);
            var best = placed.OrderBy(p => FitError(p, measurements, obstacles, wallSegments, ppm)).First();
            return (best, false);
        }

        // 2. no router on the map: estimate it from the measurements
        if (measurements.Count < 3) return null;

        Point bestPos = measurements[0].Pos;
        double bestErr = double.MaxValue;

        // the router is inside the home: the outline of the drawn walls (+ the survey points),
        // or, without walls, the survey points + 3 m. before v2.10 the whole map was searched, and
        // nearly flat measurements (all points "at the same distance") were best explained by a router
        // far outside the home, e.g. 23 m away at the edge of the map (BUG-2026-041)
        var (minX, minY, maxX, maxY) = LocateBounds(measurements, wallSegments, mapWidth, mapHeight, ppm);

        // coarse pass over the home
        for (double x = minX; x <= maxX; x += LOCATE_COARSE_STEP)
        for (double y = minY; y <= maxY; y += LOCATE_COARSE_STEP)
        {
            var c = new Point(x, y);
            double err = FitError(c, measurements, obstacles, wallSegments, ppm);
            if (err < bestErr) { bestErr = err; bestPos = c; }
        }

        // fine pass around the coarse winner
        var center = bestPos;
        for (double x = center.X - LOCATE_FINE_RADIUS; x <= center.X + LOCATE_FINE_RADIUS; x += LOCATE_FINE_STEP)
        for (double y = center.Y - LOCATE_FINE_RADIUS; y <= center.Y + LOCATE_FINE_RADIUS; y += LOCATE_FINE_STEP)
        {
            if (x < minX || y < minY || x > maxX || y > maxY) continue;
            var c = new Point(x, y);
            double err = FitError(c, measurements, obstacles, wallSegments, ppm);
            if (err < bestErr) { bestErr = err; bestPos = c; }
        }

        return (bestPos, true);
    }

    /// <summary>
    /// where the current router can be (v2.10): the outline of the drawn walls extended to the survey
    /// points, or the survey points + 3 m without walls; always clamped to the map.
    /// </summary>
    private static (double MinX, double MinY, double MaxX, double MaxY) LocateBounds(
        IReadOnlyList<(Point Pos, int Signal)> measurements,
        List<WallSegment> wallSegments,
        double mapWidth, double mapHeight,
        double ppm)
    {
        double minX = measurements.Min(m => m.Pos.X), maxX = measurements.Max(m => m.Pos.X);
        double minY = measurements.Min(m => m.Pos.Y), maxY = measurements.Max(m => m.Pos.Y);

        if (PropagationModel.HouseBounds(wallSegments, ppm) is { } h)
        {
            minX = Math.Min(minX, h.MinX); maxX = Math.Max(maxX, h.MaxX);
            minY = Math.Min(minY, h.MinY); maxY = Math.Max(maxY, h.MaxY);
        }
        else
        {
            double margin = 3 * ppm;
            minX -= margin; maxX += margin;
            minY -= margin; maxY += margin;
        }

        return (Math.Max(0, minX), Math.Max(0, minY), Math.Min(mapWidth, maxX), Math.Min(mapHeight, maxY));
    }

    /// <summary>
    /// how well a router at `routerPos` explains the measurements, independent of its TX power:
    /// residual_i = measured_i + losses_i (= the TX that would explain point i);
    /// the best TX is their mean, and the error is the mean absolute deviation from it.
    /// </summary>
    private double FitError(
        Point routerPos,
        IReadOnlyList<(Point Pos, int Signal)> measurements,
        List<MapElement> obstacles,
        List<WallSegment> wallSegments,
        double ppm)
    {
        Span<double> residuals = measurements.Count <= 256
            ? stackalloc double[measurements.Count]
            : new double[measurements.Count];

        double sum = 0;
        for (int i = 0; i < measurements.Count; i++)
        {
            var (pos, measured) = measurements[i];
            double losses = TotalLoss(routerPos, pos, obstacles, wallSegments, ppm,
                                      _profile.FrequencyGHz, _profile.PathLossExponent, _profile.WallPenaltyDb);
            residuals[i] = measured + losses;
            sum += residuals[i];
        }

        double tx = sum / measurements.Count;
        double err = 0;
        for (int i = 0; i < measurements.Count; i++)
            err += Math.Abs(residuals[i] - tx);

        return err / measurements.Count;
    }

    // step 2: calibrate the environment

    /// <summary>
    /// calibrates the router's transmit power (TX) and the path loss exponent (n) from real measurements.
    /// the LDPL model is linear in TX and n:
    ///   measured_i = TX - PL(d0) - 10·n·log10(d_i) - walls_i - obstacles_i - σ/2
    ///   =>  y_i = measured_i + PL(d0) + walls_i + obstacles_i + σ/2 = TX - n·x_i,  x_i = 10·log10(d_i)
    /// so ordinary least squares on (x_i, y_i) gives slope = -n and intercept = TX.
    /// with fewer than 3 points, or points all at a similar distance, only TX is fitted.
    /// this way, a network at -54 dBm will simulate better than one at -68 dBm, regardless of band.
    /// </summary>
    public CalibrationResult CalibrateModel(
        Point routerPos,
        IReadOnlyList<(Point Pos, int Signal)> measurements,
        IReadOnlyList<MapElement> elements,
        StrokeCollection drawnWalls,
        double pixelsPerMeter)
    {
        double ppm = PropagationModel.NormalizeScale(pixelsPerMeter);
        var wallSegments = PropagationModel.ExtractWallSegments(drawnWalls);
        var obstacles = elements.Where(e => e.Type != ElementType.Router).ToList();

        double wavelength = 3e8 / (_profile.FrequencyGHz * 1e9);
        double pl_d0 = 20 * Math.Log10(4 * Math.PI * PropagationModel.ReferenceDistanceM / wavelength);

        // 1. build the (x_i, y_i) pairs
        var xs = new List<double>();
        var ys = new List<double>();
        foreach (var (pos, measured) in measurements)
        {
            double distPx = Distance(routerPos, pos);
            if (distPx < 5.0) continue; // too close, unreliable

            double distM = Math.Max(distPx / ppm, PropagationModel.ReferenceDistanceM);
            var (attenuation, _) = PropagationModel.PathAttenuation(
                routerPos.X, routerPos.Y, pos.X, pos.Y, obstacles, wallSegments, _profile.WallPenaltyDb);

            xs.Add(10 * Math.Log10(distM / PropagationModel.ReferenceDistanceM));
            ys.Add(measured + pl_d0 + attenuation + PropagationModel.ShadowingStdDev / 2.0);
        }

        if (xs.Count == 0)
            return new CalibrationResult(_txPowerDbm, _pathLossExp, double.NaN, 0, false);

        // 2. least squares fit of n (only if the distances are spread enough)
        double meanX = xs.Average(), meanY = ys.Average();
        double sxx = 0, sxy = 0;
        for (int i = 0; i < xs.Count; i++)
        {
            sxx += (xs[i] - meanX) * (xs[i] - meanX);
            sxy += (xs[i] - meanX) * (ys[i] - meanY);
        }

        bool fitExponent = xs.Count >= 3 && sxx / xs.Count > 1.0; // spread of at least ~1 dB in 10·log10(d)
        double n = fitExponent
            ? Math.Clamp(-sxy / sxx, MIN_N, MAX_N)
            : _profile.PathLossExponent;

        // 3. TX for the chosen n (intercept), clamped to a realistic range for WiFi routers: 10-33 dBm
        double tx = Math.Clamp(meanY + n * meanX, MIN_TX, MAX_TX);

        // 4. remaining error, shown to the user as model accuracy
        double mae = 0;
        for (int i = 0; i < xs.Count; i++)
            mae += Math.Abs((tx - n * xs[i]) - ys[i]);
        mae /= xs.Count;

        _txPowerDbm  = tx;
        _isCalibrated = true;
        _pathLossExp = n;

        return new CalibrationResult(tx, n, mae, xs.Count, fitExponent);
    }

    /// <summary>
    /// switches the simulation to another band after calibrating on the measured one (v2.4),
    /// e.g. measurements on 2.4 GHz but the user wants to plan the 5 GHz coverage.
    /// the calibration describes the router and the home, not one frequency, so it is carried over
    /// the same way the WiFi 7 MLO mode does: TX offset (calibrated - default) and n ratio
    /// (calibrated / default) are applied to the defaults of the target band.
    /// no effect in MLO mode, which already simulates all bands.
    /// </summary>
    public string TransferCalibrationTo(WifiBand targetBand)
    {
        if (_isMlo || targetBand == _profile.Band) return _bandLabel;

        // the residuals of the measured band do not hold on another band (walls attenuate differently)
        _correctionGrid = null;

        double txOffset = _txPowerDbm - _profile.DefaultTxDbm;
        double nRatio   = _pathLossExp / _profile.PathLossExponent;

        // 1. new band profile (frequency, wall loss, range)
        var target = PropagationModel.ProfileFor(targetBand);
        _profile = target;

        // 2. carry over the calibration, within the same physical limits as CalibrateModel
        _txPowerDbm  = Math.Clamp(target.DefaultTxDbm + txOffset, MIN_TX, MAX_TX);
        _pathLossExp = Math.Clamp(target.PathLossExponent * nRatio, MIN_N, MAX_N);

        _bandLabel = targetBand switch
        {
            WifiBand.Band5 => "5 GHz (WiFi 6)",
            WifiBand.Band6 => "6 GHz (WiFi 6E/7)",
            _              => "2.4 GHz (WiFi 6)"
        };
        return _bandLabel;
    }

    // signal model

    /// <summary>
    /// simulated signal a client gets at `targetPos` for a router at `routerPos`:
    /// the calibrated model plus the local measurement correction at `targetPos` (v2.9, 0 when inactive).
    /// used for coverage, scores and heatmaps; out-of-range targets stay at -100 dBm.
    /// </summary>
    private double SignalAt(
        Point routerPos,
        Point targetPos,
        List<MapElement> obstacles,
        List<WallSegment> wallSegments,
        double ppm)
    {
        double s = ModelSignalAt(routerPos, targetPos, obstacles, wallSegments, ppm);
        return s <= -100 ? s : s + CorrectionAt(targetPos);
    }

    /// <summary>
    /// simulated signal at `targetPos` for a router at `routerPos`, using the calibrated model only.
    /// beyond the realistic range of the band the signal is treated as absent (-100 dBm),
    /// the same cutoff the optimized heatmap uses, so scoring and drawing agree.
    /// in WiFi 7 MLO mode the client gets the best of the 3 bands.
    /// </summary>
    private double ModelSignalAt(
        Point routerPos,
        Point targetPos,
        List<MapElement> obstacles,
        List<WallSegment> wallSegments,
        double ppm)
    {
        if (!_isMlo)
        {
            if (Distance(routerPos, targetPos) / ppm >= _profile.MaxRangeM) return -100;
            return _txPowerDbm - TotalLoss(routerPos, targetPos, obstacles, wallSegments, ppm,
                                           _profile.FrequencyGHz, _pathLossExp, _profile.WallPenaltyDb);
        }

        // WiFi 7 MLO: simulate all 3 bands and take the maximum.
        // the calibration (TX offset and n ratio) learned on the selected band is applied to every band,
        // since it describes the environment (walls, furniture), not one specific frequency.
        double txOffset = _txPowerDbm - _profile.DefaultTxDbm;
        double nRatio   = _pathLossExp / _profile.PathLossExponent;
        double distM    = Distance(routerPos, targetPos) / ppm;

        double best = -100;
        foreach (var band in new[] { PropagationModel.Band24, PropagationModel.Band5, PropagationModel.Band6 })
        {
            if (distM >= band.MaxRangeM) continue;
            double tx = (band.Band == WifiBand.Band24 ? band.DefaultTxDbm : MLO_TX_5_6_GHZ) + txOffset;
            double s  = tx - TotalLoss(routerPos, targetPos, obstacles, wallSegments, ppm,
                                       band.FrequencyGHz, band.PathLossExponent * nRatio, band.WallPenaltyDb);
            if (s > best) best = s;
        }
        return best;
    }

    /// <summary>
    /// signal a client gets at `targetPos` when several transmitters exist (mesh nodes, v2.5):
    /// the client roams to the strongest node, so the signal is the maximum over the nodes.
    /// Walls = walls crossed from that serving node (statistics).
    /// </summary>
    private (double Signal, int Walls) BestSignal(
        IReadOnlyList<Point> transmitters,
        Point targetPos,
        List<MapElement> obstacles,
        List<WallSegment> wallSegments,
        double ppm)
    {
        double best = double.MinValue;
        Point  serving = transmitters[0];
        foreach (var t in transmitters)
        {
            double s = SignalAt(t, targetPos, obstacles, wallSegments, ppm);
            if (s > best) { best = s; serving = t; }
        }

        var (_, walls) = PropagationModel.PathAttenuation(
            serving.X, serving.Y, targetPos.X, targetPos.Y, obstacles, wallSegments, _profile.WallPenaltyDb);
        return (best, walls);
    }

    /// <summary>
    /// total loss between router and target: LDPL path loss + walls + obstacles + shadowing margin (σ/2).
    /// </summary>
    private static double TotalLoss(
        Point routerPos,
        Point targetPos,
        List<MapElement> obstacles,
        List<WallSegment> wallSegments,
        double ppm,
        double frequencyGHz, double pathLossExp, double wallPenaltyDb)
    {
        double distM = Distance(routerPos, targetPos) / ppm;

        // 1. log-distance path loss (the exponent depends on the band / calibration)
        double pathLoss = PropagationModel.PathLossDb(distM, frequencyGHz, pathLossExp);

        // 2. obstacles (stamps) + drawn walls (full raycasting)
        var (attenuation, _) = PropagationModel.PathAttenuation(
            routerPos.X, routerPos.Y, targetPos.X, targetPos.Y, obstacles, wallSegments, wallPenaltyDb);

        // 3. shadowing
        return pathLoss + attenuation + PropagationModel.ShadowingStdDev / 2.0;
    }

    // step 3: optimize the position

    /// <summary>
    /// score of one candidate position, split by criterion (each 0..1).
    /// Zones is null when the user drew no priority zone.
    /// </summary>
    public readonly record struct ScoreBreakdown(
        double Total, double MinSignal, double Uniformity, double Position, double? Zones);

    /// <summary>
    /// everything the search needs, prepared once per optimization run.
    /// </summary>
    private sealed class SearchContext
    {
        public required List<MapElement> Obstacles { get; init; }
        public required List<WallSegment> WallSegments { get; init; }
        public required double Ppm { get; init; }
        public required List<SurveyPoint> SurveyPoints { get; init; }
        public required List<(Point point, double weight)> EvaluationPoints { get; init; }
        public required List<(OptimizationZone Zone, List<Point> Samples)> PriorityZones { get; init; }
        public required List<OptimizationZone> ForbiddenZones { get; init; }
        public required List<OptimizationZone> AllZones { get; init; }
        public required int MapWidth { get; init; }
        public required int MapHeight { get; init; }

        // where router candidates are placed and what "the center of the home" means (v2.10):
        // the box of the survey points, or the outline of the walls with fewer than 3 points
        public required (double MinX, double MinY, double MaxX, double MaxY) SearchBounds { get; init; }

        // practical constraints (v2.4)
        public List<CandidateSpot> Spots { get; init; } = [];
        public Point?  RelocationCenter { get; init; }   // current router, when a max distance is set
        public double? MaxRelocationPx  { get; init; }
        public double? MaxRelocationM   { get; init; }

        // local measurement correction (v2.9)
        public bool    HasCorrection    { get; init; }
        public string? CorrectionNote   { get; init; }

        // prediction mode (v2.10): no calibration, the model runs on the default band parameters
        public bool    IsPrediction     { get; init; }
    }

    private SearchContext? _ctx;

    /// <summary>
    /// finds the optimal position for the router on the calibrated model (best of FindTopPositions).
    /// </summary>
    public Point FindOptimalPosition(
        List<MapElement> elements,
        List<SurveyPoint> surveyPoints,
        StrokeCollection drawnWalls,
        double mapWidth,
        double mapHeight,
        double pixelsPerMeter,
        IReadOnlyList<OptimizationZone>? zones = null)
    {
        if (surveyPoints == null || surveyPoints.Count == 0)
            return new Point(mapWidth / 2, mapHeight / 2);

        PrepareSearch(elements, surveyPoints, drawnWalls, mapWidth, mapHeight, pixelsPerMeter, zones);
        return FindTopPositions(1)[0].Pos;
    }

    /// <summary>
    /// full customizable optimization (v2.3): the current router (rank 0, if known) followed by up to
    /// `count` distinct recommended positions (rank 1..N), each with stats, zone results and reasons.
    /// v2.4: `constraints` limit where the router can go (possible spots, maximum relocation distance).
    /// </summary>
    public List<RouterCandidate> Optimize(
        List<MapElement> elements,
        List<SurveyPoint> surveyPoints,
        StrokeCollection drawnWalls,
        double mapWidth,
        double mapHeight,
        double pixelsPerMeter,
        IReadOnlyList<OptimizationZone>? zones,
        List<HeatmapPoint>? measuredPoints,
        Point? currentRouter,
        int count = 5,
        OptimizationConstraints? constraints = null)
    {
        // v2.10: without survey points the drawn walls describe the home (prediction mode)
        surveyPoints ??= [];
        if (!PropagationModel.HasArea(surveyPoints, PropagationModel.ExtractWallSegments(drawnWalls), pixelsPerMeter))
            throw new InvalidOperationException(
                "Sunt necesare puncte de măsurare sau pereții casei desenați în schiță pentru optimizare.");

        PrepareSearch(elements, surveyPoints, drawnWalls, mapWidth, mapHeight, pixelsPerMeter, zones,
                      constraints, currentRouter);
        var ctx = _ctx!;

        // 1. search the best distinct positions (inside the constraints)
        var top = FindTopPositions(count);

        // 2. simulate each position (and the current router, as a reference)
        var raw = new List<(int Rank, Point Pos, bool IsCurrent, ScoreBreakdown Score, CoverageStats Stats, double Weakest, List<ZoneResult> Zones)>();

        if (currentRouter is Point cur)
            raw.Add(Simulate(0, [cur], isCurrent: true, ScorePosition(cur, ctx), measuredPoints, ctx));

        for (int i = 0; i < top.Count; i++)
            raw.Add(Simulate(i + 1, [top[i].Pos], isCurrent: false, top[i].Score, measuredPoints, ctx));

        var best    = raw.First(r => r.Rank == 1);
        var current = raw.FirstOrDefault(r => r.IsCurrent);
        bool hasCurrent = currentRouter.HasValue;

        // 3. build the explanations
        return raw.Select(r =>
        {
            double? dist = hasCurrent ? Distance(r.Pos, currentRouter!.Value) / ctx.Ppm : null;
            var spot     = r.IsCurrent ? null : SpotAt(r.Pos, ctx);
            var reasons  = BuildReasons(r, best, hasCurrent ? current : null, dist, spot, ctx);

            return new RouterCandidate
            {
                Rank            = r.Rank,
                Position        = r.Pos,
                IsCurrentRouter = r.IsCurrent,
                Score           = r.Score.Total,
                MinSignalScore  = r.Score.MinSignal,
                UniformityScore = r.Score.Uniformity,
                PositionScore   = r.Score.Position,
                ZoneScore       = r.Score.Zones,
                Stats           = r.Stats,
                WeakestSignal   = r.Weakest,
                Zones           = r.Zones,
                DistanceFromCurrentM = r.IsCurrent ? null : dist,
                Reasons         = reasons,
                SpotName        = spot?.Name
            };
        }).ToList();
    }

    private void PrepareSearch(
        List<MapElement> elements,
        List<SurveyPoint> surveyPoints,
        StrokeCollection drawnWalls,
        double mapWidth, double mapHeight,
        double pixelsPerMeter,
        IReadOnlyList<OptimizationZone>? zones,
        OptimizationConstraints? constraints = null,
        Point? currentRouter = null)
    {
        double ppm = PropagationModel.NormalizeScale(pixelsPerMeter);
        var allZones = zones?.ToList() ?? [];
        constraints ??= OptimizationConstraints.None;

        // priority zones are sampled on a grid of ~25 points (fewer for small zones)
        var priority = allZones
            .Where(z => z.Kind == ZoneKind.Priority && z.Width > 1 && z.Height > 1)
            .Select(z => (z, PropagationModel.ZoneSamples(z, Math.Max(10.0, Math.Sqrt(z.Width * z.Height / 25.0)))))
            .ToList();

        // the relocation limit needs a known current router; without one it is ignored
        // (MainWindow tells the user in the status bar)
        bool useRadius = constraints.MaxRelocationM is > 0 && currentRouter.HasValue;
        var wallSegments = PropagationModel.ExtractWallSegments(drawnWalls);

        _ctx = new SearchContext
        {
            Obstacles        = elements.Where(e => e.Type != ElementType.Router).ToList(),
            WallSegments     = wallSegments,
            Ppm              = ppm,
            SurveyPoints     = surveyPoints,
            EvaluationPoints = GenerateWeightedEvaluationPoints(surveyPoints, allZones, wallSegments, (int)mapWidth, (int)mapHeight, ppm),
            SearchBounds     = SearchBoundsFor(surveyPoints, wallSegments, mapWidth, mapHeight, ppm),
            PriorityZones    = priority,
            ForbiddenZones   = allZones.Where(z => z.Kind == ZoneKind.Forbidden).ToList(),
            AllZones         = allZones,
            MapWidth         = (int)mapWidth,
            MapHeight        = (int)mapHeight,
            Spots            = constraints.Spots.ToList(),
            RelocationCenter = useRadius ? currentRouter : null,
            MaxRelocationPx  = useRadius ? constraints.MaxRelocationM!.Value * ppm : null,
            MaxRelocationM   = useRadius ? constraints.MaxRelocationM : null,
            HasCorrection    = HasMeasurementCorrection,
            CorrectionNote   = HasMeasurementCorrection ? _correctionNote : null,
            IsPrediction     = !_isCalibrated
        };
    }

    /// <summary>
    /// returns the best `count` router positions that respect the zones and the constraints:
    ///   - possible spots marked by the user -> only those spots are scored and ranked
    ///   - otherwise hierarchical grid search: coarse 40px over the surveyed area -> top-K ->
    ///     fine 5px in a 60px radius, then the best positions that are at least 1.5 m apart, so the
    ///     alternatives are real alternatives and not the same spot shifted by a few pixels.
    /// with a maximum relocation distance, every position must stay inside that circle.
    /// </summary>
    private List<(Point Pos, ScoreBreakdown Score)> FindTopPositions(int count)
    {
        var ctx = _ctx!;
        double mapWidth = ctx.MapWidth, mapHeight = ctx.MapHeight;

        // spot mode (v2.4): the user knows where the router can physically go
        if (ctx.Spots.Count > 0)
        {
            var allowedSpots = ctx.Spots.Where(s => IsAllowed(s.Position, ctx)).ToList();
            if (allowedSpots.Count == 0)
                throw new InvalidOperationException(
                    "Niciun loc posibil marcat nu respectă restricțiile (zonă interzisă sau prea departe de routerul actual). " +
                    "Mută locurile, mărește distanța de mutare sau șterge zona interzisă.");

            return allowedSpots
                .Select(s => (Pos: s.Position, Score: ScorePosition(s.Position, ctx)))
                .OrderByDescending(x => x.Score.Total)
                .Take(count)
                .ToList();
        }

        // phase 1 — coarse scan (large step, covers entire space quickly); forbidden / out of reach excluded
        var coarseCandidates = GenerateBoundedCandidateGrid(ctx.SearchBounds, COARSE_STEP)
            .Concat(RelocationCandidates(ctx))
            .Where(p => IsAllowed(p, ctx))
            .ToList();

        if (coarseCandidates.Count == 0)
            throw new InvalidOperationException(ctx.MaxRelocationPx.HasValue
                ? "Nicio poziție din raza de mutare permisă nu e disponibilă (zone interzise). Mărește distanța de mutare."
                : "Toate pozițiile posibile pentru router sunt în zone interzise. Micșorează sau șterge o zonă interzisă.");

        var coarseScored = coarseCandidates
            .Select(c => (Pos: c, Score: ScorePosition(c, ctx)))
            .ToList();

        // phase 2 — fine refinement around top-K coarse winners (best point per neighborhood)
        var topCoarse = coarseScored
            .OrderByDescending(x => x.Score.Total)
            .Take(TOP_K)
            .ToList();

        var refined = new List<(Point Pos, ScoreBreakdown Score)>();
        foreach (var (center, centerScore) in topCoarse)
        {
            var bestLocal = (Pos: center, Score: centerScore);

            double startX = Math.Max(0, center.X - FINE_RADIUS);
            double endX   = Math.Min(mapWidth,  center.X + FINE_RADIUS);
            double startY = Math.Max(0, center.Y - FINE_RADIUS);
            double endY   = Math.Min(mapHeight, center.Y + FINE_RADIUS);

            for (double x = startX; x <= endX; x += FINE_STEP)
            for (double y = startY; y <= endY; y += FINE_STEP)
            {
                var candidate = new Point(x, y);
                if (!IsAllowed(candidate, ctx)) continue;

                var score = ScorePosition(candidate, ctx);
                if (score.Total > bestLocal.Score.Total)
                    bestLocal = (candidate, score);
            }

            refined.Add(bestLocal);
        }

        // phase 3 — diverse top-N: greedy pick, skipping positions closer than the minimum separation.
        // inside a small relocation circle 1.5 m would leave room for a single position,
        // so the separation shrinks to half of the allowed radius there
        double minSeparation = Math.Max(1.5 * ctx.Ppm, 60.0);
        if (ctx.MaxRelocationPx is double r)
            minSeparation = Math.Max(10.0, Math.Min(minSeparation, r * 0.5));

        var pool = refined.Concat(coarseScored).OrderByDescending(x => x.Score.Total);

        var picked = new List<(Point Pos, ScoreBreakdown Score)>();
        foreach (var c in pool)
        {
            if (picked.Any(p => Distance(p.Pos, c.Pos) < minSeparation)) continue;
            picked.Add(c);
            if (picked.Count >= count) break;
        }

        return picked;
    }

    /// <summary>
    /// extra coarse candidates inside the relocation circle: the 40px grid can be too sparse for a
    /// radius of 1-2 m, so the circle gets its own grid (about 4 steps per radius) plus its center.
    /// </summary>
    private static IEnumerable<Point> RelocationCandidates(SearchContext ctx)
    {
        if (ctx.RelocationCenter is not Point c || ctx.MaxRelocationPx is not double r) yield break;

        yield return c;
        double step = Math.Clamp(r / 4.0, FINE_STEP, COARSE_STEP);
        for (double x = c.X - r; x <= c.X + r; x += step)
            for (double y = c.Y - r; y <= c.Y + r; y += step)
                if (x >= 0 && y >= 0 && x <= ctx.MapWidth && y <= ctx.MapHeight)
                    yield return new Point(x, y);
    }

    private static bool IsForbidden(Point p, SearchContext ctx) =>
        ctx.ForbiddenZones.Any(z => z.Contains(p));

    /// <summary>
    /// a position is allowed when it is outside every forbidden zone and,
    /// with a relocation limit, at most that far from the current router.
    /// </summary>
    private static bool IsAllowed(Point p, SearchContext ctx)
    {
        if (IsForbidden(p, ctx)) return false;
        if (ctx.RelocationCenter is Point c && ctx.MaxRelocationPx is double r && Distance(p, c) > r + 0.5)
            return false;
        return true;
    }

    /// <summary>the possible spot at this exact position (spot mode), or null.</summary>
    private static CandidateSpot? SpotAt(Point p, SearchContext ctx) =>
        ctx.Spots.FirstOrDefault(s => Distance(s.Position, p) < 0.5);

    /// <summary>
    /// multi-criteria score of a router position:
    ///   without priority zones: min signal 50% + uniformity 35% + position 15%
    ///   with priority zones:    zones 40% + min signal 25% + uniformity 20% + position 15%
    /// the zone term rewards the share of each zone that reaches its target, with partial credit
    /// for near misses (so the search is pulled towards the zone even before it fully meets it).
    /// </summary>
    private ScoreBreakdown ScorePosition(Point candidate, SearchContext ctx)
    {
        double minSignal   = double.MaxValue;
        double totalSignal = 0;
        double totalWeight = 0;
        var    signals     = new List<double>(ctx.EvaluationPoints.Count);

        foreach (var (evalPoint, w) in ctx.EvaluationPoints)
        {
            double signal = SignalAt(candidate, evalPoint, ctx.Obstacles, ctx.WallSegments, ctx.Ppm);
            if (signal < minSignal) minSignal = signal;
            totalSignal += signal * w;
            totalWeight += w;
            signals.Add(signal);
        }

        double avgSignal       = totalSignal / totalWeight;
        double variance        = signals.Sum(s => Math.Pow(s - avgSignal, 2)) / signals.Count;
        double uniformityScore = 1.0 / (1.0 + variance / 100.0);
        double positionScore   = CalculatePositionScore(candidate, ctx.SearchBounds) / 100.0;
        double normalizedMin   = Math.Clamp((minSignal + 90.0) / 60.0, 0.0, 1.0);

        // v2.9: with the measurement correction the position prior weighs 5% instead of 15%;
        // the other weights are scaled so the total stays 100%
        double wPos  = HasMeasurementCorrection ? WEIGHT_POSITION_CORRECTED : WEIGHT_POSITION;
        double scale = (1.0 - wPos) / (1.0 - WEIGHT_POSITION);

        if (ctx.PriorityZones.Count == 0)
        {
            double total = normalizedMin   * WEIGHT_MIN_SIGNAL * scale +
                           uniformityScore * WEIGHT_UNIFORMITY * scale +
                           positionScore   * wPos;
            return new ScoreBreakdown(total, normalizedMin, uniformityScore, positionScore, null);
        }

        // zone satisfaction, weighted by importance
        double zoneSum = 0, importanceSum = 0;
        foreach (var (zone, samples) in ctx.PriorityZones)
        {
            int meeting = 0;
            double soft = 0;
            foreach (var p in samples)
            {
                double s = SignalAt(candidate, p, ctx.Obstacles, ctx.WallSegments, ctx.Ppm);
                if (s >= zone.TargetDbm) meeting++;
                // partial credit: 0 at 15 dB below the target, 1 at the target
                soft += Math.Clamp((s - (zone.TargetDbm - 15.0)) / 15.0, 0.0, 1.0);
            }

            double fraction  = (double)meeting / samples.Count;
            double zoneScore = 0.7 * fraction + 0.3 * soft / samples.Count;

            int importance = Math.Clamp(zone.Importance, 1, 3);
            zoneSum       += zoneScore * importance;
            importanceSum += importance;
        }
        double zonesScore = zoneSum / importanceSum;

        double totalWithZones = zonesScore      * 0.40 * scale +
                                normalizedMin   * 0.25 * scale +
                                uniformityScore * 0.20 * scale +
                                positionScore   * wPos;

        return new ScoreBreakdown(totalWithZones, normalizedMin, uniformityScore, positionScore, zonesScore);
    }

    // explanations

    /// <summary>
    /// simulates one position: coverage statistics, weakest point and the result in each priority zone.
    /// `transmitters` is the router position, or every node of a mesh plan (v2.5); Pos = the first one.
    /// </summary>
    private (int Rank, Point Pos, bool IsCurrent, ScoreBreakdown Score, CoverageStats Stats, double Weakest, List<ZoneResult> Zones)
        Simulate(int rank, IReadOnlyList<Point> transmitters, bool isCurrent, ScoreBreakdown score, List<HeatmapPoint>? measuredPoints, SearchContext ctx)
    {
        var samples = SimulateCoverage(transmitters, ctx.SurveyPoints, ctx.AllZones, ctx.Obstacles, ctx.WallSegments,
                                       ctx.MapWidth, ctx.MapHeight, ctx.Ppm);
        var stats   = PropagationModel.BuildStats(samples, hasWallCount: true);
        double weakest = samples.Count > 0 ? samples.Min(s => s.Signal) : -100;

        var zoneResults = new List<ZoneResult>();
        foreach (var (zone, zoneSamples) in ctx.PriorityZones)
        {
            var sim = zoneSamples
                .Select(p => BestSignal(transmitters, p, ctx.Obstacles, ctx.WallSegments, ctx.Ppm))
                .ToList();

            double? beforeAvg = null, beforePct = null;
            if (measuredPoints is { Count: >= 2 })
            {
                var measured = zoneSamples
                    .Select(p => PropagationModel.EstimateIdw(p.X, p.Y, measuredPoints, ctx.Obstacles,
                                                             ctx.WallSegments, ctx.Ppm, _profile))
                    .ToList();
                beforeAvg = measured.Average();
                beforePct = measured.Count(s => s >= zone.TargetDbm) * 100.0 / measured.Count;
            }

            zoneResults.Add(new ZoneResult(
                zone.Name,
                zone.TargetDbm,
                sim.Average(s => s.Signal),
                sim.Min(s => s.Signal),
                sim.Count(s => s.Signal >= zone.TargetDbm) * 100.0 / sim.Count,
                beforeAvg,
                beforePct,
                sim.Average(s => s.Walls)));
        }

        return (rank, transmitters[0], isCurrent, score, stats, weakest, zoneResults);
    }

    /// <summary>
    /// builds the concrete reasons shown when the user clicks a position on the map:
    /// score breakdown, how each priority zone is served (vs. today), coverage, weakest point,
    /// walls, distance from the current router and, for alternatives, why they rank lower than #1.
    /// </summary>
    private static List<string> BuildReasons(
        (int Rank, Point Pos, bool IsCurrent, ScoreBreakdown Score, CoverageStats Stats, double Weakest, List<ZoneResult> Zones) c,
        (int Rank, Point Pos, bool IsCurrent, ScoreBreakdown Score, CoverageStats Stats, double Weakest, List<ZoneResult> Zones) best,
        (int Rank, Point Pos, bool IsCurrent, ScoreBreakdown Score, CoverageStats Stats, double Weakest, List<ZoneResult> Zones)? current,
        double? distanceM,
        CandidateSpot? spot,
        SearchContext ctx)
    {
        var reasons = new List<string>();
        static int Pct(double v) => (int)Math.Round(v * 100);

        // 0. where the candidate comes from (v2.4 constraints)
        if (spot != null)
            reasons.Add(ctx.Spots.Count == 1
                ? $"Singurul loc posibil marcat de tine („{spot.Name}”)."
                : $"Locul posibil „{spot.Name}” marcat de tine — comparat cu {(ctx.Spots.Count == 2 ? "celălalt loc" : $"celelalte {ctx.Spots.Count - 1} locuri")}.");
        if (!c.IsCurrent && ctx.MaxRelocationM is double maxM && distanceM is double dm)
            reasons.Add($"Respectă limita de mutare: {dm:F1} m din maximum {maxM:F0} m față de routerul actual.");
        static string Points(int n) => n == 1 ? "1 punct" : $"{n} puncte";

        // 1. what this entry is
        if (c.IsCurrent)
        {
            reasons.Add(ctx.IsPrediction
                ? "Routerul tău, marcat pe hartă — PREDICȚIE cu parametrii impliciți ai benzii, fără măsurători " +
                  $"(precizie tipică ±{PredictionTypicalErrorDb:F0} dB). 3–5 puncte de măsurare calibrează modelul."
                : ctx.HasCorrection
                ? "Routerul tău de acum, simulat cu modelul calibrat și corectat local cu măsurătorile — referința pentru comparație."
                : "Routerul tău de acum, simulat cu modelul calibrat din măsurători — referința pentru comparație.");
            int gain = Pct(best.Score.Total) - Pct(c.Score.Total);
            // a gain of a few points is within the model error (v2.9): moving the router is not worth it
            reasons.Add(gain > 3
                ? $"Varianta #1 obține cu {Points(gain)} mai mult."
                : gain > 0
                ? $"Varianta #1 obține doar cu {Points(gain)} mai mult — diferență în marja de eroare a modelului: poziția actuală e practic la fel de bună."
                : "Nicio poziție testată nu e semnificativ mai bună: poziția actuală e deja foarte bună.");
        }

        // 2. score breakdown
        string breakdown = $"Scor {Pct(c.Score.Total)}/100 — semnal minim {Pct(c.Score.MinSignal)}%, " +
                           $"uniformitate {Pct(c.Score.Uniformity)}%, poziție {Pct(c.Score.Position)}%";
        if (c.Score.Zones is double zs) breakdown += $", zone prioritare {Pct(zs)}%";
        reasons.Add(breakdown + ".");

        // 3. priority zones
        foreach (var z in c.Zones)
            reasons.Add(ZoneReason(z));

        // 4. whole-home coverage and weakest point
        string coverage = $"Acoperire utilizabilă (peste -80 dBm): {c.Stats.CoveragePercent:F0}% din suprafață";
        if (current is { } cur && !c.IsCurrent)
            coverage += $" (poziția actuală: {cur.Stats.CoveragePercent:F0}%)";
        reasons.Add(coverage + ".");

        string weakest = $"Cel mai slab punct din casă: {c.Weakest:F0} dBm";
        if (current is { } cur2 && !c.IsCurrent)
        {
            double delta = c.Weakest - cur2.Weakest;
            if (Math.Abs(delta) >= 1)
                weakest += delta > 0 ? $" (cu {delta:F0} dB mai bun decât acum)" : $" (cu {-delta:F0} dB mai slab decât acum)";
        }
        reasons.Add(weakest + ".");

        // 5. walls
        if (c.Stats.AvgWallCount > 0.05)
            reasons.Add($"Semnalul traversează în medie {c.Stats.AvgWallCount:F1} pereți până în restul casei.");
        else
            reasons.Add("Semnalul ajunge în restul casei practic fără pereți intermediari.");

        // 6. distance from the current router
        if (!c.IsCurrent && distanceM is double d && ctx.MaxRelocationM == null) // already said in step 0 otherwise
            reasons.Add(d < 1.0
                ? "Practic în locul routerului actual (sub 1 m): poziția de acum e deja aproape optimă."
                : $"La {d:F1} m de routerul actual.");

        // 7. alternatives: why they rank below #1
        if (!c.IsCurrent && c.Rank > 1)
        {
            int diff = Pct(best.Score.Total) - Pct(c.Score.Total);
            var deficits = new List<(double Gap, string Text)>
            {
                (best.Score.MinSignal  - c.Score.MinSignal,  "semnalul în cel mai slab punct e mai mic"),
                (best.Score.Uniformity - c.Score.Uniformity, "acoperirea e mai puțin uniformă"),
                (best.Score.Position   - c.Score.Position,   "e mai aproape de marginea casei")
            };
            if (best.Score.Zones is double bz && c.Score.Zones is double cz)
                deficits.Add((bz - cz, "zonele prioritare sunt mai slab acoperite"));

            var main = deficits.OrderByDescending(x => x.Gap).First();
            string line = diff <= 0
                ? "Practic la egalitate cu varianta #1 — o alternativă la fel de bună."
                : $"Cu {Points(diff)} sub varianta #1, în principal pentru că {main.Text}.";

            if (current is { } cur3)
            {
                double dBest = Distance(best.Pos, cur3.Pos) / ctx.Ppm;
                double dThis = Distance(c.Pos, cur3.Pos) / ctx.Ppm;
                if (dBest - dThis >= 1.0)
                    line += $" Avantaj: e cu {dBest - dThis:F1} m mai aproape de routerul actual (mai puțin cablu de mutat).";
            }
            reasons.Add(line);
        }

        // 8. what the measurements revealed beyond the model (v2.9), once, on the recommended position
        if (c.Rank == 1 && !c.IsCurrent && ctx.CorrectionNote != null)
            reasons.Add(ctx.CorrectionNote);

        return reasons;
    }

    /// <summary>
    /// one priority zone in the explanations: simulated signal vs. target (and vs. today, when measured).
    /// </summary>
    private static string ZoneReason(ZoneResult z)
    {
        string mark = z.MeetsTarget ? "✓" : "⚠";
        string line = $"{mark} {z.ZoneName}: {z.AvgSignal:F0} dBm în medie, {z.PercentMeeting:F0}% din zonă ≥ {z.TargetDbm:F0} dBm";
        if (z.BeforeAvgSignal is double ba && z.BeforePercentMeeting is double bp)
            line += $" (acum: {ba:F0} dBm, {bp:F0}%)";
        if (!z.MeetsTarget)
            line += $" — cel mai slab punct {z.MinSignal:F0} dBm";
        return line + ".";
    }

    /// <summary>
    /// positioning score (prefers the center, avoids edges/corners) inside `bounds`
    /// (the survey area, or the outline of the home in prediction mode, v2.10).
    /// </summary>
    private double CalculatePositionScore(Point candidate, (double MinX, double MinY, double MaxX, double MaxY) bounds)
    {
        double score = 100.0;

        var (minX, minY, maxX, maxY) = bounds;

        double centerX = (minX + maxX) / 2;
        double centerY = (minY + maxY) / 2;
        double radiusX = (maxX - minX) / 2;
        double radiusY = (maxY - minY) / 2;

        // 1. light penalty for distance from the center of the surveyed area
        //    (reduced compared to before, signal matters more than geometry)
        double distFromCenter    = Distance(candidate, new Point(centerX, centerY));
        double maxDistFromCenter = Math.Sqrt(radiusX * radiusX + radiusY * radiusY);
        double centerPenalty     = maxDistFromCenter > 0
            ? (distFromCenter / maxDistFromCenter) * 15   // was 30
            : 0;

        // 2. edge penalty (reduced)
        double distToLeft   = candidate.X - minX;
        double distToRight  = maxX - candidate.X;
        double distToTop    = candidate.Y - minY;
        double distToBottom = maxY - candidate.Y;

        double minDistToEdge = Math.Min(Math.Min(distToLeft, distToRight),
                                        Math.Min(distToTop, distToBottom));

        double edgePenalty = 0;
        if (minDistToEdge < EDGE_PENALTY_DISTANCE)
            edgePenalty = (1.0 - minDistToEdge / EDGE_PENALTY_DISTANCE) * 20; // was 40

        // 3. corner penalty (reduced, signal in corners can be good thanks to reflections)
        bool isNearCorner =
            (distToLeft  < CORNER_PENALTY_RADIUS && distToTop    < CORNER_PENALTY_RADIUS) ||
            (distToRight < CORNER_PENALTY_RADIUS && distToTop    < CORNER_PENALTY_RADIUS) ||
            (distToLeft  < CORNER_PENALTY_RADIUS && distToBottom < CORNER_PENALTY_RADIUS) ||
            (distToRight < CORNER_PENALTY_RADIUS && distToBottom < CORNER_PENALTY_RADIUS);

        double cornerPenalty = isNearCorner ? 25 : 0; // was 50

        return Math.Max(0, score - centerPenalty - edgePenalty - cornerPenalty);
    }

    /// <summary>
    /// candidate grid inside the box of the survey points (no points: the middle 60% of the map).
    /// kept for the survey-based callers; the search itself uses SearchBounds (v2.10).
    /// </summary>
    private List<Point> GenerateBoundedCandidateGrid(
        List<SurveyPoint> surveyPoints,
        double mapWidth,
        double mapHeight,
        int step = COARSE_STEP)
    {
        if (surveyPoints.Count == 0)
        {
            var grid = new List<Point>();
            for (double x = mapWidth * 0.2; x < mapWidth * 0.8; x += step)
                for (double y = mapHeight * 0.2; y < mapHeight * 0.8; y += step)
                    grid.Add(new Point(x, y));
            return grid;
        }

        return GenerateBoundedCandidateGrid(SurveyBox(surveyPoints), step);
    }

    /// <summary>
    /// where the search looks for router positions (v2.10):
    ///   at least 3 survey points -> their box (as before v2.10)
    ///   fewer points + walls     -> the outline of the home (prediction mode, or a quick calibration
    ///                               with 1-2 points that do not describe the home)
    ///   otherwise                -> the box of the points, or the middle 60% of the map
    /// </summary>
    private static (double MinX, double MinY, double MaxX, double MaxY) SearchBoundsFor(
        List<SurveyPoint> surveyPoints,
        List<WallSegment> wallSegments,
        double mapWidth, double mapHeight,
        double ppm)
    {
        if (surveyPoints.Count >= 3) return SurveyBox(surveyPoints);
        if (PropagationModel.HouseBounds(wallSegments, ppm) is { } house) return house;
        if (surveyPoints.Count > 0) return SurveyBox(surveyPoints);
        return (mapWidth * 0.2, mapHeight * 0.2, mapWidth * 0.8, mapHeight * 0.8);
    }

    private static (double MinX, double MinY, double MaxX, double MaxY) SurveyBox(IReadOnlyList<SurveyPoint> surveyPoints) =>
        (surveyPoints.Min(p => p.X), surveyPoints.Min(p => p.Y), surveyPoints.Max(p => p.X), surveyPoints.Max(p => p.Y));

    /// <summary>
    /// candidate grid inside `bounds`, 30 px away from its edges.
    /// </summary>
    private static List<Point> GenerateBoundedCandidateGrid(
        (double MinX, double MinY, double MaxX, double MaxY) bounds,
        int step = COARSE_STEP)
    {
        var grid = new List<Point>();
        var (minX, minY, maxX, maxY) = bounds;

        const double margin = 30;
        minX += margin; maxX -= margin;
        minY += margin; maxY -= margin;

        // a narrow axis (span <= 2 * margin, e.g. a corridor or points measured on a line)
        // collapses to its center line only; the other axis keeps its full range.
        // before v2.7 one narrow axis returned a single center point for the whole search
        var xs = AxisValues(minX, maxX, step);
        var ys = AxisValues(minY, maxY, step);

        foreach (var x in xs)
            foreach (var y in ys)
                grid.Add(new Point(x, y));

        return grid;
    }

    /// <summary>
    /// coordinates along one axis of the candidate grid: every step from min to max,
    /// or only the midpoint when the range is empty (narrow survey along that axis)
    /// </summary>
    private static List<double> AxisValues(double min, double max, int step)
    {
        if (max <= min)
            return [(min + max) / 2];

        var values = new List<double>();
        for (double v = min; v <= max; v += step)
            values.Add(v);
        return values;
    }

    /// <summary>
    /// evaluation points of the min-signal / uniformity criteria: a 1 m grid over the area of interest
    /// (PropagationModel.AreaOfInterest, the same area as the coverage statistics; weight 1) + the survey points
    /// themselves (weight 3). points inside ignored zones are skipped.
    /// before v2.9 the grid covered only the box of the survey points, with a fixed 120 px step
    /// (6 m at 20 px/m, i.e. a handful of points): the score and the shown statistics described
    /// different areas, so a recommended position could show a weaker "weakest point" than today.
    /// </summary>
    private List<(Point point, double weight)> GenerateWeightedEvaluationPoints(
        List<SurveyPoint> surveyPoints,
        IReadOnlyList<OptimizationZone> zones,
        List<WallSegment> wallSegments,
        int mapWidth, int mapHeight, double ppm)
    {
        var points = new List<(Point, double)>();
        var ignored = zones.Where(z => z.Kind == ZoneKind.Ignored).ToList();
        bool IsIgnored(Point p) => ignored.Any(z => z.Contains(p));

        double evalStep = Math.Max(ppm, 10.0); // 1 m
        var (minX, minY, maxX, maxY) = PropagationModel.AreaOfInterest(surveyPoints, zones, mapWidth, mapHeight, ppm, wallSegments);

        // the last row / column sits on the far edge, so the corners of the area are always evaluated
        static IEnumerable<double> Axis(double min, double max, double step)
        {
            double v = min;
            for (; v < max - step * 0.5; v += step) yield return v;
            yield return max;
        }

        foreach (double x in Axis(minX, maxX, evalStep))
            foreach (double y in Axis(minY, maxY, evalStep))
            {
                var p = new Point(x, y);
                if (!IsIgnored(p)) points.Add((p, 1.0));
            }

        foreach (var sp in surveyPoints)
        {
            var p = new Point(sp.X, sp.Y);
            if (!IsIgnored(p)) points.Add((p, 3.0));
        }

        // everything ignored: fall back to the survey points (or the center of the area without points),
        // the score needs at least one point
        if (points.Count == 0)
            foreach (var sp in surveyPoints)
                points.Add((new Point(sp.X, sp.Y), 3.0));
        if (points.Count == 0)
            points.Add((new Point((minX + maxX) / 2, (minY + maxY) / 2), 1.0));

        return points;
    }

    // optimized heatmap

    /// <summary>
    /// directly generates a BitmapSource with the simulated signal heatmap from the optimal position.
    /// direct O(W x H) method: path loss + raycasting per pixel.
    /// if _isMlo = true (WiFi 7 MLO), computes max(2.4 GHz, 5 GHz, 6 GHz) per pixel,
    /// simulating the fact that a WiFi 7 client automatically picks the band with the best signal.
    /// </summary>
    public BitmapSource GenerateOptimizedHeatmap(
        Point routerPosition,
        List<MapElement> elements,
        StrokeCollection drawnWalls,
        int width,
        int height,
        double pixelsPerMeter)
        => GenerateOptimizedHeatmap([routerPosition], elements, drawnWalls, width, height, pixelsPerMeter);

    /// <summary>
    /// heatmap for several transmitters (mesh plan, v2.5): every pixel shows the strongest node,
    /// the range fade is measured from the nearest node.
    /// </summary>
    public BitmapSource GenerateOptimizedHeatmap(
        IReadOnlyList<Point> transmitters,
        List<MapElement> elements,
        StrokeCollection drawnWalls,
        int width,
        int height,
        double pixelsPerMeter)
    {
        if (width <= 0 || height <= 0 || transmitters.Count == 0) return null!;

        var wallSegments = PropagationModel.ExtractWallSegments(drawnWalls);
        var obstacles = elements.Where(e => e.Type != ElementType.Router).ToList();
        const int step = 2;

        int    stride = width * 4;
        byte[] pixels = new byte[height * stride];

        double ppm = PropagationModel.NormalizeScale(pixelsPerMeter);
        double maxRangeM = _isMlo ? PropagationModel.Band24.MaxRangeM : _profile.MaxRangeM;

        for (int y = 0; y < height; y += step)
        {
            for (int x = 0; x < width; x += step)
            {
                // hard cutoff based on the real distance (pixels to meters) to the nearest node
                var pixel = new Point(x, y);
                double distM = transmitters.Min(t => Distance(t, pixel)) / ppm;
                if (distM >= maxRangeM)
                    continue; // fully transparent pixel, no signal calculation

                double signal = transmitters.Count == 1
                    ? SignalAt(transmitters[0], pixel, obstacles, wallSegments, ppm)
                    : transmitters.Max(t => SignalAt(t, pixel, obstacles, wallSegments, ppm));

                Color color = HeatmapService.GetColorFromSignal(signal);

                // combined distance + signal fade (quadratic for a natural transition)
                // distFade: starts at 60% of the max range, reaches 1.0 at the range limit
                double distFade = 0.0;
                if (distM > maxRangeM * 0.6)
                    distFade = Math.Min(1.0, (distM - maxRangeM * 0.6) / (maxRangeM * 0.4));

                // signalFade: starts at -62 dBm (not -80), fully disappears at -90 dBm
                double signalFade = signal < -62.0
                    ? Math.Min(1.0, (-62.0 - signal) / 28.0)
                    : 0.0;

                double fade  = Math.Max(distFade, signalFade);
                byte   alpha = (byte)(210 * (1.0 - fade * fade)); // quadratic = natural edge

                for (int dy = 0; dy < step && y + dy < height; dy++)
                    for (int dx = 0; dx < step && x + dx < width; dx++)
                    {
                        int idx = (y + dy) * stride + (x + dx) * 4;
                        pixels[idx]     = color.B;
                        pixels[idx + 1] = color.G;
                        pixels[idx + 2] = color.R;
                        pixels[idx + 3] = alpha;
                    }
            }
        }

        var bitmap = BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    // coverage statistics

    /// <summary>
    /// simulated (signal, walls crossed) samples over the area of interest for the given transmitters
    /// (one router, or every node of a mesh plan); walls are counted from the serving node, not derived
    /// from the attenuation.
    /// </summary>
    private List<(double Signal, int Walls)> SimulateCoverage(
        IReadOnlyList<Point> transmitters,
        IReadOnlyList<SurveyPoint> surveyPoints,
        IReadOnlyList<OptimizationZone>? zones,
        List<MapElement> obstacles,
        List<WallSegment> wallSegments,
        int width, int height,
        double ppm)
    {
        return PropagationModel.CoverageSamples(surveyPoints, width, height, ppm, zones: zones, wallSegments: wallSegments)
            .Select(p => BestSignal(transmitters, p, obstacles, wallSegments, ppm))
            .ToList();
    }

    /// <summary>
    /// computes coverage statistics for the optimized heatmap (physical model).
    /// samples the same area of interest as CalculateRealStats (PropagationModel.CoverageSamples),
    /// so the Before/After percentages describe the same surface.
    /// </summary>
    public CoverageStats CalculateOptimizedStats(
        Point routerPosition,
        List<MapElement> elements,
        StrokeCollection drawnWalls,
        IReadOnlyList<SurveyPoint> surveyPoints,
        int width, int height,
        double pixelsPerMeter,
        IReadOnlyList<OptimizationZone>? zones = null)
    {
        var wallSegments = PropagationModel.ExtractWallSegments(drawnWalls);
        var obstacles = elements.Where(e => e.Type != ElementType.Router).ToList();
        double ppm = PropagationModel.NormalizeScale(pixelsPerMeter);

        var samples = SimulateCoverage([routerPosition], surveyPoints, zones, obstacles, wallSegments, width, height, ppm);
        return PropagationModel.BuildStats(samples, hasWallCount: true);
    }

    /// <summary>
    /// computes coverage statistics for the real heatmap (IDW from survey points).
    /// used for the "before" comparison prior to optimization.
    /// uses PropagationModel.EstimateIdw, the exact function the normal heatmap draws with.
    /// </summary>
    public static CoverageStats CalculateRealStats(
        List<HeatmapPoint> points,
        List<MapElement> elements,
        StrokeCollection drawnWalls,
        IReadOnlyList<SurveyPoint> surveyPoints,
        int width, int height,
        double pixelsPerMeter,
        WifiBand band,
        IReadOnlyList<OptimizationZone>? zones = null)
    {
        if (points == null || points.Count == 0)
            return new CoverageStats(0, 0, 0, 0, 0, -100, 0, 0, 0);

        var wallSegments = PropagationModel.ExtractWallSegments(drawnWalls);
        var obstacles = elements.Where(e => e.Type != ElementType.Router).ToList();
        double ppm = PropagationModel.NormalizeScale(pixelsPerMeter);
        var profile = PropagationModel.ProfileFor(band);

        var samples = PropagationModel.CoverageSamples(surveyPoints, width, height, ppm, zones: zones, wallSegments: wallSegments)
            .Select(p => (PropagationModel.EstimateIdw(p.X, p.Y, points, obstacles, wallSegments, ppm, profile), 0))
            .ToList();

        // real stats have no fixed router position, so there is no wall count
        return PropagationModel.BuildStats(samples, hasWallCount: false);
    }

    private static double Distance(Point a, Point b)
        => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
