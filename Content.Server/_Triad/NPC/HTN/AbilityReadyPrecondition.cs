/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server._Triad.NPC.Abilities;
using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;

namespace Content.Server._Triad.NPC.HTN;

// True when an NPC ability is off cooldown and its gates pass on the target.
public sealed partial class AbilityReadyPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;
    private NPCAbilitySystem _abilities = default!;

    [DataField(required: true)]
    public string Ability = string.Empty;

    [DataField]
    public string TargetKey = "Target";

    [DataField]
    public bool Invert;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _abilities = sysManager.GetEntitySystem<NPCAbilitySystem>();
    }

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        var ready = blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) &&
                    _abilities.IsAbilityReady(owner, Ability, target);

        return ready ^ Invert;
    }
}
