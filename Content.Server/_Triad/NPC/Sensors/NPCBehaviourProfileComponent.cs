/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

namespace Content.Server._Triad.NPC.Sensors;

public enum NPCBehaviourProfile : byte
{
    // Covers when suppressed, pursues, retreats when badly hurt.
    Normal,

    // Never covers or retreats, remembers longer.
    Aggressive,

    // Covers on the first round, never pursues, retreats early.
    Passive,
}

// Writes the profile's blackboard values at MapInit. Values already set in the HTN blackboard are kept.
[RegisterComponent, Access(typeof(NPCBehaviourProfileSystem))]
public sealed partial class NPCBehaviourProfileComponent : Component
{
    [DataField]
    public NPCBehaviourProfile Profile = NPCBehaviourProfile.Normal;

    // Walk back to the spawn point when idle.
    [DataField]
    public bool ReturnToPost = true;

    [DataField]
    public float HomeRange = 10f;
}
