using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Combat.Ranged;
using Robust.Shared.Timing;

namespace Content.Server._Eclipse.NPC.HTN;

// GunOperator that ends the plan when the firing spot goes stale, so the NPC picks a new one.
public sealed partial class SpacedGunOperator : HTNOperator, IHtnConditionalShutdown
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IGameTiming _timing = default!;
    private SharedTransformSystem _transform = default!;
    private GunOperator _gun = default!;

    private const string LostSightKey = "EclipseLostSightTime";

    [DataField]
    public string TargetKey = "Target";

    // Re-pick when the target moves this far from where it was when the spot was picked.
    [DataField]
    public float RepickDistance = 3f;

    // Re-pick after losing sight of the target for this long.
    [DataField]
    public float LostSightTime = 2f;

    // A target still in sight only forces a re-pick past this range.
    [DataField]
    public float MaxHoldRange = 12f;

    // How long a spot that lost sight is avoided.
    [DataField]
    public float BlockedTime = 8f;

    public HTNPlanState ShutdownState => _gun.ShutdownState;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _transform = sysManager.GetEntitySystem<SharedTransformSystem>();
        _gun = new GunOperator { TargetKey = TargetKey };
        _gun.Initialize(sysManager);
    }

    public override Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        return _gun.Plan(blackboard, cancelToken);
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        _gun.Startup(blackboard);
        blackboard.SetValue(LostSightKey, 0f);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var status = _gun.Update(blackboard, frameTime);
        if (status != HTNOperatorStatus.Continuing)
            return status;

        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var inSight = !_entManager.TryGetComponent<NPCRangedCombatComponent>(owner, out var combat) ||
                      combat.Status != CombatStatus.NotInSight;

        // Target moved: only re-pick if we lost it or it's out of range. Moving while still shooting looks frantic.
        if (_entManager.TryGetComponent<NPCFiringPositionComponent>(owner, out var claim) &&
            blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager))
        {
            var targetPos = _transform.GetMapCoordinates(target);
            if (targetPos.MapId != claim.TargetPos.MapId)
                return HTNOperatorStatus.Finished;

            if ((targetPos.Position - claim.TargetPos.Position).Length() > RepickDistance &&
                (!inSight || (targetPos.Position - _transform.GetMapCoordinates(owner).Position).Length() > MaxHoldRange))
            {
                return HTNOperatorStatus.Finished;
            }
        }

        var lost = 0f;
        if (!inSight)
        {
            lost = blackboard.GetValueOrDefault<float>(LostSightKey, _entManager) + frameTime;
            if (lost > LostSightTime)
            {
                // Can't hit from here (e.g. a machine in the way): pick somewhere else.
                blackboard.SetValue(PickFiringPositionOperator.BlockedSpotKey, _transform.GetMapCoordinates(owner));
                blackboard.SetValue(PickFiringPositionOperator.BlockedUntilKey, _timing.CurTime + TimeSpan.FromSeconds(BlockedTime));
                return HTNOperatorStatus.Finished;
            }
        }

        blackboard.SetValue(LostSightKey, lost);
        return HTNOperatorStatus.Continuing;
    }

    public void ConditionalShutdown(NPCBlackboard blackboard)
    {
        _gun.ConditionalShutdown(blackboard);
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);
        _gun.TaskShutdown(blackboard, status);
        blackboard.Remove<float>(LostSightKey);
    }
}
