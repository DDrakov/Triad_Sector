/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

namespace Content.Server._Triad.NPC.HTN;

// Set when the NPC couldn't path to its target, so path-based branches are skipped for a while.
[RegisterComponent]
public sealed partial class NPCUnreachableComponent : Component
{
    [ViewVariables]
    public TimeSpan Until;
}
