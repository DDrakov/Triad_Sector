using System.Numerics;
using Content.Server.Destructible; // Mono
using Content.Server.NPC.Components;
using Content.Server._Triad.NPC; // Triad (originally for Eclipse server)
using Content.Server._Triad.NPC.Abilities; // Triad (originally for Eclipse server)
using Content.Server._Triad.NPC.Accuracy; // Triad (originally for Eclipse server)
using Content.Shared._Triad.NPC; // Triad (originally for Eclipse server)
using Content.Shared._Goobstation.Weapons.SmartGun;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Components;
using Content.Shared.Interaction;
using Content.Shared.NPC.Components; // Mono
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;

namespace Content.Server.NPC.Systems;

public sealed partial class NPCCombatSystem
{
    [Dependency] private SharedCombatModeSystem _combat = default!;
    [Dependency] private SharedMapSystem _mapSystem = default!;
    [Dependency] private RotateToFaceSystem _rotate = default!;
    [Dependency] private SharedLaserPointerSystem _pointer = default!; // Goobstation
    [Dependency] private DestructibleSystem _destructible = default!;
    [Dependency] private FactionIFFSystem _iff = default!; // Triad (originally for Eclipse server)
    [Dependency] private NPCAbilitySystem _abilities = default!; // Triad (originally for Eclipse server)
    [Dependency] private NPCAccuracySystem _accuracy = default!; // Triad (originally for Eclipse server)
    [Dependency] private NPCGunObstacleSystem _gunObstacle = default!; // Triad (originally for Eclipse server)

    private EntityQuery<CombatModeComponent> _combatQuery;
    private EntityQuery<NPCSteeringComponent> _steeringQuery;
    private EntityQuery<RechargeBasicEntityAmmoComponent> _rechargeQuery;
    private EntityQuery<PhysicsComponent> _physicsQuery;
    private EntityQuery<TransformComponent> _xformQuery;
    private EntityQuery<RequireProjectileTargetComponent> _requireTargetQuery; // Mono
    private EntityQuery<NpcFactionMemberComponent> _factionQuery; // Mono

    // TODO: Don't predict for hitscan
    private const float ShootSpeed = 20f;

    /// <summary>
    /// Cooldown on raycasting to check LOS.
    /// </summary>
    public const float UnoccludedCooldown = 0.2f;

    private void InitializeRanged()
    {
        _combatQuery = GetEntityQuery<CombatModeComponent>();
        _physicsQuery = GetEntityQuery<PhysicsComponent>();
        _rechargeQuery = GetEntityQuery<RechargeBasicEntityAmmoComponent>();
        _steeringQuery = GetEntityQuery<NPCSteeringComponent>();
        _xformQuery = GetEntityQuery<TransformComponent>();
        _requireTargetQuery = GetEntityQuery<RequireProjectileTargetComponent>(); // Mono
        _factionQuery = GetEntityQuery<NpcFactionMemberComponent>(); // Mono

        SubscribeLocalEvent<NPCRangedCombatComponent, ComponentStartup>(OnRangedStartup);
        SubscribeLocalEvent<NPCRangedCombatComponent, ComponentShutdown>(OnRangedShutdown);
    }

    private void OnRangedStartup(EntityUid uid, NPCRangedCombatComponent component, ComponentStartup args)
    {
        if (TryComp<CombatModeComponent>(uid, out var combat))
        {
            _combat.SetInCombatMode(uid, true, combat);
        }
        else
        {
            component.Status = CombatStatus.Unspecified;
        }
    }

    private void OnRangedShutdown(EntityUid uid, NPCRangedCombatComponent component, ComponentShutdown args)
    {
        if (TryComp<CombatModeComponent>(uid, out var combat))
        {
            _combat.SetInCombatMode(uid, false, combat);
        }

        // Goobstation
        if (_gun.TryGetGun(uid, out var gunUid, out _) && TryComp(gunUid, out LaserPointerComponent? laser) &&
            TryComp(gunUid, out WieldableComponent? wieldable) && TryComp(gunUid, out TransformComponent? xform))
            _pointer.AddOrRemoveLine(GetNetEntity(gunUid), laser, wieldable, xform, null, null);
    }

