/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Server._Triad.NPC.Sensors;
using Content.Shared._White.Standing;
using Content.Shared.Bed.Sleep;
using Content.Shared.Buckle.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.Timing;

namespace Content.Server._Triad.NPC;

// Standing up is tried once, so a hit during the do-after leaves the NPC down. Retry here.
public sealed class NPCStandUpSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedLayingDownSystem _layingDown = default!;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private TimeSpan _nextCheck;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var curTime = _timing.CurTime;
        if (curTime < _nextCheck)
            return;

        _nextCheck = curTime + Interval;

        var query = EntityQueryEnumerator<NPCBehaviourProfileComponent, ActiveNPCComponent, StandingStateComponent, LayingDownComponent>();
        while (query.MoveNext(out var uid, out _, out _, out var standing, out var layingDown))
        {
            if (standing.CurrentState != StandingState.Lying ||
                !_mobState.IsAlive(uid) ||
                HasComp<KnockedDownComponent>(uid) ||
                HasComp<SleepingComponent>(uid) ||
                TryComp<BuckleComponent>(uid, out var buckle) && buckle.Buckled)
            {
                continue;
            }

            _layingDown.TryStandUp(uid, layingDown, standing);
        }
    }
}
