using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ColossalFramework;
using HarmonyLib;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static partial class CameraCompatibility
    {
        private const string BrokenOwner = "morecitizeninstances.brokennodedetector";
        private static Harmony broken;
        internal static bool BrokenNodesActive { get { return broken != null; } }
        private static MethodInfo getService, onFailed;
        private static FieldInfo highlightId;

        private sealed class Highlight
        {
            internal WeakReference City;
            internal object Data;
            internal uint Citizen, Instance;
        }
        private static volatile Highlight highlighted;

        private static void InstallBrokenNodes(Assembly assembly)
        {
            var patches = new Harmony(BrokenOwner);
            try
            {
                ConfigureBrokenNodes(assembly, Apply(patches));
                broken = patches;
            }
            catch (Exception ex)
            {
                patches.UnpatchAll(BrokenOwner);
                Diagnostics.Record("Broken Nodes Detector 适配未加载：" + ex.Message);
            }
        }

        private static void ConfigureBrokenNodes(Assembly assembly, CameraPatch patch)
        {
            Type service = assembly.GetType("BrokenNodeDetector.ModService", true);
            Type tool = assembly.GetType("BrokenNodeDetector.UI.Tools.StuckCimsTool.StuckCims", true);
            Type overlay = assembly.GetType("BrokenNodeDetector.Highlighter.CitizenHighlight", true);
            Type data = assembly.GetType("BrokenNodeDetector.HighlightData", true);
            getService = AccessTools.PropertyGetter(service, "Instance");
            onFailed = AccessTools.DeclaredMethod(service, "OnPathfindFailure", new[] {typeof(uint)});
            highlightId = AccessTools.Field(data, "CitizenInstanceID");
            if (getService == null || onFailed == null || highlightId == null || highlightId.FieldType != typeof(uint))
                throw new MissingMemberException("Broken Nodes Detector citizen diagnostics");
            patch(AccessTools.DeclaredMethod(tool, "JumpToCitizenClicked"), null, null, Hook("AttachCitizenTarget"));
            patch(AccessTools.DeclaredMethod(overlay, "IsValidData"), Hook("ValidHighlight"), null, null);
            patch(AccessTools.DeclaredMethod(overlay, "Render"), Hook("RenderHighlight"), null, null);
            patch(AccessTools.DeclaredMethod(data, "Reset"), Hook("ResetHighlight"), null, null);
        }

        private static void UninstallBrokenNodes()
        {
            if (broken != null) broken.UnpatchAll(BrokenOwner);
            broken = null;
            highlighted = null;
        }

        internal static void ReportPathFailure(uint citizen)
        {
            if (!BrokenNodesActive || citizen == 0) return;
            try
            {
                object service = getService.Invoke(null, null);
                if (service != null) onFailed.Invoke(service, new object[] {citizen});
            }
            catch (Exception ex) { Diagnostics.Record("Broken Nodes Detector 行人寻路记录失败：" + ex.GetBaseException().Message); }
        }

        private static IEnumerable<CodeInstruction> AttachCitizenTarget(IEnumerable<CodeInstruction> instructions)
        {
            int matches = 0;
            foreach (CodeInstruction op in instructions)
            {
                if (op.opcode == OpCodes.Stfld && Equals(op.operand, highlightId))
                {
                    // This reviewed handler stores the row's UInt32 citizen ID in local 0.
                    matches++;
                    op.opcode = OpCodes.Ldloc_0;
                    op.operand = null;
                    yield return op;
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CameraCompatibility), "SetHighlight"));
                }
                else yield return op;
            }
            if (matches != 1) throw new InvalidOperationException("Broken Nodes Detector highlight assignment changed");
        }

        private static void SetHighlight(object data, uint nativeId, uint citizen)
        {
            // Write the original value. The detector's raw array readers must never see a high ID,
            // even if MCI is disabled while this highlight is still on screen.
            highlightId.SetValue(data, nativeId);
            PedestrianSession city = ProbeLoading.Pedestrians;
            HighPedestrianView view;
            if (nativeId == 0 && city != null && city.High.TryGetCitizenView(citizen, out view))
                highlighted = new Highlight { City = new WeakReference(city), Data = data, Citizen = citizen, Instance = view.InstanceId };
            else highlighted = null;
        }

        private static void ResetHighlight(object __instance)
        {
            Highlight current = highlighted;
            if (current != null && ReferenceEquals(current.Data, __instance)) highlighted = null;
        }

        private static bool ResolveHighlight(object data, out HighPedestrianView view, out bool valid)
        {
            view = default(HighPedestrianView);
            valid = false;
            Highlight current = highlighted;
            if (current == null || !ReferenceEquals(current.Data, data)) return false;
            PedestrianSession city = ProbeLoading.Pedestrians;
            valid = city != null && ReferenceEquals(current.City.Target, city) &&
                city.High.TryGetView(current.Instance, out view) && view.CitizenId == current.Citizen;
            return true;
        }

        private static bool ValidHighlight(object ____data, ref bool __result)
        {
            HighPedestrianView view;
            bool valid;
            if (!ResolveHighlight(____data, out view, out valid)) return true;
            __result = valid;
            return false;
        }

        private static bool RenderHighlight(object ____data, RenderManager.CameraInfo __0)
        {
            HighPedestrianView view;
            bool valid;
            if (!ResolveHighlight(____data, out view, out valid)) return true;
            if (valid)
            {
                SimulationManager clock = Singleton<SimulationManager>.instance;
                Vector3 p = HighPedestrianRenderer.DisplayPosition(view, clock.m_referenceFrameIndex, clock.m_referenceTimer);
                Color c = Color.red;
                c.a = 0.7f;
                Singleton<RenderManager>.instance.OverlayEffect.DrawCircle(__0, c, p, 2f, p.y - 10f, p.y + 10f, false, false);
            }
            return false;
        }
    }
}
