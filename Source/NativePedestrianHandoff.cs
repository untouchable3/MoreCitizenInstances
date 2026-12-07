using System;
using System.Reflection;
using ColossalFramework;
using HarmonyLib;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class NativePedestrianHandoff
    {
        private const string Owner = "morecitizeninstances.nativewalkhandoff";
        private static Harmony harmony;
        internal static bool Active { get { return harmony != null; } }

        internal static void Install()
        {
            if (Active) return;
            var patcher = new Harmony(Owner);
            try
            {
                MethodInfo target = AccessTools.DeclaredMethod(typeof(HumanAI), "SimulationStep",
                    new Type[] {typeof(ushort), typeof(CitizenInstance).MakeByRefType(), typeof(Vector3)});
                patcher.Patch(target, new HarmonyMethod(typeof(NativePedestrianHandoff), "BeforeSimulationStep") { priority = Priority.Last });
                harmony = patcher;
            }
            catch (Exception ex) { Diagnostics.Record("原版步行转入高位未加载 · " + ex.GetBaseException().Message); }
        }

        internal static void Uninstall()
        {
            if (!Active) return;
            harmony.UnpatchAll(Owner);
            harmony = null;
        }

        internal static bool IsWalking(ref CitizenInstance data)
        {
            const CitizenInstance.Flags required = CitizenInstance.Flags.Created | CitizenInstance.Flags.Character | CitizenInstance.Flags.OnPath;
            const CitizenInstance.Flags excluded = CitizenInstance.Flags.Deleted | CitizenInstance.Flags.WaitingPath |
                CitizenInstance.Flags.WaitingTransport | CitizenInstance.Flags.WaitingTaxi | CitizenInstance.Flags.EnteringVehicle |
                CitizenInstance.Flags.TryingSpawnVehicle | CitizenInstance.Flags.TargetIsNode | CitizenInstance.Flags.OnTour |
                CitizenInstance.Flags.RidingBicycle | CitizenInstance.Flags.InsideBuilding | CitizenInstance.Flags.Transition |
                CitizenInstance.Flags.AtTarget | CitizenInstance.Flags.Blown | CitizenInstance.Flags.Floating | CitizenInstance.Flags.Panicking;
            return (data.m_flags & (required | excluded)) == required && data.m_targetBuilding != 0 &&
                data.m_path != 0 && data.m_pathPositionIndex != byte.MaxValue;
        }

        private static bool BeforeSimulationStep(HumanAI __instance, ushort instanceID, ref CitizenInstance data)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (!Mod.Enabled || !OverflowHooks.Ready || city == null || !(__instance is ResidentAI) ||
                instanceID == 0 || !IsWalking(ref data)) return true;
            CitizenManager manager = Singleton<CitizenManager>.instance;
            int free = NativeInstanceReserve.Free(manager.m_instances);
            if (free < 0 || free > city.Reserve.Target) return true;
            // Stagger suffix checks. A native pedestrian never has to wait for this optional transfer.
            uint frame = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            if (((frame >> 4) + instanceID) % 8 != 0 || city.RecentlyResumed(instanceID, data.m_citizen, frame) ||
                !TmpePedestrians.CanReleaseWalkingInstance(instanceID)) return true;
            if (!city.High.TryAdoptNative(manager, instanceID, ref data)) return true;
            city.Reserve.RecordDiversion();
            return false;
        }
    }

    internal sealed partial class HighPedestrians
    {
        internal bool TryAdoptNative(CitizenManager manager, ushort instance, ref CitizenInstance data)
        {
            lock (gate)
            {
                uint owner = data.m_citizen;
                Citizen[] people = manager.m_citizens.m_buffer;
                uint id = Choose(0);
                if (!NativePedestrianHandoff.IsWalking(ref data) || id == 0 || owner == 0 || owner >= people.Length ||
                    citizens.ContainsKey(owner) || TripEnded == null)
                    return false;
                Citizen resident = people[owner];
                if (!Healthy(resident.m_flags) || resident.m_instance != instance || resident.m_vehicle != 0 ||
                    resident.CurrentLocation != Citizen.Location.Moving) return false;

                ushort source = data.m_sourceBuilding, target = data.m_targetBuilding;
                Building[] buildings = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
                if (source == 0 || source == target || !OverflowHooks.IsAssigned(ref resident, source) ||
                    !OverflowHooks.IsAssigned(ref resident, target) || !OverflowHooks.ActiveBuilding(buildings, target)) return false;
                ushort prefab;
                float speed;
                if (!ResidentPrefab(owner, out prefab, out speed)) return false;
                Vector3 position = data.GetLastFrameData().m_position;
                Vector3 destination = buildings[target].CalculateSidewalkPosition();
                HighPedestrianRoute route = HighPedestrianRoute.ReadRemaining(data.m_path, data.m_pathPositionIndex >> 1,
                    position, destination, true);
                if (route == null) return false;

                var walker = new HighWalker { Source = source, Target = target, Destination = destination,
                    HasDestination = true, Route = route, Speed = speed, View = new HighPedestrianView {
                        InstanceId = id, CitizenId = owner, PrefabIndex = prefab, Position = position,
                        CollisionFlags = data.m_flags, LastStepFrame = Singleton<SimulationManager>.instance.m_currentFrameIndex } };
                Insert(walker);
                try { manager.ReleaseCitizenInstance(instance); }
                catch (Exception ex) { Diagnostics.Record("原版步行交接时释放实例失败 · " + ex); }
                if (HasOwner(walker)) return true;
                if (Find(id) == walker) Remove(walker);
                return people[owner].m_instance != instance;
            }
        }
    }
}
