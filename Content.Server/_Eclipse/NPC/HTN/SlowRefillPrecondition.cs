using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;
using Content.Server.Power.Components;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;

namespace Content.Server._Eclipse.NPC.HTN;

// Refilling the gun to Fraction of capacity takes at least MinTime, so running to cover is worth it.
// A gun that never refills by itself counts as slow.
public sealed partial class SlowRefillPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;
    private GunSystem _gun = default!;

    // Match HoldUntilReloadedOperator.Fraction.
    [DataField]
    public float Fraction = 0.5f;

    [DataField]
    public float MinTime = 3f;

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

        var ammo = new GetAmmoCountEvent();
        _entManager.EventBus.RaiseLocalEvent(gunUid, ref ammo);

        var needed = Math.Max(1, (int) MathF.Ceiling(ammo.Capacity * Fraction)) - ammo.Count;
        if (needed <= 0)
            return false;

        float perRound;
        if (_entManager.TryGetComponent<RechargeBasicEntityAmmoComponent>(gunUid, out var recharge))
        {
            perRound = recharge.RechargeCooldown;
        }
        else if (_entManager.TryGetComponent<BatterySelfRechargerComponent>(gunUid, out var battery) &&
                 battery.AutoRecharge &&
                 battery.AutoRechargeRate > 0f &&
                 TryGetFireCost(gunUid, out var cost))
        {
            perRound = cost / battery.AutoRechargeRate;
        }
        else
        {
            return true;
        }

        return needed * perRound >= MinTime;
    }

    private bool TryGetFireCost(EntityUid gunUid, out float cost)
    {
        if (_entManager.TryGetComponent<HitscanBatteryAmmoProviderComponent>(gunUid, out var hitscan))
        {
            cost = hitscan.FireCost;
            return true;
        }

        if (_entManager.TryGetComponent<ProjectileBatteryAmmoProviderComponent>(gunUid, out var projectile))
        {
            cost = projectile.FireCost;
            return true;
        }

        cost = 0f;
        return false;
    }
}
