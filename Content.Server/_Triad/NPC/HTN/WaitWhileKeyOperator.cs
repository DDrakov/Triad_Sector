/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;

namespace Content.Server._Triad.NPC.HTN;

// Waits until a blackboard key is removed, e.g. until the grenade has gone off.
public sealed partial class WaitWhileKeyOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;

    private const string TimeKey = "EclipseWaitWhileTime";

    [DataField(required: true)]
    public string Key = string.Empty;

    // Give up after this.
    [DataField]
    public float MaxTime = 10f;

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        blackboard.SetValue(TimeKey, 0f);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        if (!blackboard.ContainsKey(Key))
            return HTNOperatorStatus.Finished;

        var time = blackboard.GetValueOrDefault<float>(TimeKey, _entManager) + frameTime;
        blackboard.SetValue(TimeKey, time);

        return time >= MaxTime ? HTNOperatorStatus.Finished : HTNOperatorStatus.Continuing;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);
        blackboard.Remove<float>(TimeKey);
    }
}
