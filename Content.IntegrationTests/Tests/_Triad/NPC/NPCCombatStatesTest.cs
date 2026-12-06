/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using System.Collections.Generic;
using System.Numerics;
using Content.Server._Triad.NPC.Medic;
using Content.Server._Triad.NPC.Sensors;
using Content.Server.Explosion.EntitySystems;
using Content.Server.NPC.HTN;
using Content.Shared.CCVar;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.NPC;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Triad.NPC;

[TestFixture]
[TestOf(typeof(NPCDangerSystem))]
public sealed class NPCCombatStatesTest
{
    private static readonly ProtoId<DamageTypePrototype> BluntDamage = "Blunt";

    [TestPrototypes]
    private const string Prototypes = @"
- type: npcFaction
  id: EclipseStatesTestBlue
  hostile:
  - EclipseStatesTestRed

- type: npcFaction
  id: EclipseStatesTestRed
  hostile:
  - EclipseStatesTestBlue

- type: entity
  id: EclipseStatesTestMobBlue
  components:
  - type: Damageable
  - type: MobState
  - type: MobThresholds
    thresholds:
      0: Alive
      100: Critical
      200: Dead
  - type: SolutionContainerManager
    solutions:
      chemicals:
        maxVol: 100
  - type: InjectableSolution
    solution: chemicals
  - type: NpcFactionMember
    factions:
    - EclipseStatesTestBlue

- type: entity
  parent: EclipseStatesTestMobBlue
  id: EclipseStatesTestMobRed
  components:
  - type: NpcFactionMember
    factions:
    - EclipseStatesTestRed

- type: entity
  parent: EclipseStatesTestMobBlue
  id: EclipseStatesTestMedic
  components:
  - type: Medibot
    treatments:
      Alive:
        reagent: Bicaridine
        quantity: 10
        minDamage: 0
      Critical:
        reagent: Epinephrine
        quantity: 10
  - type: NPCCombatMedic

- type: entity
  parent: EclipseStatesTestMobBlue
  id: EclipseStatesTestDodger
  components:
  - type: HTN
    enabled: false
    rootTask:
      task: IdleCompound
    blackboard:
      CanEvade: !type:Bool
        true
  - type: NPCDangerAwareness
    minReactionDelay: 0
    maxReactionDelay: 0
";

    [Test]
    public async Task DangerRadius()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        var danger = entMan.System<NPCDangerSystem>();

        await server.WaitAssertion(() =>
        {
            var frag = entMan.SpawnEntity("ExGrenade", map.MapCoords);
            var flash = entMan.SpawnEntity("GrenadeFlashBang", map.MapCoords);
            var smoke = entMan.SpawnEntity("SmokeGrenade", map.MapCoords);

            Assert.That(danger.GetDangerRadius(frag), Is.GreaterThan(1f));
            Assert.That(danger.GetDangerRadius(flash), Is.GreaterThan(1f));
            Assert.That(danger.GetDangerRadius(smoke), Is.Zero, "Smoke is harmless.");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SpotsPrimedGrenade()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        // No players on the test server: stop NPCSystem putting the NPC to sleep.
        await server.WaitPost(() => server.CfgMan.SetCVar(CCVars.NPCPauseWhenNoPlayersInRange, false));
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        EntityUid dodger = default;
        EntityUid grenade = default;

        await server.WaitPost(() =>
        {
            var origin = map.MapCoords.Position + new Vector2(0f, 10f);
            dodger = entMan.SpawnEntity("EclipseStatesTestDodger", new MapCoordinates(origin, map.MapId));
            entMan.EnsureComponent<ActiveNPCComponent>(dodger);

            grenade = entMan.SpawnEntity("ExGrenade", new MapCoordinates(origin + new Vector2(2f, 0f), map.MapId));
            entMan.System<TriggerSystem>().HandleTimerTrigger(grenade, null, 100f, 0f, null, null);
        });

        await pair.RunSeconds(0.5f);
        await server.WaitAssertion(() =>
        {
            var bb = entMan.GetComponent<HTNComponent>(dodger).Blackboard;
            Assert.That(bb.ContainsKey(EclipseBlackboard.DangerCoordinates), Is.True);
            Assert.That(bb.ContainsKey(EclipseBlackboard.DangerRadius), Is.True);
            entMan.DeleteEntity(grenade);
        });

        await pair.RunSeconds(0.5f);
        await server.WaitAssertion(() =>
        {
            var bb = entMan.GetComponent<HTNComponent>(dodger).Blackboard;
            Assert.That(bb.ContainsKey(EclipseBlackboard.DangerCoordinates), Is.False, "Keys clear once the grenade is gone.");
        });

        await server.WaitPost(() => server.CfgMan.SetCVar(CCVars.NPCPauseWhenNoPlayersInRange, true));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MedicPicksFriendlyCritFirst()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;
        var map = await pair.CreateTestMap();
        var medicSys = entMan.System<NPCCombatMedicSystem>();
        var damageSys = entMan.System<DamageableSystem>();

        await server.WaitAssertion(() =>
        {
            var origin = map.MapCoords.Position + new Vector2(0f, 10f);
            MapCoordinates At(float x) => new(origin + new Vector2(x, 0f), map.MapId);

            // Far enough that the start-of-channel injection can't reach.
            var medic = entMan.SpawnEntity("EclipseStatesTestMedic", At(0f));
            var otherMedic = entMan.SpawnEntity("EclipseStatesTestMedic", At(0.5f));
            var hurt = entMan.SpawnEntity("EclipseStatesTestMobBlue", At(3f));
            var crit = entMan.SpawnEntity("EclipseStatesTestMobBlue", At(5f));
            var enemy = entMan.SpawnEntity("EclipseStatesTestMobRed", At(2f));

            var blunt = protoMan.Index(BluntDamage);
            damageSys.TryChangeDamage(hurt, new DamageSpecifier(blunt, 10), true);
            damageSys.TryChangeDamage(crit, new DamageSpecifier(blunt, 150), true);
            damageSys.TryChangeDamage(enemy, new DamageSpecifier(blunt, 150), true);

            var comp = entMan.GetComponent<NPCCombatMedicComponent>(medic);
            var patients = new List<(EntityUid Patient, float Score)>();
            medicSys.GetPatients(medic, comp, patients);

            Assert.That(patients, Has.Count.EqualTo(2), "Only friendly patients.");
            Assert.That(patients[0].Patient, Is.EqualTo(crit), "Crit goes first.");

            // A claimed patient is skipped by other medics, and released on stop.
            medicSys.StartTreatment((medic, comp), crit);
            var otherComp = entMan.GetComponent<NPCCombatMedicComponent>(otherMedic);
            medicSys.GetPatients(otherMedic, otherComp, patients);
            Assert.That(patients.Exists(p => p.Patient == crit), Is.False);

            medicSys.StopTreatment((medic, comp));
            Assert.That(entMan.HasComponent<NPCBeingTreatedComponent>(crit), Is.False);
        });

        await pair.CleanReturnAsync();
    }
}
