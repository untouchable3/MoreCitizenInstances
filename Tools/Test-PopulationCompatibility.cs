using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using HarmonyLib;
using UnityEngine;

internal static class PopulationTest
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static int Main(string[] args)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string arg in args)
        {
            string dir = Directory.Exists(arg) ? arg : Path.GetDirectoryName(arg);
            foreach (string path in Directory.GetFiles(dir, "*.dll"))
                files[Path.GetFileNameWithoutExtension(path)] = path;
        }
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request) {
            string path;
            return files.TryGetValue(new AssemblyName(request.Name).Name, out path) ? Assembly.LoadFrom(path) : null;
        };
        try { Run(args); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string[] args)
    {
        Assembly mod = Assembly.LoadFrom(args[0]);
        Type integration = mod.GetType("MoreCitizenInstances.PopulationCompatibility", true);
        object city = Activator.CreateInstance(mod.GetType("MoreCitizenInstances.PedestrianSession", true), true);
        object high = city.GetType().GetField("High", All).GetValue(city);
        mod.GetType("MoreCitizenInstances.ProbeLoading").GetField("loadedCity", All).SetValue(null, city);
        mod.GetType("MoreCitizenInstances.Mod").GetField("Enabled", All).SetValue(null, true);
        mod.GetType("MoreCitizenInstances.OverflowHooks").GetField("Ready", All).SetValue(null, true);
        object row = Activator.CreateInstance(mod.GetType("MoreCitizenInstances.HighWalker"), true);
        FieldInfo viewField = row.GetType().GetField("View", All);
        object view = viewField.GetValue(row);
        view.GetType().GetField("CitizenId", All).SetValue(view, 100u);
        view.GetType().GetField("InstanceId", All).SetValue(view, 65537u);
        view.GetType().GetField("Position", All).SetValue(view, new Vector3(12, 0, 40));
        viewField.SetValue(row, view);
        row.GetType().GetField("Source", All).SetValue(row, (ushort)12);
        row.GetType().GetField("Target", All).SetValue(row, (ushort)19);
        row.GetType().GetField("HasDestination", All).SetValue(row, true);
        high.GetType().GetMethod("Insert", All).Invoke(high, new object[]{row});
        for (int i = 3; i < args.Length; i++)
        {
            Assembly other = Assembly.LoadFrom(args[i]);
            bool transfer = other.GetName().Name == "TransferManagerCE";
            Guid known = new Guid(transfer ? "310156a3-e40f-46b0-8e40-9335ed5e0be7" : "6f5d92e3-2343-4aba-bfb4-72b9444d6ea3");
            if (transfer || other.ManifestModule.ModuleVersionId != known)
                integration.GetMethod("InstallAssembly", All).Invoke(null, new object[]{other});
            else
                integration.GetMethod("SubscribeToRebuild", All).Invoke(null,
                    new object[]{FormatterServices.GetUninitializedObject(typeof(LoadingManager))});
            bool active = (bool)integration.GetProperty(transfer ? "TmceActive" : "McuActive", All).GetValue(null, null);
            if (other.ManifestModule.ModuleVersionId != known)
            {
                Check(!active, "Unreviewed build patched");
                Console.WriteLine("SKIP: " + other.GetName().Name + " unreviewed build " + other.ManifestModule.ModuleVersionId);
                continue;
            }
            Check(active, "Failed to install " + other.FullName + ": " + mod.GetType("MoreCitizenInstances.Diagnostics")
                .GetMethod("EventSnapshot", All).Invoke(null, null));
            if (transfer) TestTransfer(other, integration, high, row);
            else TestUnits(other, integration, high);
        }
        high.GetType().GetMethod("Remove", All).Invoke(high, new object[]{row});
        Check((int)high.GetType().GetMethod("BuildingTrips", All).Invoke(high, new object[]{(ushort)12, true}) == 0, "Stale building count after release");
        integration.GetMethod("Uninstall", All).Invoke(null, null);
    }

    private static void TestTransfer(Assembly transfer, Type integration, object high, object walker)
    {
        InstanceID person = new InstanceID { Citizen = 100 };
        MethodInfo getPosition = transfer.GetType("SleepyCommon.InstanceHelper").GetMethod("GetPosition", All);
        Vector3 position = (Vector3)getPosition.Invoke(null, new object[]{person});
        Check(position.x == 12 && position.z == 40, "TMCE citizen jump missed high #65537");
        MethodInfo stats = transfer.GetType("TransferManagerCore.StatsPanel").GetMethod("GetGameStats", All);
        MethodInfo format = integration.GetMethod("FormatUsage", All);
        int calls = 0;
        foreach (CodeInstruction ins in PatchProcessor.GetCurrentInstructions(stats)) if (ins.Calls(format)) calls++;
        Check(calls == 1 && (string)format.Invoke(null, new object[]{"{0} / {1}", 10, 65536u}) == "11 / 131072", "TMCE instance usage");
        MethodInfo count = high.GetType().GetMethod("BuildingTrips", All);
        Check((int)count.Invoke(high, new object[]{(ushort)12, true}) == 1 && (int)count.Invoke(high, new object[]{(ushort)12, false}) == 0 &&
            (int)count.Invoke(high, new object[]{(ushort)19, false}) == 1, "TMCE per-building directional counts");
        Type status = transfer.GetType("TransferManagerCore.Data.StatusDataCitizenInstance");
        object panel = FormatterServices.GetUninitializedObject(status);
        AccessTools.Field(status,"m_buildingId").SetValue(panel, (ushort)19);
        var fixture = new Harmony("mci.tests.tmce.lowcounts");
        MethodInfo target = status.GetMethod("GetTargetCitizens", All);
        MethodInfo capture = integration.Assembly.GetType("MoreCitizenInstances.RuntimePatchReport", true).GetMethod("Capture", All);
        Check(!((string)capture.Invoke(null, null)).Contains("owner=" + fixture.Id), "Runtime report included absent owner");
        fixture.Patch(target, new HarmonyMethod(typeof(PopulationTest), "ReadLowCount"));
        Check((int)target.Invoke(panel, new object[]{new Building()}) == 5, "TMCE target count postfix on installed DLL");
        string reportText = (string)capture.Invoke(null, null);
        Check(reportText.Contains("StatusDataCitizenInstance::Int32 GetTargetCitizens(Building)") &&
            reportText.Contains("prefix  owner=" + fixture.Id) && reportText.Contains("ReadLowCount(") &&
            reportText.Contains("MVID=" + transfer.ManifestModule.ModuleVersionId) &&
            reportText.Contains("MVID=" + typeof(PopulationTest).Module.ModuleVersionId), "Runtime report omitted signatures or module IDs");
        // The real settings constructor needs Unity's application directory; supply the user's toggle and map sink.
        integration.GetField("tmceSettings", All).SetValue(null, typeof(PopulationTest).GetMethod("GetFixtureSettings",All));
        integration.GetField("logPathFailures", All).SetValue(null, typeof(FixtureSettings).GetProperty("LogFailures").GetGetMethod());
        FieldInfo reports = AccessTools.Field(transfer.GetType("TransferManagerCore.HumanAIPathfindFailure"), "s_pathFailCount");
        integration.GetField("recordFailurePair", All).SetValue(null, (Action<InstanceID,InstanceID>)SavePair);
        MethodInfo report = integration.GetMethod("ReportPathFailure", All);
        int before = (int)reports.GetValue(null);
        report.Invoke(null,new object[]{walker});
        Check((int)reports.GetValue(null) == before + 1 && pairs == 0, "Disabled TMCE pair logging changed");
        preferences.LogFailures = true;
        report.Invoke(null,new object[]{walker});
        Check((int)reports.GetValue(null) == before + 2 && pairs == 1, "Enabled TMCE failure logging");
        walker.GetType().GetField("Detour",All).SetValue(walker, true);
        report.Invoke(null,new object[]{walker});
        walker.GetType().GetField("Detour",All).SetValue(walker, false);
        Check((int)reports.GetValue(null) == before + 3 && pairs == 1, "A custom waypoint was assigned an unrelated building pair");
        fixture.UnpatchAll(fixture.Id);
        reportText = (string)capture.Invoke(null, null);
        Check(!reportText.Contains("owner=" + fixture.Id) && reportText.Contains("postfix  owner=morecitizeninstances.tmce"),
            "Runtime report kept removed owner or lost another owner's patch");
        Console.WriteLine("PASS: installed TMCE high citizen jump, city and building counts, path failure counter, logging toggle and detour endpoints with scene inputs supplied");
        Console.WriteLine("PASS: runtime Harmony export observes a dynamically registered prefix, target/patch signatures and build MVIDs, removal and another owner's surviving postfix");
    }
    private static int pairs;
    private sealed class FixtureSettings { public bool LogFailures { get; set; } }
    private static readonly FixtureSettings preferences = new FixtureSettings();
    private static FixtureSettings GetFixtureSettings() { return preferences; }
    private static void SavePair(InstanceID source, InstanceID target)
    {
        Check(source.Building == 12 && target.Building == 19, "Invalid TMCE path failure endpoints");
        pairs++;
    }
    private static bool ReadLowCount(ref int __result) { __result = 4; return false; }

    private static void TestUnits(Assembly units, Type integration, object high)
    {
        object loader = integration.GetField("mcuLoader", All).GetValue(null);
        Check(((Delegate)typeof(LoadingManager).GetField("m_simulationDataReady", All).GetValue(loader)).Method.Name == "CaptureBeforeRebuild" &&
            ((Delegate)typeof(LoadingManager).GetField("m_levelLoaded", All).GetValue(loader)).Method.Name == "RestoreAfterRebuild",
            "Expected both MCU load event subscriptions");
        byte[] save = (byte[])high.GetType().GetMethod("Save", All).Invoke(high, null);
        var source = new Array32<Citizen>(128);
        source.m_buffer[100].m_flags = Citizen.Flags.Created;
        source.m_buffer[100].CurrentLocation = Citizen.Location.Moving;
        source.m_buffer[100].m_family = 42;
        MethodInfo capture = integration.GetMethod("CaptureOwners", All);
        MethodInfo restore = integration.GetMethod("RestoreOwners", All);
        object snapshot = capture.Invoke(null, new object[]{save, source});
        // MCU builds a new allocator, then reuses the old array to keep external references valid.
        var after = new Array32<Citizen>(128);
        after.m_buffer = source.m_buffer;
        after.m_buffer[100] = new Citizen();
        restore.Invoke(null, new object[]{snapshot, after});
        Check(after.ItemCount() == 1 && after.m_buffer[100].m_family == 42, "Orphan high owner lost");
        after.m_buffer[100].m_family = 6;
        restore.Invoke(null, new object[]{snapshot, after});
        Check(after.ItemCount() == 1 && after.m_buffer[100].m_family == 6, "Previously restored MCU owner overwritten");
        var control = new Array32<Citizen>(128);
        uint id, original;
        while (control.CreateItem(out original))
            if (original != 100) Check(after.CreateItem(out id) && id == original, "Other MCU allocator slots changed order");
        Check(!after.CreateItem(out id), "Restored citizen ID left in free list");
        source.m_buffer[100].m_instance = 1;
        Check(capture.Invoke(null, new object[]{save, source}) == null, "Stale high owner with native instance copied");
        Console.WriteLine("PASS: MCU load-hook ordering, sidecar recovery across a replaced allocator, no double reservation, native slot order and stale owner rejection");
    }
}
