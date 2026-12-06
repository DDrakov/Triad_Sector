/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

namespace Content.Server._Triad.NPC.Sensors;

// Counts hostile rounds and laser shots flying past and writes IncomingFire and Suppressed.
[RegisterComponent, Access(typeof(NPCSuppressionSystem))]
public sealed partial class NPCSuppressionComponent : Component
{
    [DataField]
    public float UpdateInterval = 0.2f;

    // Near-miss radius in tiles.
    [DataField]
    public float Radius = 2.5f;

    // IncomingFire lost per second.
    [DataField]
    public float Decay = 1f;

    // Added when hit by a hostile.
    [DataField]
    public float DamageBonus = 1f;

    [ViewVariables]
    public float IncomingFire;

    [ViewVariables]
    public TimeSpan NextUpdate;

    // Projectiles already counted.
    [ViewVariables]
    public HashSet<EntityUid> Seen = new();

    // Last hostile laser shooter since the previous update.
    [ViewVariables]
    public EntityUid? HitscanShooter;
}
