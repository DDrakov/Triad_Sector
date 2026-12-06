/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server.Explosion.EntitySystems;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Shared.Explosion.Components;
using Content.Shared.Flash.Components;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Triad.NPC.Sensors;

public sealed class NPCDangerSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ExplosionSystem _explosion = default!;
    [Dependency] private NPCDebugSystem _debug = default!;

    // Extra tiles on top of the blast radius; the total is rounded (4.4 + 2 = 6).
    private const float Margin = 2f;

    private readonly HashSet<Entity<ActiveTimerTriggerComponent>> _grenades = new();

    private EntityQuery<ActiveTimerTriggerComponent> _timerQuery;
    private EntityQuery<ExplosiveComponent> _explosiveQuery;
    private EntityQuery<FlashOnTriggerComponent> _flashQuery;
    private EntityQuery<NPCDangerRadiusComponent> _overrideQuery;
    private EntityQuery<MobStateComponent> _mobQuery;

    public override void Initialize()
    {
        base.Initialize();
        _timerQuery = GetEntityQuery<ActiveTimerTriggerComponent>();
        _explosiveQuery = GetEntityQuery<ExplosiveComponent>();
        _flashQuery = GetEntityQuery<FlashOnTriggerComponent>();
        _overrideQuery = GetEntityQuery<NPCDangerRadiusComponent>();
        _mobQuery = GetEntityQuery<MobStateComponent>();
        SubscribeLocalEvent<NPCDangerAwarenessComponent, MapInitEvent>(OnMapInit);
    }

    private void OnMapInit(Entity<NPCDangerAwarenessComponent> ent, ref MapInitEvent args)
    {
        ent.Comp.NextUpdate = _timing.CurTime + TimeSpan.FromSeconds(_random.NextFloat(ent.Comp.UpdateInterval));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var curTime = _timing.CurTime;
        var anyPrimed = EntityManager.Count<ActiveTimerTriggerComponent>() > 0;
        var query = EntityQueryEnumerator<NPCDangerAwarenessComponent, ActiveNPCComponent, HTNComponent>();

        while (query.MoveNext(out var uid, out var comp, out _, out var htn))
        {
            if (curTime < comp.NextUpdate)
                continue;

            comp.NextUpdate = curTime + TimeSpan.FromSeconds(comp.UpdateInterval);
            var bb = htn.Blackboard;

            if (!anyPrimed ||
                !bb.TryGetValue<bool>(EclipseBlackboard.CanEvade, out var canEvade, EntityManager) ||
                !canEvade)
            {
                if (anyPrimed && _debug.Enabled)
                    _debug.Report(uid, "grenade primed but CanEvade is off");

                Clear(comp, bb);
                continue;
            }

            // Keep running from the same grenade until it's gone.
            if (comp.Grenade is not { } grenade || TerminatingOrDeleted(grenade) || !_timerQuery.HasComp(grenade))
            {
                if (!TryFindGrenade(uid, comp.ScanRange, out grenade, out var reason))
                {
                    if (reason != null)
                        _debug.Report(uid, $"ignoring grenade: {reason}");

                    Clear(comp, bb);
                    continue;
                }

                comp.Grenade = grenade;
                comp.Noticed = _random.Prob(comp.NoticeChance);
                var delay = _random.NextFloat(comp.MinReactionDelay, comp.MaxReactionDelay);
                comp.ReactAt = curTime + TimeSpan.FromSeconds(delay);

                if (_debug.Enabled)
                {
                    _debug.Report(uid, comp.Noticed
                        ? $"spotted {Name(grenade)} (blast {GetDangerRadius(grenade):0.0}), reacting in {delay:0.00}s"
                        : $"failed to notice {Name(grenade)}");
                }
            }

            if (!comp.Noticed || curTime < comp.ReactAt)
                continue;

            if (_debug.Enabled && !bb.ContainsKey(EclipseBlackboard.DangerCoordinates))
                _debug.Report(uid, "evading grenade");

            bb.SetValue(EclipseBlackboard.DangerCoordinates, _transform.GetMoverCoordinates(grenade));
            bb.SetValue(EclipseBlackboard.DangerRadius, GetDangerRadius(grenade));
        }
    }

    // Closest primed grenade in sight whose blast reaches us. reason is only set with npc_debug on.
    private bool TryFindGrenade(EntityUid uid, float scanRange, out EntityUid grenade, out string? reason)
    {
        grenade = default;
        reason = null;
        var pos = _transform.GetMapCoordinates(uid);
        if (pos.MapId == MapId.Nullspace)
            return false;

        _grenades.Clear();
        _lookup.GetEntitiesInRange(pos, scanRange, _grenades);
        if (_grenades.Count == 0 && _debug.Enabled)
            reason = $"none within {scanRange:0} tiles";

        var best = float.MaxValue;
        foreach (var ent in _grenades)
        {
            var radius = GetDangerRadius(ent.Owner);
            if (radius <= 0f)
            {
                if (_debug.Enabled)
                    reason = $"{Name(ent.Owner)} is harmless";
                continue;
            }

            var grenadePos = _transform.GetMapCoordinates(ent.Owner);
            var distance = (grenadePos.Position - pos.Position).Length();
            if (distance > radius || distance >= best)
            {
                if (_debug.Enabled && distance > radius)
                    reason = $"{Name(ent.Owner)} at {distance:0.0} tiles, outside blast {radius:0.0}";
                continue;
            }

            // Mobs are Opaque: without the predicate the ray hits the NPC itself.
            if (!_interaction.InRangeUnobstructed(pos, grenadePos, radius, CollisionGroup.Opaque, IgnoreMobs))
            {
                if (_debug.Enabled)
                    reason = $"{Name(ent.Owner)} not in sight";
                continue;
            }

            best = distance;
            grenade = ent.Owner;
        }

        return best < float.MaxValue;
    }

    private bool IgnoreMobs(EntityUid uid) => _mobQuery.HasComp(uid);

    // 0 means harmless (smoke, EMP).
    public float GetDangerRadius(EntityUid grenade)
    {
        if (_overrideQuery.TryComp(grenade, out var over))
            return over.Ignore ? 0f : over.Radius;

        if (_explosiveQuery.TryComp(grenade, out var explosive))
        {
            return MathF.Round(_explosion.IntensityToRadius(explosive.TotalIntensity, explosive.IntensitySlope,
                explosive.MaxIntensity) + Margin);
        }

        if (_flashQuery.TryComp(grenade, out var flash))
            return MathF.Round(flash.Range + Margin);

        return 0f;
    }

    private static void Clear(NPCDangerAwarenessComponent comp, NPCBlackboard bb)
    {
        comp.Grenade = null;
        comp.Noticed = false;
        bb.Remove<EntityCoordinates>(EclipseBlackboard.DangerCoordinates);
        bb.Remove<float>(EclipseBlackboard.DangerRadius);
    }
}
