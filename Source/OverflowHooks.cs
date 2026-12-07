using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ColossalFramework;
using ColossalFramework.Math;
using ColossalFramework.IO;
using HarmonyLib;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class OverflowHooks
    {
        private const string Owner = "morecitizeninstances.residents";
        private static Harmony harmony;
        internal static volatile bool Ready;
        internal static volatile bool WatchItActive;
        internal static Assembly WatchItNativeProvider { get; private set; }
        private static MethodInfo watchItTarget;
        internal static volatile bool LoadRecoveryActive;

        private static readonly Type CitizenRef = typeof(Citizen).MakeByRefType();
        private static readonly Type[] CreateSignature = { typeof(ushort).MakeByRefType(),
            typeof(Randomizer).MakeByRefType(), typeof(CitizenInfo), typeof(uint) };

        internal static void Install()
        {
            if (Ready) return;
            try
            {
                InstallCore();
                try { NativePedestrianCollision.Install(harmony); }
                catch (Exception ex) { Diagnostics.Record("原版行人避让高位未加载 · " + ex.GetBaseException().Message); }
                CitizenSignals.BindTrafficSignals();
                Ready = true;
                Diagnostics.Record("普通居民高位池已启用。");
            }
            catch (Exception error)
            {
                Uninstall();
                Diagnostics.Record("启用高位行人失败：" + error);
                Debug.LogError("[MoreCitizenInstances] " + error);
            }
        }

        private static void InstallCore()
        {
            harmony = new Harmony(Owner);
            Patch(typeof(ResidentAI), "UpdateLocation", new Type[] { typeof(uint), CitizenRef }, "AllowLocationUpdate", null, null);
            Patch(typeof(ResidentAI), "SimulationStep", new Type[] { typeof(uint), CitizenRef }, "AllowResidentUpdate", null, null);
            Patch(typeof(ResidentAI), "GetLocalizedStatus", new Type[] { typeof(uint), CitizenRef, typeof(InstanceID).MakeByRefType() },
                "HighCommuterStatus", null, null);
            Type instanceRef = typeof(CitizenInstance).MakeByRefType();
            Patch(typeof(HumanAI), "SimulationStep", new[] {typeof(ushort), instanceRef, typeof(Vector3)}, "AllowNativeTestStep", null, null);
            Patch(typeof(HumanAI), "PathfindFailure", new[] {typeof(ushort), instanceRef}, "KeepFailedNativeTest", null, null);
            Patch(typeof(HumanAI), "ArriveAtTarget", new[] {typeof(ushort), instanceRef}, "KeepArrivedNativeTest", null, null);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(CarAI), "CheckOtherVehicles"),
                null, new HarmonyMethod(typeof(HighPedestrianTraffic), "AfterCheckOtherVehicles"));
            Patch(typeof(CitizenManager), "ReleaseCitizenImplementation", new Type[] { typeof(uint), CitizenRef }, "BeforeCitizenRelease", null, null);
            Patch(typeof(CitizenManager), "CreateCitizenInstance", CreateSignature, "AllowNativeAllocation", null, null);
            Patch(typeof(PathManager).GetNestedType("Data", BindingFlags.Public | BindingFlags.NonPublic),
                "Serialize", new Type[] { typeof(DataSerializer) }, "BeforePathSave", null, null);
            harmony.Patch(AccessTools.Method(typeof(CitizenManager), "EndRenderingImpl", new Type[] { typeof(RenderManager.CameraInfo) }),
                null, new HarmonyMethod(typeof(HighPedestrianRenderer), "AfterRender"));
            Type vecRef = typeof(Vector3).MakeByRefType();
            Patch(typeof(InstanceManager), "GetPosition", new Type[] { typeof(InstanceID), vecRef, typeof(Quaternion).MakeByRefType(), vecRef },
                "PositionOfHighCitizen", null, null);
            Patch(typeof(HumanAI), "StartMoving", new Type[] { typeof(uint), CitizenRef, typeof(ushort), typeof(ushort) },
                null, null, "AddOverflowBranch");
        }

        internal static void InstallLoadRecovery()
        {
            if (!Ready || LoadRecoveryActive) return;
            try
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name != "LoadingScreenModRevisited") continue;
                    Patch(assembly.GetType("LoadingScreenMod.Safenets"), "RemoveCitizenInstances", Type.EmptyTypes,
                        null, "AfterRecoveryClear", null);
                    LoadRecoveryActive = true;
                    break;
                }
            }
            catch (Exception error) { Diagnostics.Record("加载恢复适配未加载：" + error.Message); }
        }

        private static void AfterRecoveryClear()
        {
            HighPedestrianSave.RequestRecoveryClear();
        }

        internal static void InstallWatchIt()
        {
            if (!Ready || WatchItActive || WatchItNativeProvider != null) return;
            try
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name != "WatchIt") continue;
                    Type type = assembly.GetType("WatchIt.Panels.LimitItem", false);
                    Type intRef = typeof(int).MakeByRefType();
                    MethodInfo target = type == null ? null : AccessTools.DeclaredMethod(type, "GetAmountAndCapacity",
                        new Type[] { typeof(string), intRef, intRef, typeof(bool).MakeByRefType() });
                    if (target == null) throw new MissingMethodException("WatchIt.Panels.LimitItem", "GetAmountAndCapacity");
                    harmony.Patch(target, null, Hook("WatchItTotals"));
                    watchItTarget = target;
                    WatchItActive = true;
                    break;
                }
            }
            catch (Exception error) { Diagnostics.Record("Watch It! 统计适配未加载：" + error.Message); }
        }

        internal static bool SetWatchItNativeCounting(Assembly provider, int protocolVersion, bool enabled)
        {
            if (protocolVersion != 1 || provider == null || provider.GetName().Name != "WatchIt") return false;
            if (!enabled)
            {
                if (WatchItNativeProvider == null) return true;
                if (WatchItNativeProvider != provider) return false;
                WatchItNativeProvider = null;
                if (Mod.Enabled) InstallWatchIt();
                return true;
            }
            if (WatchItNativeProvider != null) return WatchItNativeProvider == provider;
            bool found = false;
            foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (loaded.GetName().Name != "WatchIt") continue;
                if (loaded != provider) return false;
                found = true;
            }
            if (!found) return false;
            if (WatchItActive)
            {
                try { harmony.Unpatch(watchItTarget, AccessTools.DeclaredMethod(typeof(OverflowHooks), "WatchItTotals")); }
                catch (Exception ex) { Diagnostics.Record("Watch It! 计数交接失败：" + ex.Message); return false; }
                WatchItActive = false;
                watchItTarget = null;
            }
            WatchItNativeProvider = provider;
            return true;
        }

        internal static void Uninstall()
        {
            Ready = WatchItActive = LoadRecoveryActive = false;
            if (harmony == null) return;
            harmony.UnpatchAll(Owner);
            watchItTarget = null;
            harmony = null;
        }

        private static void Patch(Type type, string name, Type[] signature, string prefix, string postfix, string transpiler)
        {
            MethodInfo target = type == null ? null : AccessTools.DeclaredMethod(type, name, signature);
            if (target == null) throw new MissingMethodException(type == null ? "unknown" : type.FullName, name);
            harmony.Patch(target, Hook(prefix), Hook(postfix), Hook(transpiler));
        }

        private static HarmonyMethod Hook(string name)
        {
            return name == null ? null : new HarmonyMethod(typeof(OverflowHooks), name);
        }

        // Let the original allocator and travel planner choose the mode first.
        internal static IEnumerable<CodeInstruction> AddOverflowBranch(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo create = AccessTools.DeclaredMethod(typeof(CitizenManager), "CreateCitizenInstance", CreateSignature);
            MethodInfo setTarget = AccessTools.DeclaredMethod(typeof(CitizenAI), "SetTarget",
                new Type[] {typeof(ushort), typeof(CitizenInstance).MakeByRefType(), typeof(ushort)});
            int targetCall = code.FindLastIndex(delegate(CodeInstruction i) { return i.Calls(setTarget); });
            int call = code.FindIndex(delegate(CodeInstruction i) { return i.Calls(create); });
            if (call < 0 || call + 2 >= code.Count || code.FindIndex(call + 1, delegate(CodeInstruction i) { return i.Calls(create); }) >= 0)
                throw new InvalidOperationException("Cannot locate unique HumanAI citizen allocation.");
            if (targetCall <= call) throw new InvalidOperationException("Cannot locate the allocated resident's destination call.");
            code[targetCall].opcode = OpCodes.Call;
            code[targetCall].operand = AccessTools.DeclaredMethod(typeof(OverflowHooks), "SetNativeTripTarget");
            CodeInstruction branch = code[call + 1];
            if (branch.opcode != OpCodes.Brfalse && branch.opcode != OpCodes.Brfalse_S)
                throw new InvalidOperationException("Unexpected HumanAI citizen allocation branch.");
            object failed = branch.operand;
            Label succeeded = generator.DefineLabel();
            code[call + 2].labels.Add(succeeded);
            branch.opcode = OpCodes.Brtrue;
            branch.operand = succeeded;
            code.InsertRange(call + 2, new CodeInstruction[] {
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Ldarg_2), new CodeInstruction(OpCodes.Ldarg_3),
                new CodeInstruction(OpCodes.Ldarg_S, (byte)4),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(OverflowHooks), "TryOverflow")),
                new CodeInstruction(OpCodes.Brfalse, failed), new CodeInstruction(OpCodes.Ldc_I4_1), new CodeInstruction(OpCodes.Ret)
            });
            return code;
        }

        internal static bool NativePoolFull(Array16<CitizenInstance> pool)
        {
            return NativeInstanceReserve.Free(pool) == 0;
        }

        internal static bool OrdinaryTrip(ref Citizen citizen, ushort source, ushort target)
        {
            const Citizen.Flags incompatible = Citizen.Flags.Tourist | Citizen.Flags.Sick | Citizen.Flags.Dead |
                Citizen.Flags.MovingIn | Citizen.Flags.DummyTraffic | Citizen.Flags.Criminal | Citizen.Flags.Arrested |
                Citizen.Flags.Evacuating | Citizen.Flags.Collapsed;
            return (citizen.m_flags & (Citizen.Flags.Created | incompatible)) == Citizen.Flags.Created
                && citizen.m_instance == 0 && citizen.m_vehicle == 0 && citizen.CurrentLocation != Citizen.Location.Moving
                && source != 0 && source != target && source == citizen.GetBuildingByLocation()
                && target != 0 && IsAssigned(ref citizen, target);
        }

        internal static bool IsAssigned(ref Citizen citizen, ushort building)
        {
            return building == citizen.m_homeBuilding || building == citizen.m_workBuilding
                || building == citizen.m_visitBuilding || building == citizen.m_hotelBuilding;
        }

        internal static bool ActiveBuilding(Building[] buildings, ushort id)
        {
            const Building.Flags mask = Building.Flags.Created | Building.Flags.Deleted | Building.Flags.Collapsed | Building.Flags.Active;
            return id != 0 && id < buildings.Length && (buildings[id].m_flags & mask) == (Building.Flags.Created | Building.Flags.Active);
        }

        [ThreadStatic] private static uint nativeHandoffCitizen;
        [ThreadStatic] private static Vector3? nativeHandoffPosition;

        private static void SetNativeTripTarget(CitizenAI ai, ushort instance, ref CitizenInstance data, ushort target)
        {
            if (nativeHandoffPosition.HasValue && data.m_citizen == nativeHandoffCitizen)
            {
                Vector3 position = nativeHandoffPosition.Value;
                var frame = new CitizenInstance.Frame { m_position = position, m_rotation = Quaternion.identity };
                data.m_frame0 = data.m_frame1 = data.m_frame2 = data.m_frame3 = frame;
                data.m_targetPos = new Vector4(position.x, position.y, position.z, 1f);
                data.m_flags &= ~(CitizenInstance.Flags.InsideBuilding | CitizenInstance.Flags.Underground |
                    CitizenInstance.Flags.Transition);
            }
            ai.SetTarget(instance, ref data, target);
        }

        private static bool TryOverflow(HumanAI ai, uint citizenID, ref Citizen data, ushort source, ushort target)
        {
            PedestrianSession session = ProbeLoading.Pedestrians;
            if (!Ready || !Mod.Enabled || session == null || nativeHandoffCitizen == citizenID ||
                !(ai is ResidentAI) || !OrdinaryTrip(ref data, source, target)
                || session.High.OwnsCitizen(citizenID))
                return false;
            int free = NativeInstanceReserve.Free(Singleton<CitizenManager>.instance.m_instances);
            if (free != 0) return false;
            Building[] buildings = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            if (!ActiveBuilding(buildings, source) || !ActiveBuilding(buildings, target)) return false;
            Vector3 from = buildings[source].CalculateSidewalkPosition();
            Vector3 to = buildings[target].CalculateSidewalkPosition();
            return session.High.TryStartTrip(citizenID, source, target, from, to);
        }

        internal static bool ResumeNativeTrip(uint citizenId, ushort source, ushort target, Vector3? position)
        {
            CitizenManager manager = Singleton<CitizenManager>.instance;
            Citizen[] citizens = manager.m_citizens.m_buffer;
            if (nativeHandoffCitizen != 0 || citizenId == 0 || citizenId >= citizens.Length) return false;
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (NativeInstanceReserve.Free(manager.m_instances) <= 0)
            {
                if (city != null) city.Reserve.RecordBlockedHandoff();
                return false;
            }
            Building[] buildings = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            Citizen original = citizens[citizenId];
            if (original.m_instance != 0 || original.m_vehicle != 0 || original.CurrentLocation != Citizen.Location.Moving
                || !ActiveBuilding(buildings, source) || !ActiveBuilding(buildings, target)
                || !IsAssigned(ref original, source) || !IsAssigned(ref original, target)) return false;
            CitizenInfo info = original.GetCitizenInfo(citizenId);
            ResidentAI ai = ReferenceEquals(info, null) ? null : info.m_citizenAI as ResidentAI;
            if (ReferenceEquals(ai, null)) return false;
            bool committed = false;
            bool fromBuilding = !position.HasValue;
            nativeHandoffCitizen = citizenId;
            nativeHandoffPosition = position;
            try
            {
                citizens[citizenId].SetLocationByBuilding(citizenId, source);
                if (citizens[citizenId].GetBuildingByLocation() != source) return false;
                bool started = ai.StartMoving(citizenId, ref citizens[citizenId], source, target);
                ushort instance = citizens[citizenId].m_instance;
                committed = started && instance != 0 && manager.m_instances.m_buffer[instance].m_citizen == citizenId
                    && (fromBuilding || manager.m_instances.m_buffer[instance].m_path != 0);
                if (committed && !fromBuilding && city != null)
                    city.MarkNativeResume(instance, citizenId, Singleton<SimulationManager>.instance.m_currentFrameIndex);
                return committed;
            }
            catch (Exception ex) { Diagnostics.Record("原版交通交接失败 · " + ex); return false; }
            finally
            {
                nativeHandoffCitizen = 0;
                nativeHandoffPosition = null;
                if (!committed && (citizens[citizenId].m_flags & Citizen.Flags.Created) != 0)
                {
                    ushort instance = citizens[citizenId].m_instance;
                    if (instance != 0 && manager.m_instances.m_buffer[instance].m_citizen == citizenId)
                        manager.ReleaseCitizenInstance(instance);
                    citizens[citizenId] = original;
                }
            }
        }

        internal static void EndTrip(uint citizenID, ushort source, ushort target, bool arrived)
        {
            Citizen[] citizens = Singleton<CitizenManager>.instance.m_citizens.m_buffer;
            if (citizenID == 0 || citizenID >= citizens.Length) return;
            Citizen citizen = citizens[citizenID];
            if ((citizen.m_flags & Citizen.Flags.Created) == 0 || citizen.m_instance != 0 || citizen.m_vehicle != 0
                || citizen.CurrentLocation != Citizen.Location.Moving) return;
            Building[] buildings = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            bool deliver = arrived && ActiveBuilding(buildings, target) && IsAssigned(ref citizen, target);
            ushort building = deliver ? target : source;
            if (!IsAssigned(ref citizen, building) || !ActiveBuilding(buildings, building))
                building = citizen.m_homeBuilding;
            if (building == 0) citizens[citizenID].CurrentLocation = Citizen.Location.Home;
            else if (!deliver || !TmpePedestrians.TryArrive(citizenID, ref citizens[citizenID], building))
                citizens[citizenID].SetLocationByBuilding(citizenID, building);
            if (deliver && citizens[citizenID].CurrentLocation == Citizen.Location.Visit)
                buildings[building].Info.m_buildingAI.VisitorEnter(building, ref buildings[building], citizenID);
        }

        private static bool AllowLocationUpdate(uint citizenID)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            return city == null || (!city.High.OwnsCitizen(citizenID) && !IsManualResident(city, citizenID));
        }

        private static bool HighCommuterStatus(uint citizenID, ref Citizen data, ref InstanceID target, ref string __result)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (Mod.Enabled && city != null && citizenID != 0 && (data.m_flags & Citizen.Flags.Created) != 0)
            {
                string status = city.High.TestCitizenStatus(citizenID);
                if (status == null && city.IsManualNative(citizenID, data.m_instance))
                    status = Singleton<CitizenManager>.instance.m_instances.m_buffer[data.m_instance].m_path != 0
                        ? ModLanguage.Text("测试行人 · 前往指定点位", "Test pedestrian · Walking to destination") : ModLanguage.Text("测试行人 · 等待指定目的地", "Test pedestrian · Waiting for a destination");
                if (status != null)
                {
                    target = InstanceID.Empty;
                    __result = status;
                    return false;
                }
            }
            string key = CommuteStatusKey(citizenID, ref data, ref target);
            if (key == null) return true;
            __result = ColossalFramework.Globalization.Locale.Get(key);
            return false;
        }

        private static string CommuteStatusKey(uint citizenID, ref Citizen data, ref InstanceID target)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (!Ready || !Mod.Enabled || city == null || data.m_instance != 0 || data.m_vehicle != 0 ||
                (data.m_flags & Citizen.Flags.Created) == 0 || data.CurrentLocation != Citizen.Location.Moving) return null;
            ushort destination = city.High.CommuteTarget(citizenID);
            if (destination == 0 || !IsAssigned(ref data, destination) ||
                !ActiveBuilding(Singleton<BuildingManager>.instance.m_buildings.m_buffer, destination)) return null;
            target = InstanceID.Empty;
            if (destination == data.m_homeBuilding) return "CITIZEN_STATUS_GOINGTO_HOME";
            if (destination == data.m_workBuilding)
                return (data.m_flags & Citizen.Flags.Student) != 0 ? "CITIZEN_STATUS_GOINGTO_SCHOOL" : "CITIZEN_STATUS_GOINGTO_WORK";
            target.Building = destination;
            return "CITIZEN_STATUS_GOINGTO";
        }

        private static bool AllowResidentUpdate(uint citizenID)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            return city == null || (!city.High.IsTestCitizen(citizenID) && !IsManualResident(city, citizenID));
        }

        private static bool IsManualResident(PedestrianSession city, uint citizen)
        {
            if (!Mod.Enabled || citizen == 0 || !city.HasNativeTests) return false;
            Citizen[] people = Singleton<CitizenManager>.instance.m_citizens.m_buffer;
            return citizen < people.Length && city.IsManualNative(citizen, people[citizen].m_instance);
        }

        private static bool AllowNativeTestStep(ushort __0, ref CitizenInstance __1)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            return !Mod.Enabled || city == null || __1.m_path != 0 || !city.IsManualNative(__1.m_citizen, __0);
        }

        private static bool KeepFailedNativeTest(ushort __0, ref CitizenInstance __1)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            return !Mod.Enabled || city == null || !city.FinishNativeTest(__0, ref __1, false);
        }

        private static bool KeepArrivedNativeTest(ushort __0, ref CitizenInstance __1, ref bool __result)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (!Mod.Enabled || city == null || !city.FinishNativeTest(__0, ref __1, true)) return true;
            __result = true;
            return false;
        }

        private static bool AllowNativeAllocation(uint citizen, ref ushort instance, ref bool __result)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if ((citizen != 0 && nativeHandoffCitizen == citizen) || city == null || !city.High.OwnsCitizen(citizen)) return true;
            instance = 0;
            __result = false;
            return false;
        }

        private static void BeforeCitizenRelease(uint citizen)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (city == null) return;
            city.ForgetNativeTest(citizen);
            city.High.ForgetCitizen(citizen);
        }

        private static void BeforePathSave()
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (city != null) city.High.BeforeNativePathSave();
        }

        private static bool PositionOfHighCitizen(InstanceID id, ref Vector3 position, ref Quaternion rotation, ref Vector3 size, ref bool __result)
        {
            Vector3 highPosition, highSize;
            Quaternion highRotation;
            if (!CameraCompatibility.TryHighPose(id, out highPosition, out highRotation, out highSize)) return true;
            position = highPosition;
            rotation = highRotation;
            size = highSize;
            __result = true;
            return false;
        }

        private static void WatchItTotals(string name, ref int amount, ref int capacity, ref bool modded)
        {
            int used, extraCapacity;
            if (name != "Citizen Instances" || capacity != 65536 ||
                !CitizenInstanceApi.TryGetHighInstanceUsage(out used, out extraCapacity)) return;
            amount += used;
            capacity += extraCapacity;
            modded = true;
        }
    }
}
