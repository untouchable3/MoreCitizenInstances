using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;

namespace MoreCitizenInstances
{
    internal static class RuntimePatchReport
    {
        private static readonly string[] PedestrianTerms = {
            "Citizen", "Pedestrian", "ResidentAI", "TouristAI", "HumanAI", "Passenger",
            "TransportLine", "PathManager", "PathFind", "CheckTrafficLight", "Crosswalk"
        };

        internal static string Capture()
        {
            try { return CaptureInstalled(); }
            catch (Exception ex) { return "无法读取 Harmony 运行时挂钩 · " + ex.GetBaseException().Message; }
        }

        // Delay binding to Harmony until inside Capture's exception boundary.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string CaptureInstalled()
        {
            var related = new List<string>();
            var other = new List<string>();
            var errors = new List<string>();
            int patchCount = 0;
            foreach (MethodBase original in Harmony.GetAllPatchedMethods())
            {
                try
                {
                    Patches patches = Harmony.GetPatchInfo(original);
                    if (patches == null) continue;
                    string target = Describe(original);
                    bool candidate = IsPedestrian(target);
                    var block = new StringBuilder(target);
                    int count = Append(block, "prefix", patches.Prefixes, ref candidate)
                        + Append(block, "postfix", patches.Postfixes, ref candidate)
                        + Append(block, "transpiler", patches.Transpilers, ref candidate)
                        + Append(block, "finalizer", patches.Finalizers, ref candidate);
                    if (count == 0) continue;
                    patchCount += count;
                    (candidate ? related : other).Add(block.ToString());
                }
                catch (Exception ex) { errors.Add(original.Name + " · " + ex.GetBaseException().Message); }
            }
            related.Sort(StringComparer.Ordinal);
            other.Sort(StringComparer.Ordinal);
            var text = new StringBuilder();
            text.Append("Harmony 运行时挂钩 · ").Append(related.Count + other.Count).Append(" 个目标，")
                .Append(patchCount).AppendLine(" 个挂钩");
            text.AppendLine("按采集时 Harmony 注册表列出。运行时安装的补丁也在其中；间接调用、普通委托和其他挂钩机制需另行核对。");
            text.AppendLine("行人相关签名候选");
            foreach (string block in related) text.AppendLine(block);
            text.AppendLine("其他已挂钩目标（供交叉核查间接行为）");
            foreach (string block in other) text.AppendLine(block);
            foreach (string error in errors) text.AppendLine("目标读取失败 · " + error);
            return text.ToString();
        }

        private static int Append(StringBuilder block, string kind, IEnumerable<Patch> patches, ref bool candidate)
        {
            int count = 0;
            foreach (Patch patch in patches)
            {
                string method;
                try { method = Describe(patch.PatchMethod); }
                catch (Exception ex) { method = "方法读取失败 · " + ex.GetBaseException().Message; }
                candidate |= IsPedestrian(method);
                block.AppendLine().Append("  ").Append(kind).Append("  owner=").Append(patch.owner)
                    .Append("  ").Append(method);
                count++;
            }
            return count;
        }

        private static string Describe(MethodBase method)
        {
            if (method == null) return "方法未知";
            Type type = method.DeclaringType;
            var text = new StringBuilder(type == null ? "<global>" : type.ToString());
            text.Append("::").Append(method.ToString());
            Module module = method.Module;
            AssemblyName assembly = module.Assembly.GetName();
            text.Append("  [").Append(assembly.Name).Append(' ').Append(assembly.Version)
                .Append("  MVID=").Append(module.ModuleVersionId);
            if (method is DynamicMethod || module.Assembly is AssemblyBuilder) text.Append("  动态模块");
            return text.Append(']').ToString();
        }

        private static bool IsPedestrian(string signature)
        {
            foreach (string term in PedestrianTerms)
                if (signature.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }
}
