/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Weapons.Ranged.Events;

namespace Content.Server._Triad.NPC.HTN;

// Waits until the recharging gun has enough ammo to fight again.
public sealed partial class HoldUntilReloadedOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    private GunSystem _gun = default!;

    private const string TimeKey = "EclipseReloadTime";

    // Fraction of capacity to wait for.
    [DataField]
    public float Fraction = 0.5f;

    // Give up after this.
    [DataField]
    public float MaxTime = 6f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _gun = sysManager.GetEntitySystem<GunSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        blackboard.SetValue(TimeKey, 0f);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_gun.TryGetGun(owner, out var gunUid, out _))
            return HTNOperatorStatus.Failed;

        var ammo = new GetAmmoCountEvent();
        _entManager.EventBus.RaiseLocalEvent(gunUid, ref ammo);

        // Always wait for at least one round.
        if (ammo.Count > 0 && ammo.Count >= ammo.Capacity * Fraction)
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
