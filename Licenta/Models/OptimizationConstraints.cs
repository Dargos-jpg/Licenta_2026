using System.Text.Json.Serialization;
using System.Windows;

namespace WifiSignalOptimizer.Models;

/// <summary>
/// a place where the router can really be installed (power outlet, ethernet socket, shelf),
/// marked by the user on the floor plan (v2.4). when at least one spot exists, the AI
/// evaluates only these places instead of searching the whole home.
/// coordinates are in map units (the same space as survey points and obstacles).
/// </summary>
public sealed class CandidateSpot
{
    public Guid   Id   { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public double X    { get; set; }
    public double Y    { get; set; }

    [JsonIgnore]
    public Point Position => new(X, Y);

    [JsonIgnore]
    public string Description => $"({X:F0}, {Y:F0})";
}

/// <summary>
/// practical limits for the optimization (v2.4):
///   Spots          -> evaluate only these places (empty = search the whole home)
///   MaxRelocationM -> the router may move at most this many meters from its current position (null = no limit)
/// </summary>
public sealed record OptimizationConstraints(
    IReadOnlyList<CandidateSpot> Spots,
    double? MaxRelocationM)
{
    public static readonly OptimizationConstraints None = new([], null);

    public bool HasSpots => Spots.Count > 0;
}

/// <summary>band choice for the optimization; Band = null means "the band of the selected network".</summary>
public sealed record BandOption(string Label, WifiBand? Band)
{
    public static readonly IReadOnlyList<BandOption> All =
    [
        new("Auto",    null),
        new("2.4 GHz", WifiBand.Band24),
        new("5 GHz",   WifiBand.Band5),
        new("6 GHz",   WifiBand.Band6)
    ];
}

/// <summary>maximum relocation distance of the router; Meters = null means no limit.</summary>
public sealed record RelocationOption(string Label, double? Meters)
{
    public static readonly IReadOnlyList<RelocationOption> All =
    [
        new("Oriunde", null),
        new("2 m",     2),
        new("3 m",     3),
        new("5 m",     5),
        new("8 m",     8)
    ];
}
