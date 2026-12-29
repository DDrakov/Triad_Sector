using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.Physics.Controllers;
using Content.Server._Triad.NPC; // Triad
using Robust.Shared.Map;

namespace Content.Server._Mono.NPC.HTN.Operators;

/// <summary>
/// Moves parent shuttle to specified target key. Hands the actual steering off to ShipSteeringSystem.
/// </summary>
public sealed partial class ShipMoveToOperator : ShipOperator // Triad: HTNOperator -> ShipOperator
{
    private ShipSteeringSystem _steering = default!;

    /// <summary>
    /// World angle to try to be at after arrival. This gets removed after execution.
    /// </summary>
    [DataField]
    public string AngleKey = "ShipTargetAngle";

    /// <summary>
    /// Whether to keep facing target if backing off due to RangeTolerance.
    /// </summary>
    [DataField]
    public bool AlwaysFaceTarget = false;

    /// <summary>
    /// Whether to avoid obstacles.
    /// </summary>
    [DataField]
    public bool AvoidCollisions = true;

    /// <summary>
    /// Whether to avoid shipgun projectiles.
    /// </summary>
    [DataField]
    public bool AvoidProjectiles = false;

    /// <summary>
    /// How unwilling we are to use brake to adjust our velocity. Higher means less willing.
    /// </summary>
    [DataField]
    public float BrakeThreshold = 0.75f;

    /// <summary>
    /// How many evasion sectors to init on the outer ring.
    /// </summary>
    [DataField]
    public int EvasionSectorCount = 24;

    /// <summary>
    /// How many layers of evasion sectors to have.
    /// </summary>
    [DataField]
    public int EvasionSectorDepth = 2;

    /// <summary>
    /// Whether to consider the movement finished if we collide with target.
    /// </summary>
    [DataField]
    public bool FinishOnCollide = true;

    /// <summary>
    /// Triad: whether to consider the movement finished if the target is on another map, e.g. in FTL.
    /// </summary>
    [DataField]
    public bool FinishOnMapChange = false;

    /// <summary>
    /// Velocity below which we count as successfully braked.
    /// Don't care about velocity if null.
    /// </summary>
    [DataField]
    public float? InRangeMaxSpeed = 0.1f;

    /// <summary>
    /// Whether to try to match velocity with target.
    /// </summary>
    [DataField]
    public bool LeadingEnabled = true;

    /// <summary>
    /// Max rotation rate to be considered stationary, if not null.
    /// </summary>
    [DataField]
    public float? MaxRotateRate = null;

    /// <summary>
    /// What movement behavior to use.
    /// </summary>
    [DataField]
    public ShipSteeringMode Mode = ShipSteeringMode.GoToRange;

    /// <summary>
    /// In Orbit mode, how much to angularly offset our destination.
    /// </summary>
    [DataField]
    public float OrbitOffset = 30f;

    /// <summary>
    /// How close we need to get before considering movement finished.
    /// </summary>
    [DataField]
    public float Range = 5f;

    /// <summary>
    /// At most how far inside to have to stay into the desired range. If null, will consider the movement finished while in range.
    /// </summary>
    [DataField]
    public float? RangeTolerance = null;

    /// <summary>
    /// Whether to finish if there's another active pilot on the grid.
    /// </summary>
    [DataField]
    public bool RequireSolo = false;

