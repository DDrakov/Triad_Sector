/// Made for Eclipse Fork
/// Made by ddrakov (Discord)

using System.Threading;
using System.Threading.Tasks;
using Content.Server._Triad.NPC.Sensors;
using Content.Server.NPC;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Random;

namespace Content.Server._Triad.NPC.HTN;

// Random free tile near the last contact, in sight of it, for searching.
public sealed partial class PickSearchPointOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IRobustRandom _random = default!;

    private SharedTransformSystem _transform = default!;
    private SharedMapSystem _map = default!;
    private TurfSystem _turf = default!;
    private SharedInteractionSystem _interaction = default!;

    [DataField]
    public string ContactKey = EclipseBlackboard.ContactCoordinates;

    [DataField]
    public string OutputKey = "SearchCoordinates";

    [DataField]
    public float Radius = 4f;

    [DataField]
    public int Attempts = 8;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _transform = sysManager.GetEntitySystem<SharedTransformSystem>();
        _map = sysManager.GetEntitySystem<SharedMapSystem>();
        _turf = sysManager.GetEntitySystem<TurfSystem>();
        _interaction = sysManager.GetEntitySystem<SharedInteractionSystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        if (!blackboard.TryGetValue<EntityCoordinates>(ContactKey, out var contact, _entManager))
            return (false, null);

        var center = _transform.ToMapCoordinates(contact);
        if (center.MapId == MapId.Nullspace)
            return (false, null);

        for (var i = 0; i < Attempts; i++)
        {
            var sample = center.Position + _random.NextAngle().ToVec() * _random.NextFloat(1f, Radius);

            if (!_map.TryFindGridAt(center.MapId, sample, out var gridUid, out var grid))
                continue;

            var indices = _map.WorldToTile(gridUid, grid, sample);
            if (!_map.TryGetTileRef(gridUid, grid, indices, out var tile) ||
                _turf.IsSpace(tile) ||
                _turf.IsTileBlocked(tile, CollisionGroup.Impassable))
            {
                continue;
            }

            var spot = _map.GridTileToWorld(gridUid, grid, indices);
            if (!_interaction.InRangeUnobstructed(center, spot, Radius + 1f, CollisionGroup.Impassable))
                continue;

            return (true, new Dictionary<string, object>
            {
                { OutputKey, _map.GridTileToLocal(gridUid, grid, indices) },
            });
        }

        return (false, null);
    }
}
