using System.Linq;
using System.Numerics;
using Content.Client.Projectiles;
using Content.Shared._RMC14.Weapons.Ranged.Prediction;
using Content.Shared.Damage;
using Content.Shared.Fluids.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Client.GameObjects;
using Robust.Client.Physics;
using Robust.Client.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Player;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Client._RMC14.Weapons.Ranged.Prediction;

public sealed partial class GunPredictionSystem : SharedGunPredictionSystem
{
    public const string ProjectileFixture = "projectile";
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private ProjectileSystem _projectile = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SpriteSystem _sprite = default!;

    private EntityQuery<IgnorePredictionHideComponent> _ignorePredictionHideQuery;
    private EntityQuery<SpriteComponent> _spriteQuery;

    public override void Initialize()
    {
        base.Initialize();

        _ignorePredictionHideQuery = GetEntityQuery<IgnorePredictionHideComponent>();
        _spriteQuery = GetEntityQuery<SpriteComponent>();

        SubscribeLocalEvent<PhysicsUpdateBeforeSolveEvent>(OnBeforeSolve);
        SubscribeLocalEvent<PhysicsUpdateAfterSolveEvent>(OnAfterSolve);
        SubscribeLocalEvent<RequestShootEvent>(OnShootRequest);

        SubscribeLocalEvent<PredictedProjectileClientComponent, UpdateIsPredictedEvent>(OnClientProjectileUpdateIsPredicted);
        SubscribeLocalEvent<PredictedProjectileClientComponent, ComponentStartup>(OnClientProjectileStartup);
        SubscribeLocalEvent<PredictedProjectileClientComponent, StartCollideEvent>(OnClientProjectileStartCollide);
        SubscribeLocalEvent<PredictedProjectileClientComponent, ComponentShutdown>(OnClientProjectileShutdown); // TODO remove gun prediction debug log

        SubscribeLocalEvent<PredictedProjectileServerComponent, ComponentStartup>(OnServerProjectileStartup);

        UpdatesBefore.Add(typeof(TransformSystem));
    }

    private void OnBeforeSolve(ref PhysicsUpdateBeforeSolveEvent ev)
    {
        var query = EntityQueryEnumerator<PredictedProjectileClientComponent>();
        while (query.MoveNext(out var uid, out var predicted))
        {
            predicted.Coordinates = Transform(uid).Coordinates;
        }
    }

    private void OnAfterSolve(ref PhysicsUpdateAfterSolveEvent ev)
    {
        var query = EntityQueryEnumerator<PredictedProjectileClientComponent>();
        while (query.MoveNext(out var uid, out var predicted))
        {
            if (_timing.IsFirstTimePredicted)
                continue;

            if (predicted.Coordinates is { } coordinates)
                _transform.SetCoordinates(uid, coordinates);

            predicted.Coordinates = null;
        }
    }

    private void OnShootRequest(RequestShootEvent ev, EntitySessionEventArgs args)
    {
        if (_timing.IsFirstTimePredicted)
            return;

        var rerun = _gun.ShootRequested(ev.Gun, ev.Coordinates, ev.Target, null, args.SenderSession);

        // TODO remove gun prediction debug log
        if (rerun is { Count: > 0 })
            Log.Info($"[GunPred] client RERUN fired again tick {_timing.CurTick} ids [{string.Join(",", rerun.Select(e => e.Id))}]");
    }

    private void OnClientProjectileUpdateIsPredicted(Entity<PredictedProjectileClientComponent> ent, ref UpdateIsPredictedEvent args)
    {
        args.IsPredicted = true;
    }

    private void OnClientProjectileStartup(Entity<PredictedProjectileClientComponent> ent, ref ComponentStartup args)
    {
        // Ensure the client's predicted projectile sprite is visible
        if (_spriteQuery.TryComp(ent, out var sprite))
            _sprite.SetVisible((ent.Owner, sprite), true);

        // TODO remove gun prediction debug log
        Log.Info($"[GunPred] client copy started tick {_timing.CurTick} {ToPrettyString(ent)} firstTime {_timing.IsFirstTimePredicted}");
    }

    // TODO remove gun prediction debug log
    private void OnClientProjectileShutdown(Entity<PredictedProjectileClientComponent> ent, ref ComponentShutdown args)
    {
        Log.Info($"[GunPred] client copy removed tick {_timing.CurTick} {ToPrettyString(ent)} hit {ent.Comp.Hit}");
    }

