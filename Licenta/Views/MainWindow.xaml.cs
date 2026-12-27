using CommunityToolkit.Mvvm.Messaging;
using MahApps.Metro.IconPacks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WifiSignalOptimizer.Dialogs;
using WifiSignalOptimizer.Models;
using WifiSignalOptimizer.Services;
using WifiSignalOptimizer.ViewModels;

namespace WifiSignalOptimizer.Views;

/// <summary>
/// interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    // image manipulation variables
    private Point _lastMousePosition;
    private bool _isDragging = false;
    private double _currentZoom = 1.0;
    private double _currentRotation = 0.0;
    private TransformGroup _imageTransformGroup = null!;
    private ScaleTransform _scaleTransform = null!;
    private RotateTransform _rotateTransform = null!;
    private TranslateTransform _translateTransform = null!;

    // optimized view pan/zoom variables
    private bool _isOptimizedPanning = false;
    private Point _optimizedPanStart;
    private double _optimizedZoom = 1.0;
    private ScaleTransform _optScaleTransform = new ScaleTransform(1, 1);
    private TranslateTransform _optTranslateTransform = new TranslateTransform(0, 0);

    // drawing mode variables
    private Point _startPoint;
    private bool _isDrawingLine = false;
    private bool _isLineToolActive = false;
    private bool _isCalibrating = false;
    private Line? _calibrationLine;
    private const int GRID_SIZE = 20;

    // drag and drop for stamps
    private FrameworkElement? _draggedImage;
    private Point _dragOffset;
    private Point _dragStart;
    private bool _isDraggingElement = false;

    // drawing of optimization zones (rectangle drag)
    private Point _zoneStart;
    private Rectangle? _zonePreview;
    private ZoneKind? _zoneDrawKind;

    // state of the last optimization, kept so the heatmap of any recommended position
    // can be generated when the user clicks it (with the same calibrated model and snapshot)
    private RouterOptimizationService? _lastOptimizer;
    private (List<MapElement> Elements, StrokeCollection Strokes, int W, int H, double Scale)? _lastOptContext;
    private readonly Dictionary<int, BitmapSource> _candidateHeatmaps = new();
    private int _candidateRequestId;

    // relocation limit of the last optimization (v2.4): center = current router, radius in px and in m
    private (Point Center, double RadiusPx, double RadiusM)? _lastRelocationLimit;

    public MainWindow()
    {
        InitializeComponent();

        var wifiScanner = new WifiScannerService();
        var mapService = new MapService();
        _viewModel = new MainViewModel(wifiScanner, mapService);

        DataContext = _viewModel;

        Loaded += async (_, _) => await _viewModel.TryAutoLoadLastProjectAsync();

        WeakReferenceMessenger.Default.Register<ClearSurveyPointsMessage>(this, (r, m) =>
        {
            ClearVisualSurveyPoints();
        });

        WeakReferenceMessenger.Default.Register<RedrawSurveyPointsMessage>(this, (r, m) =>
        {
            RedrawSurveyPoints(m.SurveyPoints);
        });

        WeakReferenceMessenger.Default.Register<RedrawMapElementsMessage>(this, (r, m) =>
        {
            RedrawMapElements(m.MapElements);
        });

        WeakReferenceMessenger.Default.Register<RestoreSketchMessage>(this, (r, m) =>
        {
            EditorCanvas.Strokes.Clear();
            foreach (var stroke in m.Strokes)
                EditorCanvas.Strokes.Add(stroke);

            // do not enable the drawing interface here, only display the sketch
            EditorCanvas.EditingMode = InkCanvasEditingMode.None;
        });

        WeakReferenceMessenger.Default.Register<RequestSaveWithSketchMessage>(this, (r, m) =>
        {
            CollectSketchAndSave();
        });

        WeakReferenceMessenger.Default.Register<StartCalibrationFromWizardMessage>(this, (r, m) =>
        {
            if (_viewModel.FloorPlan == null && GridBackground.Visibility == Visibility.Collapsed)
            {
                _viewModel.StatusMessage = "Incarca mai intai un plan!";
                return;
            }
            _isCalibrating = true;
            Mouse.OverrideCursor = Cursors.Cross;
            _viewModel.StatusMessage = "CALIBRARE: Tine click stanga apasat si trage o linie intre 2 puncte cu distanta cunoscuta.";
        });

        WeakReferenceMessenger.Default.Register<ActivateDrawLineForCalibrationMessage>(this, (r, m) =>
        {
            if (_viewModel.FloorPlan == null && GridBackground.Visibility == Visibility.Collapsed)
                return;
            if (ToolDrawLine != null)
                ToolDrawLine.IsChecked = true; // triggers ToolDrawLine_Checked automatically
            _viewModel.StatusMessage = "Deseneaza linii drepte peste peretii din plan. Uneltele sunt in bara laterala, la Plan si unelte.";
        });

        WeakReferenceMessenger.Default.Register<ResetMapCanvasMessage>(this, (r, m) =>
        {
            // clear all visual canvases
            EditorCanvas.Strokes.Clear();
            EditorCanvas.EditingMode = InkCanvasEditingMode.None;
            ObjectsCanvas.Children.Clear();
            OptimizedObjectsCanvas?.Children.Clear();
            SurveyPointsCanvas.Children.Clear();    // also includes the survey points
            ZonesCanvas.Children.Clear();
            OptimizedZonesCanvas.Children.Clear();

            // forget the last optimization (its snapshot belongs to the old plan)
            _lastOptimizer  = null;
            _lastOptContext = null;
            _lastRelocationLimit = null;
            _candidateHeatmaps.Clear();
            _candidateRequestId++;

            GridBackground.Visibility = Visibility.Collapsed;
            _viewModel.IsGridCanvasActive = false;

            // reset image transformations (zoom, rotation, translation)
            ResetImageTransformations();
        });

        WeakReferenceMessenger.Default.Register<RequestOptimalRouterMessage>(this, async (r, m) =>
        {
            try
            {
                var elements = _viewModel.GetMapElements().ToList();
                var surveys  = _viewModel.GetSurveyPoints().ToList();
                // snapshot of the walls: the user may keep drawing while the background task runs
                var strokes  = EditorCanvas.Strokes.Clone();
                // snapshot of the zones drawn by the user (priority / ignored / forbidden)
                var zones    = _viewModel.OptimizationZones.ToList();

                // configure the simulation based on the selected network's band (2.4 / 5 / 6 GHz)
                _viewModel.StatusMessage = "Calculăm pozițiile optime cu AI Multi-Criteria...";

                // v2.10: a router placed on the plan and linked to a network gives the network when none is
                // selected (prediction mode, before any scan); routers linked to another network are not
                // the current router of this one
                var linkedRouter = elements.FirstOrDefault(e => e.Type == ElementType.Router && e.Network != null
                                                              && (m.TargetSSID == null || e.Network.Ssid == m.TargetSSID));
                string? ssid = m.TargetSSID ?? linkedRouter?.Network!.Ssid;
                WifiBand selectedBand = m.TargetSSID == null && linkedRouter != null
                    ? linkedRouter.Network!.PreferredBand(m.TargetBand)
                    : m.Band;
                var routerElements = elements
                    .Where(e => e.Type != ElementType.Router || e.Network == null || ssid == null || e.Network.Ssid == ssid)
                    .ToList();
                bool hasPlacedRouter = routerElements.Any(e => e.Type == ElementType.Router);

                // real measurements of the network on one band (strongest AP per point, same band only)
                List<(Point Pos, int Signal)> MeasurementsOn(WifiBand band) => surveys
                    .Select(p => (Pos: new Point(p.X, p.Y), Signal: p.SignalFor(ssid, band)))
                    .Where(x => x.Signal.HasValue)
                    .Select(x => (x.Pos, Signal: x.Signal!.Value))
                    .ToList();

                var measurements = MeasurementsOn(selectedBand);
                var quality      = MeasurementQuality.Assess(measurements.Select(x => x.Signal).ToList());
                WifiBand  measuredBand = selectedBand;
                WifiBand? siblingBand  = null;

                // 0. v2.10: readings that cannot locate the router (frozen in the Windows cache, or flat across
                //    the home) are replaced by another band of the same router, when its readings are good.
                //    before v2.10 they were used as they were and placed the router 23 m outside the home (BUG-2026-041)
                if (!quality.IsReliable)
                {
                    string? mainBssid = MeasurementQuality.DominantBssid(surveys, ssid, selectedBand);
                    foreach (var other in new[] { WifiBand.Band5, WifiBand.Band24, WifiBand.Band6 }.Where(b => b != selectedBand))
                    {
                        var alt = MeasurementsOn(other);
                        if (alt.Count < 3 || !MeasurementQuality.Assess(alt.Select(x => x.Signal).ToList()).IsReliable) continue;
                        if (!WifiNetwork.IsSameDevice(mainBssid, MeasurementQuality.DominantBssid(surveys, ssid, other))) continue;
                        measurements = alt;
                        measuredBand = other;
                        siblingBand  = other;
                        break;
                    }
                }

                // no usable band: the readings neither locate nor calibrate (a placed router is still used)
                bool unusable = !quality.IsReliable && siblingBand == null;
                if (unusable) measurements = [];

                // prediction mode (v2.10): nothing measured, the model runs on its default parameters
                bool predictive = measurements.Count == 0;

                int w = (int)m.Width, h = (int)m.Height;
                string bandLabel = "";
                (Point Position, bool IsEstimated)? currentRouter = null;
                CalibrationResult? calibration = null;
                MeasurementCorrection? correction = null;
                CoverageStats? beforeStats = null;
                List<RouterCandidate> candidates = [];
                string? meshError = null;
                var optimizer = new RouterOptimizationService();

                // planning for another band than the measured one (v2.4): the measurements still
                // calibrate the model, but the measured heatmap is no longer a valid "before".
                // v2.10: the measured band can also be the other band of the same router (step 0)
                WifiBand planBand = m.TargetBand ?? selectedBand;
                bool crossBand = !m.UseWifi7Mlo && planBand != measuredBand;

                var shownHeatmap = await Task.Run(() =>
                {
                    bandLabel = optimizer.Configure(measuredBand, m.UseWifi7Mlo);

                    // 1. locate the current router (placed by the user, or estimated from measurements)
                    currentRouter = optimizer.LocateCurrentRouter(
                        routerElements, measurements, strokes, m.Width, m.Height, m.Scale);

                    // 2. calibrate the environment (TX power + path loss exponent) on the current router,
                    //    before the search, so the search already uses the calibrated model
                    if (currentRouter.HasValue && measurements.Count > 0)
                        calibration = optimizer.CalibrateModel(
                            currentRouter.Value.Position, measurements, elements, strokes, m.Scale);

                    // 2a. local correction from the measurements (v2.9): where the calibrated model is off
                    //     at a measured point, part of that error is kept for every simulated position.
                    //     only on the measured band (not for another band or WiFi 7 MLO)
                    if (calibration is { PointsUsed: > 0 } && !crossBand)
                        correction = optimizer.ApplyMeasurementCorrection(
                            currentRouter!.Value.Position, measurements, elements, strokes, m.Width, m.Height, m.Scale);

                    // 2b. carry the calibration over to the band the user plans for (v2.4)
                    if (crossBand)
                        bandLabel = optimizer.TransferCalibrationTo(planBand);

                    // 3. search the best distinct positions on the calibrated model (zones and constraints
                    //    included); the measured heatmap points give the "today" values of each priority zone.
                    //    the measured heatmap is valid only for readings of the selected band that were used
                    var heatmapPoints = BuildHeatmapPoints(surveys, ssid, selectedBand);
                    bool useMeasured  = measurements.Count >= 2 && !crossBand && siblingBand == null;
                    candidates = optimizer.Optimize(
                        elements, surveys, strokes, m.Width, m.Height, m.Scale, zones,
                        useMeasured ? heatmapPoints : null,
                        currentRouter?.Position, count: 5, constraints: m.Constraints);

                    // 4. statistics before: IDW from real survey points (same area and zones as the simulation);
                    //    otherwise (another band, readings replaced or prediction) the current router simulated (rank 0)
                    beforeStats = useMeasured
                        ? RouterOptimizationService.CalculateRealStats(
                            heatmapPoints, elements, strokes, surveys, w, h, m.Scale, selectedBand, zones)
                        : candidates.FirstOrDefault(c => c.IsCurrentRouter)?.Stats;

                    // 4b. mesh plan (v2.5): main router + satellites with Simulated Annealing, on the same
                    //     calibrated model, zones and constraints; added next to the single-router positions
                    //     a mesh that cannot be built (e.g. too few possible spots) keeps the single-router
                    //     results; before v2.7 its error discarded the whole optimization
                    if (m.Mesh.IsMesh)
                    {
                        try
                        {
                            var mesh = optimizer.OptimizeMesh(m.Mesh, currentRouter?.Position,
                                                              useMeasured ? heatmapPoints : null, candidates);
                            candidates.Insert(candidates.FindIndex(c => !c.IsCurrentRouter), mesh);
                        }
                        catch (InvalidOperationException ex)
                        {
                            meshError = ex.Message;
                        }
                    }

                    // 5. heatmap of the plan selected first (mesh, or the best position); the others on click.
                    //    in prediction mode (v2.10) the placed router comes first: "what coverage do I have now"
                    var shown = candidates.FirstOrDefault(c => c.IsMesh)
                             ?? (predictive ? candidates.FirstOrDefault(c => c.IsCurrentRouter) : null)
                             ?? candidates.First(c => c.Rank == 1);
                    return (Rank: shown.Rank, Bitmap: optimizer.GenerateOptimizedHeatmap(shown.Transmitters, elements, strokes, w, h, m.Scale));
                });

                // keep the model and the snapshot for the heatmaps of the other positions
                _lastOptimizer   = optimizer;
                _lastOptContext  = (elements, strokes, w, h, m.Scale);
                _candidateHeatmaps.Clear();
                _candidateHeatmaps[shownHeatmap.Rank] = shownHeatmap.Bitmap;
                _candidateRequestId++;

                // relocation circle drawn around the current router (only when the limit was applied)
                _lastRelocationLimit = m.Constraints.MaxRelocationM is double maxM && currentRouter.HasValue
                    ? (currentRouter.Value.Position, maxM * PropagationModel.NormalizeScale(m.Scale), maxM)
                    : null;

                // 6. update the ViewModel and switch to Optimized mode
                _viewModel.OptimizedHeatmapOverlay = shownHeatmap.Bitmap;
                _viewModel.IsOptimizationDone      = true;
                _viewModel.BeforeStats             = beforeStats;
                _viewModel.CentralViewMode         = CentralViewMode.Optimized;

                // 7. initialize pan/zoom transforms and set canvas size
                SetOptimizedMapSize();
                InitializeOptimizedViewTransforms();
                DrawZones();

                // 8. publish the candidates: selects #1 (or the current router in prediction mode),
                //    which sets AfterStats and draws the markers
                _viewModel.SetOptimizationResults(candidates, shownHeatmap.Rank == 0 ? 0 : null);
                _viewModel.IsProcessing = false;

                // explain what the model learned from the measurements
                string modelInfo = calibration is { PointsUsed: > 0 } c
                    ? $"TX≈{c.TxPowerDbm:F1} dBm · n={c.PathLossExponent:F2}" +
                      (c.ExponentFitted ? "" : " (implicit)") +
                      $" · eroare model ±{c.MeanAbsErrorDb:F1} dB · " +
                      (currentRouter!.Value.IsEstimated ? "router actual estimat" : "router actual marcat")
                    : predictive && currentRouter.HasValue
                    ? $"PREDICȚIE fără măsurători: parametrii impliciți ai benzii, precizie tipică ±{RouterOptimizationService.PredictionTypicalErrorDb:F0} dB — " +
                      "adaugă 3–5 puncte de măsurare (lângă router, în camere diferite și în cea mai îndepărtată) pentru calibrare"
                    : "model necalibrat (marchează routerul pe hartă sau adaugă ≥3 măsurători)";

                // what the constraints did (v2.4)
                var notes = new List<string>();
                if (crossBand)
                    notes.Add($"calibrare transferată din măsurătorile pe {measuredBand.Label()}");
                // the readings of the selected band could not be used (v2.10, BUG-2026-041)
                if (siblingBand is WifiBand sb)
                    notes.Add($"datele pe {selectedBand.Label()} nesigure ({quality.Problem}) — routerul localizat pe {sb.Label()}, același router");
                else if (unusable)
                    notes.Add($"datele pe {selectedBand.Label()} nesigure ({quality.Problem}) — nefolosite");
                if (linkedRouter?.Network is { Standard: WifiStandard.WiFi7 } && !m.UseWifi7Mlo)
                    notes.Add("routerul e WiFi 7: bifează „Simulează router WiFi 7 (MLO)” pentru toate benzile");
                if (correction != null)
                    notes.Add($"corecție locală din {correction.PointsUsed} măsurători " +
                              $"(abatere maximă {correction.WeakerResidualDb:+0;-0} / {correction.StrongerResidualDb:+0;-0} dB)");
                if (m.Constraints.HasSpots)
                    notes.Add($"evaluate doar cele {m.Constraints.Spots.Count} locuri posibile");
                if (m.Constraints.MaxRelocationM is double lim)
                    notes.Add(currentRouter.HasValue
                        ? $"mutare maximă {lim:F0} m"
                        : "limita de mutare ignorată (routerul actual nu e cunoscut)");
                // mesh plan (v2.5): a fixed main router needs a known current router
                if (m.Mesh.IsMesh && m.Mesh.KeepMainFixed && !currentRouter.HasValue)
                    notes.Add("routerul principal nu e cunoscut, a fost plasat și el optim");
                if (meshError != null)
                    notes.Add("planul mesh nu a putut fi calculat (vezi mesajul)");
                string notesInfo = notes.Count > 0 ? $" · {string.Join(" · ", notes)}" : "";

                int recommended = candidates.Count(c => !c.IsCurrentRouter && !c.IsMesh);
                string meshInfo = candidates.FirstOrDefault(c => c.IsMesh) is { } meshPlan
                    ? $"plan mesh {meshPlan.MeshNodes.Count} noduri ({meshPlan.ScorePercent}/100) + "
                    : "";
                _viewModel.StatusMessage =
                    $"Optimizare completă [{bandLabel} · {modelInfo}{notesInfo}] · " +
                    $"{meshInfo}{recommended} poziții recomandate — click pe un router de pe hartă pentru detalii.";

                // unusable readings change what the result means: said once, clearly (v2.10)
                if (!quality.IsReliable)
                    MessageBox.Show(
                        $"Măsurătorile rețelei {ssid} pe {selectedBand.Label()} nu pot fi folosite pentru a afla unde e routerul:\n" +
                        $"{quality.Problem}.\n\n" +
                        "Windows nu reîmprospătează mereu rețelele la care laptopul nu e conectat și raportează valoarea veche.\n\n" +
                        (siblingBand is WifiBand used
                            ? $"Routerul a fost localizat și modelul calibrat pe {used.Label()} (același router, alt BSSID), apoi rezultatul a fost transferat pe {planBand.Label()}."
                            : hasPlacedRouter
                            ? "S-a folosit routerul marcat pe hartă, cu parametrii impliciți ai benzii (fără calibrare)."
                            : "Marchează routerul pe hartă (unealta Router) sau refă măsurătorile conectat la această bandă."),
                        "Măsurători nesigure", MessageBoxButton.OK, MessageBoxImage.Warning);

                // the mesh error is easy to miss in a long status line
                if (meshError != null)
                    MessageBox.Show($"Planul mesh nu a putut fi calculat:\n{meshError}\n\nPozițiile pentru un singur router sunt afișate în continuare.",
                        "Plan mesh", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                _viewModel.IsProcessing   = false;
                _viewModel.StatusMessage = $"Eroare calcul AI: {ex.Message}";
                MessageBox.Show($"Eroare la calculul poziției optime:\n{ex.Message}",
                    "Eroare AI", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        });

        WeakReferenceMessenger.Default.Register<CandidateSelectedMessage>(this, async (r, m) =>
        {
            await ShowCandidateAsync(m.Candidate);
        });

        WeakReferenceMessenger.Default.Register<RedrawZonesMessage>(this, (r, m) =>
        {
            DrawZones();
        });

        WeakReferenceMessenger.Default.Register<RequestHeatmapGenerationMessage>(this, async (r, m) =>
        {
            try
            {
                var allPoints = _viewModel.GetSurveyPoints();
                var obstacles = _viewModel.GetMapElements().ToList();
                var strokes = EditorCanvas.Strokes.Clone();

                var filteredPoints = BuildHeatmapPoints(allPoints, m.TargetSSID, m.Band);

                var heatmap = await Task.Run(() =>
                {
                    var service = new HeatmapService();
                    return service.GenerateHeatmap(filteredPoints, obstacles, strokes, m.Width, m.Height, m.Scale, m.Band);
                });

                if (heatmap != null && heatmap.CanFreeze)
                    heatmap.Freeze();

                _viewModel.HeatmapOverlay = heatmap;
                _viewModel.IsProcessing   = false;

                // regenerate the dead zone overlay if active
                if (_viewModel.IsDeadZoneOverlayActive)
                    await RegenerateDeadZoneOverlayAsync(filteredPoints, obstacles, strokes, m.Width, m.Height, m.Scale, m.Band);

                string calibrareInfo = _viewModel.IsCalibrated
                    ? $"calibrat: {_viewModel.PixelsPerMeter:F1} px/m"
                    : "necalibrat";

                _viewModel.StatusMessage =
                    $"Heatmap '{m.TargetSSID}' generat din {filteredPoints.Count} pct., " +
                    $"{obstacles.Count} obstacole ({calibrareInfo}).";
            }
            catch (Exception ex)
            {
                _viewModel.IsProcessing  = false;
                _viewModel.StatusMessage = $"Eroare heatmap: {ex.Message}";
            }
        });

        InitializeImageTransforms();

        _viewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(_viewModel.FloorPlan) && _viewModel.FloorPlan != null)
                ResetImageTransformations();

            if (e.PropertyName == nameof(_viewModel.AfterStats) && _viewModel.AfterStats != null)
                UpdateStatsBarWidths(_viewModel.AfterStats);

            if (e.PropertyName == nameof(_viewModel.CentralViewMode))
                AnimateViewTransition();
        };

        // inject access to coverage stats into DoctorPanel (for PDF export)
        DoctorPanel.GetCoverageStats = () => (_viewModel.BeforeStats, _viewModel.AfterStats);

        // give the terminal read-only access to the current visible networks
        SysadminTerminal.GetNetworks = () => _viewModel.VisibleNetworks;

        // hook into the InkCanvas stroke collection for undo/redo support
        Loaded += (_, _) =>
        {
            EditorCanvas.StrokeCollected += EditorCanvas_StrokeCollected;
            EditorCanvas.StrokeErasing   += EditorCanvas_StrokeErasing;
        };

        // Ctrl+Z / Ctrl+Y — handled via PreviewKeyDown so InkCanvas doesn't intercept them
        PreviewKeyDown += (_, e) =>
        {
            // workbench shortcuts first (v2.8): Ctrl+B / Ctrl+J / Ctrl+` / Ctrl+Shift+P / F5 ...
            if (HandleWorkbenchShortcut(e)) { e.Handled = true; return; }

            // inside a text field Ctrl+Z / Ctrl+Y belong to the text, not to the map
            if (IsTypingInTextField()) return;

            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (_viewModel.UndoCommand.CanExecute(null))
                    _viewModel.UndoCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (_viewModel.RedoCommand.CanExecute(null))
                    _viewModel.RedoCommand.Execute(null);
                e.Handled = true;
            }
        };
    }

    private void EditorCanvas_StrokeCollected(object sender, InkCanvasStrokeCollectedEventArgs e)
        => PushStrokeAddedUndo(e.Stroke);

    /// <summary>
    /// undo/redo for a wall that was added (freehand ink or straight line tool).
    /// the line tool adds its stroke from code, which does not raise StrokeCollected, so before v2.6
    /// straight walls (the default wall tool) could not be undone.
    /// </summary>
    private void PushStrokeAddedUndo(Stroke stroke)
    {
        _viewModel.PushUndoAction(
            undo: () =>
            {
                if (EditorCanvas.Strokes.Contains(stroke)) EditorCanvas.Strokes.Remove(stroke);
                _viewModel.StatusMessage = "Undo: Perete desenat eliminat.";
            },
            redo: () =>
            {
                // StrokeCollection.Add throws on a stroke that is already in the collection
                if (!EditorCanvas.Strokes.Contains(stroke)) EditorCanvas.Strokes.Add(stroke);
                _viewModel.StatusMessage = "Redo: Perete desenat readăugat.";
            });
    }

    /// <summary>
    /// undo/redo for a wall removed with the eraser (before v2.6 erasing could not be undone).
    /// </summary>
    private void EditorCanvas_StrokeErasing(object sender, InkCanvasStrokeErasingEventArgs e)
    {
        var stroke = e.Stroke;
        _viewModel.PushUndoAction(
            undo: () =>
            {
                if (!EditorCanvas.Strokes.Contains(stroke)) EditorCanvas.Strokes.Add(stroke);
                _viewModel.StatusMessage = "Undo: Perete șters readăugat.";
            },
            redo: () =>
            {
                if (EditorCanvas.Strokes.Contains(stroke)) EditorCanvas.Strokes.Remove(stroke);
                _viewModel.StatusMessage = "Redo: Perete șters din nou.";
            });
    }

    #region Image Transformations

    private void InitializeImageTransforms()
    {
        _scaleTransform = new ScaleTransform(1.0, 1.0);
        _rotateTransform = new RotateTransform(0);
        _translateTransform = new TranslateTransform(0, 0);

        _imageTransformGroup = new TransformGroup();
        _imageTransformGroup.Children.Add(_scaleTransform);
        _imageTransformGroup.Children.Add(_rotateTransform);
        _imageTransformGroup.Children.Add(_translateTransform);

        MapContent.RenderTransform = _imageTransformGroup;
        MapContent.RenderTransformOrigin = new Point(0.5, 0.5);
    }

    private void ResetImageTransformations()
    {
        _currentZoom = 1.0;
        _currentRotation = 0.0;
        _scaleTransform.ScaleX = 1.0;
        _scaleTransform.ScaleY = 1.0;
        _rotateTransform.Angle = 0;
        _translateTransform.X = 0;
        _translateTransform.Y = 0;

        if (_viewModel.FloorPlan != null)
        {
            // device-independent size (accounts for DPI scaling)
            double dpiScaleX = (_viewModel.FloorPlan.DpiX > 1 ? _viewModel.FloorPlan.DpiX : 96.0) / 96.0;  // same guard as MapWidthDip
            double dpiScaleY = (_viewModel.FloorPlan.DpiY > 1 ? _viewModel.FloorPlan.DpiY : 96.0) / 96.0;
            double w = _viewModel.FloorPlan.PixelWidth  / dpiScaleX;
            double h = _viewModel.FloorPlan.PixelHeight / dpiScaleY;

            MapCanvas.Width  = w;
            MapCanvas.Height = h;
            MapContent.Width  = w;
            MapContent.Height = h;
        }
    }

    private void MapCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_viewModel.FloorPlan == null && GridBackground.Visibility == Visibility.Collapsed) return;

        const double zoomSpeed = 0.1;
        double zoomChange = e.Delta > 0 ? zoomSpeed : -zoomSpeed;

        _currentZoom += zoomChange;
        _currentZoom = Math.Clamp(_currentZoom, 0.1, 5.0);

        _scaleTransform.ScaleX = _currentZoom;
        _scaleTransform.ScaleY = _currentZoom;

        e.Handled = true;
    }

    #endregion

    #region Map Interaction

    private void MapContent_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.FloorPlan == null && GridBackground.Visibility == Visibility.Collapsed) return;

        if (_isCalibrating)
        {
            _startPoint = e.GetPosition(MapContent);
            _calibrationLine = new Line
            {
                X1 = _startPoint.X,
                Y1 = _startPoint.Y,
                X2 = _startPoint.X,
                Y2 = _startPoint.Y,
                Stroke = Brushes.Red,
                StrokeThickness = 3,
                StrokeDashArray = new DoubleCollection { 4, 2 }
            };

            // the calibration line is placed above all layers
            Panel.SetZIndex(_calibrationLine, 100);

            MapContent.Children.Add(_calibrationLine);
            MapContent.CaptureMouse();
            e.Handled = true;
            return;
        }

        var clickPos = e.GetPosition(MapContent);
        string tool = GetActiveTool();

        switch (tool)
        {
            case "SurveyPoint":
                RecordSurveyPointAt(clickPos);
                e.Handled = true;
                break;

            case "Router":
                PlaceObstacleAtPoint(clickPos, ElementType.Router);
                e.Handled = true;
                break;

            case "ConcreteWall":
                PlaceObstacleAtPoint(clickPos, ElementType.ConcreteWall);
                e.Handled = true;
                break;

            case "BrickWall":
                PlaceObstacleAtPoint(clickPos, ElementType.BrickWall);
                e.Handled = true;
                break;

            case "WoodDoor":
                PlaceObstacleAtPoint(clickPos, ElementType.WoodDoor);
                e.Handled = true;
                break;

            case "Fridge":
                PlaceObstacleAtPoint(clickPos, ElementType.Fridge);
                e.Handled = true;
                break;

            case "TV":
                PlaceObstacleAtPoint(clickPos, ElementType.TV);
                e.Handled = true;
                break;

            case "Microwave":
                PlaceObstacleAtPoint(clickPos, ElementType.Microwave);
                e.Handled = true;
                break;

            case "ZonePriority":
            case "ZoneIgnored":
            case "ZoneForbidden":
                StartZoneDrawing(clickPos, tool switch
                {
                    "ZonePriority" => ZoneKind.Priority,
                    "ZoneIgnored"  => ZoneKind.Ignored,
                    _              => ZoneKind.Forbidden
                });
                e.Handled = true;
                break;

            case "CandidateSpot":
                _viewModel.AddCandidateSpot(clickPos);
                e.Handled = true;
                break;

            default:
                _isDragging = true;
                _lastMousePosition = e.GetPosition(MapCanvas);
                MapContent.CaptureMouse();
                e.Handled = true;
                break;
        }
    }

    private void PlaceObstacleAtPoint(Point pos, ElementType type)
    {
        var mapElement = new MapElement
        {
            Type = type,
            X = pos.X - 20,
            Y = pos.Y - 20
        };

        // v2.10: a router is linked to the network it broadcasts (Anulează = the router is not placed)
        if (type == ElementType.Router)
        {
            if (!TryEditRouterLink(mapElement)) return;
        }

        var visual = CreateIconElement(mapElement);

        Canvas.SetLeft(visual, mapElement.X);
        Canvas.SetTop(visual, mapElement.Y);

        ObjectsCanvas.Children.Add(visual);

        // RegisterMapElement also writes the status message (name + penalty)
        _viewModel.RegisterMapElementCommand.Execute(mapElement);
    }

    private void MapContent_MouseMove(object sender, MouseEventArgs e)
    {
        if (_viewModel.FloorPlan == null && GridBackground.Visibility == Visibility.Collapsed) return;

        if (_isCalibrating && _calibrationLine != null)
        {
            Point currentPos = e.GetPosition(MapContent);
            _calibrationLine.X2 = currentPos.X;
            _calibrationLine.Y2 = currentPos.Y;
            e.Handled = true;
            return;
        }

        if (_zonePreview != null)
        {
            UpdateZonePreview(e.GetPosition(MapContent));
            e.Handled = true;
            return;
        }

        if (_isDragging)
        {
            Point currentPosition = e.GetPosition(MapCanvas);
            double deltaX = currentPosition.X - _lastMousePosition.X;
            double deltaY = currentPosition.Y - _lastMousePosition.Y;

            _translateTransform.X += deltaX;
            _translateTransform.Y += deltaY;

            _lastMousePosition = currentPosition;
            e.Handled = true;
        }
    }

    private void MapContent_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isCalibrating && _calibrationLine != null)
        {
            Point endPoint = e.GetPosition(MapContent);

            MapContent.Children.Remove(_calibrationLine);
            _calibrationLine = null;
            MapContent.ReleaseMouseCapture();

            e.Handled = true;
            FinishCalibration(_startPoint, endPoint);
            return;
        }

        if (_zonePreview != null)
        {
            MapContent.ReleaseMouseCapture();
            e.Handled = true;
            FinishZoneDrawing(e.GetPosition(MapContent));
            return;
        }

        if (_isDragging)
        {
            _isDragging = false;
            MapContent.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    private void MapContent_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.FloorPlan == null && GridBackground.Visibility == Visibility.Collapsed)
            return;

        RecordSurveyPointAt(e.GetPosition(MapContent));
        e.Handled = true;
    }

    /// <summary>
    /// records a survey point and draws it. without WiFi data the view model rejects the point,
    /// so nothing is drawn (before v2.6 a gray "ghost" point appeared that was never saved).
    /// </summary>
    private void RecordSurveyPointAt(Point position)
    {
        if (_viewModel.VisibleNetworks.Count == 0)
        {
            _viewModel.RecordPointCommand.Execute(position); // shows "scan first" in the status bar
            return;
        }

        DrawSurveyPoint(position, _viewModel.VisibleNetworks.Max(n => n.SignalStrength));
        _viewModel.RecordPointCommand.Execute(position);
    }

    /// <summary>
    /// true while the user types in a text field (terminal, dialogs): map shortcuts must not fire then.
    /// </summary>
    private static bool IsTypingInTextField() =>
        Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase;

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel.FloorPlan == null && GridBackground.Visibility == Visibility.Collapsed) return;
        // typing "r" in the terminal used to rotate the map, Esc reset it or cancelled the sketch
        if (IsTypingInTextField()) return;

        if (e.Key == Key.R)
        {
            double rotationChange = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -15 : 15;
            _currentRotation += rotationChange;
            _rotateTransform.Angle = _currentRotation;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_isCalibrating)
            {
                _isCalibrating = false;
                Mouse.OverrideCursor = null;
                if (_calibrationLine != null)
                {
                    MapContent.Children.Remove(_calibrationLine);
                    _calibrationLine = null;
                }
                _viewModel.StatusMessage = "Calibrare anulata.";
            }
            else if (_zonePreview != null)
            {
                CancelZoneDrawing();
                _viewModel.StatusMessage = "Desenarea zonei a fost anulată.";
            }
            else if (DrawingOverlayUI.Visibility == Visibility.Visible)
            {
                CancelSketch_Click(sender, new RoutedEventArgs());
            }
            else
            {
                ResetImageTransformations();
            }
            e.Handled = true;
        }
    }

    #endregion

    #region Optimized View Navigation

    private void InitializeOptimizedViewTransforms()
    {
        var group = new TransformGroup();
        group.Children.Add(_optScaleTransform);
        group.Children.Add(_optTranslateTransform);
        OptimizedMapContent.RenderTransform = group;
        OptimizedMapContent.RenderTransformOrigin = new Point(0, 0);
    }

    private void SetOptimizedMapSize()
    {
        if (_viewModel.FloorPlan == null) return;
        double dpiScaleX = (_viewModel.FloorPlan.DpiX > 1 ? _viewModel.FloorPlan.DpiX : 96.0) / 96.0;  // same guard as MapWidthDip
        double dpiScaleY = (_viewModel.FloorPlan.DpiY > 1 ? _viewModel.FloorPlan.DpiY : 96.0) / 96.0;
        double w = _viewModel.FloorPlan.PixelWidth  / dpiScaleX;
        double h = _viewModel.FloorPlan.PixelHeight / dpiScaleY;
        OptimizedMapCanvas.Width  = w;
        OptimizedMapCanvas.Height = h;
        OptimizedMapContent.Width  = w;
        OptimizedMapContent.Height = h;
        // reset zoom/pan when a new optimization result arrives
        _optimizedZoom = 1.0;
        _optScaleTransform.ScaleX = 1;
        _optScaleTransform.ScaleY = 1;
        _optTranslateTransform.X  = 0;
        _optTranslateTransform.Y  = 0;
    }

    private void OptimizedMapContent_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _isOptimizedPanning = true;
        _optimizedPanStart = e.GetPosition(OptimizedMapCanvas);
        OptimizedMapContent.CaptureMouse();
        OptimizedMapContent.Cursor = Cursors.Hand;
    }

    private void OptimizedMapContent_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isOptimizedPanning) return;
        var current = e.GetPosition(OptimizedMapCanvas);
        _optTranslateTransform.X += current.X - _optimizedPanStart.X;
        _optTranslateTransform.Y += current.Y - _optimizedPanStart.Y;
        _optimizedPanStart = current;
    }

    private void OptimizedMapContent_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _isOptimizedPanning = false;
        OptimizedMapContent.ReleaseMouseCapture();
        OptimizedMapContent.Cursor = Cursors.Arrow;
    }

    private void OptimizedMapCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        double zoomChange = e.Delta > 0 ? 0.1 : -0.1;
        _optimizedZoom = Math.Clamp(_optimizedZoom + zoomChange, 0.2, 5.0);
        _optScaleTransform.ScaleX = _optimizedZoom;
        _optScaleTransform.ScaleY = _optimizedZoom;
    }

    #endregion

    #region Survey Points

    private void DrawSurveyPoint(Point position, int signalStrength)
    {
        const double dotSize = 14;
        const double outlineSize = 18;

        Brush signalColor = GetSignalColor(signalStrength);

        var outline = new Ellipse
        {
            Width = outlineSize,
            Height = outlineSize,
            Fill = Brushes.White,
            Stroke = Brushes.DarkGray,
            StrokeThickness = 1.5
        };

        var dot = new Ellipse
        {
            Width = dotSize,
            Height = dotSize,
            Fill = signalColor,
            Stroke = GetSignalStrokeColor(signalStrength),
            StrokeThickness = 2
        };

        Canvas.SetLeft(outline, position.X - outlineSize / 2);
        Canvas.SetTop(outline, position.Y - outlineSize / 2);
        Canvas.SetLeft(dot, position.X - dotSize / 2);
        Canvas.SetTop(dot, position.Y - dotSize / 2);

        SurveyPointsCanvas.Children.Add(outline);
        SurveyPointsCanvas.Children.Add(dot);

        string signalQuality = signalStrength > -50 ? "Excelent" :
                               signalStrength > -70 ? "Mediu" : "Slab";
        dot.ToolTip = $"Punct de Masurare\n" +
                      $"Coordonate: ({position.X:F0}, {position.Y:F0})\n" +
                      $"Semnal: {signalStrength} dBm ({signalQuality})";
    }

    private void RedrawSurveyPoints(IReadOnlyList<SurveyPoint> surveyPoints)
    {
        SurveyPointsCanvas.Children.Clear(); // clear any leftovers
        foreach (var point in surveyPoints)
        {
            int strongestSignal = point.DetectedNetworks.Count > 0
                ? point.DetectedNetworks.Max(n => n.SignalStrength)
                : -90;

            var position = new Point(point.X, point.Y);
            DrawSurveyPoint(position, strongestSignal);
        }
    }

    private Brush GetSignalColor(int signalStrength)
    {
        return signalStrength switch
        {
            > -50 => new SolidColorBrush(Color.FromRgb(76, 175, 80)),
            > -70 => new SolidColorBrush(Color.FromRgb(255, 193, 7)),
            _ => new SolidColorBrush(Color.FromRgb(244, 67, 54))
        };
    }

    private Brush GetSignalStrokeColor(int signalStrength)
    {
        return signalStrength switch
        {
            > -50 => new SolidColorBrush(Color.FromRgb(56, 142, 60)),
            > -70 => new SolidColorBrush(Color.FromRgb(245, 124, 0)),
            _ => new SolidColorBrush(Color.FromRgb(198, 40, 40))
        };
    }

    private void ClearVisualSurveyPoints()
    {
        SurveyPointsCanvas.Children.Clear();

        var oldIndicators = ObjectsCanvas.Children
            .OfType<FrameworkElement>()
            .Where(e => e.Tag as string == "OptimalRouter")
            .ToList();

        foreach (var old in oldIndicators)
            ObjectsCanvas.Children.Remove(old);
    }

    #endregion

    #region Map Elements (Obstacles)

    private void RedrawMapElements(IReadOnlyList<MapElement> elements)
    {
        ObjectsCanvas.Children.Clear();

        foreach (var element in elements)
        {
            var visual = CreateIconElement(element);
            Canvas.SetLeft(visual, element.X);
            Canvas.SetTop(visual, element.Y);
            ObjectsCanvas.Children.Add(visual);
        }
    }

    #endregion

    #region Drawing Mode

    private void StartDrawOverPlan_Click(object sender, RoutedEventArgs e)
    {
        DrawingOverlayUI.Visibility = Visibility.Visible;
        // the wall materials are in the sidebar since v2.8 (before: toolbox on the right)
        ShowSideBarView(ActPlan);
        Run(_viewModel.SwitchToNormalViewCommand);
        GridBackground.Visibility = Visibility.Collapsed;
        _viewModel.StatusMessage = "Mod desen: trasează linii drepte peste pereții din plan.";
        ActivateDefaultDrawTool();
        _viewModel.AdvanceWizardIfNeeded();
    }

    private void StartNewGridCanvas_Click(object sender, RoutedEventArgs e)
    {
        DrawingOverlayUI.Visibility = Visibility.Visible;
        ShowSideBarView(ActPlan);
        Run(_viewModel.SwitchToNormalViewCommand);
        EditorCanvas.Strokes.Clear();
        ObjectsCanvas.Children.Clear();
        // the obstacles leave the model too: before v2.6 they disappeared from the screen but
        // still attenuated the signal in every calculation (and undo pointed at cleared strokes)
        _viewModel.ClearMapElements();
        _viewModel.FloorPlan = null;

        MapCanvas.Width = 2000;
        MapCanvas.Height = 1500;
        MapContent.Width = 2000;
        MapContent.Height = 1500;

        GridBackground.Visibility = Visibility.Visible;
        _viewModel.PixelsPerMeter = GRID_SIZE;
        _viewModel.IsCalibrated = true;
        _viewModel.IsGridCanvasActive = true;
        _viewModel.StatusMessage = "Plan grilă nou: 1 pătrățel = 1 metru. Desenează pereții de la zero.";
        ActivateDefaultDrawTool();
        _viewModel.AdvanceWizardIfNeeded();
    }

    private void ActivateDefaultDrawTool()
    {
        if (ToolDrawWall.IsChecked != true && ToolDrawLine.IsChecked != true && ToolEraser.IsChecked != true)
            ToolDrawWall.IsChecked = true;
        else
        {
            EditorCanvas.IsHitTestVisible = true;
            _isCalibrating = false;
        }
    }

    private void StartSketch_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.FloorPlan == null && GridBackground.Visibility != Visibility.Visible)
            StartNewGridCanvas_Click(sender, e);
        else
            StartDrawOverPlan_Click(sender, e);
    }

    private void CancelSketch_Click(object sender, RoutedEventArgs e)
    {
        DrawingOverlayUI.Visibility = Visibility.Collapsed;
        GridBackground.Visibility = Visibility.Collapsed;

        // reset the canvas drawing state
        EditorCanvas.EditingMode = InkCanvasEditingMode.None;
        EditorCanvas.IsHitTestVisible = false;
        _isLineToolActive = false;

        // switch the interface back to Navigate / Move mode
        ToolPointer.IsChecked = true;

        _viewModel.StatusMessage = "Desenare anulată.";
    }

    private void SaveSketch_Click(object sender, RoutedEventArgs e)
    {
        DrawingOverlayUI.Visibility = Visibility.Collapsed;
        GridBackground.Visibility = Visibility.Collapsed;

        // stop drawing and release the mouse
        EditorCanvas.EditingMode = InkCanvasEditingMode.None;
        EditorCanvas.IsHitTestVisible = false;
        _isLineToolActive = false;

        // switch back to Navigate for safety
        ToolPointer.IsChecked = true;

        var dpiInfo = VisualTreeHelper.GetDpi(MapContent);
        int width = (int)(MapContent.ActualWidth * dpiInfo.DpiScaleX);
        int height = (int)(MapContent.ActualHeight * dpiInfo.DpiScaleY);

        if (width == 0 || height == 0) { width = 800; height = 600; }

        var rtb = new RenderTargetBitmap(
            width, height,
            dpiInfo.PixelsPerInchX, dpiInfo.PixelsPerInchY,
            PixelFormats.Pbgra32);

        var bg = new DrawingVisual();
        using (var ctx = bg.RenderOpen())
            ctx.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));

        rtb.Render(bg);
        rtb.Render(EditorCanvas);
        rtb.Render(ObjectsCanvas);
        rtb.Freeze();

        using (var stream = new System.IO.MemoryStream())
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            enc.Save(stream);
            stream.Position = 0;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            _viewModel.FloorPlan = bmp;
        }

        _viewModel.StatusMessage = "Schița setată ca plan!";

        var result = MessageBox.Show(
            "Schița a fost setată ca plan!\n\nVrei să salvezi proiectul complet acum?\n" +
            "(schiță + puncte + obstacole + calibrare)",
            "Salvare Proiect",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result == MessageBoxResult.Yes)
            CollectSketchAndSave();
    }

    private void StartCalibration_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.FloorPlan == null)
        {
            MessageBox.Show("Incarca mai intai un plan!", "Atentie");
            return;
        }

        _isCalibrating = true;
        Mouse.OverrideCursor = Cursors.Cross;
        _viewModel.StatusMessage = "MOD CALIBRARE: Tine click stanga apasat pe harta si trage o linie.";
    }

    private void SetBasicMode_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.IsExpertMode = false;
        _viewModel.IsWizardMinimized = false; // reopens the wizard when returning to Basic
        _viewModel.StatusMessage = "Mod Basic activat.";
    }

    private void SetExpertMode_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.IsExpertMode = true;
        _viewModel.StatusMessage = "Mod Expert activat — toate functiile sunt disponibile.";
    }

    #region Toolbox Handlers

    private string GetActiveTool()
    {
        if (ToolSurveyPoint?.IsChecked == true) return "SurveyPoint";
        if (ToolPointer?.IsChecked == true) return "Pointer";
        if (ToolRouter?.IsChecked == true) return "Router";
        if (ToolWallConcrete?.IsChecked == true) return "ConcreteWall";
        if (ToolWallBrick?.IsChecked == true) return "BrickWall";
        if (ToolDoorWood?.IsChecked == true) return "WoodDoor";
        if (ToolFridge?.IsChecked == true) return "Fridge";
        if (ToolTV?.IsChecked == true) return "TV";
        if (ToolMicrowave?.IsChecked == true) return "Microwave";
        if (ToolDrawWall?.IsChecked == true) return "DrawWall";
        if (ToolDrawLine?.IsChecked == true) return "DrawLine";
        if (ToolEraser?.IsChecked == true) return "Eraser";
        if (ToolZonePriority?.IsChecked == true) return "ZonePriority";
        if (ToolZoneIgnored?.IsChecked == true) return "ZoneIgnored";
        if (ToolZoneForbidden?.IsChecked == true) return "ZoneForbidden";
        if (ToolCandidateSpot?.IsChecked == true) return "CandidateSpot";
        return "SurveyPoint";
    }

    private void UpdateActiveToolLabel(string toolName)
    {
        if (ActiveToolLabel == null) return;

        // the tools act on the measured map: since v2.8 they are visible in every tab (sidebar),
        // so choosing one brings the Hartă tab to the front
        if (IsLoaded && _viewModel != null && !_viewModel.IsNormalViewActive)
            Run(_viewModel.SwitchToNormalViewCommand);

        ActiveToolLabel.Text = toolName switch
        {
            "SurveyPoint" => "Punct Masurare activ",
            "Pointer" => "Navigare / Mutare activ",
            "Router" => "Router actual activ",
            "ConcreteWall" => "Zid Beton activ  -12 dBm",
            "BrickWall" => "Caramida activa  -6 dBm",
            "WoodDoor" => "Usa Lemn activa  -3 dBm",
            "Fridge" => "Frigider activ  -15 dBm",
            "TV" => "Televizor activ  -5 dBm",
            "Microwave" => "Microunde activ  -8 dBm",
            "DrawWall" => "Desenare Perete activa",
            "DrawLine" => "Linie Dreapta activa",
            "Eraser" => "Radiera activa",
            "ZonePriority" => "Zona prioritara activa",
            "ZoneIgnored" => "Zona ignorata activa",
            "ZoneForbidden" => "Zona interzisa activa",
            "CandidateSpot" => "Loc posibil router activ",
            _ => "Unealta activa"
        };
    }

    /// <summary>
    /// the three zone tools: drag a rectangle on the plan (priority, ignored or forbidden zone).
    /// </summary>
    private void ToolZone_Checked(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        if (sender is not RadioButton rb) return;
        var tag = rb.Tag?.ToString() ?? "";
        UpdateActiveToolLabel(tag);

        _isLineToolActive = false;
        EditorCanvas.EditingMode = InkCanvasEditingMode.None;
        EditorCanvas.IsHitTestVisible = false; // release the map

        MapContent.Cursor = Cursors.Cross;
        _viewModel.StatusMessage = tag switch
        {
            "ZonePriority" => "Trage un dreptunghi peste camera unde vrei un anumit semnal (ex: birou, living).",
            "ZoneIgnored"  => "Trage un dreptunghi peste zona care nu contează (ex: balcon, garaj, curte).",
            "CandidateSpot" => "Click unde poate fi pus routerul (priză, priză de rețea, raft). Cu locuri marcate, AI-ul le evaluează doar pe ele.",
            _              => "Trage un dreptunghi peste zona unde routerul NU poate fi pus (ex: baie, exterior)."
        };
    }

    private void ToolSurveyPoint_Checked(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        UpdateActiveToolLabel("SurveyPoint");

        _isLineToolActive = false;
        EditorCanvas.EditingMode = InkCanvasEditingMode.None;
        EditorCanvas.IsHitTestVisible = false; // release the map

        MapContent.Cursor = Cursors.Cross;
        _viewModel.StatusMessage = "Click stanga pe harta pentru a plasa un punct de masurare.";
    }

    private void ToolPointer_Checked(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        UpdateActiveToolLabel("Pointer");

        _isLineToolActive = false;
        EditorCanvas.EditingMode = InkCanvasEditingMode.None;
        EditorCanvas.IsHitTestVisible = false; // release the map

        MapContent.Cursor = Cursors.Hand;
        _viewModel.StatusMessage = "Mod navigare: trage harta cu click stanga.";
    }

    private static (Color color, double thickness, string label) GetDrawingMaterial(string tag) => tag switch
    {
        "ConcreteWall" => (Color.FromRgb(47, 79, 79), 8, "Zid Beton  -12 dBm"),
        "BrickWall" => (Color.FromRgb(139, 69, 19), 5, "Caramida  -6 dBm"),
        "WoodDoor" => (Color.FromRgb(205, 133, 63), 3, "Usa Lemn  -3 dBm"),
        "Fridge" => (Color.FromRgb(0, 100, 200), 4, "Frigider  -15 dBm"),
        "Microwave" => (Color.FromRgb(200, 50, 50), 4, "Microunde  -8 dBm"),
        "TV" => (Color.FromRgb(150, 0, 200), 4, "Televizor  -5 dBm"),
        _ => (Colors.Black, 6, "Perete standard  -5 dBm")
    };

    private void ToolObstacle_Checked(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        if (sender is not RadioButton rb) return;
        var tag = rb.Tag?.ToString() ?? "";
        UpdateActiveToolLabel(tag);

        if (DrawingOverlayUI.Visibility == Visibility.Visible)
        {
            var (color, thickness, label) = GetDrawingMaterial(tag);
            SetPenAttributes(color, thickness);
            EditorCanvas.EditingMode = InkCanvasEditingMode.Ink;
            EditorCanvas.IsHitTestVisible = true;
            _isLineToolActive = false;
            _viewModel.StatusMessage = $"Material selectat: {label} (la 2.4 GHz, mai mult pe 5/6 GHz) · Deseneaza pe schita";
            return;
        }

        // normal mode: place stamp on the map
        _isLineToolActive = false;
        EditorCanvas.EditingMode = InkCanvasEditingMode.None;
        EditorCanvas.IsHitTestVisible = false; // release the map

        MapContent.Cursor = Cursors.Cross;
        string desc = tag switch
        {
            "ConcreteWall" => "Zid Beton (-12 dBm)",
            "BrickWall" => "Caramida (-6 dBm)",
            "WoodDoor" => "Usa Lemn (-3 dBm)",
            "Fridge" => "Frigider (-15 dBm)",
            "TV" => "Televizor (-5 dBm)",
            "Microwave" => "Microunde (-8 dBm)",
            "Router" => "Router Virtual",
            _ => tag
        };
        _viewModel.StatusMessage = $"Click stanga pe harta pentru a plasa: {desc}";
    }

    private void ToolDrawWall_Checked(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        UpdateActiveToolLabel("DrawWall");

        if (DrawingOverlayUI.Visibility != Visibility.Visible)
            StartSketch_Click(null!, null!);

        _isLineToolActive = false;
        _isCalibrating = false;
        EditorCanvas.EditingMode = InkCanvasEditingMode.Ink;
        EditorCanvas.IsHitTestVisible = true;
        SetPenAttributes(Colors.Black, 6);
    }

    private void ToolDrawLine_Checked(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        UpdateActiveToolLabel("DrawLine");

        if (DrawingOverlayUI.Visibility != Visibility.Visible)
            StartSketch_Click(null!, null!);

        _isLineToolActive = true;
        _isCalibrating = false;
        EditorCanvas.EditingMode = InkCanvasEditingMode.None;
        EditorCanvas.IsHitTestVisible = true;
    }

    private void ToolEraser_Checked(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        UpdateActiveToolLabel("Eraser");

        if (DrawingOverlayUI.Visibility != Visibility.Visible)
            StartSketch_Click(null!, null!);

        _isLineToolActive = false;
        _isCalibrating = false;
        EditorCanvas.EditingMode = InkCanvasEditingMode.EraseByStroke;
        EditorCanvas.IsHitTestVisible = true;
    }

    #endregion

    private void FinishCalibration(Point start, Point end)
    {
        _isCalibrating = false;
        Mouse.OverrideCursor = null;

        double pixelDistance = Math.Sqrt(Math.Pow(end.X - start.X, 2) + Math.Pow(end.Y - start.Y, 2));

        if (pixelDistance < 50)
        {
            MessageBox.Show("Linia este prea scurta. Trage o linie mai lunga pentru o precizie mai buna.",
                "Calibrare esuata", MessageBoxButton.OK, MessageBoxImage.Warning);
            _viewModel.StatusMessage = "Calibrare anulata (linie prea scurta).";
            return;
        }

        var dialog = new CalibrationDialog();
        dialog.Owner = this;

        if (dialog.ShowDialog() == true)
        {
            double realMeters = dialog.ResultMeters;
            _viewModel.PixelsPerMeter = pixelDistance / realMeters;
            _viewModel.IsCalibrated = true;

            _viewModel.StatusMessage = $"Calibrare reusita! Scara setata la: {_viewModel.PixelsPerMeter:F1} pixeli = 1 metru.";
            MessageBox.Show(
                $"Calibrare completa!\n\nDistanta de {pixelDistance:F0} pixeli a fost mapata la {realMeters} metri.\n\n" +
                $"Aplicatia stie acum ca 1 metru = {_viewModel.PixelsPerMeter:F0} pixeli.",
                "Succes", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            _viewModel.StatusMessage = "Calibrare anulata de utilizator.";
        }
    }

    #region Export PNG

    private void ExportHeatmapPng_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title  = "Exportă Heatmap ca PNG",
                Filter = "Imagini PNG|*.png",
                FileName = $"heatmap_{ReportExportService.SafeFileNamePart(_viewModel.SelectedNetwork?.SSID, "wifi")}_{DateTime.Now:yyyyMMdd_HHmm}.png"
            };

            if (dialog.ShowDialog() != true) return;

            // render MapContent (floor plan, heatmap, stamps) at actual size
            var target = MapContent;
            var renderBitmap = new RenderTargetBitmap(
                (int)target.ActualWidth, (int)target.ActualHeight,
                96, 96, PixelFormats.Pbgra32);

            target.Measure(target.RenderSize);
            target.Arrange(new Rect(target.RenderSize));
            renderBitmap.Render(target);

            using var stream = System.IO.File.Create(dialog.FileName);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(renderBitmap));
            encoder.Save(stream);

            _viewModel.StatusMessage = $"Heatmap exportat: {System.IO.Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Eroare la export:\n{ex.Message}", "Export PNG", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    #endregion

    #region Dead Zone Overlay

    private async void ToggleDeadZoneOverlay_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.IsDeadZoneOverlayActive = !_viewModel.IsDeadZoneOverlayActive;

        if (!_viewModel.IsDeadZoneOverlayActive)
        {
            _viewModel.DeadZoneOverlay = null;
            return;
        }

        if (_viewModel.HeatmapOverlay == null) return;

        if (_viewModel.FloorPlan == null || _viewModel.SelectedNetwork == null) return;

        var allPoints = _viewModel.GetSurveyPoints();
        var obstacles = _viewModel.GetMapElements().ToList();
        var strokes   = EditorCanvas.Strokes.Clone();
        var network   = _viewModel.SelectedNetwork;
        // size of the plan in DIP, the space of the survey points (the heatmap uses it too)
        int w         = _viewModel.MapWidthDip;
        int h         = _viewModel.MapHeightDip;
        double scale  = _viewModel.IsCalibrated ? _viewModel.PixelsPerMeter : PropagationModel.DefaultPixelsPerMeter;

        var filteredPoints = BuildHeatmapPoints(allPoints, network.SSID, network.Band);

        await RegenerateDeadZoneOverlayAsync(filteredPoints, obstacles, strokes, w, h, scale, network.Band);
    }

    private async Task RegenerateDeadZoneOverlayAsync(
        List<HeatmapPoint> points,
        List<MapElement> obstacles,
        System.Windows.Ink.StrokeCollection strokes,
        int w, int h, double scale, WifiBand band)
    {
        double threshold = _viewModel.DeadZoneThreshold;
        var overlay = await Task.Run(() =>
        {
            var svc = new HeatmapService();
            return svc.GenerateDeadZoneOverlay(
                points, obstacles, strokes, w, h, scale,
                threshold, band);
        });
        _viewModel.DeadZoneOverlay = overlay;
    }

    /// <summary>
    /// converts the survey points into heatmap points for one network on one band.
    /// a point where the network was not detected counts as -100 dBm (no signal there),
    /// the same rule for the heatmap, the dead zone overlay and the "Before" statistics.
    /// </summary>
    private static List<HeatmapPoint> BuildHeatmapPoints(
        IEnumerable<SurveyPoint> surveyPoints, string? ssid, WifiBand band) =>
        surveyPoints
            .Select(p => new HeatmapPoint(p.X, p.Y, p.SignalFor(ssid, band) ?? -100))
            .ToList();

    #endregion

    #region Workbench (v2.8 — VS Code style layout)

    // the old hover "Vizualizare" dropdown was replaced by editor tabs, the menu bar and the command palette.
    // everything below is pure view state (sidebar / panel sizes, palette), so it stays in the code-behind.

    private double _sideBarWidth = 350;
    private double _panelHeight  = 260;
    private bool   _panelMaximized;

    private sealed record PaletteCommand(string Category, string Title, string Gesture, Action Run)
    {
        public string SearchText { get; } = NormalizeForSearch(Category + " " + Title);
    }

    private List<PaletteCommand>? _paletteCommands;

    // ── title bar ──

    private void TitleMinimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void TitleMaximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void TitleClose_Click(object sender, RoutedEventArgs e) => Close();

    private void MenuExit_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// a maximized window without the system frame overhangs the screen by the resize border;
    /// the root border is inset by that amount so the title bar and status bar stay visible
    /// </summary>
    private void Window_StateChanged(object? sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        var t = SystemParameters.WindowResizeBorderThickness;
        RootBorder.Margin          = max ? new Thickness(t.Left + 4, t.Top + 4, t.Right + 4, t.Bottom + 4) : new Thickness(0);
        RootBorder.BorderThickness = max ? new Thickness(0) : new Thickness(1);
        MaximizeButton.Content     = max ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip     = max ? "Restaurează" : "Maximizează";
    }

    // ── activity bar + primary sidebar ──

    private bool IsSideBarVisible => SideBar.Visibility == Visibility.Visible;

    /// <summary>
    /// clicking the active activity-bar icon hides the sidebar, clicking any icon shows it (like VS Code)
    /// </summary>
    private void ActivityButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not RadioButton rb) return;

        if (rb.IsChecked == true && IsSideBarVisible)
        {
            ShowSideBar(false);
            e.Handled = true;
        }
        else
        {
            ShowSideBar(true);
        }
    }

    private void ShowSideBar(bool show)
    {
        if (!show && IsSideBarVisible && SideBarColumn.ActualWidth > 120)
            _sideBarWidth = SideBarColumn.ActualWidth;

        SideBar.Visibility         = show ? Visibility.Visible : Visibility.Collapsed;
        SideBarSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SideBarColumn.Width        = new GridLength(show ? _sideBarWidth : 0);
    }

    /// <summary>
    /// opens a sidebar view from code (status bar, palette)
    /// </summary>
    private void ShowSideBarView(RadioButton activityButton)
    {
        activityButton.IsChecked = true;
        ShowSideBar(true);
    }

    private void SideBarSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        // dragged almost closed → hide it, as VS Code does
        if (SideBarColumn.ActualWidth < 120) ShowSideBar(false);
        else _sideBarWidth = SideBarColumn.ActualWidth;
    }

    private void MenuToggleSidebar_Click(object sender, RoutedEventArgs e) => ShowSideBar(!IsSideBarVisible);

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        }
    }

    // ── bottom panel (terminal / log) ──

    private bool IsPanelVisible => PanelRow.Height.Value > 0;

    private void ShowPanel(bool show)
    {
        if (!show && IsPanelVisible && PanelRow.ActualHeight > 60 && !_panelMaximized)
            _panelHeight = PanelRow.ActualHeight;

        _panelMaximized          = false;
        PanelRow.Height          = new GridLength(show ? _panelHeight : 0);
        PanelSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenTerminalPanel()
    {
        PanelTabTerminal.IsChecked = true;
        ShowPanel(true);
        _viewModel.StatusMessage = "Network Terminal — type 'help' for available commands.";
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => SysadminTerminal.InputBox.Focus());
    }

    private void OpenLogPanel()
    {
        PanelTabLog.IsChecked = true;
        ShowPanel(true);
        if (LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
    }

    private void MenuTogglePanel_Click(object sender, RoutedEventArgs e) => ShowPanel(!IsPanelVisible);
    private void MenuOpenTerminal_Click(object sender, RoutedEventArgs e) => OpenTerminalPanel();
    private void MenuOpenLog_Click(object sender, RoutedEventArgs e) => OpenLogPanel();
    private void PanelClose_Click(object sender, RoutedEventArgs e) => ShowPanel(false);
    private void ClearLog_Click(object sender, RoutedEventArgs e) => _viewModel.StatusLog.Clear();

    private void PanelMaximize_Click(object sender, RoutedEventArgs e)
    {
        if (!IsPanelVisible) { ShowPanel(true); return; }

        if (_panelMaximized)
        {
            _panelMaximized = false;
            PanelRow.Height = new GridLength(_panelHeight);
        }
        else
        {
            _panelHeight    = PanelRow.ActualHeight;
            _panelMaximized = true;
            // leave the minimum height of the editor row visible
            var editorGrid  = (Grid)PanelRow.Parent;
            PanelRow.Height = new GridLength(Math.Max(_panelHeight, editorGrid.ActualHeight - 35 - 24 - 140));
        }
    }

    private void PanelSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _panelMaximized = false;
        if (PanelRow.ActualHeight < 60) ShowPanel(false);
        else _panelHeight = PanelRow.ActualHeight;
    }

    // ── status bar ──

    private void StatusNetwork_Click(object sender, RoutedEventArgs e) => ShowSideBarView(ActNetworks);
    private void StatusPoints_Click(object sender, RoutedEventArgs e)  => ShowSideBarView(ActPlan);

    private void StatusMode_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsExpertMode) SetBasicMode_Click(sender, e);
        else SetExpertMode_Click(sender, e);
    }

    private void MenuResetMapView_Click(object sender, RoutedEventArgs e) => ResetImageTransformations();

    private void MenuShortcuts_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "Ctrl+Shift+P / F1   Paletă de comenzi\n" +
            "Ctrl+B              Comută bara laterală\n" +
            "Ctrl+J              Comută panoul de jos\n" +
            "Ctrl+`              Terminal de rețea\n" +
            "Ctrl+1 / 2 / 3      Hartă / Hartă optimizată / Doctor WiFi\n" +
            "Ctrl+S / Ctrl+O     Salvează / deschide proiect\n" +
            "Ctrl+Z / Ctrl+Y     Anulează / refă\n" +
            "F5                  Scanează rețelele\n" +
            "F6                  Poziție optimă router (AI)\n\n" +
            "Pe hartă: scroll = zoom, drag = mutare, R / Shift+R = rotire, Esc = resetare poziție",
            "Scurtături tastatură", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void MenuAbout_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "WiFi Signal Optimizer v2.8\n\n" +
            "Audit și optimizare a acoperirii WiFi: heatmap din măsurători, poziția optimă a routerului " +
            "(AI multi-criteriu, mesh cu Simulated Annealing), Doctor WiFi (K-Means) și terminal de rețea.\n\n" +
            "Proiect de licență.",
            "Despre", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ── command palette (Ctrl+Shift+P) ──

    private static void Run(ICommand command)
    {
        if (command.CanExecute(null)) command.Execute(null);
    }

    private List<PaletteCommand> BuildPaletteCommands() =>
    [
        new("Fișier: ",      "Încarcă plan (imagine)",            "",             () => Run(_viewModel.LoadMapCommand)),
        new("Fișier: ",      "Plan grilă nou",                    "",             () => StartNewGridCanvas_Click(this, new RoutedEventArgs())),
        new("Fișier: ",      "Deschide proiect",                  "Ctrl+O",       () => Run(_viewModel.LoadProjectCommand)),
        new("Fișier: ",      "Salvează proiect",                  "Ctrl+S",       () => Run(_viewModel.SaveProjectCommand)),
        new("Fișier: ",      "Exportă heatmap PNG",               "",             () => ExportHeatmapPng_Click(this, new RoutedEventArgs())),
        new("Fișier: ",      "Exportă raport optimizare PDF",     "",             () => Run(_viewModel.ExportOptimizationReportCommand)),
        new("Editare: ",     "Anulează",                          "Ctrl+Z",       () => Run(_viewModel.UndoCommand)),
        new("Editare: ",     "Refă",                              "Ctrl+Y",       () => Run(_viewModel.RedoCommand)),
        new("Editare: ",     "Desenează pereți peste plan",       "",             () => StartDrawOverPlan_Click(this, new RoutedEventArgs())),
        new("Editare: ",     "Calibrează scara",                  "",             () => StartCalibration_Click(this, new RoutedEventArgs())),
        new("Editare: ",     "Șterge toate punctele",             "",             () => Run(_viewModel.ClearSurveyPointsCommand)),
        new("Editare: ",     "Reset complet",                     "",             () => Run(_viewModel.ResetAllCommand)),
        new("Vizualizare: ", "Hartă",                             "Ctrl+1",       () => Run(_viewModel.SwitchToNormalViewCommand)),
        new("Vizualizare: ", "Hartă optimizată",                  "Ctrl+2",       () => Run(_viewModel.SwitchToOptimizedViewCommand)),
        new("Vizualizare: ", "Doctor WiFi",                       "Ctrl+3",       () => Run(_viewModel.SwitchToDoctorViewCommand)),
        new("Vizualizare: ", "Comută bara laterală",              "Ctrl+B",       () => ShowSideBar(!IsSideBarVisible)),
        new("Vizualizare: ", "Comută panoul de jos",              "Ctrl+J",       () => ShowPanel(!IsPanelVisible)),
        new("Vizualizare: ", "Terminal de rețea",                 "Ctrl+`",       OpenTerminalPanel),
        new("Vizualizare: ", "Jurnal",                            "",             OpenLogPanel),
        new("Vizualizare: ", "Rețele Wi-Fi (bara laterală)",      "",             () => ShowSideBarView(ActNetworks)),
        new("Vizualizare: ", "Plan și unelte (bara laterală)",    "",             () => ShowSideBarView(ActPlan)),
        new("Vizualizare: ", "Optimizare AI (bara laterală)",     "",             () => ShowSideBarView(ActOptimize)),
        new("Vizualizare: ", "Proiect (bara laterală)",           "",             () => ShowSideBarView(ActProject)),
        new("Vizualizare: ", "Zone moarte (overlay pornit / oprit)", "",          () => ToggleDeadZoneOverlay_Click(this, new RoutedEventArgs())),
        new("Vizualizare: ", "Resetează poziția hărții",          "Esc",          ResetImageTransformations),
        new("Rețea: ",       "Scanează rețelele",                 "F5",           () => Run(_viewModel.ScanCommand)),
        new("Rețea: ",       "Pornește / oprește Auto-Scan",      "",             () => Run(_viewModel.ToggleAutoScanCommand)),
        new("Rețea: ",       "Diagnostichează rețeaua (Doctor)",  "",             () => Run(_viewModel.AnalyzeNetworkCommand)),
        new("Analiză: ",     "Generează heatmap",                 "",             () => Run(_viewModel.GenerateHeatmapCommand)),
        new("Analiză: ",     "Poziție optimă router (AI)",        "F6",           () => Run(_viewModel.CalculateOptimalRouterCommand)),
        new("Ajutor: ",      "Ghid pentru începători",            "",             () => SetBasicMode_Click(this, new RoutedEventArgs())),
        new("Ajutor: ",      "Mod Expert",                        "",             () => SetExpertMode_Click(this, new RoutedEventArgs())),
        new("Ajutor: ",      "Scurtături tastatură",              "",             () => MenuShortcuts_Click(this, new RoutedEventArgs())),
    ];

    /// <summary>
    /// lowercase without diacritics, so "salveaza" finds "Salvează"
    /// </summary>
    private static string NormalizeForSearch(string text)
    {
        var decomposed = text.Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    private void OpenCommandPalette()
    {
        _paletteCommands ??= BuildPaletteCommands();
        PaletteInput.Text = "";
        FilterPalette();
        PalettePopup.IsOpen = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => PaletteInput.Focus());
    }

    private void FilterPalette()
    {
        if (_paletteCommands == null) return;

        // 1. every word typed must appear in "category title"
        var words = NormalizeForSearch(PaletteInput.Text)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = _paletteCommands.Where(c => words.All(w => c.SearchText.Contains(w))).ToList();

        // 2. show them, first one selected (Enter runs it)
        PaletteList.ItemsSource = matches;
        if (matches.Count > 0) PaletteList.SelectedIndex = 0;
    }

    private void RunSelectedPaletteCommand()
    {
        if (PaletteList.SelectedItem is not PaletteCommand command) return;
        PalettePopup.IsOpen = false;
        // run after the popup closed, so dialogs opened by the command get the focus
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, command.Run);
    }

    private void MenuCommandPalette_Click(object sender, RoutedEventArgs e) => OpenCommandPalette();
    private void CommandCenter_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => OpenCommandPalette();
    private void PaletteInput_TextChanged(object sender, TextChangedEventArgs e) => FilterPalette();
    private void PaletteList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => RunSelectedPaletteCommand();
    private void PalettePopup_Closed(object? sender, EventArgs e) => PaletteInput.Text = "";

    private void PaletteInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        int count = PaletteList.Items.Count;
        switch (e.Key)
        {
            case Key.Down when count > 0:
                PaletteList.SelectedIndex = (PaletteList.SelectedIndex + 1) % count;
                PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                e.Handled = true;
                break;
            case Key.Up when count > 0:
                PaletteList.SelectedIndex = (PaletteList.SelectedIndex - 1 + count) % count;
                PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
                RunSelectedPaletteCommand();
                e.Handled = true;
                break;
            case Key.Escape:
                PalettePopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// workbench shortcuts (VS Code style). they work everywhere, also while typing in the terminal,
    /// because none of them is a plain letter. returns true when the key was handled.
    /// </summary>
    private bool HandleWorkbenchShortcut(KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var key  = e.Key == Key.System ? e.SystemKey : e.Key;

        if ((key == Key.P && mods == (ModifierKeys.Control | ModifierKeys.Shift)) || (key == Key.F1 && mods == ModifierKeys.None))
        {
            if (PalettePopup.IsOpen) PalettePopup.IsOpen = false; else OpenCommandPalette();
            return true;
        }
        if (mods == ModifierKeys.Control)
        {
            switch (key)
            {
                case Key.B:    ShowSideBar(!IsSideBarVisible); return true;
                case Key.J:    ShowPanel(!IsPanelVisible);     return true;
                case Key.Oem3:                                       // the ` key
                    if (IsPanelVisible && PanelTabTerminal.IsChecked == true) ShowPanel(false);
                    else OpenTerminalPanel();
                    return true;
                case Key.D1:   Run(_viewModel.SwitchToNormalViewCommand);    return true;
                case Key.D2:   Run(_viewModel.SwitchToOptimizedViewCommand); return true;
                case Key.D3:   Run(_viewModel.SwitchToDoctorViewCommand);    return true;
                case Key.S:    Run(_viewModel.SaveProjectCommand);           return true;
                case Key.O:    Run(_viewModel.LoadProjectCommand);           return true;
            }
        }
        if (mods == ModifierKeys.None)
        {
            switch (key)
            {
                case Key.F5: Run(_viewModel.ScanCommand);                   return true;
                case Key.F6: Run(_viewModel.CalculateOptimalRouterCommand); return true;
            }
        }
        return false;
    }

    #endregion

    private void SetPenAttributes(Color color, double thickness)
    {
        var attributes = new DrawingAttributes
        {
            Color = color,
            Width = thickness,
            Height = thickness,
            FitToCurve = false,
            IgnorePressure = true
        };
        EditorCanvas.DefaultDrawingAttributes = attributes;
    }

    private Point SnapToGrid(Point original)
    {
        double snappedX = Math.Round(original.X / GRID_SIZE) * GRID_SIZE;
        double snappedY = Math.Round(original.Y / GRID_SIZE) * GRID_SIZE;
        return new Point(snappedX, snappedY);
    }

    private void EditorCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isLineToolActive && !_isCalibrating)
            return;

        _isDrawingLine = true;

        Point rawPoint = e.GetPosition(EditorCanvas);
        _startPoint = _isCalibrating ? rawPoint : SnapToGrid(rawPoint);

        PreviewLine.X1 = _startPoint.X;
        PreviewLine.Y1 = _startPoint.Y;
        PreviewLine.X2 = _startPoint.X;
        PreviewLine.Y2 = _startPoint.Y;
        PreviewLine.Visibility = Visibility.Visible;

        EditorCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void EditorCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDrawingLine) return;

        Point currentRaw = e.GetPosition(EditorCanvas);
        Point target = _isCalibrating ? currentRaw : SnapToGrid(currentRaw);

        PreviewLine.X2 = target.X;
        PreviewLine.Y2 = target.Y;
    }

    private void EditorCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDrawingLine) return;

        _isDrawingLine = false;
        PreviewLine.Visibility = Visibility.Collapsed;
        EditorCanvas.ReleaseMouseCapture();

        Point endPoint = new Point(PreviewLine.X2, PreviewLine.Y2);

        if (_startPoint == endPoint) return;

        if (_isCalibrating)
        {
            FinishCalibration(_startPoint, endPoint);
            return;
        }

        var stylusPointCollection = new StylusPointCollection();
        stylusPointCollection.Add(new StylusPoint(_startPoint.X, _startPoint.Y));
        stylusPointCollection.Add(new StylusPoint(endPoint.X, endPoint.Y));

        var stroke = new Stroke(stylusPointCollection)
        {
            DrawingAttributes = EditorCanvas.DefaultDrawingAttributes.Clone()
        };
        EditorCanvas.Strokes.Add(stroke);
        PushStrokeAddedUndo(stroke);
    }

    #region Stamp Objects (Router, Fridge, etc.)

    /// <summary>
    /// maps ElementType to (icon kind, color) for PackIconMaterial.
    /// </summary>
    private static (PackIconMaterialKind kind, Color color) GetIconForType(ElementType type) => type switch
    {
        ElementType.Router => (PackIconMaterialKind.RouterWireless, Color.FromRgb(59, 130, 246)),
        ElementType.Fridge => (PackIconMaterialKind.Fridge, Color.FromRgb(0, 100, 200)),
        ElementType.Microwave => (PackIconMaterialKind.Microwave, Color.FromRgb(200, 50, 50)),
        ElementType.ConcreteWall => (PackIconMaterialKind.Wall, Color.FromRgb(120, 120, 120)),
        ElementType.BrickWall => (PackIconMaterialKind.Wall, Color.FromRgb(139, 69, 19)),
        ElementType.WoodDoor => (PackIconMaterialKind.DoorOpen, Color.FromRgb(205, 133, 63)),
        ElementType.TV => (PackIconMaterialKind.Television, Color.FromRgb(150, 0, 200)),
        _ => (PackIconMaterialKind.CubeOutline, Color.FromRgb(180, 180, 180))
    };

    /// <summary>
    /// creates the visual element with PackIconMaterial for an obstacle.
    /// the Tag keeps the MapElement itself, so dragging the icon moves that element in the model
    /// (before v2.6 the drag registered a second element and left the old one in place).
    /// </summary>
    private Border CreateIconElement(MapElement mapElement)
    {
        var type = mapElement.Type;
        var (kind, color) = GetIconForType(type);

        var icon = new PackIconMaterial
        {
            Kind = kind,
            Width = 20,
            Height = 20,
            Foreground = new SolidColorBrush(color),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var border = new Border
        {
            Width = 40,
            Height = 40,
            Background = new SolidColorBrush(Color.FromArgb(180, 30, 30, 30)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(200, 0, 122, 204)),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(6),
            Child = icon,
            Cursor = Cursors.Hand,
            Tag = mapElement,
            ToolTip = $"{type}  (-{mapElement.SignalPenalty} dBm)"
        };

        border.MouseLeftButtonDown += Element_MouseDown;
        border.MouseLeftButtonUp += Element_MouseUp;
        border.MouseMove += Element_MouseMove;

        // v2.10: the router shows its network; right click changes it
        if (type == ElementType.Router)
        {
            border.ToolTip = RouterToolTip(mapElement);
            border.MouseRightButtonDown += RouterIcon_MouseRightButtonDown;
        }

        return border;
    }

    private static string RouterToolTip(MapElement router) =>
        router.Network is { } link
            ? $"Router · {link.Summary}\nClick dreapta: schimbă rețeaua"
            : "Router fără rețea (folosit pentru rețeaua selectată)\nClick dreapta: alege rețeaua";

    /// <summary>
    /// right click on a router icon: choose its network again. handled here so the map
    /// does not also record a survey point (right click on the map = survey point).
    /// </summary>
    private void RouterIcon_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not Border { Tag: MapElement router } border) return;

        if (TryEditRouterLink(router))
        {
            border.ToolTip = RouterToolTip(router);
            _viewModel.StatusMessage = router.Network is { } link
                ? $"Router legat de rețeaua {link.Summary}."
                : "Router fără rețea: folosit ca router actual pentru rețeaua selectată.";
        }
    }

    /// <summary>
    /// opens the router dialog on the networks of the last scan and of the survey points;
    /// false when the user cancels (the link is left unchanged).
    /// </summary>
    private bool TryEditRouterLink(MapElement router)
    {
        var networks = _viewModel.VisibleNetworks
            .Concat(_viewModel.GetSurveyPoints().SelectMany(p => p.DetectedNetworks))
            .ToList();

        var dialog = new RouterLinkDialog(networks, router.Network) { Owner = this };
        if (dialog.ShowDialog() != true) return false;

        router.Network = dialog.Result;
        return true;
    }

    private void Element_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        _draggedImage = fe;
        _isDraggingElement = true;
        _dragOffset = e.GetPosition(_draggedImage);
        _dragStart  = new Point(Canvas.GetLeft(fe), Canvas.GetTop(fe));
        _draggedImage.CaptureMouse();
        e.Handled = true;
    }

    private void Element_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isDraggingElement && _draggedImage != null)
        {
            Point currentPos = e.GetPosition(ObjectsCanvas);
            Canvas.SetLeft(_draggedImage, currentPos.X - _dragOffset.X);
            Canvas.SetTop(_draggedImage, currentPos.Y - _dragOffset.Y);
            e.Handled = true;
        }
    }

    private void Element_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingElement && _draggedImage != null)
        {
            _isDraggingElement = false;
            _draggedImage.ReleaseMouseCapture();

            // 1. a click without movement changes nothing (before v2.6 it duplicated the obstacle)
            var finalPos = new Point(Canvas.GetLeft(_draggedImage), Canvas.GetTop(_draggedImage));
            if (_draggedImage.Tag is MapElement mapElement && (finalPos - _dragStart).Length >= 1)
            {
                // 2. move the existing element in the model (undoable)
                _viewModel.MoveMapElement(mapElement, _dragStart, finalPos);
            }

            _draggedImage = null;
            e.Handled = true;
        }
    }

    #endregion

    #region Optimization Zones & Candidates

    // colors of the three zone kinds (priority = accent blue, ignored = gray, forbidden = red)
    private static Color ZoneColor(ZoneKind kind) => kind switch
    {
        ZoneKind.Priority => Color.FromRgb(0x3B, 0x82, 0xF6),
        ZoneKind.Ignored  => Color.FromRgb(0x8A, 0x8A, 0x9A),
        _                 => Color.FromRgb(0xEF, 0x44, 0x44)
    };

    private void StartZoneDrawing(Point start, ZoneKind kind)
    {
        var color = ZoneColor(kind);
        _zoneStart    = start;
        _zoneDrawKind = kind;
        _zonePreview  = new Rectangle
        {
            Width = 0, Height = 0,
            Fill = new SolidColorBrush(Color.FromArgb(50, color.R, color.G, color.B)),
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 4, 2 }
        };
        Canvas.SetLeft(_zonePreview, start.X);
        Canvas.SetTop(_zonePreview, start.Y);
        ZonesCanvas.Children.Add(_zonePreview);
        MapContent.CaptureMouse();
    }

    private void UpdateZonePreview(Point current)
    {
        if (_zonePreview == null) return;
        var rect = new Rect(_zoneStart, current);
        Canvas.SetLeft(_zonePreview, rect.X);
        Canvas.SetTop(_zonePreview, rect.Y);
        _zonePreview.Width  = rect.Width;
        _zonePreview.Height = rect.Height;
    }

    private void CancelZoneDrawing()
    {
        if (_zonePreview != null)
            ZonesCanvas.Children.Remove(_zonePreview);
        _zonePreview  = null;
        _zoneDrawKind = null;
        MapContent.ReleaseMouseCapture();
    }

    /// <summary>
    /// ends the rectangle drag: priority zones open the requirement dialog,
    /// ignored and forbidden zones are added directly with an automatic name.
    /// </summary>
    private void FinishZoneDrawing(Point end)
    {
        var kind = _zoneDrawKind ?? ZoneKind.Priority;
        CancelZoneDrawing();

        // 1. clamp to the plan and reject accidental clicks (a zone must be at least ~0.5 m wide)
        var rect = new Rect(_zoneStart, end);
        if (MapContent.ActualWidth > 0 && MapContent.ActualHeight > 0)
            rect.Intersect(new Rect(0, 0, MapContent.ActualWidth, MapContent.ActualHeight));

        double ppm = _viewModel.IsCalibrated ? _viewModel.PixelsPerMeter : PropagationModel.DefaultPixelsPerMeter;
        double minSize = Math.Max(10, 0.5 * ppm);
        if (rect.IsEmpty || rect.Width < minSize || rect.Height < minSize)
        {
            _viewModel.StatusMessage = "Zona e prea mică. Ține apăsat click stânga și trage un dreptunghi peste cameră.";
            return;
        }

        var zone = new OptimizationZone
        {
            Name   = _viewModel.NextZoneName(kind),
            Kind   = kind,
            X      = rect.X,
            Y      = rect.Y,
            Width  = rect.Width,
            Height = rect.Height
        };

        // 2. priority zones: ask for the name, the type of use (signal target) and the importance
        if (kind == ZoneKind.Priority)
        {
            var dialog = new ZoneDialog(zone.Name) { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                _viewModel.StatusMessage = "Zona prioritară nu a fost adăugată.";
                return;
            }
            zone.Name       = dialog.ResultName;
            zone.PresetName = dialog.ResultPreset.Name;
            zone.TargetDbm  = dialog.ResultPreset.TargetDbm;
            zone.Importance = dialog.ResultImportance;
        }

        _viewModel.AddZone(zone);
    }

    /// <summary>
    /// redraws the zones on the editing map and on the Optimized map.
    /// </summary>
    private void DrawZones()
    {
        ZonesCanvas.Children.Clear();
        OptimizedZonesCanvas.Children.Clear();

        foreach (var zone in _viewModel.OptimizationZones)
        {
            foreach (var visual in CreateZoneVisuals(zone))
                ZonesCanvas.Children.Add(visual);
            foreach (var visual in CreateZoneVisuals(zone))
                OptimizedZonesCanvas.Children.Add(visual);
        }

        // possible router spots (v2.4) on top of the zones
        foreach (var spot in _viewModel.CandidateSpots)
        {
            ZonesCanvas.Children.Add(CreateSpotVisual(spot));
            OptimizedZonesCanvas.Children.Add(CreateSpotVisual(spot));
        }
    }

    /// <summary>
    /// marker of a possible router spot: small amber circle with a power plug + its name.
    /// </summary>
    private static UIElement CreateSpotVisual(CandidateSpot spot)
    {
        var amber = Color.FromRgb(0xF5, 0x9E, 0x0B);
        var root  = new Canvas { Width = 0, Height = 0, IsHitTestVisible = false };

        var circle = new Ellipse
        {
            Width = 18, Height = 18,
            Fill = new SolidColorBrush(Color.FromArgb(200, 0x15, 0x15, 0x18)),
            Stroke = new SolidColorBrush(amber),
            StrokeThickness = 2
        };
        Canvas.SetLeft(circle, -9);
        Canvas.SetTop(circle, -9);
        root.Children.Add(circle);

        var icon = new PackIconMaterial
        {
            Kind = PackIconMaterialKind.PowerPlug,
            Width = 10, Height = 10,
            Foreground = new SolidColorBrush(amber)
        };
        Canvas.SetLeft(icon, -5);
        Canvas.SetTop(icon, -5);
        root.Children.Add(icon);

        var label = new TextBlock
        {
            Text = spot.Name,
            FontSize = 9, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(amber),
            Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)),
            Padding = new Thickness(3, 0, 3, 0)
        };
        Canvas.SetLeft(label, 11);
        Canvas.SetTop(label, -7);
        root.Children.Add(label);

        Canvas.SetLeft(root, spot.X);
        Canvas.SetTop(root, spot.Y);
        return root;
    }

    private static IEnumerable<UIElement> CreateZoneVisuals(OptimizationZone zone)
    {
        var color = ZoneColor(zone.Kind);

        var rect = new Rectangle
        {
            Width = zone.Width, Height = zone.Height,
            Fill = new SolidColorBrush(Color.FromArgb(zone.Kind == ZoneKind.Ignored ? (byte)60 : (byte)45, color.R, color.G, color.B)),
            Stroke = new SolidColorBrush(Color.FromArgb(220, color.R, color.G, color.B)),
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 5, 3 }
        };
        Canvas.SetLeft(rect, zone.X);
        Canvas.SetTop(rect, zone.Y);
        yield return rect;

        string text = zone.Kind switch
        {
            ZoneKind.Priority => $"{zone.Name} · ≥{zone.TargetDbm:F0} dBm",
            ZoneKind.Ignored  => $"{zone.Name} · ignorată",
            _                 => $"{zone.Name} · fără router"
        };
        var label = new TextBlock
        {
            Text = text,
            FontSize = 9, FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(200, color.R, color.G, color.B)),
            Padding = new Thickness(4, 1, 4, 1),
            MaxWidth = Math.Max(60, zone.Width),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Canvas.SetLeft(label, zone.X);
        Canvas.SetTop(label, zone.Y);
        yield return label;
    }

    /// <summary>
    /// shows one candidate in the Optimized view: markers, then its heatmap
    /// (from the cache, or generated in the background with the model of the last optimization).
    /// </summary>
    private async Task ShowCandidateAsync(RouterCandidate candidate)
    {
        DrawCandidateMarkers();

        string summary = $"{candidate.Title}: scor {candidate.ScorePercent}/100 · " +
                         $"acoperire {candidate.Stats.CoveragePercent:F0}% · " +
                         $"cel mai slab punct {candidate.WeakestSignal:F0} dBm";

        // 1. cached heatmap (the best recommendation is generated together with the optimization)
        if (_candidateHeatmaps.TryGetValue(candidate.Rank, out var cached))
        {
            _viewModel.OptimizedHeatmapOverlay = cached;
            _viewModel.StatusMessage = summary;
            return;
        }

        if (_lastOptimizer == null || _lastOptContext == null) return;

        // 2. generate it; a newer click makes this result obsolete (request id)
        int requestId  = ++_candidateRequestId;
        var optimizer  = _lastOptimizer;
        var ctx        = _lastOptContext.Value;

        _viewModel.IsProcessing      = true;
        _viewModel.ProcessingMessage = $"Heatmap · {candidate.Title}";
        try
        {
            var bmp = await Task.Run(() =>
                optimizer.GenerateOptimizedHeatmap(candidate.Transmitters, ctx.Elements, ctx.Strokes, ctx.W, ctx.H, ctx.Scale));

            if (requestId != _candidateRequestId) return;

            _candidateHeatmaps[candidate.Rank] = bmp;
            if (_viewModel.SelectedCandidate == candidate)
            {
                _viewModel.OptimizedHeatmapOverlay = bmp;
                _viewModel.StatusMessage = summary;
            }
        }
        catch (Exception ex)
        {
            if (requestId == _candidateRequestId)
                _viewModel.StatusMessage = $"Eroare heatmap poziție: {ex.Message}";
        }
        finally
        {
            if (requestId == _candidateRequestId)
                _viewModel.IsProcessing = false;
        }
    }

    /// <summary>
    /// draws all router positions on the Optimized map: the selected one opaque (green),
    /// the other recommendations semi-transparent with their rank, the current router in gray.
    /// every marker is clickable and selects its position.
    /// </summary>
    private void DrawCandidateMarkers()
    {
        if (OptimizedObjectsCanvas == null) return;
        OptimizedObjectsCanvas.Children.Clear();

        var selected = _viewModel.SelectedCandidate;
        var current  = _viewModel.RouterCandidates.FirstOrDefault(c => c.IsCurrentRouter);

        // 0. allowed relocation area around the current router (v2.4)
        if (_lastRelocationLimit is var (center, radiusPx, radiusM))
        {
            var circle = new Ellipse
            {
                Width = radiusPx * 2, Height = radiusPx * 2,
                Fill = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)),
                Stroke = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)),
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 6, 4 },
                IsHitTestVisible = false
            };
            Canvas.SetLeft(circle, center.X - radiusPx);
            Canvas.SetTop(circle, center.Y - radiusPx);
            OptimizedObjectsCanvas.Children.Add(circle);

            var radiusLabel = new TextBlock
            {
                Text = $"rază mutare {radiusM:F0} m",
                FontSize = 9, Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
                Padding = new Thickness(3, 0, 3, 0),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(radiusLabel, center.X - 36);
            Canvas.SetTop(radiusLabel, center.Y - radiusPx - 14);
            OptimizedObjectsCanvas.Children.Add(radiusLabel);
        }

        // 1. dashed arrow from the current router to the selected position ("move it here");
        //    for a mesh plan, to its main router (only when the main router really moves)
        if (current != null && selected != null && !selected.IsCurrentRouter && selected.DistanceFromCurrentM is double d
            && !(selected.IsMesh && d < 0.5))
        {
            var path = new Line
            {
                X1 = current.Position.X, Y1 = current.Position.Y,
                X2 = selected.Position.X, Y2 = selected.Position.Y,
                Stroke = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
                StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection { 3, 3 },
                IsHitTestVisible = false
            };
            OptimizedObjectsCanvas.Children.Add(path);

            var distLabel = new TextBlock
            {
                Text = $"mută ~{d:F1} m",
                FontSize = 9, FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)),
                Padding = new Thickness(4, 1, 4, 1),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(distLabel, (current.Position.X + selected.Position.X) / 2 - 24);
            Canvas.SetTop(distLabel, (current.Position.Y + selected.Position.Y) / 2 - 8);
            OptimizedObjectsCanvas.Children.Add(distLabel);
        }

        // 2. markers, the selected one last so it stays on top
        foreach (var c in _viewModel.RouterCandidates.OrderBy(c => c == selected))
        {
            if (c.IsMesh)
                foreach (var visual in CreateMeshVisuals(c, c == selected))
                    OptimizedObjectsCanvas.Children.Add(visual);
            else
                OptimizedObjectsCanvas.Children.Add(CreateCandidateMarker(c, c == selected));
        }
    }

    /// <summary>
    /// visuals of a mesh plan (v2.5): backhaul links (colored by quality, with their dBm) and the nodes.
    /// selected: opaque cyan nodes with labels; otherwise small semi-transparent nodes with an "M" badge.
    /// any node selects the plan on click.
    /// </summary>
    private IEnumerable<UIElement> CreateMeshVisuals(RouterCandidate c, bool isSelected)
    {
        var cyan  = Color.FromRgb(0x22, 0xD3, 0xEE);
        var nodes = c.MeshNodes;

        // 1. backhaul links: green ≥ -65 dBm, amber ≥ -75 dBm, red below
        foreach (var n in nodes)
        {
            if (n.ParentIndex is not int parent || n.BackhaulDbm is not double link) continue;
            var from = nodes[parent].Position;
            var lineColor = link >= -65 ? Color.FromRgb(0x32, 0xCD, 0x32)
                          : link >= -75 ? Color.FromRgb(0xF5, 0x9E, 0x0B)
                          : Color.FromRgb(0xEF, 0x44, 0x44);

            yield return new Line
            {
                X1 = from.X, Y1 = from.Y, X2 = n.Position.X, Y2 = n.Position.Y,
                Stroke = new SolidColorBrush(Color.FromArgb(isSelected ? (byte)220 : (byte)90, lineColor.R, lineColor.G, lineColor.B)),
                StrokeThickness = isSelected ? 2.5 : 1.5,
                StrokeDashArray = new DoubleCollection { 5, 3 },
                IsHitTestVisible = false
            };

            if (!isSelected) continue;
            var linkLabel = new TextBlock
            {
                Text = $"{link:F0} dBm",
                FontSize = 9, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(lineColor),
                Background = new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)),
                Padding = new Thickness(3, 0, 3, 0),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(linkLabel, (from.X + n.Position.X) / 2 - 20);
            Canvas.SetTop(linkLabel, (from.Y + n.Position.Y) / 2 - 8);
            yield return linkLabel;
        }

        // 2. nodes
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            double size = isSelected ? (n.IsMain ? 38 : 32) : 24;

            var root = new Canvas
            {
                Width = 0, Height = 0,
                Opacity = isSelected ? 1.0 : 0.45,
                Cursor = Cursors.Hand,
                ToolTip = $"{c.Title} · {(n.IsMain ? "router principal" : $"nod {i + 1}")}\n{c.ShortSummary}\nClick pentru detalii"
            };

            var circle = new Ellipse
            {
                Width = size, Height = size,
                Fill = new SolidColorBrush(Color.FromArgb(isSelected ? (byte)150 : (byte)100, cyan.R, cyan.G, cyan.B)),
                Stroke = new SolidColorBrush(cyan),
                StrokeThickness = isSelected ? 3 : 1.5
            };
            Canvas.SetLeft(circle, -size / 2);
            Canvas.SetTop(circle, -size / 2);
            root.Children.Add(circle);

            double iconSize = size * 0.55;
            var icon = new PackIconMaterial
            {
                Kind = n.IsMain ? PackIconMaterialKind.RouterWireless : PackIconMaterialKind.AccessPoint,
                Width = iconSize, Height = iconSize,
                Foreground = isSelected ? Brushes.White : new SolidColorBrush(cyan)
            };
            Canvas.SetLeft(icon, -iconSize / 2);
            Canvas.SetTop(icon, -iconSize / 2);
            root.Children.Add(icon);

            // badge: node number when selected, "M" (mesh) otherwise
            var badge = new Border
            {
                Width = 16, Height = 16,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromRgb(0x15, 0x15, 0x18)),
                BorderBrush = new SolidColorBrush(cyan),
                BorderThickness = new Thickness(1.5),
                Child = new TextBlock
                {
                    Text = isSelected ? (i + 1).ToString() : "M",
                    FontSize = 9, FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Canvas.SetLeft(badge, size / 2 - 10);
            Canvas.SetTop(badge, -size / 2 - 6);
            root.Children.Add(badge);

            if (isSelected)
            {
                var label = new TextBlock
                {
                    Text = n.IsMain ? $"MESH PRINCIPAL · {c.ScorePercent}/100" : $"NOD {i + 1}",
                    FontSize = 9, FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(cyan),
                    Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)),
                    Padding = new Thickness(3, 1, 3, 1)
                };
                label.Loaded += (_, _) => Canvas.SetLeft(label, -label.ActualWidth / 2);
                Canvas.SetLeft(label, -20);
                Canvas.SetTop(label, size / 2 + 4);
                root.Children.Add(label);
            }

            Canvas.SetLeft(root, n.Position.X);
            Canvas.SetTop(root, n.Position.Y);
            Panel.SetZIndex(root, isSelected ? 10 : 4);

            // the click selects the plan; Handled stops the pan handler of OptimizedMapContent
            root.MouseLeftButtonDown += (_, e) =>
            {
                _viewModel.SelectedCandidate = c;
                e.Handled = true;
            };

            yield return root;
        }
    }

    private FrameworkElement CreateCandidateMarker(RouterCandidate c, bool isSelected)
    {
        // green = recommendation, gray = current router
        Color main = c.IsCurrentRouter ? Color.FromRgb(0xB0, 0xB0, 0xC0) : Color.FromRgb(0x32, 0xCD, 0x32);
        double size = isSelected ? 40 : 30;

        var root = new Canvas
        {
            Width = 0, Height = 0,
            Opacity = isSelected ? 1.0 : 0.55,
            Cursor = Cursors.Hand,
            ToolTip = $"{c.Title}\n{c.ShortSummary}\nClick pentru detalii"
        };

        if (isSelected)
        {
            var ring = new Ellipse
            {
                Width = size + 16, Height = size + 16,
                Stroke = new SolidColorBrush(Color.FromArgb(200, main.R, main.G, main.B)),
                StrokeThickness = 2.5,
                StrokeDashArray = new DoubleCollection { 4, 2 },
                Fill = Brushes.Transparent
            };
            Canvas.SetLeft(ring, -(size + 16) / 2);
            Canvas.SetTop(ring, -(size + 16) / 2);
            root.Children.Add(ring);
        }

        var circle = new Ellipse
        {
            Width = size, Height = size,
            Fill = new SolidColorBrush(Color.FromArgb(isSelected ? (byte)150 : (byte)110, main.R, main.G, main.B)),
            Stroke = new SolidColorBrush(main),
            StrokeThickness = isSelected ? 3 : 2
        };
        Canvas.SetLeft(circle, -size / 2);
        Canvas.SetTop(circle, -size / 2);
        root.Children.Add(circle);

        double iconSize = isSelected ? 22 : 16;
        var icon = new PackIconMaterial
        {
            Kind = PackIconMaterialKind.RouterWireless,
            Width = iconSize, Height = iconSize,
            Foreground = isSelected ? Brushes.White : new SolidColorBrush(main)
        };
        Canvas.SetLeft(icon, -iconSize / 2);
        Canvas.SetTop(icon, -iconSize / 2);
        root.Children.Add(icon);

        // rank badge on the top-right of the circle
        if (!c.IsCurrentRouter)
        {
            var badge = new Border
            {
                Width = 16, Height = 16,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromRgb(0x15, 0x15, 0x18)),
                BorderBrush = new SolidColorBrush(main),
                BorderThickness = new Thickness(1.5),
                Child = new TextBlock
                {
                    Text = c.Rank.ToString(),
                    FontSize = 9, FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Canvas.SetLeft(badge, size / 2 - 10);
            Canvas.SetTop(badge, -size / 2 - 6);
            root.Children.Add(badge);
        }

        string labelText = c.IsCurrentRouter
            ? (isSelected ? $"ACTUAL · {c.ScorePercent}/100" : "ACTUAL")
            : (isSelected ? $"{(c.Rank == 1 ? "RECOMANDAT" : $"VARIANTA #{c.Rank}")} · {c.ScorePercent}/100" : $"{c.ScorePercent}");
        var label = new TextBlock
        {
            Text = labelText,
            FontSize = 9, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(main),
            Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)),
            Padding = new Thickness(3, 1, 3, 1)
        };
        label.Loaded += (_, _) => Canvas.SetLeft(label, -label.ActualWidth / 2);
        Canvas.SetLeft(label, -20);
        Canvas.SetTop(label, size / 2 + (isSelected ? 10 : 3));
        root.Children.Add(label);

        Canvas.SetLeft(root, c.Position.X);
        Canvas.SetTop(root, c.Position.Y);
        Panel.SetZIndex(root, isSelected ? 10 : (c.IsCurrentRouter ? 1 : 5));

        // the click selects the candidate; Handled stops the pan handler of OptimizedMapContent
        root.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _viewModel.SelectedCandidate = c;
        };

        return root;
    }

    #endregion

    /// <summary>
    /// collects the walls (ISF) and the floor plan image (PNG) and calls SaveProjectWithSketch.
    /// </summary>
    private void CollectSketchAndSave()
    {
        System.Windows.Ink.StrokeCollection? strokes = EditorCanvas.Strokes.Count > 0 ? EditorCanvas.Strokes : null;
        BitmapSource? png = null;

        // 1. the plan under the survey is saved as it is: the imported image, or the sketch already
        //    set as plan. before v2.7 only a white render of the drawn walls was saved, so a project
        //    started from a JPG/PNG plan reopened without its plan (no heatmap possible), or with a
        //    white sheet instead of the image when walls had been drawn over it
        if (_viewModel.FloorPlan != null)
        {
            png = _viewModel.FloorPlan;
        }
        // 2. a grid sketch not yet set as plan: render the walls and stamps on white (DPI-aware)
        else if (strokes != null)
        {
            var dpiInfo = VisualTreeHelper.GetDpi(MapContent);
            int w = (int)(MapContent.ActualWidth * dpiInfo.DpiScaleX);
            int h = (int)(MapContent.ActualHeight * dpiInfo.DpiScaleY);

            if (w > 0 && h > 0)
            {
                var rtb = new RenderTargetBitmap(
                    w, h,
                    dpiInfo.PixelsPerInchX, dpiInfo.PixelsPerInchY,
                    PixelFormats.Pbgra32);

                var bg = new DrawingVisual();
                using (var ctx = bg.RenderOpen())
                    ctx.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));

                rtb.Render(bg);
                rtb.Render(EditorCanvas);
                rtb.Render(ObjectsCanvas);
                rtb.Freeze();
                png = rtb;
            }
        }

        _viewModel.SaveProjectWithSketch(strokes, png);
    }


    #endregion


    /// <summary>
    /// updates the width of the signal distribution bars in the AI Analysis panel.
    /// the bars are Border elements with x:Name; width is calculated proportionally to the container.
    /// </summary>
    private void AnimateViewTransition()
    {
        FrameworkElement? panel = _viewModel.CentralViewMode switch
        {
            CentralViewMode.Normal    => NormalViewPanel,
            CentralViewMode.Optimized => OptimizedViewPanel,
            CentralViewMode.Doctor    => DoctorViewPanel,
            _                         => null
        };
        if (panel == null) return;

        var fade = new System.Windows.Media.Animation.DoubleAnimation(0, 1,
            new Duration(TimeSpan.FromMilliseconds(180)))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase
                { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
        };
        panel.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void UpdateStatsBarWidths(WifiSignalOptimizer.Models.CoverageStats stats)
    {
        // wait for layout to be ready, then set the widths
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            // the track (parent border) gives the full width; before v2.6 an empty "excellent" bar
            // (0 px wide) made every bar fall back to a fixed 90 px track
            double maxW = (BarExcellent.Parent as Border)?.ActualWidth is double track and > 0 ? track : 90;
            // if the container is not visible yet, do nothing
            if (maxW <= 0) return;

            BarExcellent.Width   = maxW * stats.ExcellentPercent / 100.0;
            BarGood.Width        = maxW * stats.GoodPercent      / 100.0;
            BarFair.Width        = maxW * stats.FairPercent      / 100.0;
            BarPoor.Width        = maxW * stats.PoorPercent      / 100.0;
            BarDead.Width        = maxW * stats.DeadZonePercent  / 100.0;
            ScoreProgressBar.Width = (ScoreProgressBar.Parent as Grid)?.ActualWidth * stats.OverallScore / 100.0 ?? 0;
        });
    }

    protected override void OnClosed(EventArgs e)
    {
        WeakReferenceMessenger.Default.Unregister<ClearSurveyPointsMessage>(this);
        WeakReferenceMessenger.Default.Unregister<RedrawSurveyPointsMessage>(this);
        WeakReferenceMessenger.Default.Unregister<RedrawMapElementsMessage>(this);
        WeakReferenceMessenger.Default.Unregister<RestoreSketchMessage>(this);
        WeakReferenceMessenger.Default.Unregister<RequestSaveWithSketchMessage>(this);
        WeakReferenceMessenger.Default.Unregister<RequestOptimalRouterMessage>(this);
        WeakReferenceMessenger.Default.Unregister<RequestHeatmapGenerationMessage>(this);
        WeakReferenceMessenger.Default.Unregister<StartCalibrationFromWizardMessage>(this);
        WeakReferenceMessenger.Default.Unregister<ActivateDrawLineForCalibrationMessage>(this);
        WeakReferenceMessenger.Default.Unregister<ResetMapCanvasMessage>(this);
        WeakReferenceMessenger.Default.Unregister<CandidateSelectedMessage>(this);
        WeakReferenceMessenger.Default.Unregister<RedrawZonesMessage>(this);
        base.OnClosed(e);
    }
}

// HeatmapPoint moved to Models/HeatmapPoint.cs
