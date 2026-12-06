/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

namespace Content.Server._Triad.NPC.Sensors;

// Gunshots and loud actions from non-friendly sources become a contact to pursue.
[RegisterComponent, Access(typeof(NPCHearingSystem))]
public sealed partial class NPCHearingComponent : Component
{
    // Multiplies every noise radius. Up to 1, lower for hard-of-hearing mobs.
    [DataField]
    public float RangeModifier = 1f;
}

// Put on an action prototype to make using it audible to NPCs.
[RegisterComponent]
public sealed partial class NPCNoiseOnUseComponent : Component
{
    [DataField]
    public float Radius = 10f;
}
