using System.Reflection;
using UnityEngine;

namespace MoreCitizenInstances
{
    // Read-only access for mods which can retain 32-bit pedestrian IDs.
    // Returned identity and position are copied together under the high pool's lock.
    public static class CitizenInstanceApi
    {
        public const uint FirstHighId = HighPedestrians.FirstId;
        public const uint LastHighId = HighPedestrians.LastId;

        public static bool TryGetHighInstanceUsage(out int used, out int capacity)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (!Mod.Enabled || !OverflowHooks.Ready || city == null)
            {
                used = capacity = 0;
                return false;
            }
            used = city.High.Count;
            capacity = (int)(LastHighId - FirstHighId + 1);
            return true;
        }

        // Watch It calls this on the main thread during enable/disable, outside a statistics update.
        public static bool TrySetWatchItNativeCounting(Assembly provider, int protocolVersion, bool enabled)
        {
            return OverflowHooks.SetWatchItNativeCounting(provider, protocolVersion, enabled);
        }

        public static int HighInstanceCount
        {
            get
            {
                PedestrianSession city = ProbeLoading.Pedestrians;
                return city == null ? 0 : city.High.Count;
            }
        }

        public static bool TryGetHighPedestrian(uint instanceId, out uint citizenId, out Vector3 position)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            HighPedestrianView view;
            if (city != null && city.High.TryGetView(instanceId, out view))
            {
                citizenId = view.CitizenId;
                position = view.Position;
                return true;
            }
            citizenId = 0;
            position = default(Vector3);
            return false;
        }

        public static bool TryGetHighInstanceId(uint citizenId, out uint instanceId)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            HighPedestrianView view;
            if (city != null && city.High.TryGetCitizenView(citizenId, out view))
            {
                instanceId = view.InstanceId;
                return true;
            }
            instanceId = 0;
            return false;
        }

        // Call on the main thread. Pass the distance to the nearest native hit
        // as maxDistance if a tool has already raycast against native objects.
        public static bool TryPickHighPedestrian(Ray ray, float maxDistance, out uint instanceId,
            out uint citizenId, out float distance)
        {
            instanceId = citizenId = 0;
            distance = maxDistance;
            if (!Mod.Enabled || !OverflowHooks.Ready || ProbeLoading.Pedestrians == null ||
                maxDistance <= 0f || float.IsNaN(maxDistance) || float.IsInfinity(maxDistance)) return false;
            PedestrianSelection picked;
            if (!HighPedestrianRenderer.TryPick(ray, maxDistance, out picked, out distance)) return false;
            instanceId = picked.InstanceId;
            citizenId = picked.CitizenId;
            return true;
        }
    }
}
