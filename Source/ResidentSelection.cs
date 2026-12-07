using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ColossalFramework;
using HarmonyLib;
using UnityEngine;

namespace MoreCitizenInstances
{
    // RaycastOutput.m_citizenInstance cannot carry a high ID. At the vanilla
    // resident-panel click, use the same 32-bit Citizen key as the vanilla panel.
    internal static class ResidentSelection
    {
        private const string Owner = "morecitizeninstances.residentselection";
        private const string OutlineOwner = "morecitizeninstances.residentoutline";
        private static Harmony harmony;
        private static Harmony outline;
        private delegate Color ToolColor(ToolBase tool, bool warning, bool error);
        private static ToolColor toolColor;
        internal static bool Active { get { return harmony != null; } }

        internal static void Install()
        {
            if (Active || !OverflowHooks.Ready) return;
            var patcher = new Harmony(Owner);
            try
            {
                patcher.Patch(AccessTools.DeclaredMethod(typeof(DefaultTool), "OnToolGUI"),
                    new HarmonyMethod(typeof(PedestrianTool), "BeforeMapInput"), null,
                    new HarmonyMethod(typeof(ResidentSelection), "PatchClick"));
                patcher.Patch(AccessTools.DeclaredMethod(typeof(DefaultTool), "RenderOverlay", new[] {typeof(RenderManager.CameraInfo)}),
                    null, new HarmonyMethod(typeof(PedestrianTool), "AfterMapOverlay"));
                patcher.Patch(AccessTools.DeclaredMethod(typeof(DefaultTool), "OpenWorldInfoPanel"),
                    new HarmonyMethod(typeof(ResidentSelection), "OpenHighPanel"));
                patcher.Patch(AccessTools.DeclaredMethod(typeof(DefaultTool), "GetHoverInstance"),
                    null, new HarmonyMethod(typeof(ResidentSelection), "ReadHighHover"));
                harmony = patcher;
            }
            catch (Exception ex)
            {
                patcher.UnpatchAll(Owner);
                Diagnostics.Record("居民面板选取未接入 · " + ex.GetBaseException().Message);
                return;
            }
            var overlayPatcher = new Harmony(OutlineOwner);
            try
            {
                toolColor = (ToolColor)Delegate.CreateDelegate(typeof(ToolColor),
                    AccessTools.DeclaredMethod(typeof(ToolBase), "GetToolColor", new[] {typeof(bool), typeof(bool)}));
                overlayPatcher.Patch(AccessTools.DeclaredMethod(typeof(DefaultTool), "RenderOverlay", new[] {typeof(RenderManager.CameraInfo)}),
                    null, null, new HarmonyMethod(typeof(ResidentSelection), "PatchOverlay"));
                outline = overlayPatcher;
            }
            catch (Exception ex)
            {
                overlayPatcher.UnpatchAll(OutlineOwner);
                Diagnostics.Record("高位行人选中高亮未接入 · " + ex.GetBaseException().Message);
            }
        }

        internal static void Uninstall()
        {
            if (!Active) return;
            if (outline != null) outline.UnpatchAll(OutlineOwner);
            outline = null;
            harmony.UnpatchAll(Owner);
            harmony = null;
        }

        internal static IEnumerable<CodeInstruction> PatchClick(IEnumerable<CodeInstruction> code)
        {
            var result = new List<CodeInstruction>(code);
            MethodInfo target = AccessTools.DeclaredMethod(typeof(DefaultTool), "OpenWorldInfoPanel");
            int matches = result.FindAll(delegate(CodeInstruction ins) { return ins.Calls(target); }).Count;
            if (matches != 1) throw new InvalidOperationException("DefaultTool panel click changed");
            int index = result.FindIndex(delegate(CodeInstruction ins) { return ins.Calls(target); });
            var extra = new List<CodeInstruction> { new CodeInstruction(OpCodes.Ldarg_0) };
            LoadMouseRay(extra);
            extra[0].labels.AddRange(result[index].labels);
            result[index].labels.Clear();
            result[index].operand = AccessTools.DeclaredMethod(typeof(ResidentSelection), "OpenPanel");
            result.InsertRange(index, extra);
            return result;
        }

