namespace Content.Server._Eclipse.NPC.HTN;

// Named HTN cooldowns, e.g. so a mob doesn't flip-flop between retreating and charging.
[RegisterComponent]
public sealed partial class NPCCooldownsComponent : Component
{
    [ViewVariables]
    public Dictionary<string, TimeSpan> Until = new();
}
