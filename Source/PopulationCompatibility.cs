using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using ColossalFramework;
using ColossalFramework.Plugins;
using HarmonyLib;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal sealed partial class HighPedestrians
    {
        private readonly Dictionary<ushort, int> departures = new Dictionary<ushort, int>();
        private readonly Dictionary<ushort, int> arrivals = new Dictionary<ushort, int>();

        private void TrackBuildingTrip(HighWalker w, int delta)
        {
            if (w.Source == 0) return;
            ChangeBuildingCount(departures, w.Source, delta);
            ChangeBuildingCount(arrivals, w.Target, delta);
        }

        private static void ChangeBuildingCount(Dictionary<ushort, int> counts, ushort building, int delta)
        {
            int current;
            counts.TryGetValue(building, out current);
            if (current + delta == 0) counts.Remove(building);
            else counts[building] = current + delta;
        }

        internal int BuildingTrips(ushort building, bool outgoing)
        {
            lock (gate)
            {
                int count;
                (outgoing ? departures : arrivals).TryGetValue(building, out count);
                return count;
            }
        }
    }

    internal static class PopulationCompatibility
    {
        private const string TmceOwner = "morecitizeninstances.tmce";
        private static Harmony tmce;
        private static FieldInfo pathFailureCount;
        private static MethodInfo tmceSettings, logPathFailures;
        private static Action<InstanceID, InstanceID> recordFailurePair;
        private static LoadingManager mcuLoader;
        private static RebuildSnapshot loadingOwners;
        internal static bool TmceActive { get { return tmce != null; } }
        internal static bool McuActive { get { return !ReferenceEquals(mcuLoader, null); } }

        internal static void Install()
        {
            try
            {
                foreach (PluginManager.PluginInfo plugin in PluginManager.instance.GetPluginsInfo())
                {
                    if (!plugin.isEnabled) continue;
                    foreach (Assembly assembly in plugin.GetAssemblies()) InstallAssembly(assembly);
                }
            }
            catch (Exception ex) { Diagnostics.Record("读取交通与人口模组清单失败 · " + ex.Message); }
        }

        private static void InstallAssembly(Assembly assembly)
        {
            string name = assembly.GetName().Name;
            Guid build = assembly.ManifestModule.ModuleVersionId;
            if (name == "MoreCitizenUnits")
            {
                if (!McuActive && build == new Guid("6f5d92e3-2343-4aba-bfb4-72b9444d6ea3"))
                    SubscribeToRebuild(Singleton<LoadingManager>.instance);
                return;
            }
            if (name != "TransferManagerCE" || TmceActive || build != new Guid("310156a3-e40f-46b0-8e40-9335ed5e0be7")) return;
            Harmony patches = new Harmony(TmceOwner);
            try
            {
                Type status = assembly.GetType("TransferManagerCore.Data.StatusDataCitizenInstance", true);
                patches.Patch(AccessTools.DeclaredMethod(status, "GetSourceCitizens", new Type[] {typeof(Building)}), null, Hook("AddSource"));
                patches.Patch(AccessTools.DeclaredMethod(status, "GetTargetCitizens", new Type[] {typeof(Building)}), null, Hook("AddTarget"));
                patches.Patch(AccessTools.DeclaredMethod(assembly.GetType("SleepyCommon.InstanceHelper", true),
                    "GetPosition", new Type[] {typeof(InstanceID)}), Hook("ReadCitizenPosition"));
                patches.Patch(AccessTools.DeclaredMethod(assembly.GetType("TransferManagerCore.StatsPanel", true),
                    "GetGameStats", Type.EmptyTypes), null, null, Hook("IncludeHighUsage"));
                Type failure = assembly.GetType("TransferManagerCore.HumanAIPathfindFailure", true);
                Type settings = assembly.GetType("TransferManagerCore.Settings.ModSettings", true);
                pathFailureCount = AccessTools.DeclaredField(failure, "s_pathFailCount");
                tmceSettings = AccessTools.DeclaredMethod(settings, "GetSettings", Type.EmptyTypes);
                logPathFailures = AccessTools.PropertyGetter(settings, "LogCitizenPathFailures");
                recordFailurePair = (Action<InstanceID, InstanceID>)Delegate.CreateDelegate(typeof(Action<InstanceID, InstanceID>),
                    AccessTools.DeclaredMethod(assembly.GetType("TransferManagerCore.Util.PathFindFailure", true),
                        "RecordPathFindFailure", new Type[] {typeof(InstanceID), typeof(InstanceID)}));
                if (pathFailureCount == null || tmceSettings == null || logPathFailures == null)
                    throw new MissingMemberException("TMCE citizen path failure diagnostics");
                tmce = patches;
            }
            catch (Exception ex)
            {
                patches.UnpatchAll(TmceOwner);
                Diagnostics.Record(name + " 适配未加载 · " + ex.Message);
            }
        }

        internal static void Uninstall()
        {
            if (tmce != null) tmce.UnpatchAll(TmceOwner);
            tmce = null;
            if (McuActive)
            {
                mcuLoader.m_simulationDataReady -= CaptureBeforeRebuild;
                mcuLoader.m_levelLoaded -= RestoreAfterRebuild;
                mcuLoader = null;
            }
            loadingOwners = null;
        }

        private static HarmonyMethod Hook(string method) { return new HarmonyMethod(typeof(PopulationCompatibility), method); }

        internal static void ReportPathFailure(HighWalker w)
        {
            if (!TmceActive) return;
            try
            {
                pathFailureCount.SetValue(null, (int)pathFailureCount.GetValue(null) + 1);
                if (w.Source == 0 || w.Target == 0 || w.Detour) return;
                if ((bool)logPathFailures.Invoke(tmceSettings.Invoke(null, null), null))
                    recordFailurePair(new InstanceID {Building = w.Source}, new InstanceID {Building = w.Target});
            }
            catch (Exception ex) { Diagnostics.Record("TMCE 寻路失败统计 · " + ex.GetBaseException().Message); }
        }

        private static void AddSource(ushort ___m_buildingId, ref int __result)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (city != null) __result += city.High.BuildingTrips(___m_buildingId, true);
        }

        private static void AddTarget(ushort ___m_buildingId, ref int __result)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (city != null) __result += city.High.BuildingTrips(___m_buildingId, false);
        }

        private static bool ReadCitizenPosition(InstanceID instance, ref Vector3 __result)
        {
            uint citizen = instance.Citizen;
            PedestrianSession city = ProbeLoading.Pedestrians;
            HighPedestrianView view;
            if (citizen == 0 || city == null || !city.High.TryGetCitizenView(citizen, out view)) return true;
            __result = view.Position;
            return false;
        }

        private static IEnumerable<CodeInstruction> IncludeHighUsage(IEnumerable<CodeInstruction> instructions)
        {
            bool instanceRow = false;
            int matched = 0;
            MethodInfo format = AccessTools.Method(typeof(string), "Format", new Type[] {typeof(string), typeof(object), typeof(object)});
            foreach (CodeInstruction ins in instructions)
            {
                if (ins.opcode == OpCodes.Ldstr && Equals(ins.operand, "stats_CitizenInstanceCount")) instanceRow = true;
                if (instanceRow && ins.Calls(format))
                {
                    ins.operand = AccessTools.Method(typeof(PopulationCompatibility), "FormatUsage");
                    instanceRow = false;
                    matched++;
                }
                yield return ins;
            }
            if (matched != 1) throw new InvalidOperationException("TMCE citizen instance statistics row changed.");
        }

        private static string FormatUsage(string format, object count, object capacity)
        {
            int used, extra;
            if (CitizenInstanceApi.TryGetHighInstanceUsage(out used, out extra))
                return String.Format(format, (int)count + used, (uint)capacity + (uint)extra);
            return String.Format(format, count, capacity);
        }

        private sealed class RebuildSnapshot
        {
            internal Array32<Citizen> Before;
            internal readonly Dictionary<uint, Citizen> Owners = new Dictionary<uint, Citizen>();
        }

        // MCU's prefix replaces the allocator and copies its result back into the original buffer.
        // Keep copies of eligible owners before that prefix; compare allocator identity, not buffer identity.
        private static void SubscribeToRebuild(LoadingManager loader)
        {
            if (ReferenceEquals(loader, null) || McuActive) return;
            loader.m_simulationDataReady += CaptureBeforeRebuild;
            loader.m_levelLoaded += RestoreAfterRebuild;
            mcuLoader = loader;
        }

        private static void CaptureBeforeRebuild()
        {
            loadingOwners = null;
            var storage = Singleton<SimulationManager>.instance.m_serializableDataStorage;
            byte[] data;
            if (storage == null) return;
            lock (storage) if (!storage.TryGetValue(HighPedestrianSave.DataKey, out data) || data == null) return;
            loadingOwners = CaptureOwners(data, Singleton<CitizenManager>.instance.m_citizens);
        }

        private static RebuildSnapshot CaptureOwners(byte[] data, Array32<Citizen> before)
        {
            if (before == null || before.m_buffer == null) return null;
            HighWalker[] rows;
            try { rows = HighPedestrianCodec.Decode(data); }
            catch (InvalidDataException ex) { Diagnostics.Record("MCU 无法确认存档中的高位居民 · " + ex.Message); return null; }
            var result = new RebuildSnapshot { Before = before };
            foreach (HighWalker row in rows)
            {
                uint id = row.View.CitizenId;
                if (id >= before.m_buffer.Length) continue;
                Citizen owner = before.m_buffer[id];
                if ((owner.m_flags & Citizen.Flags.Created) == 0 || owner.m_instance != 0 || owner.m_vehicle != 0 ||
                    owner.CurrentLocation != Citizen.Location.Moving) continue;
                result.Owners.Add(id, owner);
            }
            return result.Owners.Count == 0 ? null : result;
        }

        private static void RestoreAfterRebuild(SimulationManager.UpdateMode mode)
        {
            RebuildSnapshot snapshot = loadingOwners;
            loadingOwners = null;
            if (snapshot != null) RestoreOwners(snapshot, Singleton<CitizenManager>.instance.m_citizens);
        }

        private static void RestoreOwners(RebuildSnapshot snapshot, Array32<Citizen> after)
        {
            if (ReferenceEquals(snapshot.Before, after) || after == null || after.m_buffer == null) return;
            var missing = new HashSet<uint>();
            foreach (uint id in snapshot.Owners.Keys)
                if (id < after.m_buffer.Length && after.m_buffer[id].m_flags == 0) missing.Add(id);
            if (missing.Count == 0) return;
            var unused = new List<uint>();
            try
            {
                uint id;
                while (missing.Count != 0 && after.CreateItem(out id))
                {
                    if (missing.Remove(id)) after.m_buffer[id] = snapshot.Owners[id];
                    else unused.Add(id);
                }
            }
            finally
            {
                // Return untouched slots in original allocation order.
                for (int i = unused.Count - 1; i >= 0; --i) after.ReleaseItem(unused[i]);
            }
        }
    }
}
