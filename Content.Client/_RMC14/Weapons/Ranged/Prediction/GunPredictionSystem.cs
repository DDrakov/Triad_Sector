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
    [Dependency] private Robust.Client.Physics.PhysicsSystem _physics = default!;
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

        _gun.ShootRequested(ev.Gun, ev.Coordinates, ev.Target, null, args.SenderSession);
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
        var ev = new PredictedProjectileHitEvent(ent.Owner.Id, hit);
        RaiseNetworkEvent(ev);

        _projectile.ProjectileCollide((ent, projectile, physics), args.OtherEntity, null, true);
    }

    private void OnServerProjectileStartup(Entity<PredictedProjectileServerComponent> ent, ref ComponentStartup args)
    {
        if (!GunPrediction)
            return;

        // Keep the server's projectile visible for the shooter so they can see it
        // Impact effects will be handled on the server side
        if (ent.Comp.ClientEnt == _player.LocalEntity && _spriteQuery.TryComp(ent, out var sprite))
        {
            _sprite.SetVisible((ent.Owner, sprite), true);
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!_timing.IsFirstTimePredicted)
            return;

        // Ensure server projectiles are visible for the shooter
        var serverProjectiles = EntityQueryEnumerator<PredictedProjectileServerComponent, SpriteComponent>();
        while (serverProjectiles.MoveNext(out var uid, out var serverProjectile, out var sprite))
        {
            if (serverProjectile.ClientEnt == _player.LocalEntity && !sprite.Visible)
                _sprite.SetVisible((uid, sprite), true);
        }

        // TODO gun prediction remove this once the client reliably detects collisions
        var projectiles = EntityQueryEnumerator<PredictedProjectileClientComponent, ProjectileComponent, PhysicsComponent>();
        while (projectiles.MoveNext(out var uid, out var predicted, out var projectile, out var physics))
        {
            if (predicted.Hit)
                continue;

            var contacts = _physics.GetContactingEntities(uid, physics, true);
            if (contacts.Count == 0)
                continue;

            if (!TryComp<FixturesComponent>(uid, out var fixtures) ||
                !fixtures.Fixtures.TryGetValue(ProjectileFixture, out var projectileFixture))
            {
                continue;
            }

            var projectileMask = projectileFixture.CollisionMask;
            var projectileMapCoords = _transform.GetMapCoordinates(uid);
            var projectileVelocity = physics.LinearVelocity;
            var hasVelocity = projectileVelocity.LengthSquared() > 0.01f;

            // Filter contacts - matching server-side logic from SharedProjectileSystem.OnStartCollide
            var filteredContacts = new List<EntityUid>();
            foreach (var contact in contacts)
            {
                // Skip shooter and weapon to prevent immediate collision at spawn point
                if (projectile.IgnoreShooter && (contact == projectile.Shooter || contact == projectile.Weapon))
                    continue;

                // Skip puddles - they should never be hit by projectiles
                if (HasComp<PuddleComponent>(contact))
                    continue;

                if (!HasComp<PhysicsComponent>(contact) ||
                    !TryComp<FixturesComponent>(contact, out var contactFixtures))
                {
                    continue;
                }

                var isAnchored = TryComp<TransformComponent>(contact, out var contactXform) && contactXform.Anchored;

                // Must have a hard fixture whose layer overlaps the projectile's mask
                var shouldCollide = false;
                foreach (var fixture in contactFixtures.Fixtures.Values)
                {
                    if (!fixture.Hard || (fixture.CollisionLayer & projectileMask) == 0)
                        continue;

                    shouldCollide = true;
                    break;
                }

                if (!shouldCollide)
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

            var ev = new PredictedProjectileHitEvent(uid.Id, hit);
            RaiseNetworkEvent(ev);

            _projectile.ProjectileCollide((uid, projectile, physics), filteredContacts.First());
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
    }
}
