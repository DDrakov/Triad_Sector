using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;
using Content.Server.Power.Components;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;

namespace Content.Server._Eclipse.NPC.HTN;

// Has a gun with ammo, or one that recharges. Unlike GunAmmoPrecondition, an empty recharging gun
// keeps the gun branch, so the NPC waits for the next round instead of walking up to melee.
public sealed partial class GunUsablePrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;
    private GunSystem _gun = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _gun = sysManager.GetEntitySystem<GunSystem>();
    }

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_gun.TryGetGun(owner, out var gunUid, out _))
            return false;

        if (_entManager.HasComponent<RechargeBasicEntityAmmoComponent>(gunUid) ||
            _entManager.TryGetComponent<BatterySelfRechargerComponent>(gunUid, out var battery) && battery.AutoRecharge)
        {
            return true;
        }

        var ammo = new GetAmmoCountEvent();
        _entManager.EventBus.RaiseLocalEvent(gunUid, ref ammo);
        return ammo.Count > 0;
    }
}
