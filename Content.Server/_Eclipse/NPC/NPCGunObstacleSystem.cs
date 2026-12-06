using System.Linq;
using Content.Server._Eclipse.NPC.Sensors;
using Content.Server.Destructible;
using Content.Shared._Eclipse.NPC;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Mobs.Components;
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Server._Eclipse.NPC;

public enum ObstacleShotResult : byte
{
    // No usable gun or nothing it can hit; fall back to melee.
    NoGun,

    // Shot fired, or waiting for the next shot.
    Busy,
}

// Gunner NPCs shoot breakable obstacles in their path, and their line of sight depends on the weapon.
public sealed class NPCGunObstacleSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private GunSystem _gun = default!;
    [Dependency] private SharedCombatModeSystem _combat = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private FactionIFFSystem _iff = default!;

    private EntityQuery<HitscanBatteryAmmoProviderComponent> _hitscanQuery;
    private EntityQuery<RechargeBasicEntityAmmoComponent> _rechargeQuery;
    private EntityQuery<DestructibleComponent> _destructibleQuery;
    private EntityQuery<PhysicsComponent> _physicsQuery;
    private EntityQuery<CombatModeComponent> _combatQuery;
    private EntityQuery<MobStateComponent> _mobQuery;
    private EntityQuery<NPCBehaviourProfileComponent> _profileQuery;

    public override void Initialize()
    {
        base.Initialize();
        _hitscanQuery = GetEntityQuery<HitscanBatteryAmmoProviderComponent>();
        _rechargeQuery = GetEntityQuery<RechargeBasicEntityAmmoComponent>();
        _destructibleQuery = GetEntityQuery<DestructibleComponent>();
        _physicsQuery = GetEntityQuery<PhysicsComponent>();
        _combatQuery = GetEntityQuery<CombatModeComponent>();
        _mobQuery = GetEntityQuery<MobStateComponent>();
        _profileQuery = GetEntityQuery<NPCBehaviourProfileComponent>();
    }

    // Eclipse NPC with a bullet gun sees the target, and only breakable glass is in the way: shoot it anyway,
    // the rounds break the window. Lasers already pass glass; walls, unbreakable glass and hostile mobs still block.
    public bool SeesThroughGlass(EntityUid shooter, EntityUid gunUid, EntityUid target, float distance)
    {
        if (!_profileQuery.HasComp(shooter) || _hitscanQuery.HasComp(gunUid))
            return false;

        var from = _transform.GetMapCoordinates(shooter);
        var to = _transform.GetMapCoordinates(target);
        if (from.MapId != to.MapId || distance <= 0f)
            return false;

        var dir = (to.Position - from.Position) / distance;
        var ray = new CollisionRay(from.Position, dir, (int) (CollisionGroup.Opaque | CollisionGroup.BulletImpassable));
        var hasIff = _iff.TryGetIFFShooter(shooter, out var iffShooter);
        var glass = false;

        foreach (var hit in _physics.IntersectRay(from.MapId, ray, distance, shooter, false).OrderBy(h => h.Distance))
        {
            var ent = hit.HitEntity;
            if (ent == target)
                break;

            // Allies are passed by IFF; anyone else in the way is the normal check's call.
            if (_mobQuery.HasComp(ent))
            {
                if (hasIff && _iff.IsFriendlyTo(iffShooter, ent))
                    continue;
                return false;
            }

            if (!_physicsQuery.TryComp(ent, out var body) ||
                (body.CollisionLayer & (int) CollisionGroup.Opaque) != 0 ||
                !_destructibleQuery.HasComp(ent))
            {
                return false;
            }

            glass = true;
        }

        return glass;
    }

    // Lasers only hit Opaque (they pass through glass); bullets also hit BulletImpassable (glass, grilles).
    public CollisionGroup GetHitMask(EntityUid gunUid)
    {
        return _hitscanQuery.HasComp(gunUid)
            ? CollisionGroup.Opaque
            : CollisionGroup.Opaque | CollisionGroup.BulletImpassable;
    }

    // Mask for "can my gun see the target". Defaults to Opaque when the NPC has no gun.
    public CollisionGroup GetLosMask(EntityUid shooter)
    {
        return _gun.TryGetGun(shooter, out var gunUid, out _) ? GetHitMask(gunUid) : CollisionGroup.Opaque;
    }

    public ObstacleShotResult TryShootObstacle(EntityUid uid, List<EntityUid> obstacles)
    {
        if (!_gun.TryGetGun(uid, out var gunUid, out var gun))
            return ObstacleShotResult.NoGun;

        var mask = (int) GetHitMask(gunUid);
        EntityUid? obstacle = null;

        foreach (var ent in obstacles)
        {
            if (_destructibleQuery.HasComp(ent) &&
                _physicsQuery.TryComp(ent, out var body) &&
                (body.CollisionLayer & mask) != 0)
            {
                obstacle = ent;
                break;
            }
        }

        // e.g. a laser against a window: punch it instead.
        if (obstacle is not { } target)
            return ObstacleShotResult.NoGun;

        var ammo = new GetAmmoCountEvent();
        RaiseLocalEvent(gunUid, ref ammo);
        if (ammo.Count == 0)
            return _rechargeQuery.HasComp(gunUid) ? ObstacleShotResult.Busy : ObstacleShotResult.NoGun;

        if (gun.NextFire > _timing.CurTime || !_gun.CanShoot(gun))
            return ObstacleShotResult.Busy;

        if (_combatQuery.TryComp(uid, out var combatMode))
            _combat.SetInCombatMode(uid, true, combatMode);

        // Aim at the obstacle itself so shots don't fly over low ones.
        _gun.SetTarget(gun, target);
        _gun.AttemptShoot(uid, gunUid, gun, Transform(target).Coordinates);

        if (combatMode != null)
            _combat.SetInCombatMode(uid, false, combatMode);

        return ObstacleShotResult.Busy;
    }
}
