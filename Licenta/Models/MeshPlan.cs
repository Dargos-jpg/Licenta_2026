using System.Windows;

namespace WifiSignalOptimizer.Models;

/// <summary>
/// one node of a mesh plan (v2.5): the main router (index 0) or a satellite.
/// a satellite connects wirelessly (backhaul) to its parent node; BackhaulDbm is the
/// simulated signal of that link, null for the main router.
/// </summary>
public sealed record MeshNode(
    Point  Position,
    bool   IsMain,
    int?   ParentIndex,
    double? BackhaulDbm)
{
    /// <summary>quality of the backhaul link, as shown in the explanations.</summary>
    public static string LinkQuality(double dbm) => dbm switch
    {
        >= -55 => "excelentă",
        >= -65 => "bună",
        >= -75 => "acceptabilă",
        _      => "prea slabă"
    };
}

/// <summary>
/// what the user asked for: total number of nodes (main router included) and whether
/// the main router stays where it is (typical when it sits at the ISP / fiber entry point).
/// Nodes = 1 means no mesh, only the single-router optimization runs.
/// </summary>
public sealed record MeshSettings(int Nodes, bool KeepMainFixed)
{
    public static readonly MeshSettings None = new(1, true);

    public bool IsMesh => Nodes > 1;
}

/// <summary>mesh choice for the sidebar chips (v2.5).</summary>
public sealed record MeshOption(string Label, int Nodes)
{
    public static readonly IReadOnlyList<MeshOption> All =
    [
        new("Fără",     1),
        new("2 noduri", 2),
        new("3 noduri", 3),
        new("4 noduri", 4)
    ];
}

/// <summary>
/// how the mesh plan was found, for the explanations and the test report:
///   Simulated Annealing -> iterations, accepted moves, score of the greedy start
///   possible spots      -> number of combinations evaluated exhaustively
/// </summary>
public sealed record MeshSearchInfo(
    bool   Exhaustive,
    int    Iterations,       // SA iterations, or combinations evaluated in spot mode
    int    AcceptedMoves,    // SA only
    double InitialScore,     // greedy start (SA) / worst combination (spots), 0..1
    double FinalScore);
