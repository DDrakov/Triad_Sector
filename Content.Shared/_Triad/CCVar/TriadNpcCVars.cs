/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Robust.Shared.Configuration;

namespace Content.Shared._Triad.CCVar;

[CVarDefs]
public sealed partial class TriadNpcCVars
{
    // Server-wide multiplier on NPC aim error. 0 = perfect aim.
    public static readonly CVarDef<float> NpcAccuracyScale =
        CVarDef.Create("eclipse.npc.accuracy_scale", 1f, CVar.SERVERONLY);

    // DEBUG ONLY. Do not enable on a live server.
    // Any player within npc.player_pause_distance wakes NPCs, ghosts and dead players included.
    public static readonly CVarDef<bool> NPCForceAwake =
        CVarDef.Create("eclipse.npc.force_awake", false, CVar.SERVERONLY);

    // Dev only: NPC plans and sensor events go to admin chat. On in development builds.
    public static readonly CVarDef<bool> NPCDebug =
        CVarDef.Create("eclipse.npc_debug", false, CVar.SERVERONLY);
}
