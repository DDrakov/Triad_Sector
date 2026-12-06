/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

namespace Content.Shared._Triad.NPC;

// Shots from this entity pass through its faction friends.
[RegisterComponent, Access(typeof(FactionIFFSystem))]
public sealed partial class FactionIFFComponent : Component
{
    [DataField]
    public bool Enabled = true;
}
