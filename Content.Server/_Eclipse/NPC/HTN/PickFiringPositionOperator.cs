using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server._Eclipse.NPC.Sensors;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Eclipse.NPC.HTN;

public enum FiringPositionMode : byte
{
    // Closest good spot.
    Hold,

    // Prefer spots 90 degrees off the current approach.
    Flank,

    // Prefer far spots, bonus for breaking line of sight.
    FallBack,

    // Ring around the NPC itself instead of the target, for cover when the target can't be reached.
    Retreat,

    // Near the NPC and out of the threat's sight.
    Cover,

    // Just outside DangerRadius around DangerCoordinates, behind a wall if possible.
    Evade,
}

// Picks a firing spot in a ring around the target, away from allies and their lines of fire, and claims it.
public sealed partial class PickFiringPositionOperator : HTNOperator, IHtnConditionalShutdown
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IGameTiming _timing = default!;

    private SharedTransformSystem _transform = default!;
    private SharedMapSystem _map = default!;
    private TurfSystem _turf = default!;
    private EntityLookupSystem _lookup = default!;
    private NpcFactionSystem _faction = default!;
    private MobStateSystem _mobState = default!;
    private SharedInteractionSystem _interaction = default!;
    private NPCGunObstacleSystem _gunObstacle = default!;
    private EntityQuery<MobStateComponent> _mobQuery;
    private EntityQuery<NPCFiringPositionComponent> _claimQuery;
    private SharedInteractionSystem.Ignored _ignoreMobs = default!;

    // Set by SpacedGunOperator when a spot couldn't see the target (e.g. a machine in the way).
    public const string BlockedSpotKey = "EclipseBlockedSpot";
    public const string BlockedUntilKey = "EclipseBlockedUntil";

    // Samples this close to a blocked spot are skipped.
    private const float BlockedRadius = 1.5f;

    // After the plan ends the claim lives this long, so the next plan reuses the spot instead of jittering.
    private static readonly TimeSpan ReuseGrace = TimeSpan.FromSeconds(3);

    private readonly HashSet<Entity<NpcFactionMemberComponent>> _allySet = new();
    private readonly List<Vector2> _allyPoints = new();

    [DataField("shutdownState")]
    public HTNPlanState ShutdownState { get; private set; } = HTNPlanState.PlanFinished;

    [DataField]
    public string TargetKey = "Target";

    [DataField]
    public string OutputKey = "FiringCoordinates";

    [DataField]
    public FiringPositionMode Mode = FiringPositionMode.Hold;

    [DataField]
    public float MinRange = 4f;

    [DataField]
    public float MaxRange = 8f;

    [DataField]
    public int Samples = 16;

    // Personal space from allies and their claimed spots.
    [DataField]
    public float Spacing = 2.5f;

    // Half width of a line of fire.
    [DataField]
    public float LineOfFireWidth = 0.75f;

    [DataField]
    public bool RequireLOS = true;

    [DataField]
    public float ClaimTime = 20f;

    // If no spot is found, double the range and retry this many times (e.g. cover: 6, 12, 24 tiles).
    [DataField]
    public int ExpandSteps;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _transform = sysManager.GetEntitySystem<SharedTransformSystem>();
        _map = sysManager.GetEntitySystem<SharedMapSystem>();
        _turf = sysManager.GetEntitySystem<TurfSystem>();
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _faction = sysManager.GetEntitySystem<NpcFactionSystem>();
        _mobState = sysManager.GetEntitySystem<MobStateSystem>();
        _interaction = sysManager.GetEntitySystem<SharedInteractionSystem>();
        _gunObstacle = sysManager.GetEntitySystem<NPCGunObstacleSystem>();
        _mobQuery = _entManager.GetEntityQuery<MobStateComponent>();
        _claimQuery = _entManager.GetEntityQuery<NPCFiringPositionComponent>();
        _ignoreMobs = ent => _mobQuery.HasComp(ent);
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var ownerPos = _transform.GetMapCoordinates(owner);

        if (!TryGetThreat(blackboard, out var threatPos) ||
            ownerPos.MapId != threatPos.MapId ||
            ownerPos.MapId == MapId.Nullspace)
        {
            return (false, null);
        }

        // Lasers see through glass, bullets don't.
        var losMask = _gunObstacle.GetLosMask(owner);
        var blocked = GetBlockedSpot(blackboard, ownerPos.MapId);

        // Reuse the claimed spot while it still works.
        if (Mode is FiringPositionMode.Hold or FiringPositionMode.Cover &&
            TryReuseClaim(owner, ownerPos, threatPos, losMask, blocked, out var reused))
        {
            return (true, new Dictionary<string, object> { { OutputKey, reused } });
        }

        var center = threatPos;
        var minRange = MinRange;
        var maxRange = MaxRange;
        MapCoordinates? dangerPos = null;

        switch (Mode)
        {
            case FiringPositionMode.Retreat:
            case FiringPositionMode.Cover:
                center = ownerPos;
                break;
            case FiringPositionMode.Evade:
                if (!blackboard.TryGetValue<EntityCoordinates>(EclipseBlackboard.DangerCoordinates, out var danger, _entManager) ||
                    !blackboard.TryGetValue<float>(EclipseBlackboard.DangerRadius, out var dangerRadius, _entManager))
                {
                    return (false, null);
                }

                center = _transform.ToMapCoordinates(danger);
                if (center.MapId != ownerPos.MapId)
                    return (false, null);

                dangerPos = center;
                minRange += dangerRadius;
                maxRange += dangerRadius;
                break;
        }

        var wantCover = Mode is FiringPositionMode.Hold or FiringPositionMode.Flank &&
                        blackboard.GetValueOrDefault<bool>(EclipseBlackboard.RequireCoverToFire, _entManager);

        var baseDir = ownerPos.Position - threatPos.Position;
        var baseAngle = baseDir.LengthSquared() > 0.01f ? baseDir.ToAngle() : _random.NextAngle();
        var step = Math.PI * 2 / Math.Max(Samples, 1);

        var bestScore = float.MinValue;
        EntityCoordinates? best = null;

        // Nothing found: double the distance and look further out, up to ExpandSteps times.
        for (var round = 0; round <= ExpandSteps && best == null; round++)
        {
            if (round > 0)
            {
                minRange = maxRange;
                maxRange *= 2f;
            }

            GatherAllies(owner, center, maxRange);

            for (var i = 0; i < Samples; i++)
            {
                var angle = new Angle(baseAngle.Theta + step * i + _random.NextDouble(-step / 2, step / 2));
                var radius = _random.NextFloat(minRange, maxRange);
                var sample = center.Position + angle.ToVec() * radius;

                if (!TryGetFreeTile(threatPos.MapId, sample, out var spot, out var coords))
                    continue;

                if (RequireLOS && IsBlocked(spot, blocked))
                    continue;

                float score;

                // Score is cheap, raycasts aren't: only raycast spots that could still win.
                switch (Mode)
                {
                    case FiringPositionMode.Evade:
                        score = ScoreEvade(spot, ownerPos.Position, threatPos.Position, dangerPos!.Value, bestScore);
                        break;
                    case FiringPositionMode.Cover:
                        score = Score(spot, ownerPos.Position, threatPos.Position, baseAngle, false);
                        if (score <= bestScore)
                            continue;

                        // Must be hidden from the threat.
                        if (HasLOS(threatPos.MapId, spot, threatPos.Position, CollisionGroup.Opaque))
                            continue;
                        break;
                    default:
                        // Best case: in sight if required, else out of sight (FallBack bonus), plus the wall bonus.
                        var optimistic = Score(spot, ownerPos.Position, threatPos.Position, baseAngle, RequireLOS) +
                                         (wantCover ? 1.5f : 0f);
                        if (optimistic <= bestScore)
                            continue;

                        var hasLos = HasLOS(threatPos.MapId, spot, threatPos.Position, losMask);
                        if (RequireLOS && !hasLos)
                            continue;

                        score = Score(spot, ownerPos.Position, threatPos.Position, baseAngle, hasLos);
                        if (wantCover && NextToWall(threatPos.MapId, spot))
                            score += 1.5f;
                        break;
                }

                if (score <= bestScore)
                    continue;

                bestScore = score;
                best = coords;
            }
        }

        if (best == null)
            return (false, null);

        return (true, new Dictionary<string, object> { { OutputKey, best.Value } });
    }

    // The target, else the last contact for cover and retreat, else the grenade for evade.
    private bool TryGetThreat(NPCBlackboard blackboard, out MapCoordinates threat)
    {
        threat = MapCoordinates.Nullspace;

        if (blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) &&
            !_entManager.Deleted(target))
        {
            threat = _transform.GetMapCoordinates(target);
            return true;
        }

        var fallbackKey = Mode switch
        {
            FiringPositionMode.Cover or FiringPositionMode.Retreat => EclipseBlackboard.ContactCoordinates,
            FiringPositionMode.Evade => EclipseBlackboard.DangerCoordinates,
            _ => null,
        };

        if (fallbackKey == null ||
            !blackboard.TryGetValue<EntityCoordinates>(fallbackKey, out var coords, _entManager))
        {
            return false;
        }

        threat = _transform.ToMapCoordinates(coords);
        return true;
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityCoordinates>(OutputKey, out var coords, _entManager))
            return;

        var claim = _entManager.EnsureComponent<NPCFiringPositionComponent>(owner);
        claim.Spot = _transform.ToMapCoordinates(coords);
        claim.Expires = _timing.CurTime + TimeSpan.FromSeconds(ClaimTime);
        claim.Mode = Mode;

        if (TryGetThreat(blackboard, out var threat))
            claim.TargetPos = threat;
    }

    public void ConditionalShutdown(NPCBlackboard blackboard)
    {
        // Short grace instead of removing it, so a replan can come back to the same spot.
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_claimQuery.TryComp(owner, out var claim))
            return;

        var graceEnd = _timing.CurTime + ReuseGrace;
        if (claim.Expires > graceEnd)
            claim.Expires = graceEnd;
    }

    // Keep the old spot while it still does its job, even if the target moved.
    private bool TryReuseClaim(EntityUid owner, MapCoordinates ownerPos, MapCoordinates targetPos, CollisionGroup losMask,
        Vector2? blocked, out EntityCoordinates coords)
    {
        coords = default;

        if (!_claimQuery.TryComp(owner, out var claim) ||
            claim.Mode != Mode ||
            claim.Expires < _timing.CurTime ||
            claim.Spot.MapId != targetPos.MapId)
        {
            return false;
        }

        bool stillGood;
        if (Mode == FiringPositionMode.Cover)
        {
            // Hidden, and not some old cover far behind us.
            stillGood = (claim.Spot.Position - ownerPos.Position).Length() <= MaxRange * 2f &&
                        !HasLOS(targetPos.MapId, claim.Spot.Position, targetPos.Position, CollisionGroup.Opaque);
        }
        else
        {
            // Still in range and in sight, and not a spot the gun found blocked.
            var range = (claim.Spot.Position - targetPos.Position).Length();
            stillGood = range >= MinRange * 0.5f &&
                        range <= MaxRange * 1.5f &&
                        !IsBlocked(claim.Spot.Position, blocked) &&
                        HasLOS(targetPos.MapId, claim.Spot.Position, targetPos.Position, losMask);
        }

        if (!stillGood)
        {
            return false;
        }

        if (!TryGetFreeTile(targetPos.MapId, claim.Spot.Position, out _, out coords))
            return false;

        return true;
    }

    private Vector2? GetBlockedSpot(NPCBlackboard blackboard, MapId mapId)
    {
        if (!blackboard.TryGetValue<TimeSpan>(BlockedUntilKey, out var until, _entManager) ||
            until < _timing.CurTime ||
            !blackboard.TryGetValue<MapCoordinates>(BlockedSpotKey, out var spot, _entManager) ||
            spot.MapId != mapId)
        {
            return null;
        }

        return spot.Position;
    }

    private static bool IsBlocked(Vector2 spot, Vector2? blocked)
    {
        return blocked is { } b && (spot - b).LengthSquared() < BlockedRadius * BlockedRadius;
    }

    private void GatherAllies(EntityUid owner, MapCoordinates center, float maxRange)
    {
        _allyPoints.Clear();

        if (!_entManager.TryGetComponent<NpcFactionMemberComponent>(owner, out var ownerFaction))
            return;

        _allySet.Clear();
        _lookup.GetEntitiesInRange(center, maxRange + Spacing, _allySet);

        foreach (var ally in _allySet)
        {
            if (ally.Owner == owner ||
                !_mobState.IsAlive(ally.Owner) ||
                !_faction.IsEntityFriendly((owner, ownerFaction), (ally.Owner, ally.Comp)))
            {
                continue;
            }

            // Use the ally's claimed spot when it has one.
            if (_claimQuery.TryComp(ally.Owner, out var claim) &&
                claim.Expires >= _timing.CurTime &&
                claim.Spot.MapId == center.MapId)
            {
                _allyPoints.Add(claim.Spot.Position);
            }
            else
            {
                _allyPoints.Add(_transform.GetWorldPosition(ally.Owner));
            }
        }
    }

    private float Score(Vector2 spot, Vector2 ownerPos, Vector2 targetPos, Angle baseAngle, bool hasLos)
    {
        var score = -(spot - ownerPos).Length() * 0.5f;

        switch (Mode)
        {
            case FiringPositionMode.Flank:
                var off = Math.Abs(Angle.ShortestDistance((spot - targetPos).ToAngle(), baseAngle).Theta);
                score -= (float) Math.Abs(off - Math.PI / 2) * 3f;
                break;
            case FiringPositionMode.FallBack:
            case FiringPositionMode.Retreat:
                score += (spot - targetPos).Length();
                if (!hasLos)
                    score += 3f;
                break;
        }

        foreach (var ally in _allyPoints)
        {
            var dist = (spot - ally).Length();
            if (dist < Spacing)
                score -= 10f * (1f - dist / Spacing);

            // Standing in an ally's line of fire.
            if (SegmentDistance(ally, targetPos, spot) < LineOfFireWidth)
                score -= 4f;

            // Ally standing in our line of fire.
            if (SegmentDistance(spot, targetPos, ally) < LineOfFireWidth)
                score -= 2f;
        }

        return score;
    }

    private float ScoreEvade(Vector2 spot, Vector2 ownerPos, Vector2 threatPos, MapCoordinates danger, float bestScore)
    {
        var score = -(spot - ownerPos).Length() * 0.5f;

        // Don't run at the enemy.
        if ((spot - threatPos).LengthSquared() < (ownerPos - threatPos).LengthSquared())
            score -= 2f;

        foreach (var ally in _allyPoints)
        {
            var dist = (spot - ally).Length();
            if (dist < Spacing)
                score -= 5f * (1f - dist / Spacing);
        }

        // A wall between us and the blast. Skip the raycast if the bonus can't make it win.
        if (score + 3f > bestScore && !HasLOS(danger.MapId, spot, danger.Position, CollisionGroup.Opaque))
            score += 3f;

        return score;
    }

    // Any orthogonal neighbour blocked: somewhere to duck back behind.
    private bool NextToWall(MapId mapId, Vector2 spot)
    {
        foreach (var dir in NeighbourOffsets)
        {
            if (!TryGetFreeTile(mapId, spot + dir, out _, out _))
                return true;
        }

        return false;
    }

    private static readonly Vector2[] NeighbourOffsets =
    {
        new(1f, 0f), new(-1f, 0f), new(0f, 1f), new(0f, -1f),
    };

    private bool TryGetFreeTile(MapId mapId, Vector2 worldPos, out Vector2 center, out EntityCoordinates coords)
    {
        center = default;
        coords = default;

        if (!_map.TryFindGridAt(mapId, worldPos, out var gridUid, out var grid))
            return false;

        var indices = _map.WorldToTile(gridUid, grid, worldPos);
        if (!_map.TryGetTileRef(gridUid, grid, indices, out var tile) ||
            _turf.IsSpace(tile) ||
            _turf.IsTileBlocked(tile, CollisionGroup.Impassable))
        {
            return false;
        }

        center = _map.GridTileToWorld(gridUid, grid, indices).Position;
        coords = _map.GridTileToLocal(gridUid, grid, indices);
        return true;
    }

    private bool HasLOS(MapId mapId, Vector2 from, Vector2 to, CollisionGroup mask)
    {
        return _interaction.InRangeUnobstructed(new MapCoordinates(from, mapId), new MapCoordinates(to, mapId),
            0f, mask, _ignoreMobs);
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
}
