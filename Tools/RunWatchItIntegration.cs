using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using HarmonyLib;

internal static class RunWatchItIntegration
{
    private static readonly Dictionary<string,string> Paths = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static int Main(string[] args)
    {
        try
        {
            foreach (string dir in new string[] { args[1], args[2], Path.GetDirectoryName(args[0]), Path.GetDirectoryName(args[3]) })
                foreach (string file in Directory.GetFiles(dir, "*.dll"))
                    Paths[Path.GetFileNameWithoutExtension(file)] = file;
            Paths["EManagersLib.API"] = args[4];
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request)
            {
                string path;
                return Paths.TryGetValue(new AssemblyName(request.Name).Name, out path) ? Assembly.LoadFrom(path) : null;
            };
            Run(args);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 1; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string[] args)
    {
        Assembly mod = Assembly.LoadFrom(args[0]), watchIt = Assembly.LoadFrom(args[3]);
        Type limit = watchIt.GetType("WatchIt.Panels.LimitItem",true);
        MethodInfo totals = limit.GetMethod("GetAmountAndCapacity", All);
        Type overflow = mod.GetType("MoreCitizenInstances.OverflowHooks",true);
        var city = Activator.CreateInstance(mod.GetType("MoreCitizenInstances.PedestrianSession",true),true);
        object pool = city.GetType().GetField("High",All).GetValue(city);
        // Insert two entries through the actual high pool. The native engine isn't loaded in this process.
        Type walker = mod.GetType("MoreCitizenInstances.HighWalker",true), view = mod.GetType("MoreCitizenInstances.HighPedestrianView",true);
        for (uint id = 65536; id <= 65537; id++)
        {
            object row = Activator.CreateInstance(walker,true), current = Activator.CreateInstance(view);
            view.GetField("InstanceId",All).SetValue(current,id);
            view.GetField("CitizenId",All).SetValue(current,id + 1);
            walker.GetField("View",All).SetValue(row,current);
            pool.GetType().GetMethod("Insert",All).Invoke(pool,new object[] { row });
        }
        mod.GetType("MoreCitizenInstances.ProbeLoading",true).GetField("loadedCity",All).SetValue(null,city);
        var harmony = new Harmony("mci.offline.watchit.preview");
        overflow.GetField("harmony",All).SetValue(null,harmony);
        Type api = mod.GetType("MoreCitizenInstances.CitizenInstanceApi", true);
        MethodInfo handoff = api.GetMethod("TrySetWatchItNativeCounting");
        usage = api.GetMethod("TryGetHighInstanceUsage");
        FieldInfo enabled = mod.GetType("MoreCitizenInstances.Mod",true).GetField("Enabled",All);
        MethodInfo install = overflow.GetMethod("InstallWatchIt",All);
        // A consumer may enable itself before MCI is ready.
        SetCounting(handoff, watchIt, 1, true, true);
        enabled.SetValue(null,true);
        overflow.GetField("Ready",All).SetValue(null,true);
        // Skip the native singletons in the original UI and supply exactly the values returned by Watch It.
        harmony.Patch(totals, new HarmonyMethod(typeof(RunWatchItIntegration),"StubNativeCounts"));
        install.Invoke(null,null);
        CheckPostfixCount(totals, overflow, 0);
        object panel = totals.IsStatic ? null : FormatterServices.GetUninitializedObject(limit);
        NativeCounting = true;
        Check(totals, panel, "Citizen Instances",102,131072,true);
        SetCounting(handoff, watchIt, 1, false, true);
        NativeCounting = false;
        CheckPostfixCount(totals, overflow, 1);
        if (!(bool)overflow.GetField("WatchItActive",All).GetValue(null))
            throw new InvalidOperationException("Watch It integration installation failed: " +
                mod.GetType("MoreCitizenInstances.Diagnostics", true).GetMethod("EventSnapshot",All).Invoke(null,null));
        Check(totals, panel, "Citizen Instances", 102,131072,true);
        Check(totals, panel, "Citizen Units",100,65536,false);
        AlternateCapacity = true;
        Check(totals, panel, "Citizen Instances",100,98304,false);
        AlternateCapacity = false;
        SetCounting(handoff, watchIt, 2, true, false);
        SetCounting(handoff, mod, 1, true, false);
        CheckPostfixCount(totals, overflow, 1);
        SetCounting(handoff, watchIt, 1, true, true);
        SetCounting(handoff, watchIt, 1, true, true);
        SetCounting(handoff, mod, 1, false, false);
        install.Invoke(null,null);
        NativeCounting = true;
        CheckPostfixCount(totals, overflow, 0);
        Check(totals, panel, "Citizen Instances",102,131072,true);
        enabled.SetValue(null,false);
        Check(totals, panel, "Citizen Instances",100,65536,false);
        enabled.SetValue(null,true);
        Check(totals, panel, "Citizen Instances",102,131072,true);
        mod.GetType("MoreCitizenInstances.ProbeLoading",true).GetField("loadedCity",All).SetValue(null,null);
        Check(totals, panel, "Citizen Instances",100,65536,false);
        SetCounting(handoff, watchIt, 1, false, true);
        SetCounting(handoff, watchIt, 1, false, true);
        NativeCounting = false;
        CheckPostfixCount(totals, overflow, 1);
        Check(totals, panel, "Citizen Instances",100,65536,false);
        mod.GetType("MoreCitizenInstances.ProbeLoading",true).GetField("loadedCity",All).SetValue(null,city);
        Check(totals, panel, "Citizen Instances",102,131072,true);
        Console.WriteLine("PASS: real installed Watch It method with MCI postfix and offline native-count prefix: two high walkers, other limit, other capacity, and no-city cases");
        Console.WriteLine("PASS: native counting handoff before and after fallback installation, exact postfix removal, duplicate registration/release, disabled MCI and rejected requests");
    }

    private static void SetCounting(MethodInfo api, Assembly provider, int version, bool enabled, bool expected)
    {
        if ((bool)api.Invoke(null, new object[] { provider, version, enabled }) != expected)
            throw new InvalidOperationException("Unexpected counting handoff result");
    }

    private static void CheckPostfixCount(MethodInfo target, Type overflow, int expected)
    {
        int count = 0;
        var patches = Harmony.GetPatchInfo(target);
        foreach (var patch in patches.Postfixes)
            if (patch.PatchMethod == overflow.GetMethod("WatchItTotals", All)) count++;
        if (count != expected || patches.Prefixes.Count != 1)
            throw new InvalidOperationException("Wrong Harmony patch set after handoff");
    }

    private static MethodInfo usage;
    private static bool NativeCounting;
    private static bool AlternateCapacity;
    private static bool StubNativeCounts(string name, ref int amount, ref int capacity, ref bool modded)
    {
        amount = 100; capacity = AlternateCapacity ? 98304 : 65536; modded = false;
        if (NativeCounting && name == "Citizen Instances")
        {
            object[] values = {0, 0};
            if ((bool)usage.Invoke(null, values))
            {
                amount += (int)values[0]; capacity += (int)values[1]; modded = true;
            }
        }
        return false;
    }

    private static void Check(MethodInfo target, object panel, string name, int amount, int capacity, bool modded)
    {
        object[] arguments = {name,0,0,false};
        target.Invoke(panel,arguments);
        if ((int)arguments[1] != amount || (int)arguments[2] != capacity || (bool)arguments[3] != modded)
            throw new InvalidOperationException("Unexpected " + name + " totals: " + arguments[1] + "/" + arguments[2] + " modded=" + arguments[3]);
    }
}
