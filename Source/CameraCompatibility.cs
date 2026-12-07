using System;
using System.Collections.Generic;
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
        internal List<HighPedestrianView> CameraCandidates()
        {
            lock (gate)
            {
                var views = new List<HighPedestrianView>(citizens.Count);
                foreach (HighWalker w in citizens.Values)
                    if (!w.NeedsValidation) views.Add(w.View);
                return views;
            }
        }
    }

    internal static partial class CameraCompatibility
    {
        private const string FpsOwner = "morecitizeninstances.fpscamera";
        private static Harmony fps;
        internal static bool FpsActive { get { return fps != null; } }
        internal delegate void CameraPatch(MethodInfo target, HarmonyMethod prefix, HarmonyMethod postfix, HarmonyMethod transpiler);

        internal static void Install()
        {
            InstallGameCamera();
            try
            {
                foreach (PluginManager.PluginInfo plugin in PluginManager.instance.GetPluginsInfo())
                {
                    if (!plugin.isEnabled) continue;
                    foreach (Assembly assembly in plugin.GetAssemblies()) InstallAssembly(assembly);
                }
            }
            catch (Exception ex) { Diagnostics.Record("读取相机适配目标失败：" + ex.Message); }
        }

        internal static void InstallAssembly(Assembly assembly)
        {
            // These transpilers target the reviewed UI and highlighting implementations.
            if (assembly.GetName().Name == "BrokenNodeDetector" && !BrokenNodesActive &&
                assembly.ManifestModule.ModuleVersionId == new Guid("2a55def8-7aa9-490d-9811-932d34162313"))
                InstallBrokenNodes(assembly);
            if (fps != null || assembly.GetName().Name != "FPSCamera" ||
                assembly.ManifestModule.ModuleVersionId != new Guid("ece4799c-8f9e-4c30-80a3-d15a126e7329")) return;
            var patches = new Harmony(FpsOwner);
            try
            {
                ConfigureFps(assembly, Apply(patches));
                fps = patches;
            }
            catch (Exception ex)
            {
                patches.UnpatchAll(FpsOwner);
                Diagnostics.Record("FPS Camera 适配未加载：" + ex.Message);
            }
        }

        private static CameraPatch Apply(Harmony patches)
        {
            return delegate(MethodInfo target, HarmonyMethod prefix, HarmonyMethod postfix, HarmonyMethod transpiler)
                { patches.Patch(target, prefix, postfix, transpiler); };
        }

        private static void ConfigureFps(Assembly assembly, CameraPatch patch)
        {
            Type cam = assembly.GetType("FPSCamera.Cam.CitizenCam", true);
            Type walk = assembly.GetType("FPSCamera.Cam.WalkThruCam", true);
            Type control = assembly.GetType("FPSCamera.Cam.Controller.FPSCamController", true);
            patch(AccessTools.DeclaredMethod(cam, "GetCitizenInstance"), null, null, Hook("ReadFollowCitizen"));
            patch(AccessTools.DeclaredMethod(cam, "GetPositioning"), null, null, Hook("SmoothFollowPosition"));
            patch(AccessTools.DeclaredMethod(control, "StartFollowing"), null, null, Hook("ResolveFollowTarget"));
            patch(AccessTools.DeclaredMethod(walk, "GetCitizenInstances"), null, Hook("AddWalkThruResidents"), null);
            patch(AccessTools.DeclaredMethod(walk, "SwitchTarget"), null, null, Hook("ClassifyWalkThruTarget"));
        }

        private static HarmonyMethod Hook(string name) { return new HarmonyMethod(typeof(CameraCompatibility), name); }

        internal static void Uninstall()
        {
            if (gameCamera != null) gameCamera.UnpatchAll(GameCameraOwner);
            gameCamera = null;
            if (fps != null) fps.UnpatchAll(FpsOwner);
            fps = null;
            UninstallBrokenNodes();
        }

        private static bool TryView(uint citizen, out HighPedestrianView view)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (citizen != 0 && city != null && city.High.Count != 0) return city.High.TryGetCitizenView(citizen, out view);
            view = default(HighPedestrianView);
            return false;
        }

        // FPS Camera receives a value copy; its native array and all ushort links stay untouched.
        private static CitizenInstance Snapshot(HighPedestrianView view)
        {
            CitizenInstance row = default(CitizenInstance);
            row.m_flags = CitizenInstance.Flags.Created | CitizenInstance.Flags.Character;
            row.m_citizen = view.CitizenId;
            row.m_infoIndex = view.PrefabIndex;
            var frame = new CitizenInstance.Frame();
            frame.m_position = view.Position;
            frame.m_velocity = view.Velocity * 16f;
            row.m_frame0 = row.m_frame1 = row.m_frame2 = row.m_frame3 = frame;
            return row;
        }

        private static CitizenInstance ReadForFollow(CitizenInstance[] native, int index, uint citizen)
        {
            HighPedestrianView view;
            if (TryView(citizen, out view)) return Snapshot(view);
            CitizenManager manager = Singleton<CitizenManager>.instance;
            if (citizen != 0 && !ReferenceEquals(manager, null) && manager.m_citizens != null)
            {
                Citizen[] people = manager.m_citizens.m_buffer;
                if (citizen >= people.Length || (people[citizen].m_flags & Citizen.Flags.Created) == 0)
                    return default(CitizenInstance);
                // A tracked citizen can resume in a different native slot after a pool handoff.
                index = people[citizen].m_instance;
            }
            if (index <= 0 || index >= native.Length) return default(CitizenInstance);
            CitizenInstance row = native[index];
            return row.m_citizen == citizen ? row : default(CitizenInstance);
        }

        private static IEnumerable<CodeInstruction> ReadFollowCitizen(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            int matches = 0;
            foreach (CodeInstruction op in instructions)
            {
                if (op.opcode == OpCodes.Ldelem && Equals(op.operand, typeof(CitizenInstance)))
                {
                    matches++;
                    op.opcode = OpCodes.Ldarg_0;
                    op.operand = null;
                    yield return op;
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(__originalMethod.DeclaringType, "FollowID"));
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CameraCompatibility), "ReadForFollow"));
                }
                else yield return op;
            }
            if (matches != 1) throw new InvalidOperationException("FPS Camera citizen buffer read changed");
        }

        private static void Smooth(ref CitizenInstance row, ushort id, out Vector3 position, out Quaternion rotation)
        {
            HighPedestrianView view;
            if (id == 0 && TryView(row.m_citizen, out view))
            {
                SimulationManager clock = Singleton<SimulationManager>.instance;
                position = HighPedestrianRenderer.DisplayPosition(view, clock.m_referenceFrameIndex, clock.m_referenceTimer);
                rotation = view.Direction.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(view.Direction) : Quaternion.identity;
                return;
            }
            row.GetSmoothPosition(id, out position, out rotation);
        }

        private static InstanceID FollowLocation(InstanceID id)
        {
            HighPedestrianView view;
            return TryView(id.Citizen, out view) ? id : InstanceManager.GetLocation(id);
        }

        private static InstanceType WalkThruType(ref InstanceID id)
        {
            // SwitchTarget dispatches a typed pedestrian to CitizenCam and everything else to VehicleCam.
            return id.Type == InstanceType.Citizen ? InstanceType.CitizenInstance : id.Type;
        }

        private static IEnumerable<CodeInstruction> ReplaceOne(IEnumerable<CodeInstruction> instructions,
            MethodInfo target, string replacement)
        {
            int matches = 0;
            foreach (CodeInstruction op in instructions)
            {
                if (op.Calls(target))
                {
                    matches++;
                    op.opcode = OpCodes.Call;
                    op.operand = AccessTools.DeclaredMethod(typeof(CameraCompatibility), replacement);
                }
                yield return op;
            }
            if (matches != 1) throw new InvalidOperationException("Expected one " + target.Name + " call");
        }

        private static IEnumerable<CodeInstruction> ResolveFollowTarget(IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceOne(instructions, AccessTools.DeclaredMethod(typeof(InstanceManager), "GetLocation", new[] {typeof(InstanceID)}), "FollowLocation");
        }

        private static IEnumerable<CodeInstruction> ClassifyWalkThruTarget(IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceOne(instructions, AccessTools.PropertyGetter(typeof(InstanceID), "Type"), "WalkThruType");
        }

        private static IEnumerable<CodeInstruction> SmoothFollowPosition(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo target = AccessTools.DeclaredMethod(typeof(CitizenInstance), "GetSmoothPosition",
                new[] {typeof(ushort), typeof(Vector3).MakeByRefType(), typeof(Quaternion).MakeByRefType()});
            return ReplaceOne(instructions, target, "Smooth");
        }

        private static void AddWalkThruResidents(Func<CitizenInstance,bool> __0, ref IEnumerable<InstanceID> __result)
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (city != null && city.High.Count != 0)
                __result = WithResidents(__result, city.High.CameraCandidates(), __0);
        }

        private static IEnumerable<InstanceID> WithResidents(IEnumerable<InstanceID> native,
            List<HighPedestrianView> views, Func<CitizenInstance,bool> filter)
        {
            foreach (InstanceID id in native) yield return id;
            foreach (HighPedestrianView view in views)
            {
                if (!filter(Snapshot(view))) continue;
                InstanceID target = default(InstanceID);
                target.Citizen = view.CitizenId;
                yield return target;
            }
        }
    }
}
