/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server.NPC;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Robust.Shared.Timing;

namespace Content.Server._Triad.NPC.HTN;

// Starts a named cooldown when the task runs. Pair with CooldownReadyPrecondition.
public sealed partial class SetCooldownOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IGameTiming _timing = default!;

    [DataField(required: true)]
    public string Key = string.Empty;

    [DataField]
    public float Duration = 15f;

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var comp = _entManager.EnsureComponent<NPCCooldownsComponent>(owner);
        comp.Until[Key] = _timing.CurTime + TimeSpan.FromSeconds(Duration);
    }
}
