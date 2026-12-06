/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

namespace Content.Server._Triad.NPC.Abilities.Effects;

[ImplicitDataDefinitionForInheritors]
public abstract partial class NPCAbilityEffect
{
    // Return false to refund the use.
    public abstract bool Execute(NPCAbilityContext ctx, IEntityManager entMan);
}
