using System.Windows;

namespace WifiSignalOptimizer.Models;

/// <summary>
/// how one priority zone is served by a candidate router position.
/// "Before" values come from the measured heatmap (IDW), "After" values from the simulation.
/// </summary>
public sealed record ZoneResult(
    string ZoneName,
    double TargetDbm,
    double AvgSignal,           // simulated average signal in the zone (dBm)
    double MinSignal,           // simulated weakest point of the zone (dBm)
    double PercentMeeting,      // % of the zone at or above the target
    double? BeforeAvgSignal,    // measured average today, null without measurements
    double? BeforePercentMeeting,
    double AvgWalls)            // average walls crossed from the router to the zone
{
    public bool MeetsTarget => PercentMeeting >= 90.0;
}

/// <summary>
/// a router position proposed by the AI, with everything needed to explain the choice:
/// score breakdown, coverage statistics, per-zone results and readable reasons.
/// Rank 0 is the current router (for comparison), 1..N are the recommendations,
/// MeshRank is the multi-node mesh plan (v2.5).
/// </summary>
public sealed class RouterCandidate
{
    public int    Rank     { get; init; }
    public Point  Position { get; init; }
    public bool   IsCurrentRouter { get; init; }

    // score breakdown (each component normalized 0..1, Total 0..1)
    public double Score            { get; init; }
    public double MinSignalScore   { get; init; }
    public double UniformityScore  { get; init; }
    public double PositionScore    { get; init; }
    public double? ZoneScore       { get; init; }   // null when no priority zones exist

    public CoverageStats Stats     { get; init; } = new(0, 0, 0, 0, 0, -100, 0, 0, 0);
    public double WeakestSignal    { get; init; }   // simulated weakest point of the coverage area (dBm)
    public IReadOnlyList<ZoneResult> Zones { get; init; } = [];

    /// <summary>distance from the current router, in meters (null if the current router is unknown).</summary>
    public double? DistanceFromCurrentM { get; init; }

    /// <summary>concrete reasons for the choice, in Romanian, shown in the details panel.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = [];

    /// <summary>name of the possible spot this position comes from (v2.4), null for free search.</summary>
    public string? SpotName { get; init; }

    // mesh plan (v2.5): Position = the main router, MeshNodes = main router + satellites

    /// <summary>rank of the mesh plan; keeps it apart from the single-router ranks 0..N (heatmap cache key).</summary>
    public const int MeshRank = 100;

    public IReadOnlyList<MeshNode> MeshNodes { get; init; } = [];
    public double? BackhaulScore { get; init; }   // 0..1, quality of the links between mesh nodes
    public MeshSearchInfo? MeshSearch { get; init; }
    public bool IsMesh => MeshNodes.Count > 1;

    /// <summary>every transmitter of this candidate (one for a single router, all nodes for a mesh plan).</summary>
    public IReadOnlyList<Point> Transmitters => IsMesh ? MeshNodes.Select(n => n.Position).ToList() : [Position];

    public int    ScorePercent => (int)Math.Round(Score * 100);
    public string Title => IsCurrentRouter ? "Poziția actuală"
                         : IsMesh ? $"Mesh · {MeshNodes.Count} noduri"
                         : SpotName != null ? $"#{Rank} · {SpotName}"
                         : $"Varianta #{Rank}";
    public string ShortSummary => IsCurrentRouter
        ? $"{ScorePercent}/100 · referință"
        : IsMesh
        ? $"{ScorePercent}/100 · {Stats.CoveragePercent:F0}% acoperire · backhaul min " +
          $"{MeshNodes.Where(n => n.BackhaulDbm.HasValue).Min(n => n.BackhaulDbm!.Value):F0} dBm"
        : $"{ScorePercent}/100 · {Stats.CoveragePercent:F0}% acoperire" +
          (DistanceFromCurrentM is double d ? $" · {d:F1} m" : "");
}
