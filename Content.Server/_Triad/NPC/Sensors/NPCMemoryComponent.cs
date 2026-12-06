/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

namespace Content.Server._Triad.NPC.Sensors;

// Remembers where the last contact was, so the NPC can pursue after losing sight.
[RegisterComponent, Access(typeof(NPCMemorySystem))]
public sealed partial class NPCMemoryComponent : Component
{
    [DataField]
    public float UpdateInterval = 0.5f;

    [ViewVariables]
    public TimeSpan NextUpdate;

    // Who the contact is, if known. Null for noises.
    [ViewVariables]
    public EntityUid? Contact;

    [ViewVariables]
    public TimeSpan Expires;
}
