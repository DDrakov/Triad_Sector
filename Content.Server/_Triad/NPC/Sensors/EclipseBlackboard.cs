/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

namespace Content.Server._Triad.NPC.Sensors;

// Blackboard keys written by the NPC sensors and profiles.
public static class EclipseBlackboard
{
    // Profile switches.
    public const string CanCover = "CanCover";
    public const string CanPursue = "CanPursue";
    public const string CanEvade = "CanEvade";
    public const string CoverThreshold = "CoverThreshold";
    public const string MemoryTime = "MemoryTime";
    public const string RetreatHealth = "RetreatHealth";
    public const string RequireCoverToFire = "RequireCoverToFire";
    public const string HomePosition = "HomePosition";
    public const string HomeRange = "HomeRange";

    // Memory and hearing.
    public const string ContactCoordinates = "ContactCoordinates";

    // True while the contact is in sight. Pursue waits for false.
    public const string ContactSeen = "ContactSeen";

    // Suppression.
    public const string IncomingFire = "IncomingFire";
    public const string Suppressed = "Suppressed";

    // Danger.
    public const string DangerCoordinates = "DangerCoordinates";
    public const string DangerRadius = "DangerRadius";

    public const float DefaultCoverThreshold = 3f;
    public const float DefaultMemoryTime = 20f;
}
