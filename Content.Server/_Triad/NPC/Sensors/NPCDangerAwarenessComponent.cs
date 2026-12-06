/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

namespace Content.Server._Triad.NPC.Sensors;

// Spots primed grenades in sight and writes DangerCoordinates and DangerRadius.
[RegisterComponent, Access(typeof(NPCDangerSystem))]
public sealed partial class NPCDangerAwarenessComponent : Component
{
    [DataField]
    public float UpdateInterval = 0.25f;

    // How far to look for grenades.
    [DataField]
    public float ScanRange = 10f;

    [DataField]
    public float MinReactionDelay = 0.2f;

    [DataField]
    public float MaxReactionDelay = 0.6f;

    // Chance to notice a grenade at all.
    [DataField]
    public float NoticeChance = 1f;

    [ViewVariables]
    public TimeSpan NextUpdate;

    [ViewVariables]
    public EntityUid? Grenade;

    [ViewVariables]
    public bool Noticed;

    [ViewVariables]
    public TimeSpan ReactAt;
}

// Overrides the danger radius of a grenade, or marks it harmless.
[RegisterComponent]
public sealed partial class NPCDangerRadiusComponent : Component
{
    [DataField]
    public float Radius = 3f;

    [DataField]
    public bool Ignore;
}
