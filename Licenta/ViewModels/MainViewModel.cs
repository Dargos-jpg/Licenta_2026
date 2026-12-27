using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Win32;
using WifiSignalOptimizer.Models;
using WifiSignalOptimizer.Services;

namespace WifiSignalOptimizer.ViewModels;

/// <summary>
/// view mode for the central area.
/// </summary>
// the network terminal is no longer a central view (v2.8): it lives in the bottom panel, like the VS Code terminal
public enum CentralViewMode { Normal, Optimized, Doctor }

public enum WizardStep
{
    ScanWifi        = 0,
    LoadPlan        = 1,
    Calibrate       = 2,   // drag 2 points, how many meters (Ekahau-style)
    DrawWalls       = 3,   // optional: draw walls/obstacles
    MarkLocations   = 4,
    GenerateHeatmap = 5,
    OptimizeRouter  = 6,
    Done            = 7
}

/// <summary>
/// main ViewModel for the application following strict MVVM pattern
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly IWifiScannerService _wifiScanner;
    private readonly IMapService _mapService;
    private readonly ProjectService _projectService;
    private readonly DispatcherTimer _autoScanTimer;
    private readonly List<SurveyPoint> _surveyPoints = [];
    private readonly List<MapElement> _mapElements = [];

    // continuous survey: signal tracking
    private readonly Dictionary<string, Queue<int>> _signalHistory = new();
    private readonly Dictionary<string, double> _signalBaselines = new();

    // counts finished scans, used to detect two survey points taken from the same scan
    private int _scanGeneration;
    private int _lastRecordedScanGeneration = -1;
    private const int SignalHistorySize      = 10;
    private const int BaselineSampleCount    = 3;
    private const int SignalDropAlertThresholdDbm = 10;

    // undo / redo
    private readonly Stack<(Action Undo, Action Redo)> _undoStack = new();
    private readonly Stack<(Action Undo, Action Redo)> _redoStack = new();

    [ObservableProperty]
    private ObservableCollection<WifiNetwork> _visibleNetworks = [];

    [ObservableProperty]
    private WifiNetwork? _selectedNetwork;

    [ObservableProperty]
    private BitmapImage? _floorPlan;

    public bool HasFloorPlan => FloorPlan != null;
    public bool ShowEmptyPlaceholder => FloorPlan == null && !IsGridCanvasActive;

    [ObservableProperty]
    private ImageSource? _heatmapOverlay;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private bool _isAutoScanning;

    // signal trend for the selected network (e.g. "up +3 dBm", "down -8 dBm", "stable")
    [ObservableProperty]
    private string _selectedNetworkTrend = "";

    // alert for signal drop relative to baseline
    [ObservableProperty]
    private bool _isSignalAlert = false;

    [ObservableProperty]
    private string _signalAlertMessage = "";

    [ObservableProperty]
    private string _statusMessage = "Gata. Încărcați un plan pentru a începe.";

    /// <summary>
    /// history of the status messages, shown in the JURNAL tab of the bottom panel (v2.8).
    /// the status bar has room for one line only, so long messages (warnings, results) stay readable here
    /// </summary>
    public ObservableCollection<StatusLogEntry> StatusLog { get; } = new();
    private const int StatusLogLimit = 500;

    partial void OnStatusMessageChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;

        // 1. the collection is bound to the UI: add on the UI thread
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => OnStatusMessageChanged(value));
            return;
        }

        // 2. append, keep only the last StatusLogLimit entries
        StatusLog.Add(new StatusLogEntry(DateTime.Now, value));
        while (StatusLog.Count > StatusLogLimit)
            StatusLog.RemoveAt(0);
    }

    [ObservableProperty]
    private int _surveyPointCount;

    [ObservableProperty]
    private double _pixelsPerMeter = 50.0;

    [ObservableProperty]
    private bool _isCalibrated = false;

    // default to expert mode; basic wizard is opt-in via the guide button
    [ObservableProperty]
    private bool _isExpertMode = true;

    // the wizard can be closed with X without changing Basic/Expert mode
    [ObservableProperty]
    private bool _isWizardMinimized = false;

    // wizard (Basic Mode)
    [ObservableProperty]
    private WizardStep _currentWizardStep = WizardStep.ScanWifi;

    public bool IsWizardVisible => !IsExpertMode && !IsWizardMinimized && CurrentWizardStep != WizardStep.Done;

    public string WizardStepNumber => $"Pas {(int)CurrentWizardStep + 1} din 7";
    public double WizardProgress   => (int)CurrentWizardStep / 7.0 * 100.0;

    public string WizardTitle => CurrentWizardStep switch
    {
        WizardStep.ScanWifi        => "Scanează rețelele WiFi",
        WizardStep.LoadPlan        => "Încarcă planul casei",
        WizardStep.Calibrate       => "Calibrează scara planului",
        WizardStep.DrawWalls       => "Adaugă pereți și obstacole",
        WizardStep.MarkLocations   => "Marchează locurile de măsurare",
        WizardStep.GenerateHeatmap => "Generează harta de semnal",
        WizardStep.OptimizeRouter  => "Optimizează poziția routerului",
        _                          => "Finalizat!"
    };

    public string WizardDescription => CurrentWizardStep switch
    {
        WizardStep.ScanWifi        => "Apasă butonul din dreapta (sau F5) pentru a detecta rețelele WiFi din jur.",
        WizardStep.LoadPlan        => "Alege o imagine cu planul apartamentului sau casei tale.",
        WizardStep.Calibrate       => IsCalibrated
            ? $"Calibrare reusita! Scara: {PixelsPerMeter:F0} px/m. Apasa Continua."
            : "Apasa Calibreaza, apoi trage o linie pe harta intre 2 puncte cu distanta cunoscuta (ex: un perete de 4m).",
        WizardStep.DrawWalls       => "Deseneaza peretii si obstacolele. Ai doua optiuni in bara laterala: 'Deseneaza Pereti' (trasezi peste planul incarcat) sau 'Plan Grila Nou' (canvas alb, de la zero). Apasa Continua cand esti gata.",
        WizardStep.MarkLocations   => $"Plimba-te prin casa si apasa pe harta in fiecare camera ({SurveyPointCount} marcate — minim 2 necesare).",
        WizardStep.GenerateHeatmap => "Ai suficiente puncte! Genereaza harta de acoperire WiFi acum.",
        WizardStep.OptimizeRouter  => "Harta e gata. Apasa pentru a gasi pozitia optima a routerului cu ajutorul AI.",
        _                          => "Felicitari! Urmeaza recomandarea pentru acoperire maxima in toata casa."
    };

    public string WizardActionText => CurrentWizardStep switch
    {
        WizardStep.ScanWifi        => "Scaneaza Acum",
        WizardStep.LoadPlan        => "Incarca Plan",
        WizardStep.Calibrate       => IsCalibrated ? "Continua →" : "Calibreaza Scara",
        WizardStep.DrawWalls       => "Continua →",
        WizardStep.MarkLocations   => SurveyPointCount >= 2 ? "Continua →" : "Marcheaza pe harta",
        WizardStep.GenerateHeatmap => "Genereaza Heatmap",
        WizardStep.OptimizeRouter  => "Optimizeaza cu AI",
        _                          => "Inchide Ghidul"
    };

    partial void OnIsExpertModeChanged(bool value)      => OnPropertyChanged(nameof(IsWizardVisible));
    partial void OnIsWizardMinimizedChanged(bool value)  => OnPropertyChanged(nameof(IsWizardVisible));
    partial void OnCurrentWizardStepChanged(WizardStep value)
    {
        OnPropertyChanged(nameof(IsWizardVisible));
        OnPropertyChanged(nameof(WizardStepNumber));
        OnPropertyChanged(nameof(WizardProgress));
        OnPropertyChanged(nameof(WizardTitle));
        OnPropertyChanged(nameof(WizardDescription));
        OnPropertyChanged(nameof(WizardActionText));

        // when entering DrawWalls, automatically activate the Straight Line tool
        if (value == WizardStep.DrawWalls)
            WeakReferenceMessenger.Default.Send(new ActivateDrawLineForCalibrationMessage());
    }

    // IsGridCanvasActive = true when the user chose "New Grid Plan" without loading an image
    [ObservableProperty]
    private bool _isGridCanvasActive = false;

    partial void OnIsGridCanvasActiveChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyPlaceholder));

    public void AdvanceWizardIfNeeded()
    {
        if (IsExpertMode) return;
        bool hasCanvas = FloorPlan != null || IsGridCanvasActive;
        CurrentWizardStep = CurrentWizardStep switch
        {
            WizardStep.ScanWifi        when VisibleNetworks.Count > 0 => WizardStep.LoadPlan,
            WizardStep.LoadPlan        when hasCanvas                  => WizardStep.Calibrate,
            WizardStep.Calibrate       when IsCalibrated               => WizardStep.DrawWalls,
            // DrawWalls: no automatic condition, the user manually presses Continue
            WizardStep.MarkLocations   when SurveyPointCount >= 2      => WizardStep.GenerateHeatmap,
            WizardStep.GenerateHeatmap when HeatmapOverlay != null     => WizardStep.OptimizeRouter,
            WizardStep.OptimizeRouter  when IsOptimizationDone         => WizardStep.Done,
            _                                                           => CurrentWizardStep
        };
        OnPropertyChanged(nameof(WizardDescription));
        OnPropertyChanged(nameof(WizardActionText));
    }

    // auto-advance once calibration is complete (Calibrate to DrawWalls)
    partial void OnIsCalibratedChanged(bool value)
    {
        if (value) AdvanceWizardIfNeeded();
        OnPropertyChanged(nameof(WizardDescription));
        OnPropertyChanged(nameof(WizardActionText));
    }

    [RelayCommand]
    private void DismissWizard() => IsWizardMinimized = true;

    [RelayCommand]
    private void ShowWizard() => IsWizardMinimized = false;

    [RelayCommand]
    private void SkipCalibration()
    {
        if (CurrentWizardStep == WizardStep.Calibrate)
            CurrentWizardStep = WizardStep.DrawWalls;
    }

    [RelayCommand]
    private async Task ExecuteWizardStep()
    {
        switch (CurrentWizardStep)
        {
            case WizardStep.ScanWifi:
                await ScanAsync(CancellationToken.None);
                AdvanceWizardIfNeeded();
                break;
            case WizardStep.LoadPlan:
                await LoadMapAsync();
                AdvanceWizardIfNeeded();
                break;
            case WizardStep.Calibrate when IsCalibrated:
                CurrentWizardStep = WizardStep.DrawWalls;
                break;
            case WizardStep.Calibrate:
                // starts drag-calibration mode (Ekahau-style)
                WeakReferenceMessenger.Default.Send(new StartCalibrationFromWizardMessage());
                break;
            case WizardStep.DrawWalls:
                // "Continue" advances to MarkLocations
                CurrentWizardStep = WizardStep.MarkLocations;
                break;
            case WizardStep.MarkLocations when SurveyPointCount >= 2:
                CurrentWizardStep = WizardStep.GenerateHeatmap;
                break;
            case WizardStep.GenerateHeatmap:
                GenerateHeatmap();
                break;
            case WizardStep.OptimizeRouter:
                CalculateOptimalRouter();
                break;
            case WizardStep.Done:
                IsExpertMode = true; // let them explore on their own
                break;
        }
    }

    // threshold overlay: dead zones
    [ObservableProperty]
    private bool _isDeadZoneOverlayActive = false;

    [ObservableProperty]
    private double _deadZoneThreshold = -75.0;  // dBm, default threshold

    [ObservableProperty]
    private ImageSource? _deadZoneOverlay;

    // view switching
    [ObservableProperty]
    private CentralViewMode _centralViewMode = CentralViewMode.Normal;

    [ObservableProperty]
    private bool _isOptimizationDone = false;

    // simulate a WiFi 7 router (802.11be MLO: 2.4 + 5 + 6 GHz at the same time) in the optimization
    [ObservableProperty]
    private bool _useWifi7Mlo = false;

    // customizable AI optimization (v2.3)

    /// <summary>zones drawn by the user: priority (target signal), ignored, forbidden for the router.</summary>
    public ObservableCollection<OptimizationZone> OptimizationZones { get; } = new();

    /// <summary>result of the last optimization: current router (rank 0, if known) + recommendations.</summary>
    public ObservableCollection<RouterCandidate> RouterCandidates { get; } = new();

    /// <summary>the position whose heatmap, statistics and reasons are shown in the Optimized view.</summary>
    [ObservableProperty]
    private RouterCandidate? _selectedCandidate;

    public bool HasZones      => OptimizationZones.Count > 0;
    public bool HasCandidates => RouterCandidates.Count > 0;

    partial void OnSelectedCandidateChanged(RouterCandidate? value)
    {
        if (value == null) return;

        // the comparison panel and the PDF export follow the selected position
        AfterStats = value.Stats;
        WeakReferenceMessenger.Default.Send(new CandidateSelectedMessage(value));
    }

    [RelayCommand]
    private void SelectCandidate(RouterCandidate? candidate)
    {
        if (candidate != null) SelectedCandidate = candidate;
    }

    /// <summary>
    /// shows the results of a new optimization and selects the best recommendation.
    /// v2.10: `selectRank` selects another entry instead (the current router in prediction mode).
    /// </summary>
    public void SetOptimizationResults(IEnumerable<RouterCandidate> candidates, int? selectRank = null)
    {
        RouterCandidates.Clear();
        foreach (var c in candidates)
            RouterCandidates.Add(c);
        OnPropertyChanged(nameof(HasCandidates));

        SelectedCandidate = null; // force a change notification even if the same rank is picked again
        // the mesh plan, when requested, is what the user asked for (v2.5); otherwise the best single position
        SelectedCandidate = (selectRank is int rank ? RouterCandidates.FirstOrDefault(c => c.Rank == rank && !c.IsMesh) : null)
                         ?? RouterCandidates.FirstOrDefault(c => c.IsMesh)
                         ?? RouterCandidates.FirstOrDefault(c => c.Rank == 1)
                         ?? RouterCandidates.FirstOrDefault();
    }

    private void ClearOptimizationResults()
    {
        RouterCandidates.Clear();
        SelectedCandidate = null;
        OnPropertyChanged(nameof(HasCandidates));
    }

    public void AddZone(OptimizationZone zone)
    {
        OptimizationZones.Add(zone);
        OnPropertyChanged(nameof(HasZones));
        WeakReferenceMessenger.Default.Send(new RedrawZonesMessage());
        StatusMessage = $"Zonă adăugată: {zone.Name} ({zone.KindLabel}). Rulează din nou optimizarea pentru a o lua în calcul.";
    }

    [RelayCommand]
    private void DeleteZone(OptimizationZone? zone)
    {
        if (zone == null) return;
        OptimizationZones.Remove(zone);
        OnPropertyChanged(nameof(HasZones));
        WeakReferenceMessenger.Default.Send(new RedrawZonesMessage());
        StatusMessage = $"Zona „{zone.Name}” a fost ștearsă.";
    }

    private void ClearZones()
    {
        OptimizationZones.Clear();
        OnPropertyChanged(nameof(HasZones));
        WeakReferenceMessenger.Default.Send(new RedrawZonesMessage());
    }

    /// <summary>next default name for a zone of the given kind ("Zonă ignorată 2" ...).</summary>
    public string NextZoneName(ZoneKind kind)
    {
        string prefix = kind switch
        {
            ZoneKind.Priority => "Zonă prioritară",
            ZoneKind.Ignored  => "Zonă ignorată",
            _                 => "Zonă interzisă"
        };
        return $"{prefix} {OptimizationZones.Count(z => z.Kind == kind) + 1}";
    }

    // practical constraints + band choice (v2.4)

    /// <summary>places where the router can really go (outlet, ethernet socket), marked by the user.</summary>
    public ObservableCollection<CandidateSpot> CandidateSpots { get; } = new();

    public bool HasCandidateSpots => CandidateSpots.Count > 0;

    public IReadOnlyList<BandOption>       BandOptions       => BandOption.All;
    public IReadOnlyList<RelocationOption> RelocationOptions => RelocationOption.All;

    /// <summary>band the optimization simulates; "Auto" = the band of the selected network.</summary>
    [ObservableProperty]
    private BandOption _selectedOptimizationBand = BandOption.All[0];

    /// <summary>how far the router may be moved from its current position.</summary>
    [ObservableProperty]
    private RelocationOption _selectedRelocation = RelocationOption.All[0];

    // multi-node mesh (v2.5)

    public IReadOnlyList<MeshOption> MeshOptions => MeshOption.All;

    /// <summary>total number of mesh nodes (main router included); "Fără" = a single router.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMeshSelected))]
    private MeshOption _selectedMeshOption = MeshOption.All[0];

    /// <summary>the main router stays where it is (ISP / fiber entry), only the satellites are placed.</summary>
    [ObservableProperty]
    private bool _keepMainRouterFixed = true;

    public bool IsMeshSelected => SelectedMeshOption.Nodes > 1;

    public void AddCandidateSpot(System.Windows.Point position)
    {
        var spot = new CandidateSpot
        {
            Name = $"Loc {CandidateSpots.Count + 1}",
            X    = position.X,
            Y    = position.Y
        };
        CandidateSpots.Add(spot);
        OnPropertyChanged(nameof(HasCandidateSpots));
        WeakReferenceMessenger.Default.Send(new RedrawZonesMessage());
        StatusMessage = $"{spot.Name} adăugat. AI-ul va evalua doar locurile posibile marcate ({CandidateSpots.Count}).";
    }

    [RelayCommand]
    private void DeleteCandidateSpot(CandidateSpot? spot)
    {
        if (spot == null) return;
        CandidateSpots.Remove(spot);
        OnPropertyChanged(nameof(HasCandidateSpots));
        WeakReferenceMessenger.Default.Send(new RedrawZonesMessage());
        StatusMessage = CandidateSpots.Count > 0
            ? $"„{spot.Name}” șters. Rămân {CandidateSpots.Count} locuri posibile."
            : $"„{spot.Name}” șters. Fără locuri marcate, AI-ul caută din nou în toată casa.";
    }

    private void ClearCandidateSpots()
    {
        CandidateSpots.Clear();
        OnPropertyChanged(nameof(HasCandidateSpots));
    }

    /// <summary>
    /// size of the floor plan in device-independent units (1/96 inch), the coordinate space of the
    /// canvas, survey points and obstacles. a plan saved at 72 or 144 DPI has a pixel size different
    /// from its on-screen size, so heatmaps must be computed in this space to line up with the points.
    /// </summary>
    public int MapWidthDip  => FloorPlan == null ? 0 : (int)Math.Round(FloorPlan.PixelWidth  * 96.0 / (FloorPlan.DpiX > 1 ? FloorPlan.DpiX : 96.0));
    public int MapHeightDip => FloorPlan == null ? 0 : (int)Math.Round(FloorPlan.PixelHeight * 96.0 / (FloorPlan.DpiY > 1 ? FloorPlan.DpiY : 96.0));

    [ObservableProperty]
    private ImageSource? _optimizedHeatmapOverlay;

    [ObservableProperty]
    private NetworkHealthReport? _doctorReport;

    [ObservableProperty]
    private bool _isAnalyzingDoctor = false;

    // loading overlay for long async operations (heatmap generation, router optimization)
    [ObservableProperty]
    private bool _isProcessing = false;

    [ObservableProperty]
    private string _processingMessage = string.Empty;

    // comparative statistics before/after optimization
    [ObservableProperty]
    private CoverageStats? _beforeStats;

    [ObservableProperty]
    private CoverageStats? _afterStats;

    public bool HasCompareStats => BeforeStats != null && AfterStats != null;

    // deltas for comparison
    public double CoverageDelta      => HasCompareStats ? AfterStats!.CoveragePercent  - BeforeStats!.CoveragePercent  : 0;
    public double SignalDelta        => HasCompareStats ? AfterStats!.AverageSignal    - BeforeStats!.AverageSignal    : 0;
    public double ExcellentDelta     => HasCompareStats ? AfterStats!.ExcellentPercent - BeforeStats!.ExcellentPercent : 0;
    public double DeadZoneDelta      => HasCompareStats ? AfterStats!.DeadZonePercent  - BeforeStats!.DeadZonePercent  : 0;
    public double ThroughputDelta    => HasCompareStats ? AfterStats!.EstimatedThroughputMbps - BeforeStats!.EstimatedThroughputMbps : 0;
    public double UniformityDelta    => HasCompareStats ? AfterStats!.UniformityScore  - BeforeStats!.UniformityScore  : 0;

    // AI score and progress bar (0-1) for After
    public double AfterScoreNorm     => AfterStats != null ? AfterStats.OverallScore / 100.0 : 0;
    public double BeforeScoreNorm    => BeforeStats != null ? BeforeStats.OverallScore / 100.0 : 0;

    partial void OnBeforeStatsChanged(CoverageStats? value) => NotifyStatsChanged();
    partial void OnAfterStatsChanged(CoverageStats? value)  => NotifyStatsChanged();

    private void NotifyStatsChanged()
    {
        OnPropertyChanged(nameof(HasCompareStats));
        OnPropertyChanged(nameof(CoverageDelta));
        OnPropertyChanged(nameof(SignalDelta));
        OnPropertyChanged(nameof(ExcellentDelta));
        OnPropertyChanged(nameof(DeadZoneDelta));
        OnPropertyChanged(nameof(ThroughputDelta));
        OnPropertyChanged(nameof(UniformityDelta));
        OnPropertyChanged(nameof(AfterScoreNorm));
        OnPropertyChanged(nameof(BeforeScoreNorm));
        ExportOptimizationReportCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(HasCompareStats))]
    private void ExportOptimizationReport()
    {
        if (BeforeStats == null || AfterStats == null) return;
        ReportExportService.ExportOptimizationReport(BeforeStats, AfterStats);
    }

    public bool IsNormalViewActive    => CentralViewMode == CentralViewMode.Normal;
    public bool IsOptimizedViewActive => CentralViewMode == CentralViewMode.Optimized;
    public bool IsDoctorViewActive    => CentralViewMode == CentralViewMode.Doctor;
    public bool ShowDoctorNoNetwork   => IsDoctorViewActive && !IsAnalyzingDoctor && DoctorReport == null && SelectedNetwork == null;

    partial void OnCentralViewModeChanged(CentralViewMode value)
    {
        OnPropertyChanged(nameof(IsNormalViewActive));
        OnPropertyChanged(nameof(IsOptimizedViewActive));
        OnPropertyChanged(nameof(IsDoctorViewActive));
        OnPropertyChanged(nameof(ShowDoctorNoNetwork));
    }

    partial void OnIsAnalyzingDoctorChanged(bool value) => OnPropertyChanged(nameof(ShowDoctorNoNetwork));
    partial void OnDoctorReportChanged(NetworkHealthReport? value) => OnPropertyChanged(nameof(ShowDoctorNoNetwork));

    partial void OnSelectedNetworkChanged(WifiNetwork? value)
    {
        DoctorReport = null;
        UpdateSelectedNetworkTrend();
        OnPropertyChanged(nameof(ShowDoctorNoNetwork));

        // in the Doctor view a newly chosen network is diagnosed right away: before v2.7 the report
        // was cleared and the view stayed blank (no report, no "select a network" hint).
        // not during a scan, where the list refresh reselects the same network (see ScanAsync)
        if (value != null && !IsScanning && CentralViewMode == CentralViewMode.Doctor)
            AnalyzeNetwork();
    }

    partial void OnVisibleNetworksChanged(ObservableCollection<WifiNetwork> value) => AdvanceWizardIfNeeded();
    partial void OnFloorPlanChanged(BitmapImage? value)
    {
        OnPropertyChanged(nameof(HasFloorPlan));
        OnPropertyChanged(nameof(ShowEmptyPlaceholder));
        AdvanceWizardIfNeeded();
    }
    partial void OnHeatmapOverlayChanged(ImageSource? value) => AdvanceWizardIfNeeded();
    partial void OnIsOptimizationDoneChanged(bool value) => AdvanceWizardIfNeeded();
    partial void OnSurveyPointCountChanged(int value)
    {
        AdvanceWizardIfNeeded();
        OnPropertyChanged(nameof(WizardDescription));
        OnPropertyChanged(nameof(WizardActionText));
    }

    public string AutoScanButtonText => IsAutoScanning ? "⏸ Stop Auto-Scan" : "▶ Start Auto-Scan";

    // undo / redo
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    /// <summary>
    /// pushed by ViewModel internals and by MainWindow (for InkCanvas strokes).
    /// </summary>
    public void PushUndoAction(Action undo, Action redo)
    {
        _undoStack.Push((undo, redo));
        _redoStack.Clear();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (_undoStack.TryPop(out var action))
        {
            action.Undo();
            _redoStack.Push(action);
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (_redoStack.TryPop(out var action))
        {
            action.Redo();
            _undoStack.Push(action);
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
        }
    }

    // configurable auto-scan interval (seconds)
    [ObservableProperty]
    private int _autoScanIntervalSeconds = 5;

    partial void OnAutoScanIntervalSecondsChanged(int value)
    {
        _autoScanTimer.Interval = TimeSpan.FromSeconds(Math.Max(2, value));
        StatusMessage = $"Interval auto-scan: {value}s";
    }

    public MainViewModel(IWifiScannerService wifiScanner, IMapService mapService)
    {
        _wifiScanner = wifiScanner;
        _mapService = mapService;
        _projectService = new ProjectService();

        _autoScanTimer = new DispatcherTimer();
        _autoScanTimer.Interval = TimeSpan.FromSeconds(AutoScanIntervalSeconds);
        _autoScanTimer.Tick += AutoScanTimer_Tick;
    }

    [RelayCommand]
    private async Task LoadMapAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Selectați Planul Clădirii",
            Filter = "Fișiere Imagine|*.png;*.jpg;*.jpeg;*.bmp;*.gif|Toate Fișierele|*.*",
            FilterIndex = 0
        };

        if (dialog.ShowDialog() == true)
        {
            StatusMessage = "Se încarcă planul...";

            var bitmap = await _mapService.LoadFloorPlanAsync(dialog.FileName);

            if (bitmap != null)
            {
                // full reset before the new plan (clears all previous state)
                _surveyPoints.Clear();
                _mapElements.Clear();
                _undoStack.Clear();
                _redoStack.Clear();
                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
                SurveyPointCount   = 0;
                HeatmapOverlay     = null;
                DeadZoneOverlay    = null;   // before v2.6 the dead zones of the old plan stayed on top
                OptimizedHeatmapOverlay = null;
                IsOptimizationDone = false;
                BeforeStats        = null;
                AfterStats         = null;
                ClearOptimizationResults();
                ClearZones();
                ClearCandidateSpots();
                CentralViewMode    = CentralViewMode.Normal;
                DoctorReport       = null;
                IsCalibrated       = false;
                PixelsPerMeter     = 50.0;
                _signalHistory.Clear();
                _signalBaselines.Clear();
                SelectedNetworkTrend = "";
                IsSignalAlert        = false;
                SignalAlertMessage   = "";

                FloorPlan = bitmap;
                StatusMessage = $"Plan încărcat: {Path.GetFileName(dialog.FileName)}";

                // clear the visual canvases (survey points, stamps, drawn walls)
                WeakReferenceMessenger.Default.Send(new ClearSurveyPointsMessage());
                WeakReferenceMessenger.Default.Send(new ResetMapCanvasMessage());
            }
            else
            {
                StatusMessage = "Eroare la încărcarea planului. Încercați alt fișier.";
            }
        }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ScanAsync(CancellationToken cancellationToken)
    {
        try
        {
            IsScanning = true;
            StatusMessage = "Se scanează rețelele WiFi...";

            // save the current network so the selection doesn't disappear on refresh
            var savedNetwork = SelectedNetwork;
            // the Doctor report too: refreshing the list deselects and reselects the network,
            // which cleared the report on every scan (and every auto-scan tick) before v2.6
            var savedReport  = DoctorReport;

            var networks = await _wifiScanner.ScanNetworksAsync();

            if (cancellationToken.IsCancellationRequested)
                return;

            VisibleNetworks.Clear();
            foreach (var network in networks)
                VisibleNetworks.Add(network);
            _scanGeneration++;

            // re-select the network after refresh: same access point (BSSID) if still visible,
            // otherwise the strongest AP of the same network on the same band
            if (savedNetwork != null)
                SelectedNetwork = VisibleNetworks.FirstOrDefault(n => n.BSSID == savedNetwork.BSSID)
                               ?? VisibleNetworks.FirstOrDefault(n => n.SSID == savedNetwork.SSID && n.Band == savedNetwork.Band);

            // same access point still selected: keep its diagnosis
            if (savedReport != null && SelectedNetwork?.BSSID == savedNetwork?.BSSID)
                DoctorReport = savedReport;

            // update the signal history for Continuous Survey
            UpdateSignalHistory(networks);

            StatusMessage = _wifiScanner.IsSimulated
                ? $"[SIMULARE — niciun adaptor WiFi detectat] {networks.Count} rețele simulate."
                : networks.Count == 0
                    ? "Scanare completă, dar nu s-a găsit nicio rețea. Verifică dacă WiFi-ul este pornit."
                    : $"Scanare completă. {networks.Count} rețele găsite.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Eroare la scanare: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private void ToggleAutoScan()
    {
        if (IsAutoScanning)
        {
            _autoScanTimer.Stop();
            IsAutoScanning = false;
            StatusMessage = "Auto-Scan oprit.";
        }
        else
        {
            _autoScanTimer.Start();
            IsAutoScanning = true;
            StatusMessage = $"Auto-Scan pornit. Scanare la fiecare {AutoScanIntervalSeconds}s.";
            _ = ScanAsync(CancellationToken.None);
        }

        OnPropertyChanged(nameof(AutoScanButtonText));
    }

    private void AutoScanTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsScanning)
            _ = ScanAsync(CancellationToken.None);
    }

    // signal history for Continuous Survey
    private void UpdateSignalHistory(IReadOnlyList<WifiNetwork> networks)
    {
        // history is kept per access point (BSSID): with several APs sharing one SSID,
        // a per-SSID queue would mix readings of different routers into one fake trend
        foreach (var net in networks)
        {
            if (!_signalHistory.TryGetValue(net.BSSID, out var queue))
            {
                queue = new Queue<int>(SignalHistorySize);
                _signalHistory[net.BSSID] = queue;
            }
            if (queue.Count >= SignalHistorySize) queue.Dequeue();
            queue.Enqueue(net.SignalStrength);

            // compute the baseline after the first BaselineSampleCount readings
            if (!_signalBaselines.ContainsKey(net.BSSID) && queue.Count >= BaselineSampleCount)
                _signalBaselines[net.BSSID] = queue.Take(BaselineSampleCount).Average();
        }

        UpdateSelectedNetworkTrend();
    }

    private void UpdateSelectedNetworkTrend()
    {
        if (SelectedNetwork == null)
        {
            SelectedNetworkTrend = "";
            IsSignalAlert = false;
            SignalAlertMessage = "";
            return;
        }

        var bssid = SelectedNetwork.BSSID;

        if (!_signalHistory.TryGetValue(bssid, out var queue) || queue.Count < 2)
        {
            SelectedNetworkTrend = "";
            return;
        }

        var values  = queue.ToArray();
        int current  = values[^1];
        int previous = values[^2];
        int delta    = current - previous;

        SelectedNetworkTrend = delta > 1  ? $"↑ +{delta} dBm" :
                               delta < -1 ? $"↓ {delta} dBm"  : "— stabil";

        // alert if the signal dropped relative to the baseline
        if (_signalBaselines.TryGetValue(bssid, out double baseline))
        {
            double drop = baseline - current; // positive = drop
            if (drop >= SignalDropAlertThresholdDbm)
            {
                IsSignalAlert = true;
                SignalAlertMessage = $"Semnal degradat: -{(int)drop} dBm față de normal ({(int)baseline} dBm)";
            }
            else
            {
                IsSignalAlert = false;
                SignalAlertMessage = "";
            }
        }
    }

    [RelayCommand]
    private void RecordPoint(object parameter)
    {
        if (parameter is not System.Windows.Point point)
            return;

        if (VisibleNetworks.Count == 0)
        {
            StatusMessage = "Nu există date WiFi. Scanați mai întâi.";
            return;
        }

        // a point stores the readings of the last scan. before v2.7 nothing signalled that the
        // previous point was recorded from the very same scan, so walking to another room and
        // clicking without rescanning gave identical values in different places
        bool sameScanAsPrevious = _surveyPoints.Count > 0 && _scanGeneration == _lastRecordedScanGeneration;
        _lastRecordedScanGeneration = _scanGeneration;

        var surveyPoint = new SurveyPoint
        {
            X = point.X,
            Y = point.Y,
            DetectedNetworks = [.. VisibleNetworks],
            Timestamp = DateTime.UtcNow
        };

        _surveyPoints.Add(surveyPoint);
        SurveyPointCount = _surveyPoints.Count;

        int pointNumber = _surveyPoints.Count;
        StatusMessage = $"Punctul {pointNumber} înregistrat la ({point.X:F0}, {point.Y:F0}) " +
                       $"- {VisibleNetworks.Count} rețele detectate" +
                       (sameScanAsPrevious
                           ? " ⚠ aceleași valori ca punctul anterior (nu s-a scanat între ele) — scanează din nou după ce te muți sau pornește Auto-Scan."
                           : "");

        // push undo action
        PushUndoAction(
            undo: () =>
            {
                _surveyPoints.Remove(surveyPoint);
                SurveyPointCount = _surveyPoints.Count;
                WeakReferenceMessenger.Default.Send(new ClearSurveyPointsMessage());
                WeakReferenceMessenger.Default.Send(new RedrawSurveyPointsMessage(_surveyPoints));
                StatusMessage = $"Undo: Punct de măsurare #{pointNumber} eliminat.";
            },
            redo: () =>
            {
                _surveyPoints.Add(surveyPoint);
                SurveyPointCount = _surveyPoints.Count;
                WeakReferenceMessenger.Default.Send(new ClearSurveyPointsMessage());
                WeakReferenceMessenger.Default.Send(new RedrawSurveyPointsMessage(_surveyPoints));
                StatusMessage = $"Redo: Punct de măsurare #{pointNumber} readăugat.";
            });
    }

    [RelayCommand]
    private void AnalyzeNetwork()
    {
        if (SelectedNetwork == null)
        {
            StatusMessage = "Selectează o rețea din panoul din stânga pentru a rula diagnosticul.";
            return;
        }

        try
        {
            IsAnalyzingDoctor = true;
            StatusMessage = "Analizăm rețeaua folosind Machine Learning...";

            var doctor = new WifiDoctorService();
            DoctorReport = doctor.AnalyzeNetwork(SelectedNetwork, VisibleNetworks.ToList().AsReadOnly());

            StatusMessage = $"Diagnostic complet pentru '{SelectedNetwork.SSID}'. Scor sănătate: {DoctorReport.OverallHealthScore}/100.";
            CentralViewMode = CentralViewMode.Doctor;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Eroare diagnostic AI: {ex.Message}";
        }
        finally
        {
            IsAnalyzingDoctor = false;
        }
    }

    [RelayCommand]
    private void SwitchToNormalView()
    {
        CentralViewMode = CentralViewMode.Normal;
        StatusMessage = "Vizualizare: Heatmap normal.";
    }

    [RelayCommand]
    private void SwitchToOptimizedView()
    {
        if (!IsOptimizationDone)
        {
            StatusMessage = "Rulați mai întâi 'Poziție Optimă Router' pentru a vedea simularea.";
            return;
        }
        CentralViewMode = CentralViewMode.Optimized;
        StatusMessage = "Vizualizare: Simulare semnal cu router la poziția optimă.";
    }

    [RelayCommand]
    private void SwitchToDoctorView()
    {
        CentralViewMode = CentralViewMode.Doctor;
        if (SelectedNetwork == null)
        {
            StatusMessage = "Selectează o rețea din panoul din stânga pentru a rula diagnosticul.";
        }
        else if (DoctorReport == null)
        {
            AnalyzeNetwork();
        }
    }

    [RelayCommand]
    private void RegisterMapElement(object parameter)
    {
        if (parameter is not MapElement element)
            return;

        _mapElements.Add(element);

        string elementName = ElementName(element.Type);

        StatusMessage = $"{elementName} adăugat la ({element.X:F0}, {element.Y:F0}) " +
                       $"- Penalizare semnal: {element.SignalPenalty} dBm";

        // push undo action
        PushUndoAction(
            undo: () =>
            {
                _mapElements.Remove(element);
                WeakReferenceMessenger.Default.Send(new RedrawMapElementsMessage(_mapElements));
                StatusMessage = $"Undo: {elementName} eliminat.";
            },
            redo: () =>
            {
                _mapElements.Add(element);
                WeakReferenceMessenger.Default.Send(new RedrawMapElementsMessage(_mapElements));
                StatusMessage = $"Redo: {elementName} readăugat.";
            });
    }

    private static string ElementName(ElementType type) => type switch
    {
        ElementType.Router       => "Router",
        ElementType.Fridge       => "Frigider",
        ElementType.Microwave    => "Microunde",
        ElementType.ConcreteWall => "Zid Beton",
        ElementType.BrickWall    => "Zid Cărămidă",
        ElementType.WoodDoor     => "Ușă Lemn",
        ElementType.TV           => "Televizor",
        _                        => "Obiect"
    };

    /// <summary>
    /// moves an obstacle already on the map (dragged by the user), with undo/redo.
    /// the element keeps its identity, so it is never counted twice in the calculations.
    /// </summary>
    public void MoveMapElement(MapElement element, System.Windows.Point from, System.Windows.Point to)
    {
        if (!_mapElements.Contains(element)) return;

        element.X = to.X;
        element.Y = to.Y;
        string elementName = ElementName(element.Type);
        StatusMessage = $"{elementName} mutat la ({to.X:F0}, {to.Y:F0}).";

        PushUndoAction(
            undo: () =>
            {
                element.X = from.X;
                element.Y = from.Y;
                WeakReferenceMessenger.Default.Send(new RedrawMapElementsMessage(_mapElements));
                StatusMessage = $"Undo: {elementName} readus la poziția inițială.";
            },
            redo: () =>
            {
                element.X = to.X;
                element.Y = to.Y;
                WeakReferenceMessenger.Default.Send(new RedrawMapElementsMessage(_mapElements));
                StatusMessage = $"Redo: {elementName} mutat din nou.";
            });
    }

    /// <summary>
    /// removes all obstacles from the model (a new empty grid plan starts from zero).
    /// </summary>
    public void ClearMapElements()
    {
        _mapElements.Clear();
        _undoStack.Clear();
        _redoStack.Clear();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    public IReadOnlyList<MapElement> GetMapElements() => _mapElements.AsReadOnly();

    [RelayCommand]
    private void GenerateHeatmap()
    {
        if (_surveyPoints.Count < 2)
        {
            StatusMessage = "Necesare cel puțin 2 puncte pentru generarea heatmap-ului.";
            return;
        }

        if (FloorPlan == null)
        {
            StatusMessage = "Încărcați mai întâi un plan.";
            return;
        }

        if (SelectedNetwork == null)
        {
            MessageBox.Show("Te rog selectează o rețea din listă pentru a-i vedea acoperirea!",
                            "Atenție", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusMessage = "Generare anulată. Nicio rețea selectată.";
            return;
        }

        StatusMessage = $"Se generează heatmap-ul pentru {SelectedNetwork.SSID}...";
        IsProcessing = true;
        ProcessingMessage = $"Generare heatmap · {SelectedNetwork.SSID}";

        int width  = MapWidthDip;   // DIP, same space as the survey points (BUG-2026-014)
        int height = MapHeightDip;
        double scara = IsCalibrated ? PixelsPerMeter : 50.0;

        WeakReferenceMessenger.Default.Send(
            new RequestHeatmapGenerationMessage(width, height, scara, SelectedNetwork.SSID, SelectedNetwork.Band));
    }

    // the "Save" button in the panel sends a message to MainWindow
    // which collects the current sketch and calls SaveProjectWithSketch
    [RelayCommand]
    private void SaveProject()
    {
        // ask MainWindow to collect the sketch and trigger the full save
        WeakReferenceMessenger.Default.Send(new RequestSaveWithSketchMessage());
    }

    /// <summary>
    /// full save: called from MainWindow when there is a sketch to include.
    /// </summary>
    public void SaveProjectWithSketch(
        System.Windows.Ink.StrokeCollection? sketchStrokes,
        System.Windows.Media.Imaging.BitmapSource? sketchPng)
    {
        // a plan with zones, obstacles or possible spots is worth saving too, even before any measurement
        if (_surveyPoints.Count == 0 && sketchStrokes == null && sketchPng == null && _mapElements.Count == 0)
        {
            MessageBox.Show("Nu ai nicio măsurătoare sau schiță de salvat!", "Informație",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            _projectService.SaveProject(
                _surveyPoints.ToList(),
                _mapElements.ToList(),
                PixelsPerMeter,
                IsCalibrated,
                sketchStrokes,
                sketchPng,
                SelectedNetwork?.SSID,
                SelectedNetwork?.Band,
                OptimizationZones.ToList(),
                CandidateSpots.ToList());

            string calibrareInfo = IsCalibrated ? $" | Scară: {PixelsPerMeter:F1} px/m" : "";
            StatusMessage = $"Proiect salvat! ({_surveyPoints.Count} puncte, " +
                            $"{_mapElements.Count} obstacole{calibrareInfo})";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Eroare la salvarea proiectului: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task LoadProjectAsync()
    {
        try
        {
            var (projectData, strokes) = _projectService.LoadProject();

            if (projectData != null)
                await ApplyLoadedProjectAsync(projectData, strokes, isAutoLoad: false);
            else
                StatusMessage = "Nu s-au găsit date în proiectul încărcat.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Eroare la încărcarea proiectului: {ex.Message}";
        }
    }

    /// <summary>
    /// silently loads the last saved project on startup if one exists. no dialog shown.
    /// </summary>
    public async Task TryAutoLoadLastProjectAsync()
    {
        var lastPath = ProjectService.GetLastProjectPath();
        if (lastPath == null) return;

        var result = MessageBox.Show(
            $"S-a găsit ultimul proiect salvat:\n{System.IO.Path.GetFileName(lastPath)}\n\nDorești să îl încarci automat?",
            "Restaurare Sesiune", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        try
        {
            var (projectData, strokes) = _projectService.LoadProjectFromPath(lastPath);
            if (projectData == null) return;

            await ApplyLoadedProjectAsync(projectData, strokes, isAutoLoad: true);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Eroare la restaurare sesiune: {ex.Message}";
        }
    }

    /// <summary>
    /// applies a loaded project to the view model and the canvases.
    /// shared by manual load and auto-load (before v2.2 the two had separate, duplicated copies).
    /// </summary>
    private async Task ApplyLoadedProjectAsync(
        ProjectData projectData,
        System.Windows.Ink.StrokeCollection? strokes,
        bool isAutoLoad)
    {
        // step 1: full reset of visual state and old data
        _surveyPoints.Clear();
        _mapElements.Clear();
        _undoStack.Clear();
        _redoStack.Clear();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        SurveyPointCount  = 0;
        HeatmapOverlay    = null;
        OptimizedHeatmapOverlay = null;
        DeadZoneOverlay   = null;
        IsOptimizationDone = false;
        DoctorReport      = null;
        BeforeStats       = null;
        ClearOptimizationResults();
        AfterStats        = null;
        CentralViewMode   = CentralViewMode.Normal;

        // step 2: load the plan from JSON before any redraw
        //    (so ResetMapCanvasMessage uses the correct dimensions)
        FloorPlan = null;   // clear the old plan from the binding
        if (!string.IsNullOrEmpty(projectData.SketchPngBase64))
        {
            var restoredPlan = await _mapService.LoadFromBase64Async(projectData.SketchPngBase64);
            if (restoredPlan != null)
                FloorPlan = restoredPlan;
        }

        // step 3: fully clear the visual canvases (with the new plan set)
        WeakReferenceMessenger.Default.Send(new ResetMapCanvasMessage());

        // step 4: populate data from JSON ("null" lists in a hand-edited file count as empty)
        foreach (var point in projectData.SurveyPoints ?? [])
            _surveyPoints.Add(point);

        foreach (var element in projectData.MapElements ?? [])
            _mapElements.Add(element);

        PixelsPerMeter   = projectData.PixelsPerMeter;
        IsCalibrated     = projectData.IsCalibrated;
        SurveyPointCount = _surveyPoints.Count;

        // optimization zones (v2.3); older projects have none
        OptimizationZones.Clear();
        foreach (var zone in projectData.Zones ?? [])
            OptimizationZones.Add(zone);
        OnPropertyChanged(nameof(HasZones));

        // possible router spots (v2.4); older projects have none
        CandidateSpots.Clear();
        foreach (var spot in projectData.CandidateSpots ?? [])
            CandidateSpots.Add(spot);
        OnPropertyChanged(nameof(HasCandidateSpots));

        // rebuild VisibleNetworks from data saved in the points, one entry per access point (BSSID)
        var networksFromSave = _surveyPoints
            .SelectMany(p => p.DetectedNetworks)
            .GroupBy(n => n.BSSID)
            .Select(g => new WifiNetwork
            {
                SSID           = g.First().SSID,
                BSSID          = g.Key,
                SignalStrength = (int)g.Average(n => n.SignalStrength),
                Channel        = g.First().Channel,
                FrequencyMhz   = g.First().FrequencyMhz
            })
            .OrderByDescending(n => n.SignalStrength)
            .ToList();

        VisibleNetworks.Clear();
        foreach (var net in networksFromSave)
            VisibleNetworks.Add(net);

        // restore the network that was selected at save time (same SSID + band), if the project has it
        WifiNetwork? savedSelection = null;
        if (!string.IsNullOrEmpty(projectData.SelectedSsid))
            savedSelection = VisibleNetworks.FirstOrDefault(n =>
                n.SSID == projectData.SelectedSsid &&
                (projectData.SelectedBand == null || n.Band == projectData.SelectedBand));

        if (savedSelection != null)
            SelectedNetwork = savedSelection;
        else if (VisibleNetworks.Count > 0)
            SelectedNetwork = VisibleNetworks[0];

        // step 5: redraw visually on the clean canvas
        WeakReferenceMessenger.Default.Send(new RedrawSurveyPointsMessage(_surveyPoints));
        WeakReferenceMessenger.Default.Send(new RedrawMapElementsMessage(_mapElements));
        WeakReferenceMessenger.Default.Send(new RedrawZonesMessage());

        if (strokes != null)
            WeakReferenceMessenger.Default.Send(new RestoreSketchMessage(strokes));

        if (isAutoLoad)
        {
            StatusMessage = $"Sesiune restaurată: {_surveyPoints.Count} puncte, {VisibleNetworks.Count} rețele.";
        }
        else
        {
            string calibrareInfo = IsCalibrated
                ? $" | Scară: {PixelsPerMeter:F1} px/m"
                : " | Fără calibrare";
            string reteleInfo = VisibleNetworks.Count > 0
                ? $", {VisibleNetworks.Count} rețele restaurate"
                : "";

            StatusMessage = $"Proiect încărcat! ({_surveyPoints.Count} puncte{reteleInfo}{calibrareInfo})";
        }

        // step 6: generate the heatmap if there is enough data
        if (FloorPlan != null && _surveyPoints.Count >= 2 && SelectedNetwork != null)
            GenerateHeatmap();
    }

    public IReadOnlyList<SurveyPoint> GetSurveyPoints() => _surveyPoints.AsReadOnly();

    [RelayCommand]
    private void CalculateOptimalRouter() // no longer async
    {
        if (FloorPlan == null)
        {
            MessageBox.Show("Încarcă o hartă mai întâi!", "Eroare",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // v2.10: a router placed on the plan is enough for a prediction (the walls describe the home)
        bool hasPlacedRouter = _mapElements.Any(e => e.Type == ElementType.Router);
        if (_surveyPoints.Count < 2 && !hasPlacedRouter)
        {
            MessageBox.Show("Avem nevoie de cel puțin 2 puncte pentru a delimita zona casei,\n" +
                            "sau de routerul marcat pe hartă (unealta Router) pentru o predicție fără măsurători.",
                "Atenție", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        StatusMessage = "Calculăm poziția optimă folosind AI Multi-Criteria...";
        IsProcessing = true;
        ProcessingMessage = "Optimizare AI · Hierarchical Grid Search";

        double scara = IsCalibrated ? PixelsPerMeter : 50.0;
        double width  = MapWidthDip;   // DIP, same space as the survey points (BUG-2026-014)
        double height = MapHeightDip;

        // send the band and SSID of the selected network (band parameters + model calibration)
        WifiBand band = SelectedNetwork?.Band ?? WifiBand.Band24;
        string? ssid  = SelectedNetwork?.SSID;
        // v2.4: practical constraints + the band to plan for (null = the measured band)
        var constraints = new OptimizationConstraints(CandidateSpots.ToList(), SelectedRelocation.Meters);
        WifiBand? targetBand = UseWifi7Mlo ? null : SelectedOptimizationBand.Band;
        // v2.5: optional mesh plan, computed after the single-router search
        var mesh = new MeshSettings(SelectedMeshOption.Nodes, KeepMainRouterFixed);
        if (mesh.IsMesh) ProcessingMessage = "Optimizare AI · Grid Search + Simulated Annealing (mesh)";
        WeakReferenceMessenger.Default.Send(new RequestOptimalRouterMessage(
            width, height, scara, band, ssid, UseWifi7Mlo, targetBand, constraints, mesh));
    }

    [RelayCommand]
    private void ClearSurveyPoints()
    {
        _surveyPoints.Clear();
        _undoStack.Clear();
        _redoStack.Clear();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        SurveyPointCount = 0;
        HeatmapOverlay   = null;
        DeadZoneOverlay  = null;
        // the optimization was computed from these points: before v2.6 its positions, heatmap
        // and Before/After statistics stayed on screen after the points were gone
        OptimizedHeatmapOverlay = null;
        IsOptimizationDone      = false;
        BeforeStats             = null;
        ClearOptimizationResults();
        AfterStats              = null;
        if (CentralViewMode == CentralViewMode.Optimized) CentralViewMode = CentralViewMode.Normal;
        StatusMessage    = "Punctele de survey au fost șterse. Pereții și obstacolele sunt păstrate.";

        // clear only survey point visuals — keep strokes and obstacles
        WeakReferenceMessenger.Default.Send(new ClearSurveyPointsMessage());
    }

    /// <summary>
    /// full reset, as if the application had just started.
    /// clears everything: plan, points, obstacles, heatmap, sketch.
    /// </summary>
    [RelayCommand]
    private void ResetAll()
    {
        _surveyPoints.Clear();
        _mapElements.Clear();
        _undoStack.Clear();
        _redoStack.Clear();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        SurveyPointCount        = 0;
        FloorPlan               = null;
        HeatmapOverlay          = null;
        DeadZoneOverlay         = null;
        OptimizedHeatmapOverlay = null;
        IsOptimizationDone      = false;
        BeforeStats             = null;
        ClearOptimizationResults();
        ClearZones();
        ClearCandidateSpots();
        AfterStats              = null;
        DoctorReport            = null;
        IsCalibrated            = false;
        PixelsPerMeter          = 50.0;
        CentralViewMode         = CentralViewMode.Normal;
        VisibleNetworks.Clear();
        SelectedNetwork         = null;
        CurrentWizardStep       = WizardStep.ScanWifi;
        StatusMessage           = "Reset complet efectuat. Încarcă un plan nou pentru a începe.";

        WeakReferenceMessenger.Default.Send(new ResetMapCanvasMessage());
        WeakReferenceMessenger.Default.Send(new ClearSurveyPointsMessage());
    }
}

public sealed class StartCalibrationFromWizardMessage { }
public sealed class ActivateDrawLineForCalibrationMessage { }

public sealed class ClearSurveyPointsMessage
{
}

public sealed class RedrawSurveyPointsMessage
{
    public IReadOnlyList<SurveyPoint> SurveyPoints { get; }

    public RedrawSurveyPointsMessage(IReadOnlyList<SurveyPoint> surveyPoints)
    {
        SurveyPoints = surveyPoints;
    }
}

public sealed class RedrawMapElementsMessage
{
    public IReadOnlyList<MapElement> MapElements { get; }

    public RedrawMapElementsMessage(IReadOnlyList<MapElement> mapElements)
    {
        MapElements = mapElements;
    }
}

/// <summary>
/// one line of the JURNAL panel: when a status message was shown and its text
/// </summary>
public sealed record StatusLogEntry(DateTime Time, string Message)
{
    public string TimeText => Time.ToString("HH:mm:ss");
}

public sealed class RestoreSketchMessage
{
    public System.Windows.Ink.StrokeCollection Strokes { get; }

    public RestoreSketchMessage(System.Windows.Ink.StrokeCollection strokes)
    {
        Strokes = strokes;
    }
}

public sealed class RequestSaveWithSketchMessage
{
}

/// <summary>
/// asks MainWindow to reset the visual canvases (walls, stamps, transforms).
/// </summary>
public sealed class ResetMapCanvasMessage
{
}

// message for calculating the optimal router position
public sealed class RequestOptimalRouterMessage
{
    public double Width   { get; }
    public double Height  { get; }
    public double  Scale       { get; }
    public WifiBand Band       { get; }   // band of the selected network (from the real frequency)
    public string? TargetSSID  { get; }   // SSID of the selected network, for the model calibration
    public bool    UseWifi7Mlo { get; }   // simulate a WiFi 7 router (MLO on 2.4 + 5 + 6 GHz)
    public WifiBand? TargetBand { get; }  // band to plan for (v2.4); null = Band (the measured one)
    public OptimizationConstraints Constraints { get; }  // possible spots + max relocation (v2.4)
    public MeshSettings Mesh { get; }                    // number of mesh nodes + fixed main router (v2.5)

    public RequestOptimalRouterMessage(double w, double h, double scale, WifiBand band, string? ssid, bool useWifi7Mlo,
                                       WifiBand? targetBand = null, OptimizationConstraints? constraints = null,
                                       MeshSettings? mesh = null)
    {
        Width = w; Height = h; Scale = scale; Band = band; TargetSSID = ssid; UseWifi7Mlo = useWifi7Mlo;
        TargetBand = targetBand; Constraints = constraints ?? OptimizationConstraints.None;
        Mesh = mesh ?? MeshSettings.None;
    }
}

public sealed class RequestHeatmapGenerationMessage
{
    public int Width { get; }
    public int Height { get; }
    public double Scale { get; }
    public string TargetSSID { get; }
    public WifiBand Band { get; }

    public RequestHeatmapGenerationMessage(int w, int h, double scale, string targetSsid, WifiBand band)
    {
        Width = w; Height = h; Scale = scale; TargetSSID = targetSsid; Band = band;
    }
}

/// <summary>
/// asks MainWindow to redraw the optimization zones (after add, delete, load or reset).
/// </summary>
public sealed class RedrawZonesMessage
{
}

/// <summary>
/// sent when the user selects another recommended position: MainWindow regenerates
/// the optimized heatmap for it and redraws the router markers.
/// </summary>
public sealed class CandidateSelectedMessage
{
    public RouterCandidate Candidate { get; }

    public CandidateSelectedMessage(RouterCandidate candidate)
    {
        Candidate = candidate;
    }
}
