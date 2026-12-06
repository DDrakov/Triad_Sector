using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Server._Eclipse.NPC.Medic;

// Hybrid combat medic: chems through the Medibot component, plus direct bleed, debuff and fire treatment.
[RegisterComponent, Access(typeof(NPCCombatMedicSystem))]
public sealed partial class NPCCombatMedicComponent : Component
{
    public const float MinTickInterval = 0.5f;

    // Patient search radius in tiles.
    [DataField]
    public float SearchRange = 8f;

    // Wait this long before searching again after finding nobody.
    [DataField]
    public float SearchInterval = 2f;

    [ViewVariables]
    public TimeSpan NextSearch;

    // Must stay within this while treating. A bit over interact range, allies shuffle around.
    [DataField]
    public float HealRange = 2f;

    // Bleeding below this doesn't make someone a patient (still treated while channelling).
    [DataField]
    public float MinBleed = 1f;

    // Skip the last patient for this long after a channel ends, unless they're crit.
    [DataField]
    public float RetryDelay = 8f;

    [ViewVariables]
    public EntityUid? LastPatient;

    [ViewVariables]
    public TimeSpan LastPatientUntil;

    // Clamped to at least MinTickInterval.
    [DataField]
    public float TickInterval = 0.8f;

    // Give up on one patient after this.
    [DataField]
    public float MaxChannelTime = 20f;

    [DataField]
    public float BleedReductionPerTick = 3f;

    // Blood put back per tick while the patient is below MinBloodLevel.
    [DataField]
    public float BloodRestorePerTick = 6f;

    // Blood fill fraction below this needs treatment.
    [DataField]
    public float MinBloodLevel = 0.9f;

    [DataField]
    public List<string> StatusEffectsToRemove = new() { "Stun", "KnockedDown", "SlowedDown", "Jitter" };

    [DataField]
    public bool Extinguish = true;

    // Stop when the medic got hit since the last tick.
    [DataField]
    public bool InterruptOnDamage = true;

    // Revive: heal a dead friendly until it's under the dead threshold, then it goes crit.
    [DataField]
    public bool CanRevive = true;

    // Healed per damage group each tick while reviving.
    [DataField]
    public float ReviveHealPerTick = 15f;

    // Stop this far under the dead threshold, so one more hit doesn't kill again.
    [DataField]
    public float ReviveMargin = 5f;

    [DataField]
    public float MaxReviveTime = 20f;

    // Revives left; null is unlimited.
    [DataField]
    public int? ReviveCharges = 3;

    // Skip a body the revive timed out on for this long.
    [DataField]
    public float ReviveFailDelay = 30f;

    // Healed per damage group each tick while the patient is crit. The medibot's one Epinephrine dose
    // (1 Brute/s, then no re-inject for a minute) can't get a badly hurt patient out of crit on its own.
    [DataField]
    public float CritHealPerTick = 6f;

    // Groups healed by the crit and revive ticks.
    [DataField]
    public List<ProtoId<DamageGroupPrototype>> HealGroups = new() { "Brute", "Burn", "Toxin", "Airloss" };

    [DataField]
    public SoundSpecifier ReviveSound = new SoundPathSpecifier("/Audio/Items/Defib/defib_success.ogg");

    [ViewVariables]
    public TimeSpan NextReviveSearch;

    [ViewVariables]
    public bool Reviving;

    [ViewVariables]
    public EntityUid? FailedBody;

    [ViewVariables]
    public TimeSpan FailedBodyUntil;

    [ViewVariables]
    public EntityUid? Patient;

    [ViewVariables]
    public float TickAccumulator;

    [ViewVariables]
    public float ChannelTime;

    [ViewVariables]
    public FixedPoint2 LastOwnDamage;
}

// Claim on a patient so two medics don't treat the same one.
[RegisterComponent, Access(typeof(NPCCombatMedicSystem))]
public sealed partial class NPCBeingTreatedComponent : Component
{
    [ViewVariables]
    public EntityUid Medic;
}
