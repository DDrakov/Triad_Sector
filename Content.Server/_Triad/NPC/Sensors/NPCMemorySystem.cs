/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC;
using Robust.Shared.Map;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Triad.NPC.Sensors;

// Writes ContactCoordinates while the target is seen and clears it after MemoryTime.
public sealed class NPCMemorySystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private NPCDebugSystem _debug = default!;

    private EntityQuery<NPCRangedCombatComponent> _rangedQuery;

    public override void Initialize()
    {
        base.Initialize();
        _rangedQuery = GetEntityQuery<NPCRangedCombatComponent>();
        SubscribeLocalEvent<NPCMemoryComponent, MapInitEvent>(OnMapInit);
    }

    private void OnMapInit(Entity<NPCMemoryComponent> ent, ref MapInitEvent args)
    {
        // Spread the checks over frames.
        ent.Comp.NextUpdate = _timing.CurTime + TimeSpan.FromSeconds(_random.NextFloat(ent.Comp.UpdateInterval));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var curTime = _timing.CurTime;
        var query = EntityQueryEnumerator<NPCMemoryComponent, ActiveNPCComponent, HTNComponent>();

        while (query.MoveNext(out var uid, out var memory, out _, out var htn))
        {
            if (curTime < memory.NextUpdate)
                continue;

            memory.NextUpdate = curTime + TimeSpan.FromSeconds(memory.UpdateInterval);
            var bb = htn.Blackboard;

            if (bb.TryGetValue<EntityUid>("Target", out var target, EntityManager) &&
                _mobState.IsAlive(target) &&
                CanSee(uid, target))
            {
                Remember((uid, memory), htn, _transform.GetMoverCoordinates(target), target, true);
                continue;
            }

            if (!bb.ContainsKey(EclipseBlackboard.ContactCoordinates))
                continue;

            if (_debug.Enabled && bb.GetValueOrDefault<bool>(EclipseBlackboard.ContactSeen, EntityManager))
                _debug.Report(uid, "lost sight of contact");

            bb.SetValue(EclipseBlackboard.ContactSeen, false);

            // Forget on expiry or when the contact died.
            if (curTime >= memory.Expires ||
                memory.Contact is { } contact && (TerminatingOrDeleted(contact) || !_mobState.IsAlive(contact)))
            {
                Forget((uid, memory), htn);
            }
        }
    }

    public void Remember(Entity<NPCMemoryComponent> ent, HTNComponent htn, EntityCoordinates coords, EntityUid? contact, bool seen = false)
    {
        var memoryTime = htn.Blackboard.GetValueOrDefault<float>(EclipseBlackboard.MemoryTime, EntityManager);
        if (memoryTime <= 0f)
            memoryTime = EclipseBlackboard.DefaultMemoryTime;

        if (_debug.Enabled &&
            (ent.Comp.Contact != contact || !htn.Blackboard.ContainsKey(EclipseBlackboard.ContactCoordinates)))
        {
            _debug.Report(ent, $"new contact {(contact is { } c ? Name(c) : "noise")} ({(seen ? "seen" : "unseen")})");
        }

        htn.Blackboard.SetValue(EclipseBlackboard.ContactCoordinates, coords);
        htn.Blackboard.SetValue(EclipseBlackboard.ContactSeen, seen);
        ent.Comp.Contact = contact;
        ent.Comp.Expires = _timing.CurTime + TimeSpan.FromSeconds(memoryTime);
    }

    public void Forget(Entity<NPCMemoryComponent> ent, HTNComponent htn)
    {
        if (_debug.Enabled)
            _debug.Report(ent, "forgot contact");

        htn.Blackboard.Remove<EntityCoordinates>(EclipseBlackboard.ContactCoordinates);
        htn.Blackboard.Remove<bool>(EclipseBlackboard.ContactSeen);
        ent.Comp.Contact = null;
    }

    // Gunners already track LOS; anything else counts the Target key as seen.
    private bool CanSee(EntityUid uid, EntityUid target)
    {
        return !_rangedQuery.TryComp(uid, out var ranged) || ranged.Target != target || ranged.TargetInLOS;
    }
}
