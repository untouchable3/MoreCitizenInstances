using System;
using System.Collections.Generic;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class HighPedestrianTraffic
    {
        private sealed class Scan
        {
            internal readonly List<HighPedestrianView> People = new List<HighPedestrianView>();
            internal readonly Segment3[] Segments = new Segment3[4];
            internal readonly float[] Lengths = new float[4];
        }

        [ThreadStatic] private static Scan scratch;
        private static readonly Func<float, float, float, float> MaxSpeed =
            (Func<float, float, float, float>)Delegate.CreateDelegate(typeof(Func<float, float, float, float>),
                typeof(CarAI).GetMethod("CalculateMaxSpeed", BindingFlags.Static | BindingFlags.NonPublic,
                    null, new Type[] {typeof(float), typeof(float), typeof(float)}, null));

        // CarAI.CheckOtherVehicles uses these four forward targets only at the closest physics LOD.
        // The native scan has already considered the low citizen grid and other vehicles.
        internal static void AfterCheckOtherVehicles(ref Vehicle vehicleData, ref float maxSpeed, float maxBraking, int lodPhysics)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (lodPhysics != 0 || !Mod.Enabled || city == null || city.High.Count == 0) return;
            Scan scan = scratch ?? (scratch = new Scan());
            Vector3 position = vehicleData.m_segment.b, direction = position - vehicleData.m_segment.a;
            Vector3 min = position, max = position;
            int count = 0;
            for (int i = 0; i < 4; i++)
            {
                Vector3 target = vehicleData.GetTargetPos(i);
                Vector3 delta = target - position;
                if (Vector3.Dot(direction, delta) <= 0f) continue;
                float length = delta.magnitude;
                if (length > 0.01f)
                {
                    scan.Segments[count] = new Segment3(position, target);
                    scan.Lengths[count++] = length;
                    min = Vector3.Min(min, target); max = Vector3.Max(max, target);
                }
                position = target;
                direction = delta;
            }
            if (count == 0) return;
            scan.People.Clear();
            city.High.VisitCells(min.x - 3f, min.z - 3f, max.x + 3f, max.z + 3f, scan.People);
            if (scan.People.Count == 0) return;
            uint frame = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            for (int i = 0; i < scan.People.Count; i++)
            {
                HighPedestrianView person = scan.People[i];
                if ((person.CollisionFlags & CitizenInstance.Flags.InsideBuilding) != 0) continue;
                if (!SameLayer(vehicleData.m_flags, person.CollisionFlags)) continue;
                CitizenInfo info = PrefabCollection<CitizenInfo>.GetPrefab(person.PrefabIndex);
                if (ReferenceEquals(info, null)) continue;
                Vector3 feet = HighPedestrianRenderer.DisplayPosition(person, frame, 0f);
                Segment3 walker = new Segment3(feet, feet + person.Velocity);
                float ahead = 0f;
                for (int j = 0; j < count; j++)
                {
                    LimitForWalker(scan.Segments[j], ahead, scan.Lengths[j], walker, info.m_radius, info.m_height,
                        maxBraking, ref maxSpeed);
                    ahead += scan.Lengths[j];
                }
            }
        }

        private static bool SameLayer(Vehicle.Flags vehicle, CitizenInstance.Flags person)
        {
            return (vehicle & Vehicle.Flags.Transition) != 0 || (person & CitizenInstance.Flags.Transition) != 0 ||
                ((vehicle & Vehicle.Flags.Underground) != 0) == ((person & CitizenInstance.Flags.Underground) != 0);
        }

        // Wait at the curb while a physical vehicle occupies the join. A predicted target alone
        // must not hold the pedestrian indefinitely while the approaching car is also yielding.
        internal static bool VehicleOnJoin(ushort prefab, Vector3 start, Vector3 end, CitizenInstance.Flags layer)
        {
            if ((end - start).sqrMagnitude < 0.01f || (layer & CitizenInstance.Flags.InsideBuilding) != 0) return false;
            VehicleManager manager = Singleton<VehicleManager>.instance;
            if (ReferenceEquals(manager, null) || manager.m_vehicleGrid == null || manager.m_vehicles == null) return false;
            CitizenInfo info = PrefabCollection<CitizenInfo>.GetPrefab(prefab);
            if (ReferenceEquals(info, null)) return false;
            Segment3 crossing = new Segment3(start, end);
            Vector3 min = crossing.Min(), max = crossing.Max();
            int left = GridCell(min.x - 10f), right = GridCell(max.x + 10f);
            int bottom = GridCell(min.z - 10f), top = GridCell(max.z + 10f);
            float distance = 1f + info.m_radius;
            Vehicle[] vehicles = manager.m_vehicles.m_buffer;
            for (int z = bottom; z <= top; z++)
                for (int x = left; x <= right; x++)
                {
                    ushort id = manager.m_vehicleGrid[z * VehicleManager.VEHICLEGRID_RESOLUTION + x];
                    for (int visited = 0; id != 0 && id < vehicles.Length && visited < vehicles.Length; visited++)
                    {
                        if (Occupies(ref vehicles[id], crossing, distance * distance, layer)) return true;
                        ushort next = vehicles[id].m_nextGridVehicle;
                        if (id == next) break;
                        id = next;
                    }
                }
            return false;
        }

        private static bool Occupies(ref Vehicle car, Segment3 crossing, float clearanceSquared, CitizenInstance.Flags layer)
        {
            float onCar, onPath;
            if ((car.m_flags & Vehicle.Flags.Spawned) == 0 || !SameLayer(car.m_flags, layer) ||
                car.m_segment.DistanceSqr(crossing, out onCar, out onPath) >= clearanceSquared) return false;
            VehicleInfo info = car.Info;
            return !ReferenceEquals(info, null) && info.m_vehicleType != VehicleInfo.VehicleType.Bicycle;
        }

        internal static int GridCell(float value)
        {
            return Mathf.Clamp((int)(value / VehicleManager.VEHICLEGRID_CELL_SIZE + VehicleManager.VEHICLEGRID_RESOLUTION / 2),
                0, VehicleManager.VEHICLEGRID_RESOLUTION - 1);
        }

        // Mirrors the geometry in CarAI.CheckCitizen without ever placing a high ID in its ushort argument.
        internal static void LimitForWalker(Segment3 vehicle, float ahead, float length, Segment3 walker,
            float radius, float height, float braking, ref float speed)
        {
            Vector3 min = vehicle.Min(), max = vehicle.Max(), low = walker.Min(), high = walker.Max();
            float clearance = 1f + radius;
            if (min.x >= high.x + clearance || min.z >= high.z + clearance || min.y >= high.y + height ||
                low.x >= max.x + clearance || low.z >= max.z + clearance || low.y >= max.y + 2f) return;
            float along, onWalker;
            if (vehicle.DistanceSqr(walker, out along, out onWalker) >= clearance * clearance) return;
            float distance = ahead + length * along;
            if (distance >= 0.01f)
                speed = Math.Min(speed, Math.Max(1f, MaxSpeed(distance - 2f, 0f, braking)));
        }
    }
}