    private void UpdateRanged(float frameTime)
    {
        var query = EntityQueryEnumerator<NPCRangedCombatComponent>();

        while (query.MoveNext(out var uid, out var comp))
        {
            var xform = Transform(uid); // Mono

            if (!_gun.TryGetGun(uid, out var gunUid, out var gun))
            {
                comp.Status = CombatStatus.NoWeapon;
                comp.ShootAccumulator = 0f;
                continue;
            }

            if (comp.Status == CombatStatus.Unspecified)
            {
                UpdatePointerLineNoTarget(gunUid); // Goobstation
                continue;
            }

            if (_steeringQuery.TryGetComponent(uid, out var steering) && steering.Status == SteeringStatus.NoPath)
            {
                comp.Status = CombatStatus.TargetUnreachable;
                comp.ShootAccumulator = 0f;
                UpdatePointerLineNoTarget(gunUid); // Goobstation
                continue;
            }

            if (!_xformQuery.TryGetComponent(comp.Target, out var targetXform) ||
                !_physicsQuery.TryGetComponent(comp.Target, out var targetBody))
            {
                comp.Status = CombatStatus.TargetUnreachable;
                comp.ShootAccumulator = 0f;
                UpdatePointerLineNoTarget(gunUid); // Goobstation
                continue;
            }

            if (targetXform.MapID != xform.MapID)
            {
                comp.Status = CombatStatus.TargetUnreachable;
                comp.ShootAccumulator = 0f;
                continue;
            }

            if (_combatQuery.TryGetComponent(uid, out var combatMode))
            {
                _combat.SetInCombatMode(uid, true, combatMode);
            }

            var ammoEv = new GetAmmoCountEvent();
            RaiseLocalEvent(gunUid, ref ammoEv);

            var worldPos = _transform.GetWorldPosition(xform);
            var targetPos = _transform.GetWorldPosition(targetXform);

            if (ammoEv.Count == 0)
            {
                // Recharging then?
                if (_rechargeQuery.HasComponent(gunUid))
                {
                    UpdatePointerLine(gunUid, targetPos, worldPos, comp.Target); // Goobstation
                    continue;
                }

                comp.Status = CombatStatus.Unspecified;
                comp.ShootAccumulator = 0f;
                UpdatePointerLine(gunUid, targetPos, worldPos, comp.Target); // Goobstation
                continue;
            }

            comp.LOSAccumulator -= frameTime;

            // We'll work out the projected spot of the target and shoot there instead of where they are.
            var distance = (targetPos - worldPos).Length();
            var oldInLos = comp.TargetInLOS;

            // TODO: Should be doing these raycasts in parallel
            // Ideally we'd have 2 steps, 1. to go over the normal details for shooting and then 2. to handle beep / rotate / shoot
            if (comp.LOSAccumulator < 0f)
            {
                comp.LOSAccumulator += UnoccludedCooldown;
                // Mono
                // Triad (originally for Eclipse server): Bullet guns also see glass and grilles, so they break or avoid them; lasers see through
                // comp.TargetInLOS = InRangeGoodTarget((gunUid, gun), uid, comp.Target, distance, comp.ShotsThreshold, comp.ObstructedMask, comp.BulletMask);
                comp.TargetInLOS = InRangeGoodTarget((gunUid, gun), uid, comp.Target, distance, comp.ShotsThreshold, comp.ObstructedMask | _gunObstacle.GetHitMask(gunUid), comp.BulletMask);
                // Seen through breakable glass, so shoot through it
                if (!comp.TargetInLOS)
                    comp.TargetInLOS = _gunObstacle.SeesThroughGlass(uid, gunUid, comp.Target, distance);
                // End Triad
            }

            if (!comp.TargetInLOS)
            {
                comp.ShootAccumulator = 0f;
                comp.Status = CombatStatus.NotInSight;

                if (TryComp(uid, out steering))
                {
                    steering.ForceMove = true;
                }

                _accuracy.ResetSettle(uid); // Triad (originally for Eclipse server)

                UpdatePointerLine(gunUid, targetPos, worldPos, comp.Target); // Goobstation
                continue;
            }

            if (!oldInLos && comp.SoundTargetInLOS != null)
            {
                _audio.PlayPvs(comp.SoundTargetInLOS, uid);
            }

            comp.ShootAccumulator += frameTime;

            // Triad (originally for Eclipse server): NPC reaction time
            var accuracy = _accuracy.GetValues(uid);
            // if (comp.ShootAccumulator < comp.ShootDelay)
            if (comp.ShootAccumulator < (accuracy?.ReactionTime ?? comp.ShootDelay))
            // End Triad
            {
                UpdatePointerLine(gunUid, targetPos, worldPos, comp.Target); // Goobstation
                continue;
            }

            var mapVelocity = targetBody.LinearVelocity;
            // Triad (originally for Eclipse server): NPC lead accuracy
            // var targetSpot = targetPos + mapVelocity * distance / ShootSpeed;
            var targetSpot = targetPos + mapVelocity * (distance / ShootSpeed * (accuracy?.LeadAccuracy ?? 1f));
            // End Triad

            // If we have a max rotation speed then do that.
            var goalRotation = (targetSpot - worldPos).ToWorldAngle();
            var rotationSpeed = comp.RotationSpeed;

            // Triad (originally for Eclipse server): NPC facing tolerance
            // if (!_rotate.TryRotateTo(uid, goalRotation, frameTime, comp.AccuracyThreshold, rotationSpeed?.Theta ?? double.MaxValue, xform))
            var facingTolerance = accuracy?.FacingTolerance is { } facing ? Angle.FromDegrees(facing) : comp.AccuracyThreshold;
            if (!_rotate.TryRotateTo(uid, goalRotation, frameTime, facingTolerance, rotationSpeed?.Theta ?? double.MaxValue, xform))
            // End Triad
            {
                UpdatePointerLine(gunUid, targetPos, worldPos, comp.Target); // Goobstation
                continue;
            }

            // TODO: LOS
            // TODO: Ammo checks
            // TODO: Burst fire
            // TODO: Cycling
            // Max rotation speed

            // TODO: Check if we can face

            if (!Enabled || !_gun.CanShoot(gun))
            {
                UpdatePointerLine(gunUid, targetPos, worldPos, comp.Target); // Goobstation
                continue;
            }

            EntityCoordinates targetCordinates;

            if (_mapSystem.TryFindGridAt(xform.MapID, targetPos, out var gridUid, out var mapGrid))
            {
                targetCordinates = new EntityCoordinates(gridUid, _mapSystem.WorldToLocal(gridUid, mapGrid, targetSpot));
            }
            else
            {
                targetCordinates = new EntityCoordinates(xform.MapUid!.Value, targetSpot);
            }

            comp.Status = CombatStatus.Normal;

            UpdatePointerLine(gunUid, targetPos, worldPos, comp.Target); // Goobstation

            // Triad (originally for Eclipse server): Hold fire while throwing a grenade
            if (_abilities.IsWindingUp(uid))
                continue;
            // End Triad

            if (gun.NextFire > _timing.CurTime)
            {
                // Triad (originally for Eclipse server): Skip only this NPC, not every NPC after it
                // return;
                continue;
                // End Triad
            }

            // Triad (originally for Eclipse server): NPC aim error
            if (_accuracy.TryApplyShotError(uid, comp.Target, xform.MapID, worldPos, targetPos, distance, ref targetSpot))
            {
                targetCordinates = _mapSystem.TryFindGridAt(xform.MapID, targetSpot, out var shotGridUid, out var shotGrid)
                    ? new EntityCoordinates(shotGridUid, _mapSystem.WorldToLocal(shotGridUid, shotGrid, targetSpot))
                    : new EntityCoordinates(xform.MapUid!.Value, targetSpot);
            }
            // End Triad

            _gun.SetTarget(gun, comp.Target); // Frontier - This ensures that the bullet won't fly over the target if it's downed
            _gun.AttemptShoot(uid, gunUid, gun, targetCordinates);
        }
    }

