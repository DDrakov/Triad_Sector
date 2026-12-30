using System.Linq;
using Content.Shared.DeviceLinking;
using Robust.Shared.Map.Events;

namespace Content.Server.DeviceLinking.Systems;

public sealed partial class DeviceLinkSystem
{
    /// <summary>
    /// Drops links to anything that isn't in the save. Each one is written under the key "invalid",
    /// so two on the same source are a duplicate key and fail the whole save.
    /// </summary>
    [SubscribeLocalEvent]
    private void OnBeforeSerialization(BeforeSerializationEvent ev)
    {
        var sources = AllEntityQuery<DeviceLinkSourceComponent>();
        while (sources.MoveNext(out var uid, out var source))
        {
            if (source.LinkedPorts.Count == 0 || !WillBeSaved(uid, ev.Entities))
                continue;

            var removed = 0;
            foreach (var sink in source.LinkedPorts.Keys.ToArray())
            {
                if (WillBeSaved(sink, ev.Entities))
                    continue;

                removed++;

                if (TryComp<DeviceLinkSinkComponent>(sink, out var sinkComp))
                {
                    RemoveSinkFromSource(uid, sink, source, sinkComp);
                    continue;
                }

                source.LinkedPorts.Remove(sink);
                foreach (var outputs in source.Outputs.Values)
                {
                    outputs.Remove(sink);
                }
            }

            if (removed > 0)
                Log.Info($"Drydock Log: removed {removed} device link(s) from {ToPrettyString(uid)} before saving: the linked devices are gone or not aboard.");
        }
    }

    private bool WillBeSaved(EntityUid uid, HashSet<EntityUid> roots)
    {
        while (TryComp(uid, out TransformComponent? xform))
        {
            if (Prototype(uid)?.MapSavable == false)
                return false;

            if (roots.Contains(uid))
                return true;

            uid = xform.ParentUid;
        }

        return false;
    }
}
