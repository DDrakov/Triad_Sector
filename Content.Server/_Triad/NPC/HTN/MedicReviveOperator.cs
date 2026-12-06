/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server._Triad.NPC.Medic;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;

namespace Content.Server._Triad.NPC.HTN;

// Heals a dead friendly until it goes crit.
public sealed partial class MedicReviveOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    private NPCCombatMedicSystem _medic = default!;

    [DataField]
    public string TargetKey = "PatientTarget";

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _medic = sysManager.GetEntitySystem<NPCCombatMedicSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (_entManager.TryGetComponent<NPCCombatMedicComponent>(owner, out var medic) &&
            blackboard.TryGetValue<EntityUid>(TargetKey, out var body, _entManager))
        {
            _medic.StartRevive((owner, medic), body);
        }
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entManager.TryGetComponent<NPCCombatMedicComponent>(owner, out var medic))
            return HTNOperatorStatus.Failed;

        return _medic.UpdateRevive((owner, medic), frameTime);
    }

    // Runs on Finished, Failed and BetterPlan, so the claim can't leak.
    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (_entManager.TryGetComponent<NPCCombatMedicComponent>(owner, out var medic))
            _medic.StopTreatment((owner, medic));

        blackboard.Remove<EntityUid>(TargetKey);
    }
}
