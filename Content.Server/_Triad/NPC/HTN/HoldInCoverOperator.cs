/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server._Triad.NPC.Sensors;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Combat.Ranged;
using Robust.Shared.Random;

namespace Content.Server._Triad.NPC.HTN;

// Waits in cover and returns fire if the target shows itself. Ends on a timer or when the fire dies down.
public sealed partial class HoldInCoverOperator : HTNOperator, IHtnConditionalShutdown
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IRobustRandom _random = default!;
    private GunOperator _gun = default!;

    private const string TimeKey = "EclipseHoldTime";
    private const string EndKey = "EclipseHoldEnd";
    private const string GunKey = "EclipseHoldGun";

    [DataField]
    public string TargetKey = "Target";

    [DataField]
    public float MinHoldTime = 6f;

    [DataField]
    public float MaxHoldTime = 8f;

    // Leave early once IncomingFire drops below this fraction of CoverThreshold...
    [DataField]
    public float ReleaseFraction = 0.25f;

    // ...but not before this.
    [DataField]
    public float MinTime = 1.5f;

    public HTNPlanState ShutdownState => HTNPlanState.TaskFinished;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _gun = new GunOperator { TargetKey = TargetKey };
        _gun.Initialize(sysManager);
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);

        // No target means we're hiding from a noise or an unseen shooter.
        var hasGun = blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) && target.IsValid();
        if (hasGun)
            _gun.Startup(blackboard);

        blackboard.SetValue(GunKey, hasGun);
        blackboard.SetValue(TimeKey, 0f);
        blackboard.SetValue(EndKey, _random.NextFloat(MinHoldTime, MaxHoldTime));
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var hasGun = blackboard.GetValueOrDefault<bool>(GunKey, _entManager);

        // A target showed up while hiding: shoot back.
        if (!hasGun &&
            blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) &&
            target.IsValid() &&
            !_entManager.Deleted(target))
        {
            _gun.Startup(blackboard);
            blackboard.SetValue(GunKey, true);
            hasGun = true;
        }

        if (hasGun && _gun.Update(blackboard, frameTime) == HTNOperatorStatus.Failed)
            return HTNOperatorStatus.Failed;

        var time = blackboard.GetValueOrDefault<float>(TimeKey, _entManager) + frameTime;
        blackboard.SetValue(TimeKey, time);

        if (time >= blackboard.GetValueOrDefault<float>(EndKey, _entManager))
            return HTNOperatorStatus.Finished;

        if (time < MinTime)
            return HTNOperatorStatus.Continuing;

        var threshold = blackboard.GetValueOrDefault<float>(EclipseBlackboard.CoverThreshold, _entManager);
        if (threshold <= 0f)
            threshold = EclipseBlackboard.DefaultCoverThreshold;

        var fire = blackboard.GetValueOrDefault<float>(EclipseBlackboard.IncomingFire, _entManager);
        return fire < threshold * ReleaseFraction ? HTNOperatorStatus.Finished : HTNOperatorStatus.Continuing;
    }

    public void ConditionalShutdown(NPCBlackboard blackboard)
    {
        if (blackboard.GetValueOrDefault<bool>(GunKey, _entManager))
            _gun.ConditionalShutdown(blackboard);
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);
        if (blackboard.GetValueOrDefault<bool>(GunKey, _entManager))
            _gun.TaskShutdown(blackboard, status);

        blackboard.Remove<float>(TimeKey);
        blackboard.Remove<float>(EndKey);
        blackboard.Remove<bool>(GunKey);
    }
}
