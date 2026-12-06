/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server.NPC.HTN;
using Content.Shared.Actions.Events;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Server._Triad.NPC.Sensors;

public sealed class NPCHearingSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private NpcFactionSystem _faction = default!;
    [Dependency] private NPCMemorySystem _memory = default!;
    [Dependency] private NPCDebugSystem _debug = default!;

    public const float GunshotRadius = 15f;

    // One noise per source per interval, so automatic fire doesn't spam lookups.
    private static readonly TimeSpan NoiseInterval = TimeSpan.FromSeconds(0.5);

    private readonly Dictionary<EntityUid, TimeSpan> _lastNoise = new();
    private readonly HashSet<Entity<NPCHearingComponent>> _listeners = new();

    private EntityQuery<ActiveNPCComponent> _activeQuery;
    private EntityQuery<HTNComponent> _htnQuery;
    private EntityQuery<NPCMemoryComponent> _memoryQuery;
    private EntityQuery<NpcFactionMemberComponent> _factionQuery;
    private EntityQuery<MobStateComponent> _mobQuery;

    public override void Initialize()
    {
        base.Initialize();
        _activeQuery = GetEntityQuery<ActiveNPCComponent>();
        _htnQuery = GetEntityQuery<HTNComponent>();
        _memoryQuery = GetEntityQuery<NPCMemoryComponent>();
        _factionQuery = GetEntityQuery<NpcFactionMemberComponent>();
        _mobQuery = GetEntityQuery<MobStateComponent>();

        SubscribeLocalEvent<GunComponent, GunShotEvent>(OnGunShot);
        SubscribeLocalEvent<NPCNoiseOnUseComponent, ActionPerformedEvent>(OnActionPerformed);
    }

    private void OnGunShot(Entity<GunComponent> ent, ref GunShotEvent args)
    {
        MakeNoise(args.User, GunshotRadius);
    }

    private void OnActionPerformed(Entity<NPCNoiseOnUseComponent> ent, ref ActionPerformedEvent args)
    {
        MakeNoise(args.Performer, ent.Comp.Radius);
    }

    // Mobs are Opaque: without this the ray hits the listener or the shooter.
    private bool IgnoreMobs(EntityUid uid) => _mobQuery.HasComp(uid);

    public void MakeNoise(EntityUid source, float radius)
    {
        if (radius <= 0f || EntityManager.Count<NPCHearingComponent>() == 0)
            return;

        var curTime = _timing.CurTime;
        if (_lastNoise.TryGetValue(source, out var last) && curTime < last + NoiseInterval)
            return;

        if (_lastNoise.Count > 256)
            _lastNoise.Clear();

        _lastNoise[source] = curTime;

        var coords = _transform.GetMoverCoordinates(source);
        var mapCoords = _transform.ToMapCoordinates(coords);
        if (mapCoords.MapId == MapId.Nullspace)
            return;

        _factionQuery.TryComp(source, out var sourceFaction);

        _listeners.Clear();
        _lookup.GetEntitiesInRange(mapCoords, radius, _listeners);

        foreach (var listener in _listeners)
        {
            var uid = listener.Owner;
            if (uid == source ||
                !_activeQuery.HasComp(uid) ||
                !_htnQuery.TryComp(uid, out var htn) ||
                !_memoryQuery.TryComp(uid, out var memory))
            {
                continue;
            }

            // Busy fighting something it can see.
            if (htn.Blackboard.ContainsKey("Target"))
            {
                if (_debug.Enabled)
                    _debug.Report(uid, $"ignored noise from {Name(source)}: already has a Target");
                continue;
            }

            if (sourceFaction != null &&
                _faction.IsEntityFriendly(uid, (source, sourceFaction)))
            {
                continue;
            }

            var range = radius * MathF.Min(listener.Comp.RangeModifier, 1f);
            var listenerPos = _transform.GetMapCoordinates(uid);
            var distance = (listenerPos.Position - mapCoords.Position).Length();
            if (distance > range)
                continue;

            // Walls halve the radius.
            if (distance > range / 2f &&
                !_interaction.InRangeUnobstructed(listenerPos, mapCoords, range, CollisionGroup.Opaque, IgnoreMobs))
            {
                if (_debug.Enabled)
                    _debug.Report(uid, $"noise from {Name(source)} muffled by walls ({distance:0.0} tiles)");
                continue;
            }

            _memory.Remember((uid, memory), htn, coords, null);
            if (_debug.Enabled)
                _debug.Report(uid, $"heard {Name(source)} at {distance:0.0} tiles");
        }
    }
}
