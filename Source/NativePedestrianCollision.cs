using System;
using System.Collections.Generic;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.Math;
using HarmonyLib;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class NativePedestrianCollision
    {
        private const float ScanMargin = 3f;
        private const float NativeStepFrames = 16f;
        private delegate ushort CheckPair(CitizenAI ai, ushort id, ref CitizenInstance data, Segment3 segment,
            Vector3 min, Vector3 max, ushort otherId, ref CitizenInstance other, ref Vector3 push, ref float divider);
        private delegate ushort CheckMovingCar(CitizenAI ai, ushort id, ref CitizenInstance data, Segment3 segment,
            Vector3 min, Vector3 max, ushort otherId, ref Vehicle other, ref Vector3 push, ref float divider);
        private delegate ushort CheckParkedCar(CitizenAI ai, ushort id, ref CitizenInstance data, Segment3 segment,
            Vector3 min, Vector3 max, ushort otherId, ref VehicleParked other, ref Vector3 push, ref float divider);
        private static CheckPair checkPair;
        private static CheckMovingCar checkMoving;
        private static CheckParkedCar checkParked;
        [ThreadStatic] private static List<HighPedestrianView> nearby;

        internal static void Install(Harmony harmony)
        {
            Type instance = typeof(CitizenInstance).MakeByRefType(), vector = typeof(Vector3).MakeByRefType();
            BindPair();
            MethodInfo scan = AccessTools.DeclaredMethod(typeof(CitizenAI), "CheckCollisions",
                new Type[] {typeof(ushort), instance, typeof(Vector3), typeof(Vector3), typeof(ushort), vector,
                    typeof(float).MakeByRefType()});
            harmony.Patch(scan, null, new HarmonyMethod(typeof(NativePedestrianCollision), "AfterScan"));
        }

        private static void BindPair()
        {
            checkPair = Bind<CheckPair>(typeof(CitizenInstance));
            checkMoving = Bind<CheckMovingCar>(typeof(Vehicle));
            checkParked = Bind<CheckParkedCar>(typeof(VehicleParked));
        }

        private static T Bind<T>(Type other) where T : class
        {
            MethodInfo pair = AccessTools.DeclaredMethod(typeof(CitizenAI), "CheckCollisions",
                new Type[] {typeof(ushort), typeof(CitizenInstance).MakeByRefType(), typeof(Segment3), typeof(Vector3),
                    typeof(Vector3), typeof(ushort), other.MakeByRefType(), typeof(Vector3).MakeByRefType(),
                    typeof(float).MakeByRefType()});
            return (T)(object)Delegate.CreateDelegate(typeof(T), pair);
        }

        private static void AfterScan(CitizenAI __instance, ushort __0, ref CitizenInstance __1,
            Vector3 __2, Vector3 __3, ref Vector3 __5, ref float __6)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (!Mod.Enabled || city == null || city.High.Count == 0 || __0 == 0 ||
                (__1.m_flags & CitizenInstance.Flags.InsideBuilding) != 0) return;
            CitizenInfo info = __instance.m_info;
            if (ReferenceEquals(info, null)) return;
            Segment3 segment = new Segment3(__2, __3);
            Vector3 min, max;
            Bounds(info, segment, out min, out max);
            uint frame = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            AccumulateHigh(city.High, __instance, ref __1, segment, min, max, __0, 0, frame, ref __5, ref __6);
        }

        internal static Vector3 PushForHigh(HighPedestrians city, HighPedestrianView view, Vector3 start, Vector3 stride, uint frame)
        {
            if (checkPair == null || (view.CollisionFlags & CitizenInstance.Flags.InsideBuilding) != 0) return Vector3.zero;
            var subject = new CitizenInstance {m_infoIndex = view.PrefabIndex, m_flags = view.CollisionFlags};
            CitizenInfo info = subject.Info;
            if (ReferenceEquals(info, null) || ReferenceEquals(info.m_citizenAI, null) ||
                ReferenceEquals(info.m_citizenAI.m_info, null)) return Vector3.zero;

            const float scale = NativeStepFrames / HighPedestrians.Stripes;
            Vector3 velocity = stride * scale;
            if (velocity.sqrMagnitude <= 0.01f) return Vector3.zero;
            Segment3 segment = new Segment3(start, start + velocity);
            Vector3 min, max;
            Bounds(info, segment, out min, out max);
            Vector3 push = Vector3.zero;
            float divider = 0f;
            AccumulateNative(info.m_citizenAI, ref subject, segment, min, max, ref push, ref divider);
            AccumulateVehicles(info.m_citizenAI, ref subject, segment, min, max, ref push, ref divider);
            AccumulateHigh(city, info.m_citizenAI, ref subject, segment, min, max, 0, view.InstanceId, frame,
                ref push, ref divider);
            if (divider <= 0.01f) return Vector3.zero;
            // HumanAI caps the averaged impulse then adds half of it to this simulation step's position.
            return Vector3.ClampMagnitude(push / divider, velocity.magnitude * 0.9f) * (0.5f / scale);
        }

        private static void Bounds(CitizenInfo info, Segment3 segment, out Vector3 min, out Vector3 max)
        {
            min = segment.Min() - new Vector3(info.m_radius, 0f, info.m_radius);
            max = segment.Max() + new Vector3(info.m_radius, info.m_height, info.m_radius);
        }

        private static bool SameLayer(CitizenInstance.Flags first, CitizenInstance.Flags second)
        {
            return (second & CitizenInstance.Flags.InsideBuilding) == 0 &&
                (((first | second) & CitizenInstance.Flags.Transition) != 0 ||
                ((first ^ second) & CitizenInstance.Flags.Underground) == 0);
        }

        private static void AccumulateNative(CitizenAI ai, ref CitizenInstance subject, Segment3 segment,
            Vector3 min, Vector3 max, ref Vector3 push, ref float divider)
        {
            const int size = 2160;
            CitizenManager manager = Singleton<CitizenManager>.instance;
            if (ReferenceEquals(manager, null) || manager.m_citizenGrid == null || manager.m_citizenGrid.Length != size * size ||
                manager.m_instances == null) return;
            CitizenInstance[] instances = manager.m_instances.m_buffer;
            int left = NativeCell(min.x - ScanMargin), right = NativeCell(max.x + ScanMargin);
            int bottom = NativeCell(min.z - ScanMargin), top = NativeCell(max.z + ScanMargin);
            for (int z = bottom; z <= top; z++)
                for (int x = left; x <= right; x++)
                {
                    ushort id = manager.m_citizenGrid[z * size + x];
                    for (int visited = 0; id != 0 && id < instances.Length && visited < instances.Length; visited++)
                    {
                        // The original helper receives a local value. A high-pool scan never hands out a native write reference.
                        CitizenInstance other = instances[id];
                        const CitizenInstance.Flags live = CitizenInstance.Flags.Created | CitizenInstance.Flags.Character |
                            CitizenInstance.Flags.Deleted;
                        if ((other.m_flags & live) == (CitizenInstance.Flags.Created | CitizenInstance.Flags.Character) &&
                            SameLayer(subject.m_flags, other.m_flags) && !ReferenceEquals(other.Info, null))
                            checkPair(ai, 0, ref subject, segment, min, max, id, ref other, ref push, ref divider);
                        if (other.m_nextGridInstance == id) break;
                        id = other.m_nextGridInstance;
                    }
                }
        }

        private static int NativeCell(float coordinate)
        {
            return Mathf.Clamp((int)(coordinate / 8f + 1080), 0, 2159);
        }

        private static void AccumulateVehicles(CitizenAI ai, ref CitizenInstance subject, Segment3 segment,
            Vector3 min, Vector3 max, ref Vector3 push, ref float divider)
        {
            const int size = VehicleManager.VEHICLEGRID_RESOLUTION;
            VehicleManager manager = Singleton<VehicleManager>.instance;
            if (ReferenceEquals(manager, null)) return;
            ushort[] movingGrid = manager.m_vehicleGrid, parkedGrid = manager.m_parkedGrid;
            Vehicle[] moving = movingGrid != null && movingGrid.Length == size * size && manager.m_vehicles != null
                ? manager.m_vehicles.m_buffer : null;
            VehicleParked[] parked = parkedGrid != null && parkedGrid.Length == size * size && manager.m_parkedVehicles != null
                ? manager.m_parkedVehicles.m_buffer : null;
            if (moving == null && parked == null) return;
            int left = HighPedestrianTraffic.GridCell(min.x - 10f), right = HighPedestrianTraffic.GridCell(max.x + 10f);
            int bottom = HighPedestrianTraffic.GridCell(min.z - 10f), top = HighPedestrianTraffic.GridCell(max.z + 10f);
            for (int z = bottom; z <= top; z++)
                for (int x = left; x <= right; x++)
                {
                    int cell = z * size + x;
                    if (moving != null)
                    {
                        ushort id = movingGrid[cell];
                        for (int visited = 0; id != 0 && id < moving.Length && visited < moving.Length; visited++)
                        {
                            Vehicle car = moving[id];
                            const Vehicle.Flags live = Vehicle.Flags.Created | Vehicle.Flags.Spawned | Vehicle.Flags.Deleted;
                            if ((car.m_flags & live) == (Vehicle.Flags.Created | Vehicle.Flags.Spawned) && !ReferenceEquals(car.Info, null))
                                checkMoving(ai, 0, ref subject, segment, min, max, id, ref car, ref push, ref divider);
                            if (car.m_nextGridVehicle == id) break;
                            id = car.m_nextGridVehicle;
                        }
                    }
                    if (parked != null)
                    {
                        ushort id = parkedGrid[cell];
                        for (int visited = 0; id != 0 && id < parked.Length && visited < parked.Length; visited++)
                        {
                            VehicleParked car = parked[id];
                            const VehicleParked.Flags live = VehicleParked.Flags.Created | VehicleParked.Flags.Deleted;
                            if (((VehicleParked.Flags)car.m_flags & live) == VehicleParked.Flags.Created)
                            {
                                VehicleInfo info = car.Info;
                                if (!ReferenceEquals(info, null) && !ReferenceEquals(info.m_generatedInfo, null))
                                    checkParked(ai, 0, ref subject, segment, min, max, id, ref car, ref push, ref divider);
                            }
                            if (car.m_nextGridParked == id) break;
                            id = car.m_nextGridParked;
                        }
                    }
                }
        }

        private static void AccumulateHigh(HighPedestrians city, CitizenAI ai, ref CitizenInstance subject,
            Segment3 segment, Vector3 min, Vector3 max, ushort nativeId, uint highId, uint frame, ref Vector3 push, ref float divider)
        {
            List<HighPedestrianView> walkers = nearby ?? (nearby = new List<HighPedestrianView>());
            walkers.Clear();
            city.VisitCells(min.x - ScanMargin, min.z - ScanMargin, max.x + ScanMargin, max.z + ScanMargin, walkers);
            foreach (HighPedestrianView high in walkers)
            {
                if (high.InstanceId == highId || !SameLayer(subject.m_flags, high.CollisionFlags)) continue;
                var other = new CitizenInstance {m_infoIndex = high.PrefabIndex, m_flags = high.CollisionFlags};
                if (ReferenceEquals(other.Info, null)) continue;
                other.SetLastFrameData(new CitizenInstance.Frame {
                    m_position = HighPedestrianRenderer.DisplayPosition(high, frame, 0f), m_velocity = high.Velocity * NativeStepFrames });
                // These markers only satisfy the original helper's equality check. High IDs are compared above at full width.
                ushort marker = nativeId == 0 ? (ushort)1 : (ushort)0;
                checkPair(ai, nativeId, ref subject, segment, min, max, marker, ref other, ref push, ref divider);
            }
        }
    }
}
