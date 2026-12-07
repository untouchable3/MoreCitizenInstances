using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using ColossalFramework.Plugins;

namespace MoreCitizenInstances
{
    internal sealed class CompatibilityEntry
    {
        internal readonly string Name, Title, Note;
        internal readonly Guid ReviewedBuild;

        internal CompatibilityEntry(string name, string title, string build, string note)
        {
            Name = name;
            Title = title;
            ReviewedBuild = new Guid(build);
            Note = note;
        }
    }

    internal sealed class CompatibilityAssembly
    {
        internal readonly string Name, Version;
        internal readonly Guid Build;
        internal bool? Enabled;

        internal CompatibilityAssembly(string name, string version, Guid build, bool? enabled)
        {
            Name = name;
            Version = version;
            Build = build;
            Enabled = enabled;
        }

        internal string State { get { return !Enabled.HasValue ? ModLanguage.Text("已加载", "Loaded") : Enabled.Value ? ModLanguage.Text("已启用", "Enabled") : ModLanguage.Text("已停用", "Disabled"); } }
    }

    internal sealed class CompatibilitySnapshot
    {
        internal static readonly CompatibilityEntry[] Catalog = {
            new CompatibilityEntry("TrafficManager", "TM:PE", "6f31e6d4-8a7a-4e56-9a18-c488269d0eb7", "支持过街、抵达同步及卡住行人的寻路恢复。"),
            new CompatibilityEntry("MoreCitizenUnits", "More Citizen Units", "6f5d92e3-2343-4aba-bfb4-72b9444d6ea3", "重建市民单元时保留高位行人的所属市民。"),
            new CompatibilityEntry("TransferManagerCE", "Transfer Manager CE", "310156a3-e40f-46b0-8e40-9335ed5e0be7", "高位通勤计入出发和目的建筑，可按市民定位。"),
            new CompatibilityEntry("TransportLinesManager", "Transport Lines Manager", "47127efa-d36d-4d7a-b559-29a34b925ae3", "候车统计使用原版候车链。"),
            new CompatibilityEntry("ExpressBusServices", "Express Bus Services", "4b4881b0-924b-4709-b043-ca41f91dd85b", "乘客查询使用原版实例链。"),
            new CompatibilityEntry("WatchIt", "Watch It!", "fc7c210d-a012-4e85-9ded-0a7a3ef730b2", "汇总两池用量与容量。"),
            new CompatibilityEntry("HeavyOutsideTraffic", "Heavy Outside Traffic", "98bdd62f-c67f-4f90-a9a5-cdf3883173ca", "过境交通使用原版计数和上限。"),
            new CompatibilityEntry("FPSCamera", "FPS Camera", "ece4799c-8f9e-4c30-80a3-d15a126e7329", "按市民跟随和漫游轮选可识别高位行人。"),
            new CompatibilityEntry("LoadingScreenModRevisited", "Loading Screen Mod Revisited", "4da9709b-323c-4bc4-824a-65c4d5eae4f5", "读档时可一并清理高位行人。"),
            new CompatibilityEntry("MovableBridge", "Movable Bridge", "153eb429-cb42-44ad-ba53-b525a09c9731", "高位行人会等待活动桥放行。"),
            new CompatibilityEntry("NodeControllerRenewal", "Node Controller Renewal", "037633f0-4008-446c-83cc-840b29588139", "高位行人使用调整后的节点过街距离限制。"),
            new CompatibilityEntry(AdaptiveRoadObstacles.AssemblyName, "Adaptive Roads", AdaptiveRoadObstacles.ReviewedBuild, "节点过渡道具、车道道具条件与随机种子。"),
            new CompatibilityEntry("BrokenNodeDetector", "Broken Nodes Detector", "2a55def8-7aa9-490d-9811-932d34162313", "高位寻路失败可按市民报告和定位。"),
            new CompatibilityEntry("CampusIndustriesHousingMod", "Campus Industries Housing", "befeedb6-6d31-4675-94ed-cca8923a1411", "直接释放实例的读档补丁针对牲畜。"),
            new CompatibilityEntry("CSUtil.CameraControl", "CSUtil Camera Control", "a5f05093-d009-4e13-aacf-70571bf71b3c", "相机跳转使用原版实例 ID。"),
            new CompatibilityEntry("EManagersLib.API", "EManagersLib API", "da97dc75-c8d7-47c8-aead-ba9f1b86de4c", "地图拾取使用原版实例。"),
            new CompatibilityEntry("RealPopRevisited", "Realistic Population", "23222b28-6a3c-4cec-b0ea-73e3b65f953a", "涉及市民单元释放，影响待验证。"),
            new CompatibilityEntry("GameAnarchy", "Game Anarchy", "95498294-da07-4b45-81a7-c20dc7e0edc7", "死亡清理通过市民释放入口回收高位实例。")
        };