    private void OnClientProjectileStartCollide(Entity<PredictedProjectileClientComponent> ent, ref StartCollideEvent args)
    {
        if (ent.Comp.Hit)
            return;

        if (!TryComp(ent, out ProjectileComponent? projectile) ||
            !TryComp(ent, out PhysicsComponent? physics))
        {
            return;
        }

        if (args.OurFixtureId != ProjectileFixture || !args.OtherFixture.Hard ||
            projectile.ProjectileSpent || projectile is { Weapon: null, OnlyCollideWhenShot: true })
            return;

        // Skip collision with shooter and weapon if IgnoreShooter is true, matching SharedProjectileSystem.PreventCollision behavior
        if (projectile.IgnoreShooter && (args.OtherEntity == projectile.Shooter || args.OtherEntity == projectile.Weapon))
            return;

        // Skip puddles - they should never be hit by projectiles
        if (HasComp<PuddleComponent>(args.OtherEntity))
            return;

        if (!HasComp<PhysicsComponent>(args.OtherEntity))
            return;

        var isAnchored = TryComp<TransformComponent>(args.OtherEntity, out var contactXform) && contactXform.Anchored;

        // Only hit non-anchored entities if they can be damaged or are mobs
        if (!isAnchored &&
            !HasComp<DamageableComponent>(args.OtherEntity) &&
            !HasComp<MobStateComponent>(args.OtherEntity))
        {
            return;
        }

        // For anchored entities (walls, fixtures), only collide if they're in the direction of travel
        if (isAnchored && physics.LinearVelocity.LengthSquared() > 0.01f)
        {
            var projectileMapCoords = _transform.GetMapCoordinates(ent);
            var contactMapCoords = _transform.GetMapCoordinates(args.OtherEntity);
            var toContact = contactMapCoords.Position - projectileMapCoords.Position;
            var dot = Vector2.Dot(toContact.Normalized(), physics.LinearVelocity.Normalized());

            if (dot < 0.3f)
                return;
        }

        var netEnt = GetNetEntity(args.OtherEntity);
        var pos = _transform.GetMapCoordinates(args.OtherEntity);
        var hit = new HashSet<(NetEntity, MapCoordinates)> { (netEnt, pos) };
        ReportHit((ent.Owner, ent.Comp, projectile, physics), hit, args.OtherEntity);
    }

    // Triad: one hit per predicted projectile, then it is spent like the server's
    private void ReportHit(
        Entity<PredictedProjectileClientComponent, ProjectileComponent, PhysicsComponent> ent,
        HashSet<(NetEntity, MapCoordinates)> hit,
        EntityUid target)
    {
        var (uid, predicted, projectile, physics) = ent;
        RaiseNetworkEvent(new PredictedProjectileHitEvent(uid.Id, hit));

        // TODO remove gun prediction debug log
        Log.Info($"[GunPred] client copy hit tick {_timing.CurTick} {ToPrettyString(uid)} -> {ToPrettyString(target)} firstTime {_timing.IsFirstTimePredicted} inPrediction {_timing.InPrediction}");

        predicted.Hit = true;
        _projectile.ProjectileCollide((uid, projectile, physics), target, null, true);

        projectile.ProjectileSpent = true;
        if (projectile.DeleteOnCollide && IsClientSide(uid))
            QueueDel(uid);
    }