    // Goobstation - Helper methods moved outside the loop to avoid redefinition
    private void UpdatePointerLineNoTarget(EntityUid gunUid)
    {
        if (TryComp(gunUid, out LaserPointerComponent? pointer) && TryComp(gunUid, out WieldableComponent? wieldable))
        {
            _pointer.AddOrRemoveLine(GetNetEntity(gunUid),
                pointer,
                wieldable,
                _xformQuery.Comp(gunUid),
                null,
                null);
        }
    }

    private void UpdatePointerLine(EntityUid gunUid, Vector2 targetPos, Vector2 worldPos, EntityUid target)
    {
        if (TryComp(gunUid, out LaserPointerComponent? pointer) && TryComp(gunUid, out WieldableComponent? wieldable))
        {
            _pointer.AddOrRemoveLine(GetNetEntity(gunUid),
                pointer,
                wieldable,
                _xformQuery.Comp(gunUid),
                targetPos - worldPos,
                target);
        }
    }

    // Mono
    public bool InRangeGoodTarget(Entity<GunComponent?> gun, EntityUid source, EntityUid target, float distance, float shotsThreshold, CollisionGroup obstructedMask = CollisionGroup.Opaque, CollisionGroup bulletMask = CollisionGroup.Impassable | CollisionGroup.BulletImpassable)
    {
        if (!Resolve(gun, ref gun.Comp, false))
            return false;

        var dmg = _gun.GetNextDamage(gun).GetTotal().Float(); // this will be wrong but damageable is evil and i have no idea how to do this better
        var destroyAccum = 0f;
        var firerate = gun.Comp.FireRateModified;
        var threshold = shotsThreshold;
        // Triad (originally for Eclipse server): Faction IFF
        var hasIff = _iff.TryGetIFFShooter(source, out var iffShooter);
        // End Triad
        // For consistency with NPC steering.                                                  // Mono
        return _interaction.InRangeUnobstructed(source, target, distance + 0.1f, obstructedMask,
            predicate: (EntityUid uid) => {
                // Triad (originally for Eclipse server): Allies don't block the shot
                if (hasIff && _iff.IsFriendlyTo(iffShooter, uid))
                    return true;
                // End Triad

                if (_physicsQuery.TryGetComponent(uid, out var physics)
                    && (physics.CollisionLayer & (int)bulletMask) == 0
                ) // this will collide with the bullet
                    return true;

                if (_requireTargetQuery.HasComponent(uid)) // requires targeting so it won't collide
                    return true;

                // do not consider living things for shoot-through
                if (!_factionQuery.HasComp(uid)
                    && _destructible.TryGetDestroyedAt(uid, out var at))
                {
                    destroyAccum += at.Value.Float() / dmg / firerate;
                    if (destroyAccum < threshold)
                        return true;
                }
                return false;
            });
    }
}
