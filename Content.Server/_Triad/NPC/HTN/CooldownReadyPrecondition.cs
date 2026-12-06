/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;
using Robust.Shared.Timing;

namespace Content.Server._Triad.NPC.HTN;

// True when the named cooldown from SetCooldownOperator has run out (or was never set).
public sealed partial class CooldownReadyPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IGameTiming _timing = default!;

    [DataField(required: true)]
    public string Key = string.Empty;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        return !_entManager.TryGetComponent<NPCCooldownsComponent>(owner, out var comp) ||
               !comp.Until.TryGetValue(Key, out var until) ||
               _timing.CurTime >= until;
    }
}
