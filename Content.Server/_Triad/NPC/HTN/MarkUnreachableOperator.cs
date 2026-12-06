/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Robust.Shared.Timing;

namespace Content.Server._Triad.NPC.HTN;

// Marks the NPC unreachable so path branches skip pathfinding for a few seconds.
public sealed partial class MarkUnreachableOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IGameTiming _timing = default!;

    [DataField]
    public float Duration = 3f;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var comp = _entManager.EnsureComponent<NPCUnreachableComponent>(owner);
        var curTime = _timing.CurTime;

        // Only refresh once the old mark ran out, or path branches stay skipped forever.
        if (curTime >= comp.Until)
            comp.Until = curTime + TimeSpan.FromSeconds(Duration);

        return (true, null);
    }
}
