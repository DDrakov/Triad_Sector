using Content.Server._Mono.NPC.HTN;

namespace Content.Server._Triad.NPC;

/// <summary>
/// Per-core tuning for ship AI, read by <see cref="ShipOperator"/>s with <see cref="ShipOperator.UseProfile"/> set.
/// Lets cores share one HTN. Defaults match the operators' own.
/// </summary>
[RegisterComponent]
public sealed partial class ShipAiProfileComponent : Component
{
    /// <summary>
    /// Distance to keep from the target.
    /// </summary>
    [DataField]
    public float Range = 5f;

    /// <summary>
    /// How far from <see cref="Range"/> we can be, either way. If null, anywhere inside it is fine.
    /// </summary>
    [DataField]
    public float? RangeTolerance = null;

    /// <summary>
    /// Max speed to count as arrived. Null ignores speed.
    /// </summary>
    [DataField]
    public float? InRangeMaxSpeed = 0.1f;

    [DataField]
    public ShipSteeringMode Mode = ShipSteeringMode.GoToRange;

    /// <summary>
    /// Degrees to lead our destination by when orbiting. Higher orbits faster.
    /// </summary>
    [DataField]
    public float OrbitOffset = 30f;

    /// <summary>
    /// Degrees to turn away from the target direction, e.g. 90 for broadsides.
    /// </summary>
    [DataField]
    public float TargetRotation = 0f;

    [DataField]
    public bool AlwaysFaceTarget = false;

    /// <summary>
    /// Whether to match velocity with the target.
    /// </summary>
    [DataField]
    public bool LeadingEnabled = true;

    /// <summary>
    /// How unwilling we are to brake. Higher means less willing.
    /// </summary>
    [DataField]
    public float BrakeThreshold = 0.75f;

    [DataField]
    public bool AvoidCollisions = true;

    /// <summary>
    /// Whether to dodge shipgun projectiles.
    /// </summary>
    [DataField]
    public bool AvoidProjectiles = false;

    /// <summary>
    /// Directions to consider when dodging.
    /// </summary>
    [DataField]
    public int EvasionSectorCount = 24;

    /// <summary>
    /// Thrust levels to consider when dodging.
    /// </summary>
    [DataField]
    public int EvasionSectorDepth = 2;

    /// <summary>
    /// How well to lead shots, from 0 to 1.
    /// </summary>
    [DataField]
    public float LeadingAccuracy = 1f;

    /// <summary>
    /// How far to look for targets. If null, uses the query's range.
    /// </summary>
    [DataField]
    public float? TargetRange = null;
}
