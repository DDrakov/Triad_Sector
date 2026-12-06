namespace Content.Server._Eclipse.NPC.HTN;

// Set when the NPC couldn't path to its target, so path-based branches are skipped for a while.
[RegisterComponent]
public sealed partial class NPCUnreachableComponent : Component
{
    [ViewVariables]
    public TimeSpan Until;
}
