using System;
using System.Reflection;
using ColossalFramework.Plugins;

namespace MoreCitizenInstances
{
    internal static class NodeControllerPedestrians
    {
        internal delegate float GapRule(PathUnit.Position endpoint);
        private static readonly Guid ReviewedBuild = new Guid("037633f0-4008-446c-83cc-840b29588139");
        private static volatile GapRule rule;
        internal static bool Active { get { return rule != null; } }

        internal static void Bind()
        {
            Clear();
            try
            {
                Assembly target = null;
                foreach (PluginManager.PluginInfo plugin in PluginManager.instance.GetPluginsInfo())
                {
                    if (!plugin.isEnabled) continue;
                    foreach (Assembly assembly in plugin.GetAssemblies())
                    {
                        if (assembly.GetName().Name != "NodeControllerRenewal") continue;
                        if (target != null && target != assembly)
                        {
                            Diagnostics.Record("检测到多个已启用的 Node Controller Renewal 构建，使用原版过街距离。");
                            return;
                        }
                        target = assembly;
                    }
                }
                if (target == null) return;
                if (target.ManifestModule.ModuleVersionId != ReviewedBuild)
                {
                    Diagnostics.Record("Node Controller Renewal 版本待核对，使用原版过街距离。");
                    return;
                }
                Type patches = target.GetType("NodeController.Patches.CitizenAIPatches", true);
                MethodInfo method = patches.GetMethod("GetGap", BindingFlags.Static | BindingFlags.Public |
                    BindingFlags.NonPublic, null, new Type[] {typeof(PathUnit.Position)}, null);
                rule = (GapRule)Delegate.CreateDelegate(typeof(GapRule), method);
            }
            catch (Exception ex) { Diagnostics.Record("Node Controller Renewal 过街适配未加载 · " + ex.GetBaseException().Message); }
        }

        internal static void Clear() { rule = null; }

        internal static float MaximumGap(PathUnit.Position endpoint)
        {
            GapRule current = rule;
            if (current == null) return 128f;
            try
            {
                float maximum = current(endpoint);
                if (maximum >= 0f && !float.IsInfinity(maximum)) return maximum;
                throw new InvalidOperationException("无效的过街距离 " + maximum);
            }
            catch (Exception ex)
            {
                Clear();
                Diagnostics.Record("Node Controller Renewal 过街适配已停用 · " + ex.GetBaseException().Message);
                return 128f;
            }
        }
    }
}
