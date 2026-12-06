using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Systems;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Server._Eclipse.NPC.HTN;

// Pulls the target to the picked spot. If it can't grab it, sets a cooldown and finishes so the
// next task (e.g. revive) runs where it lies.
public sealed partial class DragToSafetyOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IGameTiming _timing = default!;
    private NPCSteeringSystem _steering = default!;
    private PullingSystem _pulling = default!;
    private NPCDebugSystem _debug = default!;

    [DataField]
    public string TargetKey = "PatientTarget";

    [DataField]
    public string CoordinatesKey = "FiringCoordinates";

    // Skips the drag branch for this long after a failed grab.
    [DataField]
    public string CooldownKey = "Drag";

    [DataField]
    public float FailCooldown = 30f;

    [DataField]
    public float Range = 0.6f;

    // Give up dragging after this and work where we stand.
    [DataField]
    public float MaxTime = 12f;

    private const string StartedKey = "EclipseDragStarted";

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _steering = sysManager.GetEntitySystem<NPCSteeringSystem>();
        _pulling = sysManager.GetEntitySystem<PullingSystem>();
        _debug = sysManager.GetEntitySystem<NPCDebugSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var body, _entManager) ||
            !blackboard.TryGetValue<EntityCoordinates>(CoordinatesKey, out var coords, _entManager))
        {
            return;
        }

        if (!_pulling.TryStartPull(owner, body))
        {
            var cooldowns = _entManager.EnsureComponent<NPCCooldownsComponent>(owner);
            cooldowns.Until[CooldownKey] = _timing.CurTime + TimeSpan.FromSeconds(FailCooldown);
            _debug.Report(owner, $"can't drag {_entManager.ToPrettyString(body)}");
            return;
        }

        blackboard.SetValue(StartedKey, _timing.CurTime);
        var steering = _steering.Register(owner, coords);
        steering.Range = Range;
        _debug.Report(owner, $"dragging {_entManager.ToPrettyString(body)} to cover");
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        // Grab failed in Startup: skip straight to the next task.
        if (!blackboard.TryGetValue<TimeSpan>(StartedKey, out var started, _entManager) ||
            !blackboard.TryGetValue<EntityUid>(TargetKey, out var body, _entManager))
        {
            return HTNOperatorStatus.Finished;
        }

        // Pull broke, or the body is gone.
        if (!_entManager.TryGetComponent<PullerComponent>(owner, out var puller) || puller.Pulling != body)
            return HTNOperatorStatus.Finished;

        if (_timing.CurTime > started + TimeSpan.FromSeconds(MaxTime) ||
            !_entManager.TryGetComponent<NPCSteeringComponent>(owner, out var steering))
        {
            return HTNOperatorStatus.Finished;
        }

        return steering.Status == SteeringStatus.Moving
            ? HTNOperatorStatus.Continuing
            : HTNOperatorStatus.Finished;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        _steering.Unregister(owner);
        blackboard.Remove<TimeSpan>(StartedKey);

        // Let go so the hands are free for the revive.
        if (blackboard.TryGetValue<EntityUid>(TargetKey, out var body, _entManager) &&
            _entManager.TryGetComponent<PullerComponent>(owner, out var puller) &&
            puller.Pulling == body &&
            _entManager.TryGetComponent<PullableComponent>(body, out var pullable))
        {
            _pulling.TryStopPull(body, pullable, owner);
        }
    }
}