    /// <summary>
    /// Rotation to move at relative to direction to target.
    /// </summary>
    [DataField]
    public float TargetRotation = 0f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _steering = sysManager.GetEntitySystem<ShipSteeringSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);

        // Need to remove the planning value for execution.
        blackboard.Remove<EntityCoordinates>(NPCBlackboard.OwnerCoordinates);
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var targetCoordinates, EntManager))
            return;
        Angle? targetAngle = blackboard.TryGetValue<Angle>(AngleKey, out var keyAngle, EntManager) ? keyAngle : null;

        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        // Triad: if can't steer then pass everything
        if (!CanOperate(uid))
            return;

        var comp = _steering.Steer(uid, targetCoordinates);

        if (comp == null)
            return;

        comp.AlwaysFaceTarget = AlwaysFaceTarget;
        comp.AvoidCollisions = AvoidCollisions;
        comp.AvoidProjectiles = AvoidProjectiles;
        comp.BrakeThreshold = BrakeThreshold;
        comp.EvasionSectorCount = EvasionSectorCount;
        comp.EvasionSectorDepth = EvasionSectorDepth;
        comp.FinishOnCollide = FinishOnCollide;
        comp.InRangeMaxSpeed = InRangeMaxSpeed;
        comp.InRangeRotation = targetAngle;
        comp.LeadingEnabled = LeadingEnabled;
        comp.MaxRotateRate = MaxRotateRate;
        comp.Mode = Mode;
        comp.NoFinish = ShutdownState == HTNPlanState.PlanFinished;
        comp.OrbitOffset = Angle.FromDegrees(OrbitOffset);
        comp.Range = Range;
        comp.RangeTolerance = RangeTolerance;
        comp.TargetRotation = TargetRotation;

        // Triad
        if (!TryGetProfile(uid, out var profile))
            return;

        comp.AlwaysFaceTarget = profile.AlwaysFaceTarget;
        comp.AvoidCollisions = profile.AvoidCollisions;
        comp.AvoidProjectiles = profile.AvoidProjectiles;
        comp.BrakeThreshold = profile.BrakeThreshold;
        comp.EvasionSectorCount = profile.EvasionSectorCount;
        comp.EvasionSectorDepth = profile.EvasionSectorDepth;
        comp.InRangeMaxSpeed = profile.InRangeMaxSpeed;
        comp.LeadingEnabled = profile.LeadingEnabled;
        comp.Mode = profile.Mode;
        comp.OrbitOffset = Angle.FromDegrees(profile.OrbitOffset);
        comp.Range = profile.Range;
        comp.RangeTolerance = profile.RangeTolerance;
        comp.TargetRotation = profile.TargetRotation;
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!EntManager.TryGetComponent<ShipSteererComponent>(owner, out var steerer)
            || !blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var target, EntManager)
            || !EntManager.TryGetComponent<TransformComponent>(owner, out var xform)
            || !CanOperate(owner) // Triad
        )
            return HTNOperatorStatus.Failed;

        // Triad
        if (FinishOnMapChange
            && EntManager.TryGetComponent<TransformComponent>(target.EntityId, out var targetXform)
            && targetXform.MapID != xform.MapID)
            return HTNOperatorStatus.Finished;

        // ensure we're still steering if we e.g. move grids
        var comp = _steering.Steer(owner, target);
        if (comp == null)
            return HTNOperatorStatus.Failed;

        Angle? targetAngle = blackboard.TryGetValue<Angle>(AngleKey, out var keyAngle, EntManager) ? keyAngle : null;
        comp.InRangeRotation = targetAngle;

        // Just keep moving in the background and let the other tasks handle it.
        if (ShutdownState == HTNPlanState.PlanFinished && steerer.Status == ShipSteeringStatus.Moving)
        {
            return HTNOperatorStatus.Finished;
        }

        if (RequireSolo && EntManager.TryGetComponent<PilotedShuttleComponent>(xform.GridUid, out var piloted) && piloted.ActiveSources > 1)
            return HTNOperatorStatus.Finished;

        return steerer.Status switch
        {
            ShipSteeringStatus.InRange => HTNOperatorStatus.Finished,
            ShipSteeringStatus.Moving => HTNOperatorStatus.Continuing,
            _ => throw new ArgumentOutOfRangeException()
        };
    }

    public override void ConditionalShutdown(NPCBlackboard blackboard)
    {
        if (RemoveKeyOnFinish)
        {
            blackboard.Remove<EntityCoordinates>(TargetKey);
            blackboard.Remove<Angle>(AngleKey);
        }

        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        // Triad: runs again on plan shutdown, only raise if we were still steering
        var wasSteering = EntManager.HasComponent<ShipSteererComponent>(uid);
        _steering.Stop(uid);
        if (wasSteering)
            EntManager.EventBus.RaiseLocalEvent(uid, new SteeringDoneEvent(), false);
    }
}

public record struct SteeringDoneEvent();
