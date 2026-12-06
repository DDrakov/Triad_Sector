using System.Linq;
using System.Text;
using Content.Server.Chat.Managers;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Shared._Eclipse.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Eclipse.NPC;

// Dev only (eclipse.npc_debug): reports NPC plans and sensor events to admin chat and the server log.
// Only NPCs on an Eclipse HTN root (Eclipse*Compound) report; shuttle autopilots, pets and vanilla mobs stay quiet.
public sealed class NPCDebugSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IGameTiming _timing = default!;

    // Drop identical repeats from the same NPC within this window.
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(1);

    private readonly Dictionary<EntityUid, (string Message, TimeSpan Time)> _last = new();
    private readonly Queue<HTNTask> _walk = new();

    // NPCs that already reported "no plan", so failed replans aren't repeated.
    private readonly HashSet<EntityUid> _noPlan = new();

    private const string EclipseRootPrefix = "Eclipse";

    private EntityQuery<HTNComponent> _htnQuery;

    public bool Enabled { get; private set; }

    public override void Initialize()
    {
        base.Initialize();
        _htnQuery = GetEntityQuery<HTNComponent>();

        Subs.CVar(_cfg, EclipseCVars.NPCDebug, value =>
        {
            Enabled = value;
            _last.Clear();
            _noPlan.Clear();
        }, true);
    }

    public void Report(EntityUid npc, string message)
    {
        if (!Enabled || !IsEclipseNpc(npc))
            return;

        var now = _timing.CurTime;
        if (_last.TryGetValue(npc, out var last) && last.Message == message && now < last.Time + RepeatWindow)
            return;

        if (_last.Count > 512)
            _last.Clear();

        _last[npc] = (message, now);

        var text = $"NPC {Name(npc)} ({npc}): {message}";
        Log.Info(text);
        _chat.SendAdminAlert(text);
    }

    public void ReportPlan(EntityUid npc, HTNComponent htn)
    {
        if (!Enabled || !IsEclipseNpc(npc))
            return;

        if (htn.Plan is not { } plan)
        {
            if (_noPlan.Count > 512)
                _noPlan.Clear();

            if (_noPlan.Add(npc))
                Report(npc, "no plan");
            return;
        }

        _noPlan.Remove(npc);

        var text = new StringBuilder("new plan ");
        AppendCompounds(htn.RootTask, plan.BranchTraversalRecord, text);
        text.Append(" | ");
        text.AppendJoin(" > ", plan.Tasks.Select(TaskName));
        Report(npc, text.ToString());
    }

    public void ReportTask(EntityUid npc, HTNPrimitiveTask task, string what)
    {
        if (Enabled)
            Report(npc, $"{TaskName(task)} {what}");
    }

    private bool IsEclipseNpc(EntityUid uid)
    {
        return _htnQuery.TryComp(uid, out var htn) &&
               htn.RootTask.Task.Id.StartsWith(EclipseRootPrefix, StringComparison.Ordinal);
    }

    public static string TaskName(HTNPrimitiveTask task)
    {
        var name = task.Operator.GetType().Name;
        return name.EndsWith("Operator") ? name[..^"Operator".Length] : name;
    }

    // Replays the planner's queue order to name the compound branches taken.
    private void AppendCompounds(HTNCompoundTask root, List<int> btr, StringBuilder text)
    {
        _walk.Clear();
        _walk.Enqueue(root);
        var index = 0;

        while (_walk.TryDequeue(out var task))
        {
            if (task is not HTNCompoundTask compound || index >= btr.Count)
                continue;

            var branch = btr[index++];
            if (!_proto.TryIndex(compound.Task, out var proto) || branch >= proto.Branches.Count)
                break;

            if (index > 1)
                text.Append(" > ");

            text.Append(proto.ID).Append('#').Append(branch);

            foreach (var sub in proto.Branches[branch].Tasks)
            {
                _walk.Enqueue(sub);
            }
        }
    }
}
