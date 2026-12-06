/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Content.Shared._Triad.NPC;
using Robust.Shared.Prototypes;

namespace Content.Server._Triad.NPC.Accuracy;

// NPC shooter accuracy. A preset replaces Values at map init.
[RegisterComponent, Access(typeof(NPCAccuracySystem))]
public sealed partial class NPCAccuracyComponent : Component
{
    [DataField]
    public ProtoId<NPCAccuracyPresetPrototype>? Preset;

    [DataField]
    public NPCAccuracyValues Values = new();

    [ViewVariables]
    public EntityUid? SettleTarget;

    [ViewVariables]
    public TimeSpan SettleStart;
}
