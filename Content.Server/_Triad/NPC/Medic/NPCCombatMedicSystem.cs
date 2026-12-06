/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server._Shitmed.DelayedDeath;
using Content.Server.Atmos.EntitySystems;
using Content.Server.NPC.HTN;
using Content.Shared._Shitmed.Body.Organ;
using Content.Shared.ActionBlocker;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Silicons.Bots;
using Content.Shared.StatusEffect;
using Content.Shared.Traits.Assorted;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Triad.NPC.Medic;

public sealed class NPCCombatMedicSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private NpcFactionSystem _faction = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private MedibotSystem _medibot = default!;
    [Dependency] private SharedBloodstreamSystem _bloodstream = default!;
    [Dependency] private StatusEffectsSystem _status = default!;
    [Dependency] private FlammableSystem _flammable = default!;
    [Dependency] private NPCDebugSystem _debug = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private MobThresholdSystem _thresholds = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private SharedRottingSystem _rotting = default!;
    [Dependency] private SharedAudioSystem _audio = default!;

    private EntityQuery<DamageableComponent> _damageQuery;
    private EntityQuery<BloodstreamComponent> _bloodQuery;
    private EntityQuery<FlammableComponent> _fireQuery;
    private EntityQuery<NPCBeingTreatedComponent> _claimQuery;
    private EntityQuery<NpcFactionMemberComponent> _factionQuery;
    private EntityQuery<MindContainerComponent> _mindQuery;

    private readonly HashSet<Entity<MobStateComponent>> _mobs = new();
    private readonly List<ProtoId<DamageTypePrototype>> _damagedTypes = new();

    public override void Initialize()
    {
        base.Initialize();
        _damageQuery = GetEntityQuery<DamageableComponent>();
        _bloodQuery = GetEntityQuery<BloodstreamComponent>();
        _fireQuery = GetEntityQuery<FlammableComponent>();
        _claimQuery = GetEntityQuery<NPCBeingTreatedComponent>();
        _factionQuery = GetEntityQuery<NpcFactionMemberComponent>();
        _mindQuery = GetEntityQuery<MindContainerComponent>();

        SubscribeLocalEvent<NPCCombatMedicComponent, ComponentShutdown>(OnMedicShutdown);
    }

    private void OnMedicShutdown(Entity<NPCCombatMedicComponent> ent, ref ComponentShutdown args)
    {
        StopTreatment(ent);
    }

    // Patients in range, best first.
    public void GetPatients(EntityUid medic, NPCCombatMedicComponent comp, List<(EntityUid Patient, float Score)> patients)
    {
        patients.Clear();

        if (_timing.CurTime < comp.NextSearch || !_factionQuery.TryComp(medic, out var medicFaction))
            return;

        var curTime = _timing.CurTime;
        var medicPos = _transform.GetMapCoordinates(medic);
        _mobs.Clear();
        _lookup.GetEntitiesInRange(medicPos, comp.SearchRange, _mobs);

        foreach (var mob in _mobs)
        {
            var uid = mob.Owner;
            if (uid == medic ||
                _mobState.IsDead(uid, mob.Comp) ||
                _claimQuery.TryComp(uid, out var claim) && claim.Medic != medic ||
                !_factionQuery.TryComp(uid, out var faction) ||
                !_faction.IsEntityFriendly((medic, medicFaction), (uid, faction)))
            {
                continue;
            }

            // Just treated (or gave up on): fight for a bit unless they're dying.
            var crit = _mobState.IsCritical(uid, mob.Comp);
            if (uid == comp.LastPatient && curTime < comp.LastPatientUntil && !crit)
                continue;

            if (!NeedsTreatment(medic, uid, comp, true, comp.MinBleed))
                continue;

            var distance = (_transform.GetMapCoordinates(uid).Position - medicPos.Position).Length();
            patients.Add((uid, Score(uid, mob.Comp, distance)));
        }

        // Nobody to treat: skip the lookup on the next few replans.
        if (patients.Count == 0)
            comp.NextSearch = _timing.CurTime + TimeSpan.FromSeconds(comp.SearchInterval);

        patients.Sort((a, b) => b.Score.CompareTo(a.Score));
    }

    // All candidates were unreachable.
    public void DelaySearch(NPCCombatMedicComponent comp)
    {
        comp.NextSearch = _timing.CurTime + TimeSpan.FromSeconds(comp.SearchInterval);
    }

    // Friendly dead in range that can be brought back, closest first.
    public void GetDeadAllies(EntityUid medic, NPCCombatMedicComponent comp, List<(EntityUid Patient, float Score)> bodies)
    {
        bodies.Clear();

        var curTime = _timing.CurTime;
        if (!comp.CanRevive ||
            comp.ReviveCharges <= 0 ||
            curTime < comp.NextReviveSearch ||
            !_factionQuery.TryComp(medic, out var medicFaction))
        {
            return;
        }

        var medicPos = _transform.GetMapCoordinates(medic);
        _mobs.Clear();
        _lookup.GetEntitiesInRange(medicPos, comp.SearchRange, _mobs);

        foreach (var mob in _mobs)
        {
            var uid = mob.Owner;
            if (uid == medic ||
                !_mobState.IsDead(uid, mob.Comp) ||
                uid == comp.FailedBody && curTime < comp.FailedBodyUntil ||
                _claimQuery.TryComp(uid, out var claim) && claim.Medic != medic ||
                !_factionQuery.TryComp(uid, out var faction) ||
                !_faction.IsEntityFriendly((medic, medicFaction), (uid, faction)) ||
                !CanBeRevived(uid))
            {
                continue;
            }

            var distance = (_transform.GetMapCoordinates(uid).Position - medicPos.Position).Length();
            bodies.Add((uid, -distance));
        }

        if (bodies.Count == 0)
            DelayReviveSearch(comp);

        bodies.Sort((a, b) => b.Score.CompareTo(a.Score));
    }

    public void DelayReviveSearch(NPCCombatMedicComponent comp)
    {
        comp.NextReviveSearch = _timing.CurTime + TimeSpan.FromSeconds(comp.SearchInterval);
    }

    // Same rules as a defib, plus no player bodies: players get revived by players.
    private bool CanBeRevived(EntityUid body)
    {
        if (HasComp<UnrevivableComponent>(body) ||
            HasComp<DebrainedComponent>(body) ||
            HasComp<DelayedDeathComponent>(body) ||
            _rotting.IsRotten(body) ||
            _mindQuery.TryComp(body, out var mind) && mind.HasMind)
        {
            return false;
        }

        return _damageQuery.HasComp(body) && _thresholds.TryGetThresholdForState(body, MobState.Dead, out _);
    }

    // Crit first, then most damage, then bleeding, then closest.
    private float Score(EntityUid patient, MobStateComponent mobState, float distance)
    {
        var score = _mobState.IsCritical(patient, mobState) ? 1000f : 0f;

        if (_damageQuery.TryComp(patient, out var damage))
            score += damage.TotalDamage.Float();

        if (_bloodQuery.TryComp(patient, out var blood))
            score += blood.BleedAmount * 10f;

        return score - distance * 5f;
    }

    // Chems count only when the medibot part could inject right now.
    public bool NeedsTreatment(EntityUid medic, EntityUid patient, NPCCombatMedicComponent comp, bool includeChems, float minBleed = 0f)
    {
        if (NeedsDirectTreatment(patient, comp, minBleed))
            return true;

        return includeChems &&
               TryComp<MedibotComponent>(medic, out var bot) &&
               _medibot.CheckInjectable((medic, bot), patient);
    }

    // Crit, bleeding, low on blood, a listed debuff, or on fire.
    public bool NeedsDirectTreatment(EntityUid patient, NPCCombatMedicComponent comp, float minBleed = 0f)
    {
        if (comp.CritHealPerTick > 0f && _mobState.IsCritical(patient))
            return true;

        if (_bloodQuery.TryComp(patient, out var blood) &&
            (blood.BleedAmount > MathF.Max(minBleed, 0f) || LowOnBlood((patient, blood), comp)))
        {
            return true;
        }

        if (comp.Extinguish && _fireQuery.TryComp(patient, out var fire) && fire.OnFire)
            return true;

        foreach (var key in comp.StatusEffectsToRemove)
        {
            if (_status.HasStatusEffect(patient, key))
                return true;
        }

        return false;
    }

    public void StartTreatment(Entity<NPCCombatMedicComponent> medic, EntityUid patient)
    {
        StopTreatment(medic);

        medic.Comp.Patient = patient;
        medic.Comp.TickAccumulator = 0f;
        medic.Comp.ChannelTime = 0f;
        medic.Comp.LastOwnDamage = OwnDamage(medic);
        EnsureComp<NPCBeingTreatedComponent>(patient).Medic = medic;
        if (_debug.Enabled)
            _debug.Report(medic, $"treating {Name(patient)} ({(_mobState.IsCritical(patient) ? "crit" : "alive")})");

        TryInject(medic, patient);
    }

    // Per frame: only adds time. Real work at most once per TickInterval.
    public HTNOperatorStatus UpdateTreatment(Entity<NPCCombatMedicComponent> medic, float frameTime)
    {
        var comp = medic.Comp;
        if (comp.Patient is not { } patient || comp.Reviving)
            return HTNOperatorStatus.Failed;

        comp.TickAccumulator += frameTime;
        comp.ChannelTime += frameTime;

        if (comp.TickAccumulator < MathF.Max(comp.TickInterval, NPCCombatMedicComponent.MinTickInterval))
            return HTNOperatorStatus.Continuing;

        comp.TickAccumulator = 0f;

        if (!ChecksPass(medic, patient, false))
            return HTNOperatorStatus.Failed;

        // Nothing left to do, e.g. only damage and the chems are already in.
        if (!NeedsTreatment(medic, patient, comp, true))
            return HTNOperatorStatus.Finished;

        Tick(medic, patient);

        return NeedsDirectTreatment(patient, comp) && comp.ChannelTime < comp.MaxChannelTime
            ? HTNOperatorStatus.Continuing
            : HTNOperatorStatus.Finished;
    }

    public void StartRevive(Entity<NPCCombatMedicComponent> medic, EntityUid body)
    {
        StopTreatment(medic);

        medic.Comp.Patient = body;
        medic.Comp.Reviving = true;
        medic.Comp.TickAccumulator = 0f;
        medic.Comp.ChannelTime = 0f;
        medic.Comp.LastOwnDamage = OwnDamage(medic);
        EnsureComp<NPCBeingTreatedComponent>(body).Medic = medic;
        if (_debug.Enabled)
            _debug.Report(medic, $"reviving {Name(body)}");
    }

    // Heals the body each tick; once it's under the dead threshold it goes crit and the normal treatment takes over.
    public HTNOperatorStatus UpdateRevive(Entity<NPCCombatMedicComponent> medic, float frameTime)
    {
        var comp = medic.Comp;
        if (comp.Patient is not { } body || !comp.Reviving)
            return HTNOperatorStatus.Failed;

        comp.TickAccumulator += frameTime;
        comp.ChannelTime += frameTime;

        if (comp.TickAccumulator < MathF.Max(comp.TickInterval, NPCCombatMedicComponent.MinTickInterval))
            return HTNOperatorStatus.Continuing;

        comp.TickAccumulator = 0f;

        // Someone else got them up.
        if (!TerminatingOrDeleted(body) && !_mobState.IsDead(body))
            return HTNOperatorStatus.Finished;

        if (!ChecksPass(medic, body, true))
            return HTNOperatorStatus.Failed;

        if (comp.ChannelTime >= comp.MaxReviveTime || !CanBeRevived(body))
        {
            comp.FailedBody = body;
            comp.FailedBodyUntil = _timing.CurTime + TimeSpan.FromSeconds(comp.ReviveFailDelay);
            if (_debug.Enabled)
                _debug.Report(medic, $"gave up reviving {Name(body)}");

            return HTNOperatorStatus.Failed;
        }

        ReviveTick(medic, body);

        return TryFinishRevive(medic, body) ? HTNOperatorStatus.Finished : HTNOperatorStatus.Continuing;
    }

    private void ReviveTick(Entity<NPCCombatMedicComponent> medic, EntityUid body)
    {
        var comp = medic.Comp;

        HealGroups(medic, body, comp.ReviveHealPerTick);

        // Bleeding and blood loss would just kill them again.
        if (_bloodQuery.TryComp(body, out var blood))
        {
            if (blood.BleedAmount > 0f)
                _bloodstream.TryModifyBleedAmount((body, blood), -comp.BleedReductionPerTick);

            if (LowOnBlood((body, blood), comp))
                _bloodstream.TryModifyBloodLevel((body, blood), comp.BloodRestorePerTick);
        }

        if (comp.Extinguish && _fireQuery.TryComp(body, out var fire) && fire.OnFire)
            _flammable.Extinguish(body, fire);
    }

    // Same as a defib zap: under the dead threshold means crit.
    private bool TryFinishRevive(Entity<NPCCombatMedicComponent> medic, EntityUid body)
    {
        var comp = medic.Comp;
        if (!_thresholds.TryGetThresholdForState(body, MobState.Dead, out var threshold) ||
            !_damageQuery.TryComp(body, out var damage) ||
            damage.TotalDamage >= threshold.Value - comp.ReviveMargin)
        {
            return false;
        }

        _mobState.ChangeMobState(body, MobState.Critical, origin: medic);
        _audio.PlayPvs(comp.ReviveSound, body);

        if (comp.ReviveCharges is { } charges)
            comp.ReviveCharges = charges - 1;

        if (_debug.Enabled)
            _debug.Report(medic, $"revived {Name(body)} ({comp.ReviveCharges?.ToString() ?? "unlimited"} revives left)");

        return true;
    }

    public void StopTreatment(Entity<NPCCombatMedicComponent> medic)
    {
        if (medic.Comp.Patient is { } patient &&
            _claimQuery.TryComp(patient, out var claim) &&
            claim.Medic == medic.Owner)
        {
            RemComp<NPCBeingTreatedComponent>(patient);
        }

        if (medic.Comp.Patient is { } last)
        {
            if (_debug.Enabled)
                _debug.Report(medic, $"stopped treating {Name(last)}");

            medic.Comp.LastPatient = last;
            medic.Comp.LastPatientUntil = _timing.CurTime + TimeSpan.FromSeconds(medic.Comp.RetryDelay);
        }

        medic.Comp.Patient = null;
        medic.Comp.Reviving = false;
    }

    // Cheapest first; any failure ends the channel. dead = revive.
    private bool ChecksPass(Entity<NPCCombatMedicComponent> medic, EntityUid patient, bool dead)
    {
        if (TerminatingOrDeleted(patient) ||
            !_actionBlocker.CanInteract(medic, patient) ||
            _mobState.IsIncapacitated(medic) ||
            _mobState.IsDead(patient) != dead ||
            !_faction.IsEntityFriendly(medic.Owner, patient) ||
            !_interaction.InRangeUnobstructed(medic.Owner, patient, medic.Comp.HealRange))
        {
            return false;
        }

        var damage = OwnDamage(medic);
        if (medic.Comp.InterruptOnDamage && damage > medic.Comp.LastOwnDamage)
            return false;

        medic.Comp.LastOwnDamage = damage;
        return true;
    }

    private void Tick(Entity<NPCCombatMedicComponent> medic, EntityUid patient)
    {
        var comp = medic.Comp;

        // Out of crit happens on its own once damage drops under the threshold.
        if (comp.CritHealPerTick > 0f && _mobState.IsCritical(patient))
            HealGroups(medic, patient, comp.CritHealPerTick);

        if (_bloodQuery.TryComp(patient, out var blood))
        {
            if (blood.BleedAmount > 0f)
                _bloodstream.TryModifyBleedAmount((patient, blood), -comp.BleedReductionPerTick);

            if (LowOnBlood((patient, blood), comp))
                _bloodstream.TryModifyBloodLevel((patient, blood), comp.BloodRestorePerTick);
        }

        foreach (var key in comp.StatusEffectsToRemove)
        {
            _status.TryRemoveStatusEffect(patient, key);
        }

        if (comp.Extinguish && _fireQuery.TryComp(patient, out var fire) && fire.OnFire)
            _flammable.Extinguish(patient, fire);

        // Re-injects once the medibot's per-patient cooldown is over.
        TryInject(medic, patient);
    }

    // Each group's amount goes only to its damaged types, so one damage type heals at the full rate.
    private void HealGroups(Entity<NPCCombatMedicComponent> medic, EntityUid target, float perGroup)
    {
        if (!_damageQuery.TryComp(target, out var damageable))
            return;

        var heal = new DamageSpecifier();
        foreach (var id in medic.Comp.HealGroups)
        {
            if (!_proto.TryIndex(id, out var group))
                continue;

            _damagedTypes.Clear();
            foreach (var type in group.DamageTypes)
            {
                if (damageable.Damage.DamageDict.TryGetValue(type, out var amount) && amount > 0)
                    _damagedTypes.Add(type);
            }

            if (_damagedTypes.Count == 0)
                continue;

            var share = FixedPoint2.New(perGroup / _damagedTypes.Count);
            foreach (var type in _damagedTypes)
            {
                heal.DamageDict[type] = -FixedPoint2.Min(share, damageable.Damage.DamageDict[type]);
            }
        }

        if (!heal.Empty)
            _damageable.TryChangeDamage(target, heal, ignoreResistances: true, interruptsDoAfters: false, origin: medic);
    }

    private bool LowOnBlood(Entity<BloodstreamComponent> patient, NPCCombatMedicComponent comp)
    {
        return comp.BloodRestorePerTick > 0f &&
               _bloodstream.GetBloodLevelPercentage((patient, patient.Comp)) < comp.MinBloodLevel;
    }

    private void TryInject(EntityUid medic, EntityUid patient)
    {
        if (TryComp<MedibotComponent>(medic, out var bot) && _medibot.CheckInjectable((medic, bot), patient))
            _medibot.TryInject((medic, bot), patient);
    }

    private FixedPoint2 OwnDamage(EntityUid uid)
    {
        return _damageQuery.TryComp(uid, out var damage) ? damage.TotalDamage : FixedPoint2.Zero;
    }
}
