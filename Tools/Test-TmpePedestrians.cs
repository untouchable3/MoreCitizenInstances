using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using ColossalFramework;
using ColossalFramework.UI;

internal static class TestTmpePedestrians
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request)
        {
            string name = new AssemblyName(request.Name).Name;
            foreach (string dir in new string[] {args[4], args[1], args[2], Path.GetDirectoryName(args[0]), Path.GetDirectoryName(args[3])})
            {
                string path = Path.Combine(dir, name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        try { Assembly.LoadFrom(Path.Combine(args[4], "ColossalManaged.dll")); Run(args); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string[] args)
    {
        Assembly mci = Assembly.LoadFrom(args[0]), tm = Assembly.LoadFrom(args[3]);
        Type integration = mci.GetType("MoreCitizenInstances.TmpePedestrians", true);
        MethodInfo bind = integration.GetMethod("BindAssembly", All);
        bind.Invoke(null, new object[] {mci});
        Assert(!(bool)integration.GetProperty("ArrivalActive", All).GetValue(null, null), "Unreviewed implementation accepted");
        if (tm.ManifestModule.ModuleVersionId != new Guid("6f31e6d4-8a7a-4e56-9a18-c488269d0eb7"))
        {
            Console.WriteLine("SKIP: installed TM:PE build has changed; known-build integration is disabled.");
            return;
        }

        var manager = (CitizenManager)FormatterServices.GetUninitializedObject(typeof(CitizenManager));
        Type recovery = mci.GetType("MoreCitizenInstances.TmpeRecoveryCompatibility", true);
        MethodInfo findReset = recovery.GetMethod("FindResetMethod", All);
        MethodInfo reset = (MethodInfo)findReset.Invoke(null, new object[] {tm});
        Assert(reset != null && reset.Name == "ResetStuckEntities" && reset.ReturnType == typeof(void) &&
            findReset.Invoke(null, new object[] {mci}) == null, "wrong TM:PE recovery binding");
        Console.WriteLine("PASS: exact installed TM:PE stuck entity reset binding and unrelated module rejection.");
        MethodInfo findPanelRemove = recovery.GetMethod("FindPanelRemoveMethod", All);
        MethodInfo panelRemove = (MethodInfo)findPanelRemove.Invoke(null, new object[] {tm});
        Assert(panelRemove != null && panelRemove.ReturnType == typeof(void) &&
            panelRemove.GetParameters().Length == 1 && panelRemove.GetParameters()[0].ParameterType == typeof(UIMouseEventParameter) &&
            findPanelRemove.Invoke(null, new object[] {mci}) == null, "wrong TM:PE citizen panel remove binding");
        Console.WriteLine("PASS: installed TM:PE resident panel button binding matches its real click signature and rejects unrelated assemblies.");
        manager.m_citizens = new Array32<Citizen>(70000);
        manager.m_instances = new Array16<CitizenInstance>(65536);
        typeof(Singleton<CitizenManager>).GetField("sInstance", All).SetValue(null, manager);
        Type optionsType = tm.GetType("TrafficManager.State.SavedGameOptions",true);
        object options = FormatterServices.GetUninitializedObject(optionsType);
        optionsType.GetProperty("Instance", All).SetValue(null, options, null);
        bind.Invoke(null, new object[] {tm});
        Assert((bool)integration.GetProperty("CrossingsActive", All).GetValue(null, null), "Rules not bound");
        MethodInfo road = mci.GetType("MoreCitizenInstances.CitizenSignals", true).GetMethod("RoadCrossing", All);
        Type junctions = tm.GetType("TrafficManager.Manager.Impl.JunctionRestrictionsManager", true);
        object jm = junctions.GetProperty("Instance").GetValue(null, null);
        Array segments = (Array)junctions.GetField("segmentRestrictions", All).GetValue(jm);
        const ushort segment = 42;
        object ends = segments.GetValue(segment);
        FieldInfo endField = ends.GetType().GetField("endNodeRestrictions", All);
        object end = endField.GetValue(ends);
        FieldInfo defaults = end.GetType().GetField("defaults", All);
        defaults.SetValue(end, Enum.Parse(defaults.FieldType, "AllowPedestrianCrossing"));
        endField.SetValue(ends, end);
        segments.SetValue(ends, segment);
        optionsType.GetField("junctionRestrictionsEnabled").SetValue(options, true);
        Assert(Decision(road, segment, true) == "Reroute" && Decision(road, segment, false) == "Proceed", "Wrong restricted segment end");
        optionsType.GetField("junctionRestrictionsEnabled").SetValue(options, false);
        Assert(Decision(road, segment, true) == "Proceed", "Disabled restrictions still applied");
        Console.WriteLine("PASS: real TM:PE manager and live options, opposite ends of one unsignalized road, permanent ban requests a new route");
        TestSignal(mci, tm, options, segment);

        Type extManager = tm.GetType("TrafficManager.Manager.Impl.ExtCitizenManager", true);
        object cm = extManager.GetField("Instance", All).GetValue(null);
        Array residents = (Array)extManager.GetProperty("ExtCitizens", All).GetValue(cm, null);
        const uint owner = 65537;
        const ushort target = 32;
        Citizen citizen = new Citizen {m_workBuilding = target};
        citizen.CurrentLocation = Citizen.Location.Moving;
        object[] arrival = {owner, citizen, target};
        MethodInfo arrive = integration.GetMethod("TryArrive", All);
        optionsType.GetField("parkingAI").SetValue(options, false);
        Assert(!(bool)arrive.Invoke(null, arrival), "Disabled parking received an arrival");
        optionsType.GetField("parkingAI").SetValue(options, true);
        Type extInstances = tm.GetType("TrafficManager.Manager.Impl.ExtCitizenInstanceManager", true);
        Array nativeStates = (Array)extInstances.GetProperty("ExtInstances", All)
            .GetValue(extInstances.GetField("Instance", All).GetValue(null), null);
        object walking = nativeStates.GetValue(7);
        FieldInfo mode = walking.GetType().GetField("pathMode");
        MethodInfo canRelease = integration.GetMethod("CanReleaseWalkingInstance", All);
        MethodInfo occupiesParking = integration.GetMethod("OccupiesParkingSlot", All);
        mode.SetValue(walking, Enum.Parse(mode.FieldType, "WalkingToParkedCar"));
        nativeStates.SetValue(walking, 7);
        Assert(!(bool)canRelease.Invoke(null, new object[] {(ushort)7}), "active parking leg must remain native");
        Assert((bool)occupiesParking.Invoke(null, new object[] {(ushort)7}), "walk to car is counted as parking demand");
        mode.SetValue(walking, Enum.Parse(mode.FieldType, "WalkingToTarget"));
        nativeStates.SetValue(walking, 7);
        Assert((bool)canRelease.Invoke(null, new object[] {(ushort)7}), "finished parking permits verified walking suffix");
        Assert(!(bool)occupiesParking.Invoke(null, new object[] {(ushort)7}), "final walking does not count as active parking");
        Console.WriteLine("PASS: actual TM:PE extension state keeps walking-to-car native and permits final walking after parking.");
        object beforeLow = residents.GetValue(1);
        Assert((bool)arrive.Invoke(null, arrival) && ((Citizen)arrival[1]).CurrentLocation == Citizen.Location.Work, "TM:PE failed to deliver the resident");
        object state = residents.GetValue(owner);
        Assert((Citizen.Location)state.GetType().GetField("lastLocation", All).GetValue(state) == Citizen.Location.Work &&
            beforeLow.Equals(residents.GetValue(1)), "Wrong 32-bit resident updated");
        integration.GetMethod("Clear", All).Invoke(null,null);
        Assert(!(bool)arrive.Invoke(null, arrival) && Decision(road, segment, true) == "Proceed", "Stale rules after unloading");
        Console.WriteLine("PASS: real advanced parking arrival updates resident 65537, leaves resident 1 intact, parking opt-out and unload fallback");
        TestResidentStatus(mci);
        TestTmpeTraffic.Run(mci, manager);
    }

    private static string Decision(MethodInfo method, ushort segment, bool start)
    {
        return method.Invoke(null, new object[] {(ushort)0,(ushort)8,segment,start,false}).ToString();
    }

    private static void TestSignal(Assembly mci, Assembly tm, object options, ushort segment)
    {
        const ushort node = 8;
        var nets = (NetManager)FormatterServices.GetUninitializedObject(typeof(NetManager));
        nets.m_segments = new Array16<NetSegment>(128);
        nets.m_segments.m_buffer[segment].m_startNode = node;
        typeof(Singleton<NetManager>).GetField("sInstance", All).SetValue(null, nets);
        var simulation = (SimulationManager)FormatterServices.GetUninitializedObject(typeof(SimulationManager));
        typeof(Singleton<SimulationManager>).GetField("sInstance", All).SetValue(null, simulation);
        options.GetType().GetField("timedLightsEnabled").SetValue(options, true);

        Type timing = tm.GetType("TrafficManager.Manager.Impl.TrafficLightSimulationManager", true);
        Array nodes = (Array)timing.GetProperty("TrafficLightSimulations", All).GetValue(timing.GetField("Instance", All).GetValue(null), null);
        object entry = nodes.GetValue(node);
        FieldInfo mode = entry.GetType().GetField("type", All), timed = entry.GetType().GetField("timedLight", All);
        mode.SetValue(entry, Enum.Parse(mode.FieldType, "Timed"));
        object clock = FormatterServices.GetUninitializedObject(timed.FieldType);
        timed.FieldType.GetField("started", All).SetValue(clock, true);
        timed.SetValue(entry, clock);
        nodes.SetValue(entry, node);

        Type lights = tm.GetType("TrafficManager.Manager.Impl.CustomSegmentLightsManager", true);
        Array segments = (Array)lights.GetField("customSegments_", All).GetValue(lights.GetProperty("Instance", All).GetValue(null, null));
        object arm = FormatterServices.GetUninitializedObject(segments.GetType().GetElementType());
        FieldInfo start = arm.GetType().GetField("StartNodeLights", All);
        object signal = FormatterServices.GetUninitializedObject(start.FieldType);
        start.FieldType.GetField("manualPedestrianMode", All).SetValue(signal, true);
        start.SetValue(arm, signal);
        segments.SetValue(arm, segment);
        FieldInfo state = start.FieldType.GetField("<InternalPedestrianLightState>k__BackingField", All);

        Type signals = mci.GetType("MoreCitizenInstances.CitizenSignals", true);
        signals.GetMethod("BindTrafficSignals", All).Invoke(null,null);
        Delegate check = (Delegate)signals.GetField("check", All).GetValue(null);
        MethodInfo original = typeof(HumanAI).GetMethod("CheckTrafficLights", All);
        MethodInfo prefix = tm.GetType("TrafficManager.Patch._CitizenAI._HumanAI.CheckTrafficLightsPatch",true).GetMethod("Prefix", All);
        Assert(check.Method == original, "MCI signal reader targets a different method");
        object[] args = {false,node,segment};
        state.SetValue(signal, RoadBaseAI.TrafficLightState.Red);
        Assert(!(bool)prefix.Invoke(null,args) && !(bool)args[0], "Red timed light was ignored");
        state.SetValue(signal, RoadBaseAI.TrafficLightState.Green);
        Assert(!(bool)prefix.Invoke(null,args) && (bool)args[0], "Green timed light did not release pedestrian");
        Console.WriteLine("PASS: real TM:PE timed pedestrian red/green rule and MCI signal target; live Harmony dispatch not exercised");
    }

    private static void Assert(bool passed, string message) { if (!passed) throw new InvalidOperationException(message); }

    private static void TestResidentStatus(Assembly mci)
    {
        var buildings = (BuildingManager)FormatterServices.GetUninitializedObject(typeof(BuildingManager));
        buildings.m_buildings = new Array16<Building>(64);
        buildings.m_buildings.m_buffer[32].m_flags = Building.Flags.Created | Building.Flags.Active;
        typeof(Singleton<BuildingManager>).GetField("sInstance", All).SetValue(null, buildings);
        Type hooks = mci.GetType("MoreCitizenInstances.OverflowHooks",true);
        hooks.GetField("Ready", All).SetValue(null, true);
        mci.GetType("MoreCitizenInstances.Mod",true).GetField("Enabled", All).SetValue(null, true);
        FieldInfo active = mci.GetType("MoreCitizenInstances.ProbeLoading",true).GetField("loadedCity", All);
        object city = Activator.CreateInstance(active.FieldType,true);
        active.SetValue(null,city);
        object pool = city.GetType().GetField("High", All).GetValue(city);
        Type walker = mci.GetType("MoreCitizenInstances.HighWalker",true), view = mci.GetType("MoreCitizenInstances.HighPedestrianView",true);
        object row = Activator.CreateInstance(walker,true), current = Activator.CreateInstance(view);
        view.GetField("InstanceId",All).SetValue(current,65537u);
        view.GetField("CitizenId",All).SetValue(current,51u);
        walker.GetField("View",All).SetValue(row,current);
        walker.GetField("Source",All).SetValue(row,(ushort)41);
        walker.GetField("Target",All).SetValue(row,(ushort)32);
        walker.GetField("HasDestination",All).SetValue(row,true);
        pool.GetType().GetMethod("Insert",All).Invoke(pool,new object[] { row });
        Citizen citizen = new Citizen {m_flags = Citizen.Flags.Created, m_homeBuilding = 41, m_workBuilding = 32};
        citizen.CurrentLocation = Citizen.Location.Moving;
        MethodInfo key = hooks.GetMethod("CommuteStatusKey",All);
        object[] args = {51u, citizen, InstanceID.Empty};
        Assert((string)key.Invoke(null,args) == "CITIZEN_STATUS_GOINGTO_WORK", "Working commuter status");
        citizen.m_flags |= Citizen.Flags.Student; args[1] = citizen;
        Assert((string)key.Invoke(null,args) == "CITIZEN_STATUS_GOINGTO_SCHOOL", "Student status");
        citizen.m_workBuilding = 0; citizen.m_visitBuilding = 32; args[1] = citizen;
        Assert((string)key.Invoke(null,args) == "CITIZEN_STATUS_GOINGTO" && ((InstanceID)args[2]).Building == 32, "Clickable visit destination");
        citizen.m_instance = 1; args[1] = citizen;
        Assert(key.Invoke(null,args) == null, "Reallocated native pedestrian must keep original status");
        citizen.m_instance = 0; args[1] = citizen;
        walker.GetField("Detour",All).SetValue(row,true);
        Assert(key.Invoke(null,args) == null, "Test detour must not report a building");
        walker.GetField("Detour",All).SetValue(row,false);
        buildings.m_buildings.m_buffer[32].m_flags = Building.Flags.Deleted;
        Assert(key.Invoke(null,args) == null, "Demolished destination");
        active.SetValue(null,null);
        Assert(key.Invoke(null,args) == null, "Status leaked across city unload");
        Console.WriteLine("PASS: high commuter status for work, school and visit with target, native instance, detour, demolished destination and unload");
    }
}
