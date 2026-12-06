/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using Robust.Shared.Prototypes;

namespace Content.Shared._Triad.NPC;

// Named accuracy preset. In Shared so the client can load the YAML.
[Prototype("npcAccuracyPreset")]
public sealed partial class NPCAccuracyPresetPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public NPCAccuracyValues Values = new();
}
