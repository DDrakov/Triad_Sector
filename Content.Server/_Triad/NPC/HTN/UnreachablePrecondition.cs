/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;
using Robust.Shared.Timing;

namespace Content.Server._Triad.NPC.HTN;

// True while the NPC is marked unreachable (MarkUnreachableOperator). Use invert on path branches.
public sealed partial class UnreachablePrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IGameTiming _timing = default!;

    [DataField]
    public bool Invert;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        var marked = _entManager.TryGetComponent<NPCUnreachableComponent>(owner, out var comp) &&
                     _timing.CurTime < comp.Until;

        return marked ^ Invert;
    }
}