        private readonly SortedDictionary<string, List<CompatibilityAssembly>> assemblies =
            new SortedDictionary<string, List<CompatibilityAssembly>>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> errors = new List<string>();

        internal static CompatibilitySnapshot Capture()
        {
            CompatibilitySnapshot snapshot = new CompatibilitySnapshot();
            try
            {
                foreach (PluginManager.PluginInfo plugin in PluginManager.instance.GetPluginsInfo())
                {
                    try
                    {
                        foreach (Assembly assembly in plugin.GetAssemblies())
                            snapshot.Observe(assembly, plugin.isEnabled);
                    }
                    catch (Exception ex) { snapshot.errors.Add("读取模组程序集失败 · " + ex.Message); }
                }
            }
            catch (Exception ex) { snapshot.errors.Add("无法读取模组清单 · " + ex.Message); }
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    string name = assembly.GetName().Name;
                    foreach (CompatibilityEntry entry in Catalog)
                        if (String.Equals(name, entry.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            snapshot.Observe(assembly, null);
                            break;
                        }
                }
                catch (Exception ex) { snapshot.errors.Add("读取程序集标识失败 · " + ex.Message); }
            }
            return snapshot;
        }

        private void Observe(Assembly assembly, bool? enabled)
        {
            AssemblyName identity = assembly.GetName();
            Add(identity.Name, identity.Version.ToString(), assembly.ManifestModule.ModuleVersionId, enabled);
        }

        internal void Add(string name, string version, Guid build, bool? enabled)
        {
            List<CompatibilityAssembly> list;
            if (!assemblies.TryGetValue(name, out list))
            {
                list = new List<CompatibilityAssembly>();
                assemblies.Add(name, list);
            }
            foreach (CompatibilityAssembly item in list)
            {
                if (item.Build != build) continue;
                if (enabled == true || !item.Enabled.HasValue) item.Enabled = enabled;
                return;
            }
            list.Add(new CompatibilityAssembly(name, version, build, enabled));
        }

        internal IList<CompatibilityAssembly> Builds(string name)
        {
            List<CompatibilityAssembly> list;
            if (assemblies.TryGetValue(name, out list)) return list.AsReadOnly();
            return new CompatibilityAssembly[0];
        }

        internal static string Review(CompatibilityEntry entry, CompatibilityAssembly item)
        {
            return entry.ReviewedBuild == item.Build ? "与离线扫描版本一致" : "此构建未经扫描";
        }

        internal string Errors { get { return String.Join("\n", errors.ToArray()); } }

        internal CompatibilityAssembly[] OtherAssemblies()
        {
            var reviewed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CompatibilityEntry entry in Catalog) reviewed.Add(entry.Name);
            var result = new List<CompatibilityAssembly>();
            foreach (KeyValuePair<string, List<CompatibilityAssembly>> pair in assemblies)
            {
                if (reviewed.Contains(pair.Key)) continue;
                result.AddRange(pair.Value);
            }
            return result.ToArray();
        }

        internal string Report()
        {
            StringBuilder output = new StringBuilder("模组程序集\t版本\t构建标识\t加载状态\n");
            foreach (List<CompatibilityAssembly> list in assemblies.Values)
                foreach (CompatibilityAssembly item in list)
                    output.AppendLine(item.Name + "\t" + item.Version + "\t" + item.Build + "\t" + item.State);
            output.AppendLine("\n兼容列表（静态检查范围）");
            foreach (CompatibilityEntry entry in Catalog)
            {
                IList<CompatibilityAssembly> builds = Builds(entry.Name);
                if (builds.Count == 0) output.AppendLine(entry.Title + "\t未检测到");
                foreach (CompatibilityAssembly item in builds)
                    output.AppendLine(entry.Title + "\t" + item.Version + "\t" + Review(entry, item) + "\t" + entry.Note);
            }
            output.AppendLine(Errors);
            return output.ToString();
        }
    }
}
