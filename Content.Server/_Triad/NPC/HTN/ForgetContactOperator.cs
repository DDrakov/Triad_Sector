/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server._Triad.NPC.Sensors;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Robust.Shared.Map;

namespace Content.Server._Triad.NPC.HTN;

// Clears ContactCoordinates, e.g. after searching or when the contact can't be reached.
public sealed partial class ForgetContactOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    private NPCMemorySystem _memory = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _memory = sysManager.GetEntitySystem<NPCMemorySystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (_entManager.TryGetComponent<NPCMemoryComponent>(owner, out var memory) &&
            _entManager.TryGetComponent<HTNComponent>(owner, out var htn))
        {
            _memory.Forget((owner, memory), htn);
        }
        else
        {
            blackboard.Remove<EntityCoordinates>(EclipseBlackboard.ContactCoordinates);
        }
    }
}
