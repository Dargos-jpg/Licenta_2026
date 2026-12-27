using System.Text.Json.Serialization;
using System.Windows;

namespace WifiSignalOptimizer.Models;

/// <summary>
/// how a zone drawn by the user influences the AI optimization.
/// </summary>
public enum ZoneKind
{
    Priority  = 0,   // the signal must reach a target here (office, living room)
    Ignored   = 1,   // coverage here does not matter (balcony, garage, yard)
    Forbidden = 2    // the router cannot be placed here (bathroom, outside)
}

/// <summary>
/// rectangular zone drawn on the floor plan (customizable AI optimization, v2.3).
/// coordinates are in map units (the same space as survey points and obstacles).
/// </summary>
public sealed class OptimizationZone
{
    public Guid     Id         { get; set; } = Guid.NewGuid();
    public string   Name       { get; set; } = "";
    public ZoneKind Kind       { get; set; } = ZoneKind.Priority;

    public double X      { get; set; }
    public double Y      { get; set; }
    public double Width  { get; set; }
    public double Height { get; set; }

    /// <summary>minimum signal required in the zone (dBm), used only for Priority zones.</summary>
    public double TargetDbm  { get; set; } = -67;

    /// <summary>name of the requirement preset the target came from (e.g. "Apeluri video").</summary>
    public string PresetName { get; set; } = "";

    /// <summary>1 = low, 2 = normal, 3 = high; weight of the zone in the score.</summary>
    public int Importance { get; set; } = 2;

    public bool Contains(Point p) =>
        p.X >= X && p.X <= X + Width && p.Y >= Y && p.Y <= Y + Height;

    [JsonIgnore]
    public Point Center => new(X + Width / 2, Y + Height / 2);

    [JsonIgnore]
    public string KindLabel => Kind switch
    {
        ZoneKind.Priority  => "Prioritară",
        ZoneKind.Ignored   => "Ignorată",
        _                  => "Interzisă router"
    };

    /// <summary>one-line description shown in the zone list.</summary>
    [JsonIgnore]
    public string Description => Kind switch
    {
        ZoneKind.Priority  => $"{PresetName} · ≥ {TargetDbm:F0} dBm · importanță {ImportanceLabel}",
        ZoneKind.Ignored   => "nu contează la acoperire",
        _                  => "routerul nu poate fi pus aici"
    };

    [JsonIgnore]
    public string ImportanceLabel => Importance switch
    {
        >= 3 => "mare",
        <= 1 => "mică",
        _    => "normală"
    };
}

/// <summary>
/// signal requirement for a type of use, chosen when drawing a priority zone.
/// thresholds follow the usual WiFi design guidelines (Ekahau / Cisco voice and video design):
/// -67 dBm is the common minimum for real-time voice/video, -60 dBm for high throughput.
/// </summary>
public sealed record SignalRequirementPreset(string Name, double TargetDbm, string Description);

public static class SignalRequirementPresets
{
    public static readonly IReadOnlyList<SignalRequirementPreset> All =
    [
        new("Gaming / Streaming 4K", -60, "latență mică și debit mare"),
        new("Apeluri video",         -67, "Zoom / Teams / WhatsApp fără întreruperi"),
        new("Navigare / Email",      -70, "web, social media, muzică"),
        new("Smart home / IoT",      -75, "senzori, prize, becuri inteligente")
    ];
}
