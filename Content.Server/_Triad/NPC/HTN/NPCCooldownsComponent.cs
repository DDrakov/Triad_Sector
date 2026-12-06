/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

namespace Content.Server._Triad.NPC.HTN;

// Named HTN cooldowns, e.g. so a mob doesn't flip-flop between retreating and charging.
[RegisterComponent]
public sealed partial class NPCCooldownsComponent : Component
{
    [ViewVariables]
    public Dictionary<string, TimeSpan> Until = new();
}
