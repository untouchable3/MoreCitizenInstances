using System;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.Plugins;
using ColossalFramework.UI;
using HarmonyLib;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class TmpeRecoveryCompatibility
    {
        private const string Owner = "morecitizeninstances.tmpe.recovery";
        private const string PanelOwner = "morecitizeninstances.tmpe.residentpanel";
        private static Harmony harmony;
        private static Harmony panelHarmony;
        internal static bool Active { get { return harmony != null; } }
        internal static bool PanelActive { get { return panelHarmony != null; } }

        internal static MethodInfo FindResetMethod(Assembly assembly)
        {
            if (assembly.GetName().Name != "TrafficManager" ||
                assembly.ManifestModule.ModuleVersionId != TmpePedestrians.ReviewedBuild) return null;
            Type utility = assembly.GetType("TrafficManager.Manager.Impl.UtilityManager", false);
            return utility == null ? null : AccessTools.DeclaredMethod(utility, "ResetStuckEntities", Type.EmptyTypes);
        }

        internal static MethodInfo FindPanelRemoveMethod(Assembly assembly)
        {
            if (assembly.GetName().Name != "TrafficManager" ||
                assembly.ManifestModule.ModuleVersionId != TmpePedestrians.ReviewedBuild) return null;
            Type button = assembly.GetType("TrafficManager.UI.RemoveCitizenInstanceButtonExtender+RemoveCitizenInstanceButton", false);
            return button == null ? null : AccessTools.DeclaredMethod(button, "HandleClick", new[] {typeof(UIMouseEventParameter)});
        }

        internal static void Install()
        {
            if (Active) return;
            try
            {
                foreach (PluginManager.PluginInfo plugin in PluginManager.instance.GetPluginsInfo())
                {
                    if (!plugin.isEnabled) continue;
                    foreach (Assembly assembly in plugin.GetAssemblies())
                    {
                        MethodInfo method = FindResetMethod(assembly);
                        if (method == null) continue;
                        var patcher = new Harmony(Owner);
                        patcher.Patch(method, null, new HarmonyMethod(typeof(TmpeRecoveryCompatibility), "AfterReset"));
                        harmony = patcher;
                        InstallPanelButton(assembly);
                        return;
                    }
                }
            }
            catch (Exception ex) { Diagnostics.Record("TM:PE 卡住实体恢复未加载 · " + ex.GetBaseException().Message); }
        }

        private static void InstallPanelButton(Assembly assembly)
        {
            var patcher = new Harmony(PanelOwner);
            try
            {
                MethodInfo method = FindPanelRemoveMethod(assembly);
                if (method == null) throw new MissingMethodException("TM:PE RemoveCitizenInstanceButton.HandleClick");
                patcher.Patch(method, new HarmonyMethod(typeof(TmpeRecoveryCompatibility), "BeforePanelRemove"));
                panelHarmony = patcher;
                Diagnostics.Record("TM:PE 居民面板高位行人移除已接入。");
            }
            catch (Exception ex)
            {
                patcher.UnpatchAll(PanelOwner);
                Diagnostics.Record("TM:PE 居民面板移除未接入 · " + ex.GetBaseException().Message);
            }
        }

        internal static void Uninstall()
        {
            if (panelHarmony != null) panelHarmony.UnpatchAll(PanelOwner);
            panelHarmony = null;
            if (harmony != null) harmony.UnpatchAll(Owner);
            harmony = null;
        }

        private static bool BeforePanelRemove()
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            PedestrianSelection selection;
            if (!Mod.Enabled || city == null || !TryGetPanelSelection(city, WorldInfoPanel.GetCurrentInstanceID(), out selection))
                return true;

            Singleton<SimulationManager>.instance.AddAction(delegate
            {
                if (!Mod.Enabled || city != ProbeLoading.Pedestrians) return;
                PedestrianResult result = city.High.RemoveFromResidentPanel(selection);
                string message = "TM:PE 居民面板 · " + result.Text + " · " + selection.Label;
                Diagnostics.Record(message);
                Debug.Log("[MoreCitizenInstances] " + message);
            });
            WorldInfoPanel.Hide<CitizenWorldInfoPanel>();
            return false;
        }

        internal static bool TryGetPanelSelection(PedestrianSession city, InstanceID id, out PedestrianSelection selection)
        {
            selection = default(PedestrianSelection);
            HighPedestrianView view;
            if (id.Type != InstanceType.Citizen || !city.High.TryGetCitizenView(id.Citizen, out view)) return false;
            selection = new PedestrianSelection(view.InstanceId, view.CitizenId);
            return true;
        }

        private static void AfterReset()
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (Mod.Enabled && city != null) city.High.SchedulePathReset();
        }
    }

    internal sealed partial class HighPedestrians
    {
        private bool pathResetRequested;

        internal void SchedulePathReset()
        {
            lock (gate) pathResetRequested = true;
        }

        private void ResetPendingPaths()
        {
            if (!pathResetRequested) return;
            pathResetRequested = false;
            int reset = 0;
            foreach (HighWalker walker in citizens.Values)
            {
                if (walker.Path == 0) continue;
                ReleasePath(walker);
                reset++;
            }
            if (reset != 0) Diagnostics.Record("TM:PE 卡住实体恢复 · 已重新排队的高位行人路径 " + reset);
        }
    }
}
