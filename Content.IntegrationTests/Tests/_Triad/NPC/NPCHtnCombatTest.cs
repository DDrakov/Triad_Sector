/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using System.Linq;
using System.Numerics;
using System.Threading;
using Content.Server._Triad.NPC.Abilities;
using Content.Server._Triad.NPC.HTN;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Shared.CCVar;
using Content.Shared.NPC;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Triad.NPC;

[TestFixture]
[TestOf(typeof(PickFiringPositionOperator))]
public sealed class NPCHtnCombatTest
{
    private const string Rock = "EclipseHtnTestRock";

    [TestPrototypes]
    private const string Prototypes = @"
- type: npcFaction
  id: EclipseHtnTestBlue
  hostile:
  - EclipseHtnTestRed

- type: npcFaction
  id: EclipseHtnTestRed
  hostile:
  - EclipseHtnTestBlue

- type: entity
  id: EclipseHtnTestRock
  components:
  - type: Physics
    bodyType: Dynamic
  - type: Fixtures
    fixtures:
      fix1:
        shape:
          !type:PhysShapeCircle
          radius: 0.2
        density: 10
        mask:
        - ItemMask

- type: entity
  id: EclipseHtnTestMobBlue
  components:
  - type: Damageable
  - type: MobState
  - type: MobThresholds
    thresholds:
      0: Alive
      100: Critical
      200: Dead
  - type: Physics
    bodyType: KinematicController
  - type: Fixtures
    fixtures:
      fix1:
        shape:
          !type:PhysShapeCircle
          radius: 0.35
        hard: true
        layer:
        - MobLayer
        mask:
        - MobMask
  - type: NpcFactionMember
    factions:
    - EclipseHtnTestBlue

- type: entity
  parent: EclipseHtnTestMobBlue
  id: EclipseHtnTestMobRed
  components:
  - type: NpcFactionMember
    factions:
    - EclipseHtnTestRed

- type: entity
  parent: EclipseHtnTestMobBlue
  id: EclipseHtnTestThrower
  components:
  - type: HTN
    enabled: false
    rootTask:
      task: IdleCompound
  - type: NPCAbilities
    abilities:
    - id: Smoke
      htnOnly: true
      cooldownGroup: Smoke
      minRange: 3
      maxRange: 8
      initialCooldown: 0
      cooldown: 100
      windup: 1
      effect: !type:ThrowEntityEffect
        proto: EclipseHtnTestRock
    - id: SmokeRetreat
      htnOnly: true
      cooldownGroup: Smoke
      minRange: 3
      maxRange: 8
      initialCooldown: 0
      cooldown: 100
      effect: !type:ThrowEntityEffect
        proto: EclipseHtnTestRock
";

    private static int CountRocks(IEntityManager entMan)
    {
        return entMan.EntityQuery<MetaDataComponent>().Count(meta => meta.EntityPrototype?.ID == Rock);
    }

    [Test]
    public async Task HtnAbilities()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        // No players on the test server: stop NPCSystem putting the NPC to sleep.
        await server.WaitPost(() => server.CfgMan.SetCVar(CCVars.NPCPauseWhenNoPlayersInRange, false));
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        var abilities = entMan.System<NPCAbilitySystem>();

        EntityUid thrower = default;
        EntityUid target = default;

        await server.WaitPost(() =>
        {
            var origin = map.MapCoords.Position + new Vector2(0f, 10f);
            thrower = entMan.SpawnEntity("EclipseHtnTestThrower", new MapCoordinates(origin, map.MapId));
            target = entMan.SpawnEntity("EclipseHtnTestMobRed", new MapCoordinates(origin + new Vector2(5f, 0f), map.MapId));
            entMan.GetComponent<HTNComponent>(thrower).Blackboard.SetValue("Target", target);
            entMan.EnsureComponent<ActiveNPCComponent>(thrower);
        });

        // HTN-only abilities are never fired by the background loop.
        await pair.RunSeconds(2f);
        await server.WaitAssertion(() => Assert.That(CountRocks(entMan), Is.Zero));

        await server.WaitAssertion(() =>
        {
            Assert.That(abilities.IsAbilityReady(thrower, "Smoke", target), Is.True);
            Assert.That(abilities.TryUseAbility(thrower, "Smoke", target), Is.True);
            Assert.That(abilities.IsWindingUp(thrower), Is.True);

            // Shared cooldown group.
            Assert.That(abilities.IsAbilityReady(thrower, "SmokeRetreat", target), Is.False);
        });

        await pair.RunSeconds(1.5f);
        await server.WaitAssertion(() =>
        {
            Assert.That(CountRocks(entMan), Is.EqualTo(1), "The windup should finish and throw once.");
            Assert.That(abilities.IsWindingUp(thrower), Is.False);
        });

        await server.WaitPost(() => server.CfgMan.SetCVar(CCVars.NPCPauseWhenNoPlayersInRange, true));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FiringPositionsSpreadOut()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        var mapSys = entMan.System<SharedMapSystem>();
        var xformSys = entMan.System<SharedTransformSystem>();

        await server.WaitAssertion(() =>
        {
            // 31x31 open floor around the origin.
            for (var x = -15; x <= 15; x++)
            {
                for (var y = -15; y <= 15; y++)
                {
                    mapSys.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                }
            }

            var gridPos = xformSys.GetWorldPosition(map.Grid.Owner);
            MapCoordinates At(float x, float y) => new(gridPos + new Vector2(x + 0.5f, y + 0.5f), map.MapId);

            var target = entMan.SpawnEntity("EclipseHtnTestMobRed", At(0f, 0f));
            var first = entMan.SpawnEntity("EclipseHtnTestMobBlue", At(-10f, 0f));
            var second = entMan.SpawnEntity("EclipseHtnTestMobBlue", At(-10f, 1f));

            var op = new PickFiringPositionOperator();
            op.Initialize(entMan.EntitySysManager);

            MapCoordinates Pick(EntityUid owner)
            {
                var blackboard = new NPCBlackboard();
                blackboard.SetValue(NPCBlackboard.Owner, owner);
                blackboard.SetValue("Target", target);

                // Plan never awaits, so it has already finished.
#pragma warning disable RA0004
                var (valid, effects) = op.Plan(blackboard, CancellationToken.None).Result;
#pragma warning restore RA0004
                Assert.That(valid, Is.True, "Open floor should always have a firing spot.");

                var coords = (EntityCoordinates) effects![op.OutputKey];
                blackboard.SetValue(op.OutputKey, coords);
                op.Startup(blackboard); // Claims the spot.
                return xformSys.ToMapCoordinates(coords);
            }

            var spotA = Pick(first);
            var spotB = Pick(second);
            var targetPos = xformSys.GetMapCoordinates(target).Position;

            foreach (var spot in new[] { spotA, spotB })
            {
                var range = (spot.Position - targetPos).Length();
                Assert.That(range, Is.InRange(op.MinRange - 1f, op.MaxRange + 1f), "Spot should sit in the range ring.");
            }

            Assert.That((spotA.Position - spotB.Position).Length(), Is.GreaterThanOrEqualTo(op.Spacing - 1f),
                "The second NPC should avoid the first one's claimed spot.");
        });

        await pair.CleanReturnAsync();
    }
}
