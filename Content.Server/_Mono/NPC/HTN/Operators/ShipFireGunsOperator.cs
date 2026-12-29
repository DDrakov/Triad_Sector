using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server._Triad.NPC; // Triad
using Robust.Shared.Map;

namespace Content.Server._Mono.NPC.HTN.Operators;

/// <summary>
/// Makes guns of parent shuttle fire at specified target key. Hands the targeting off to ShipTargetingSystem.
/// </summary>
public sealed partial class ShipFireGunsOperator : ShipOperator // Triad: HTNOperator -> ShipOperator
{
    private ShipTargetingSystem _targeting = default!;

    /// <summary>
    /// How good to lead the target.
    /// </summary>
    [DataField]
    public float LeadingAccuracy = 1f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _targeting = sysManager.GetEntitySystem<ShipTargetingSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);

        // Need to remove the planning value for execution.
        blackboard.Remove<EntityCoordinates>(NPCBlackboard.OwnerCoordinates);
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var targetCoordinates, EntManager))
            return;

        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        var comp = _targeting.Target(uid, targetCoordinates);

        if (comp == null)
            return;

        comp.LeadingAccuracy = TryGetProfile(uid, out var profile) ? profile.LeadingAccuracy : LeadingAccuracy; // Triad: profile
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var target, EntManager)
            || !CanOperate(owner))
            return HTNOperatorStatus.Failed;

        // hack to update ShipMoveTo or such when we swap targets
        // Triad: now compare per-drone, and operators are shared between NPCs
        if (EntManager.TryGetComponent<ShipTargetingComponent>(owner, out var targeting) && targeting.Target != target)
            return HTNOperatorStatus.Finished;

        // ensure we're still targeting if we e.g. move grids
        var comp = _targeting.Target(owner, target);

        if (comp == null)
            return HTNOperatorStatus.Finished;

        if (target.EntityId == EntityUid.Invalid)
            return HTNOperatorStatus.Finished;

        if (ShutdownState == HTNPlanState.PlanFinished)
            return HTNOperatorStatus.Finished;

        return HTNOperatorStatus.Continuing;
    }

    public override void ConditionalShutdown(NPCBlackboard blackboard)
    {
        if (RemoveKeyOnFinish)
            blackboard.Remove<EntityCoordinates>(TargetKey);

        _targeting.Stop(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner));
    }
}
