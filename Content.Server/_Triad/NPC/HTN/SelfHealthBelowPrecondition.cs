/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;
using Content.Shared.Damage;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;

namespace Content.Server._Triad.NPC.HTN;

// True when the NPC's health is below a fraction of its crit threshold (1 = unhurt).
public sealed partial class SelfHealthBelowPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;
    private MobThresholdSystem _thresholds = default!;

    [DataField]
    public float Fraction = 0.5f;

    // Read the fraction from this blackboard key instead. Missing key = not met.
    [DataField]
    public string? FractionKey;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _thresholds = sysManager.GetEntitySystem<MobThresholdSystem>();
    }

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var fraction = Fraction;

        if (FractionKey != null && !blackboard.TryGetValue(FractionKey, out fraction, _entManager))
            return false;

        if (!_entManager.TryGetComponent<DamageableComponent>(owner, out var damageable) ||
            !_thresholds.TryGetThresholdForState(owner, MobState.Critical, out var crit) ||
            crit <= 0)
        {
            return false;
        }

        var health = 1f - damageable.TotalDamage.Float() / crit.Value.Float();
        return health < fraction;
    }
}
