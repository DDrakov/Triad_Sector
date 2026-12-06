/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using System.Threading;
using System.Threading.Tasks;
using Content.Server._Triad.NPC.Abilities;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;

namespace Content.Server._Triad.NPC.HTN;

// Fires an NPC ability through NPCAbilitySystem and waits for its windup.
public sealed partial class UseAbilityOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    private NPCAbilitySystem _abilities = default!;

    private const string StartedKey = "EclipseAbilityStarted";

    [DataField(required: true)]
    public string Ability = string.Empty;

    [DataField]
    public string TargetKey = "Target";

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _abilities = sysManager.GetEntitySystem<NPCAbilitySystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager))
            return (false, null);

        return (_abilities.IsAbilityReady(owner, Ability, target), null);
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        var started = blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) &&
                      _abilities.TryUseAbility(owner, Ability, target);

        blackboard.SetValue(StartedKey, started);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        if (!blackboard.TryGetValue<bool>(StartedKey, out var started, _entManager) || !started)
            return HTNOperatorStatus.Failed;

        // Stand still during the windup.
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        return _abilities.IsWindingUp(owner) ? HTNOperatorStatus.Continuing : HTNOperatorStatus.Finished;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);
        blackboard.Remove<bool>(StartedKey);
    }
}
