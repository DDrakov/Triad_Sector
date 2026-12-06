using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Shared._White.Standing;

namespace Content.Server._Eclipse.NPC.Sensors;

public sealed class NPCBehaviourProfileSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<NPCBehaviourProfileComponent, MapInitEvent>(OnMapInit);
    }

    private void OnMapInit(Entity<NPCBehaviourProfileComponent> ent, ref MapInitEvent args)
    {
        if (!TryComp<HTNComponent>(ent, out var htn))
            return;

        // AutoGetUp normally comes from the player's client; without it an NPC stays down after
        // any knockdown, even once revived. A player taking over sends their own setting.
        if (TryComp<LayingDownComponent>(ent, out var layingDown) && !layingDown.AutoGetUp)
        {
            layingDown.AutoGetUp = true;
            Dirty(ent, layingDown);
        }

        var bb = htn.Blackboard;

        switch (ent.Comp.Profile)
        {
            case NPCBehaviourProfile.Normal:
                SetDefault(bb, EclipseBlackboard.CanCover, true);
                SetDefault(bb, EclipseBlackboard.CanPursue, true);
                SetDefault(bb, EclipseBlackboard.CoverThreshold, EclipseBlackboard.DefaultCoverThreshold);
                SetDefault(bb, EclipseBlackboard.MemoryTime, 20f);
                SetDefault(bb, EclipseBlackboard.RetreatHealth, 0.25f);
                break;
            case NPCBehaviourProfile.Aggressive:
                SetDefault(bb, EclipseBlackboard.CanCover, false);
                SetDefault(bb, EclipseBlackboard.CanPursue, true);
                SetDefault(bb, EclipseBlackboard.MemoryTime, 40f);
                break;
            case NPCBehaviourProfile.Passive:
                SetDefault(bb, EclipseBlackboard.CanCover, true);
                SetDefault(bb, EclipseBlackboard.CanPursue, false);
                SetDefault(bb, EclipseBlackboard.CoverThreshold, 0.5f);
                SetDefault(bb, EclipseBlackboard.MemoryTime, 5f);
                SetDefault(bb, EclipseBlackboard.RetreatHealth, 0.6f);
                SetDefault(bb, EclipseBlackboard.RequireCoverToFire, true);
                break;
        }

        // Even an aggressive mob shouldn't stand on a frag.
        SetDefault(bb, EclipseBlackboard.CanEvade, true);

        if (ent.Comp.ReturnToPost)
        {
            bb.SetValue(EclipseBlackboard.HomePosition, Transform(ent).Coordinates);
            SetDefault(bb, EclipseBlackboard.HomeRange, ent.Comp.HomeRange);
        }
    }

    private static void SetDefault(NPCBlackboard bb, string key, object value)
    {
        if (!bb.ContainsKey(key))
            bb.SetValue(key, value);
    }
}
