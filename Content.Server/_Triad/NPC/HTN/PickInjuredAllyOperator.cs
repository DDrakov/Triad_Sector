/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using System.Threading;
using System.Threading.Tasks;
using Content.Server._Triad.NPC.Medic;
using Content.Server.NPC;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Pathfinding;
using Content.Shared.Interaction;

namespace Content.Server._Triad.NPC.HTN;

// Worst hurt friendly patient first, one pathfind each, at most MaxAttempts.
public sealed partial class PickInjuredAllyOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    private NPCCombatMedicSystem _medic = default!;
    private PathfindingSystem _pathfinding = default!;

    // Planning runs one NPC at a time, so a shared list is fine.
    private readonly List<(EntityUid Patient, float Score)> _patients = new();

    [DataField]
    public string TargetKey = "PatientTarget";

    [DataField]
    public string TargetMoveKey = "TargetCoordinates";

    [DataField]
    public int MaxAttempts = 3;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _medic = sysManager.GetEntitySystem<NPCCombatMedicSystem>();
        _pathfinding = sysManager.GetEntitySystem<PathfindingSystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entManager.TryGetComponent<NPCCombatMedicComponent>(owner, out var medic))
            return (false, null);

        _medic.GetPatients(owner, medic, _patients);

        // Copy, the await below can let another NPC's plan reuse the list.
        var candidates = _patients.GetRange(0, Math.Min(MaxAttempts, _patients.Count));
        var pathRange = SharedInteractionSystem.InteractionRange - 1f;

        foreach (var (patient, _) in candidates)
        {
            var path = await _pathfinding.GetPath(owner, patient, pathRange, cancelToken);
            if (path.Result == PathResult.NoPath)
                continue;

            return (true, new Dictionary<string, object>
            {
                { TargetKey, patient },
                { TargetMoveKey, _entManager.GetComponent<TransformComponent>(patient).Coordinates },
                { NPCBlackboard.PathfindKey, path },
            });
        }

        if (candidates.Count > 0)
            _medic.DelaySearch(medic);

        return (false, null);
    }
}
