using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Robust.Shared.Timing;

namespace Content.Server._Eclipse.NPC.HTN;

// Put in branches that only plan when the path branches failed. Marks the NPC so those branches
// skip their pathfinding for a few seconds instead of failing it again every replan.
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

        // Only set once the old mark ran out, i.e. the path branches were tried again and failed.
        // Refreshing while marked would keep them skipped forever.
        if (curTime >= comp.Until)
            comp.Until = curTime + TimeSpan.FromSeconds(Duration);

        return (true, null);
    }
}