    private void OnServerProjectileStartup(Entity<PredictedProjectileServerComponent> ent, ref ComponentStartup args)
    {
        // TODO remove gun prediction debug log
        Log.Info($"[GunPred] client got server tag tick {_timing.CurTick} on {ToPrettyString(ent)} clientId {ent.Comp.ClientId} " +
                 $"clientEnt {ToPrettyString(ent.Comp.ClientEnt)} local {ToPrettyString(_player.LocalEntity)} prediction {GunPrediction} " +
                 $"ignoreHide {_ignorePredictionHideQuery.HasComp(ent)} hasSprite {_spriteQuery.HasComp(ent)}");

        if (!GunPrediction)
            return;

        // The shooter already sees their own predicted copy
        if (ent.Comp.ClientEnt == _player.LocalEntity &&
            !_ignorePredictionHideQuery.HasComp(ent) &&
            _spriteQuery.TryComp(ent, out var sprite))
        {
            _sprite.SetVisible((ent.Owner, sprite), false);
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!_timing.IsFirstTimePredicted)
            return;

        var serverProjectiles = EntityQueryEnumerator<PredictedProjectileServerComponent, SpriteComponent>();
        while (serverProjectiles.MoveNext(out var uid, out var serverProjectile, out var sprite))
        {
            if (GunPrediction &&
                serverProjectile.ClientEnt == _player.LocalEntity &&
                sprite.Visible &&
                !_ignorePredictionHideQuery.HasComp(uid))
            {
                // TODO remove gun prediction debug log
                Log.Info($"[GunPred] client re-hid server bullet tick {_timing.CurTick} {ToPrettyString(uid)} (something made it visible)");
                _sprite.SetVisible((uid, sprite), false);
            }
        }

        // TODO gun prediction remove this once the client reliably detects collisions
        var projectiles = EntityQueryEnumerator<PredictedProjectileClientComponent, ProjectileComponent, PhysicsComponent>();
        while (projectiles.MoveNext(out var uid, out var predicted, out var projectile, out var physics))
        {
            if (predicted.Hit || projectile.ProjectileSpent)
                continue;

            // Only the projectile fixture counts, not the fly-by sensor
            if (!TryComp<FixturesComponent>(uid, out var fixtures) ||
                !fixtures.Fixtures.TryGetValue(ProjectileFixture, out var projectileFixture) ||
                projectileFixture.Contacts.Count == 0)
            {
                continue;
            }

            var projectileMask = projectileFixture.CollisionMask;
            var projectileMapCoords = _transform.GetMapCoordinates(uid);
            var projectileVelocity = physics.LinearVelocity;
            var hasVelocity = projectileVelocity.LengthSquared() > 0.01f;

            // Filter contacts - matching server-side logic from SharedProjectileSystem.OnStartCollide
            var filteredContacts = new List<EntityUid>();
            foreach (var contactInfo in projectileFixture.Contacts.Values)
            {
                var contact = contactInfo.EntityA == uid ? contactInfo.EntityB : contactInfo.EntityA;
                if (filteredContacts.Contains(contact))
                    continue;

                // Skip shooter and weapon to prevent immediate collision at spawn point
                if (projectile.IgnoreShooter && (contact == projectile.Shooter || contact == projectile.Weapon))
                    continue;

                // Skip puddles - they should never be hit by projectiles
                if (HasComp<PuddleComponent>(contact))
                    continue;

                if (!HasComp<PhysicsComponent>(contact))
                    continue;

                var isAnchored = TryComp<TransformComponent>(contact, out var contactXform) && contactXform.Anchored;

                // The touched fixture must be hard and its layer must overlap the projectile's mask
                var (_, otherFixture) = contactInfo.OtherFixture(uid);
                if (!otherFixture.Hard || (otherFixture.CollisionLayer & projectileMask) == 0)
                    continue;

                // Only hit non-anchored entities if they can be damaged or are mobs
                if (!isAnchored &&
                    !HasComp<DamageableComponent>(contact) &&
                    !HasComp<MobStateComponent>(contact))
                {
                    continue;
                }

                // For anchored entities (walls, fixtures), only collide if they're in the direction of travel
                if (hasVelocity && isAnchored)
                {
                    var contactMapCoords = _transform.GetMapCoordinates(contact);
                    var toContact = contactMapCoords.Position - projectileMapCoords.Position;
                    var dot = Vector2.Dot(toContact.Normalized(), projectileVelocity.Normalized());

                    if (dot < 0.3f)
                        continue;
                }

                filteredContacts.Add(contact);
            }

            if (filteredContacts.Count == 0)
                continue;

            var hit = new HashSet<(NetEntity, MapCoordinates)>();
            foreach (var contact in filteredContacts)
            {
                var netEnt = GetNetEntity(contact);
                var pos = _transform.GetMapCoordinates(contact);
                hit.Add((netEnt, pos));
            }

            ReportHit((uid, predicted, projectile, physics), hit, filteredContacts[0]);
        }

        var predictedQuery = EntityQueryEnumerator<PredictedProjectileHitComponent, SpriteComponent, TransformComponent>();
        while (predictedQuery.MoveNext(out var uid, out var hit, out var sprite, out var xform))
        {
            var origin = hit.Origin;
            var coordinates = xform.Coordinates;
            if (!origin.TryDistance(EntityManager, _transform, coordinates, out var distance) ||
                distance >= hit.Distance)
            {
                _sprite.SetVisible((uid, sprite), false);
            }
        }
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        // TODO bullet prediction remove this when lerping doesnt make the client's entity slightly slower
        var projectiles = EntityQueryEnumerator<PredictedProjectileClientComponent, TransformComponent>();
        while (projectiles.MoveNext(out _, out var xform))
        {
            xform.ActivelyLerping = false;
        }

        // TODO remove gun prediction debug log
        _debugDrawn.RemoveWhere(e => !Exists(e));
        var drawn = EntityQueryEnumerator<SpriteComponent>();
        while (drawn.MoveNext(out var uid, out var sprite))
        {
            TryComp(uid, out PhysicsComponent? body);
            var speed = body?.LinearVelocity.Length() ?? 0f;
            var bulletRsi = sprite.BaseRSI?.Path.ToString().Contains("Projectiles") == true;
            if (!sprite.Visible ||
                !HasComp<ProjectileComponent>(uid) && speed < 3f && !bulletRsi ||
                !_debugDrawn.Add(uid))
            {
                continue;
            }

            var tag = TryComp(uid, out PredictedProjectileServerComponent? server)
                ? $"clientEnt {ToPrettyString(server.ClientEnt)} clientId {server.ClientId}"
                : "none";
            Log.Info($"[GunPred] client DRAWING projectile tick {_timing.CurTick} {ToPrettyString(uid)} projectile {HasComp<ProjectileComponent>(uid)} " +
                     $"speed {speed:0.0} rsi {sprite.BaseRSI?.Path} parent {ToPrettyString(Transform(uid).ParentUid)} clientSide {IsClientSide(uid)} " +
                     $"clientCopy {HasComp<PredictedProjectileClientComponent>(uid)} serverTag {tag} local {ToPrettyString(_player.LocalEntity)} " +
                     $"pos {_transform.GetMapCoordinates(uid)}");
        }
    }

    private readonly HashSet<EntityUid> _debugDrawn = new(); // TODO remove gun prediction debug log
}