        private static void LoadMouseRay(List<CodeInstruction> extra)
        {
            foreach (string field in new string[] { "m_mouseRay", "m_mouseRayLength", "m_mouseRayValid",
                "m_accuratePosition", "m_accuratePositionValid" })
            {
                FieldInfo info = AccessTools.DeclaredField(typeof(DefaultTool), field);
                if (info == null) throw new MissingFieldException(field);
                extra.Add(new CodeInstruction(OpCodes.Ldarg_0));
                extra.Add(new CodeInstruction(OpCodes.Ldfld, info));
            }
        }

        internal static IEnumerable<CodeInstruction> PatchOverlay(IEnumerable<CodeInstruction> code)
        {
            var result = new List<CodeInstruction>(code);
            MethodInfo type = AccessTools.PropertyGetter(typeof(InstanceID), "Type");
            MethodInfo baseRender = AccessTools.DeclaredMethod(typeof(ToolBase), "RenderOverlay", new[] {typeof(RenderManager.CameraInfo)});
            MethodInfo citizenRender = AccessTools.DeclaredMethod(typeof(CitizenInstance), "RenderOverlay",
                new[] {typeof(RenderManager.CameraInfo), typeof(ushort), typeof(Color)});
            int dispatch = result.FindIndex(delegate(CodeInstruction ins) { return ins.Calls(type); }) - 1;
            int citizenBranch = result.FindIndex(delegate(CodeInstruction ins) { return ins.Calls(citizenRender); }) + 1;
            if (citizenBranch <= 0 || citizenBranch >= result.Count ||
                (result[citizenBranch].opcode != OpCodes.Br && result[citizenBranch].opcode != OpCodes.Br_S) ||
                !(result[citizenBranch].operand is Label))
                throw new InvalidOperationException("DefaultTool citizen overlay branch changed");
            Label done = (Label)result[citizenBranch].operand;
            int continuation = result.FindIndex(delegate(CodeInstruction ins) { return ins.labels.Contains(done); });
            if (dispatch < 0 || dispatch >= continuation ||
                citizenBranch <= dispatch || citizenBranch >= continuation || continuation + 2 >= result.Count ||
                (result[dispatch].opcode != OpCodes.Ldloca && result[dispatch].opcode != OpCodes.Ldloca_S) ||
                result.FindLastIndex(delegate(CodeInstruction ins) { return ins.Calls(type); }) != dispatch + 1 ||
                result[continuation].opcode != OpCodes.Ldarg_0 || result[continuation + 1].opcode != OpCodes.Ldarg_1 ||
                !result[continuation + 2].Calls(baseRender))
                throw new InvalidOperationException("DefaultTool overlay dispatch changed");

            // The original UI/cursor guards have already run here. On a high hit, skip just the native
            // object highlight and still run ToolBase.RenderOverlay at the game's normal continuation.
            var hover = new CodeInstruction(result[dispatch].opcode, result[dispatch].operand);
            hover.labels.AddRange(result[dispatch].labels);
            result[dispatch].labels.Clear();
            var extra = new List<CodeInstruction> { hover, new CodeInstruction(OpCodes.Ldobj, typeof(InstanceID)),
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, AccessTools.DeclaredField(typeof(DefaultTool), "m_selectErrors")) };
            LoadMouseRay(extra);
            extra.Add(new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(ResidentSelection), "TryRenderHighOverlay")));
            extra.Add(new CodeInstruction(OpCodes.Brtrue, done));
            result.InsertRange(dispatch, extra);
            return result;
        }

        internal static float PickLimit(Ray ray, float length, bool hasHit, Vector3 hit)
        {
            if (!hasHit) return length;
            Vector3 delta = hit - ray.origin;
            float along = Vector3.Dot(delta, ray.direction);
            // A fast-moving cursor can leave the previous simulation ray under the GUI event.
            if (along <= 0f || (delta - ray.direction * along).sqrMagnitude > 1f) return 0f;
            return Mathf.Min(length, along);
        }

        private static bool TryHighHover(InstanceID native, DefaultTool tool, Ray ray, float length,
            bool valid, Vector3 hit, bool hasHit, out InstanceID resident, out HighPedestrianView view)
        {
            resident = InstanceID.Empty;
            view = default(HighPedestrianView);
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (Mod.Enabled && valid && city != null && city.High.Count != 0 && tool.GetType() == typeof(DefaultTool)
                && (hasHit || native.IsEmpty) && Singleton<InfoManager>.instance.CurrentMode == InfoManager.InfoMode.None
                && (tool.GetCitizenIgnoreFlags() & (CitizenInstance.Flags.Created | CitizenInstance.Flags.Character)) == 0)
            {
                PedestrianSelection selected;
                float distance;
                if (HighPedestrianRenderer.TryPick(ray, PickLimit(ray, length, hasHit, hit), out selected, out distance)
                    && HighPedestrianRenderer.TryGetDisplayView(selected, out view))
                {
                    resident.Citizen = selected.CitizenId;
                    return true;
                }
            }
            return false;
        }

        private static void OpenPanel(InstanceID native, Vector3 nativePosition, DefaultTool tool, Ray ray, float length,
            bool valid, Vector3 hit, bool hasHit)
        {
            InstanceID resident;
            HighPedestrianView view;
            if (TryHighHover(native, tool, ray, length, valid, hit, hasHit, out resident, out view) &&
                TryOpenResidentPanel(resident, view.Position)) return;
            DefaultTool.OpenWorldInfoPanel(native, nativePosition);
        }

        private static bool OpenHighPanel(InstanceID __0)
        {
            Vector3 position, size;
            Quaternion rotation;
            return !CameraCompatibility.TryHighPose(__0, out position, out rotation, out size) ||
                !TryOpenResidentPanel(__0, position);
        }

        internal static bool TryOpenResidentPanel(InstanceID resident, Vector3 position)
        {
            if (!Singleton<InstanceManager>.instance.SelectInstance(resident)) return false;
            WorldInfoPanel.Show<CitizenWorldInfoPanel>(position, resident);
            return true;
        }

        private static void ReadHighHover(DefaultTool __instance, ref InstanceID __0, ref int __1,
            Ray ___m_mouseRay, float ___m_mouseRayLength, bool ___m_mouseRayValid,
            Vector3 ___m_accuratePosition, bool ___m_accuratePositionValid)
        {
            InstanceID resident;
            HighPedestrianView view;
            if (!TryHighHover(__0, __instance, ___m_mouseRay, ___m_mouseRayLength, ___m_mouseRayValid,
                ___m_accuratePosition, ___m_accuratePositionValid, out resident, out view)) return;
            __0 = resident;
            __1 = 0;
        }

        private static bool TryRenderHighOverlay(InstanceID native, DefaultTool tool, RenderManager.CameraInfo camera,
            ToolBase.ToolErrors errors, Ray ray, float length, bool valid, Vector3 hit, bool hasHit)
        {
            InstanceID resident;
            HighPedestrianView view;
            if (camera == null || !TryHighHover(native, tool, ray, length, valid, hit, hasHit, out resident, out view))
                return false;
            CitizenInstance model = OverlaySnapshot(view);
            if (ReferenceEquals(model.Info, null)) return false;
            Color color = toolColor(tool, false, errors != ToolBase.ToolErrors.None);
            float alpha = 1f;
            model.CheckOverlayAlpha(ref alpha);
            color.a *= alpha;
            model.RenderOverlay(camera, 0, color);
            return true;
        }

        internal static CitizenInstance OverlaySnapshot(HighPedestrianView view)
        {
            // RenderOverlay reads only the prefab and frames. Fill the local copy at the actual display
            // position so the native render helper's 16-bit phase input cannot affect the high identity.
            var frame = new CitizenInstance.Frame {m_position = view.Position};
            return new CitizenInstance {m_infoIndex = view.PrefabIndex, m_frame0 = frame,
                m_frame1 = frame, m_frame2 = frame, m_frame3 = frame};
        }
    }
}
