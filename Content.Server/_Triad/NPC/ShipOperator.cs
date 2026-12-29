using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared.Construction.Components;
using Robust.Shared.Map;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server._Triad.NPC;

/// <summary>
/// Shared base for operators that control the parent shuttle.
/// Operators are shared between NPCs, so only keep settings here, never per-NPC state.
/// </summary>
public abstract partial class ShipOperator : HTNOperator, IHtnConditionalShutdown
{
    [Dependency] protected IEntityManager EntManager = default!;
    private PowerReceiverSystem _power = default!;

    /// <summary>
    /// When to shut the task down.
    /// </summary>
    [DataField]
    public HTNPlanState ShutdownState { get; private set; } = HTNPlanState.TaskFinished;

    /// <summary>
    /// When this operator finishes, should we remove the target key?
    /// </summary>
    [DataField]
    public bool RemoveKeyOnFinish = true;

    /// <summary>
    /// Key of the target EntityCoordinates.
    /// </summary>
    [DataField]
    public string TargetKey = "ShipTargetCoordinates";

    /// <summary>
    /// Whether to require us to be anchored.
    /// Here because HTN does not allow us to continuously check a condition by itself.
    /// Ignored if we're not anchorable.
    /// </summary>
    [DataField]
    public bool RequireAnchored = true;

    /// <summary>
    /// Whether to require us to be powered, if we have ApcPowerReceiver.
    /// </summary>
    [DataField]
    public bool RequirePowered = true;

    /// <summary>
    /// Whether to use tuning from our <see cref="ShipAiProfileComponent"/> instead of this operator's, if we have one.
    /// </summary>
    [DataField]
    public bool UseProfile = false;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _power = sysManager.GetEntitySystem<PowerReceiverSystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var targetCoordinates, EntManager))
        {
            return (false, null);
        }

        return (true, new Dictionary<string, object>()
        {
            {NPCBlackboard.OwnerCoordinates, targetCoordinates}
        });
    }

    /// <summary>
    /// Whether we're anchored and powered, if required.
    /// </summary>
    protected bool CanOperate(EntityUid owner)
    {
        if (RequireAnchored
            && EntManager.HasComponent<AnchorableComponent>(owner)
            && !EntManager.GetComponent<TransformComponent>(owner).Anchored)
            return false;

        if (RequirePowered
            && EntManager.TryGetComponent<ApcPowerReceiverComponent>(owner, out var receiver)
            && !_power.IsPowered(owner, receiver))
            return false;

        return true;
    }

    protected bool TryGetProfile(EntityUid owner, [NotNullWhen(true)] out ShipAiProfileComponent? profile)
    {
        profile = null;
        return UseProfile && EntManager.TryGetComponent(owner, out profile);
    }

    public abstract void ConditionalShutdown(NPCBlackboard blackboard);

    public override void PlanShutdown(NPCBlackboard blackboard)
    {
        base.PlanShutdown(blackboard);

        ConditionalShutdown(blackboard);
    }
}
