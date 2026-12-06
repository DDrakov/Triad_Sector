/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using System.Numerics;
using Content.Server.NPC.HTN;
using Content.Shared.Damage;
using Content.Shared.NPC;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Robust.Shared.Map;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Triad.NPC.Sensors;

public sealed class NPCSuppressionSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private NpcFactionSystem _faction = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private NPCMemorySystem _memory = default!;
    [Dependency] private NPCDebugSystem _debug = default!;

    private readonly HashSet<Entity<ProjectileComponent>> _projectiles = new();
    private readonly HashSet<EntityUid> _current = new();
    private readonly HashSet<Entity<NPCSuppressionComponent>> _listeners = new();

    // Extra lookup range around a laser beam.
    private const float HitscanLookupMargin = 3f;

    private EntityQuery<NpcFactionMemberComponent> _factionQuery;
    private EntityQuery<NPCMemoryComponent> _memoryQuery;

    public override void Initialize()
    {
        base.Initialize();
        _factionQuery = GetEntityQuery<NpcFactionMemberComponent>();
        _memoryQuery = GetEntityQuery<NPCMemoryComponent>();
        SubscribeLocalEvent<NPCSuppressionComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<NPCSuppressionComponent, DamageChangedEvent>(OnDamageChanged);
        SubscribeLocalEvent<HitscanBasicRaycastComponent, HitscanRaycastFiredEvent>(OnHitscanFired);
    }

    // Lasers spawn no projectile, so count beams passing within Radius here.
    private void OnHitscanFired(Entity<HitscanBasicRaycastComponent> ent, ref HitscanRaycastFiredEvent args)
    {
        if (args.Canceled || args.Shooter is not { } shooter || args.ShotDirection.LengthSquared() <= 0f)
            return;

        var from = _transform.ToMapCoordinates(args.FromCoordinates);
        var to = from.Position + Vector2.Normalize(args.ShotDirection) * args.DistanceTried;
        var mid = new MapCoordinates((from.Position + to) / 2f, from.MapId);

        _listeners.Clear();
        _lookup.GetEntitiesInRange(mid, args.DistanceTried / 2f + HitscanLookupMargin, _listeners);

        foreach (var listener in _listeners)
        {
            if (listener.Owner == shooter || !IsHostile(listener, shooter))
                continue;

            var pos = _transform.GetWorldPosition(listener);
            if (SegmentDistance(from.Position, to, pos) > listener.Comp.Radius)
                continue;

            listener.Comp.IncomingFire += 1f;
            listener.Comp.HitscanShooter = shooter;
        }
    }

    private static float SegmentDistance(Vector2 a, Vector2 b, Vector2 p)
    {
        var ab = b - a;
        var lengthSq = ab.LengthSquared();
        if (lengthSq <= 0f)
            return (p - a).Length();

        var t = Math.Clamp(Vector2.Dot(p - a, ab) / lengthSq, 0f, 1f);
        return (a + ab * t - p).Length();
    }

    private void OnMapInit(Entity<NPCSuppressionComponent> ent, ref MapInitEvent args)
    {
        ent.Comp.NextUpdate = _timing.CurTime + TimeSpan.FromSeconds(_random.NextFloat(ent.Comp.UpdateInterval));
    }

    private void OnDamageChanged(Entity<NPCSuppressionComponent> ent, ref DamageChangedEvent args)
    {
        if (!args.DamageIncreased || args.Origin is not { } origin || !IsHostile(ent, origin))
            return;

        ent.Comp.IncomingFire += ent.Comp.DamageBonus;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var curTime = _timing.CurTime;
        var anyProjectiles = EntityManager.Count<ProjectileComponent>() > 0;
        var query = EntityQueryEnumerator<NPCSuppressionComponent, ActiveNPCComponent, HTNComponent>();

        while (query.MoveNext(out var uid, out var comp, out _, out var htn))
        {
            if (curTime < comp.NextUpdate)
                continue;

            comp.NextUpdate = curTime + TimeSpan.FromSeconds(comp.UpdateInterval);
            var bb = htn.Blackboard;

            // Mobs that never cover skip the lookup.
            if (!bb.TryGetValue<bool>(EclipseBlackboard.CanCover, out var canCover, EntityManager) || !canCover)
            {
                comp.IncomingFire = 0f;
                comp.HitscanShooter = null;
                comp.Seen.Clear();
                bb.SetValue(EclipseBlackboard.Suppressed, false);
                continue;
            }

            comp.IncomingFire = MathF.Max(0f, comp.IncomingFire - comp.Decay * comp.UpdateInterval);
            EntityUid? shooter = comp.HitscanShooter;
            comp.HitscanShooter = null;
            if (anyProjectiles)
            {
                comp.IncomingFire += CountNewRounds((uid, comp), out var roundShooter);
                shooter = roundShooter ?? shooter;
            }
            else
            {
                comp.Seen.Clear();
            }

            // Unseen shooter: remember where the fire came from so cover has a direction.
            if (shooter != null &&
                !bb.ContainsKey("Target") &&
                _memoryQuery.TryComp(uid, out var memory) &&
                !TerminatingOrDeleted(shooter.Value))
            {
                _memory.Remember((uid, memory), htn, _transform.GetMoverCoordinates(shooter.Value), shooter);
                if (_debug.Enabled)
                    _debug.Report(uid, $"shot at by unseen {Name(shooter.Value)}");
            }

            var threshold = bb.GetValueOrDefault<float>(EclipseBlackboard.CoverThreshold, EntityManager);
            if (threshold <= 0f)
                threshold = EclipseBlackboard.DefaultCoverThreshold;

            var suppressed = comp.IncomingFire >= threshold;
            if (_debug.Enabled && suppressed != bb.GetValueOrDefault<bool>(EclipseBlackboard.Suppressed, EntityManager))
            {
                _debug.Report(uid, suppressed
                    ? $"suppressed (fire {comp.IncomingFire:0.0} >= {threshold:0.0})"
                    : "no longer suppressed");
            }

            bb.SetValue(EclipseBlackboard.IncomingFire, comp.IncomingFire);
            bb.SetValue(EclipseBlackboard.Suppressed, suppressed);
        }
    }

    private int CountNewRounds(Entity<NPCSuppressionComponent> ent, out EntityUid? lastShooter)
    {
        lastShooter = null;
        _projectiles.Clear();
        _current.Clear();
        _lookup.GetEntitiesInRange(Transform(ent).Coordinates, ent.Comp.Radius, _projectiles);

        var count = 0;
        foreach (var proj in _projectiles)
        {
            if (proj.Comp.Shooter is not { } shooter || shooter == ent.Owner)
                continue;

            _current.Add(proj.Owner);
            if (!ent.Comp.Seen.Contains(proj.Owner) && IsHostile(ent, shooter))
            {
                count++;
                lastShooter = shooter;
            }
        }

        ent.Comp.Seen.Clear();
        ent.Comp.Seen.UnionWith(_current);
        return count;
    }

    private bool IsHostile(EntityUid uid, EntityUid other)
    {
        if (uid == other)
            return false;

        if (!_factionQuery.TryComp(uid, out var faction) || !_factionQuery.TryComp(other, out var otherFaction))
            return true;

        return !_faction.IsEntityFriendly((uid, faction), (other, otherFaction));
    }
}
