/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Robust.Shared.Map;

namespace Content.Server._Triad.NPC.HTN;

// Firing spot this NPC has claimed, so allies pick somewhere else.
[RegisterComponent]
public sealed partial class NPCFiringPositionComponent : Component
{
    [ViewVariables]
    public MapCoordinates Spot;

    // Where the target stood when the spot was picked.
    [ViewVariables]
    public MapCoordinates TargetPos;

    [ViewVariables]
    public TimeSpan Expires;

    // Only a pick in the same mode reuses the spot.
    [ViewVariables]
    public FiringPositionMode Mode;
}
