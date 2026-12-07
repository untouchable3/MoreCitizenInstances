using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;
using ICities;
using MoreCitizenInstances;

internal static class NativeRunner
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request) {
            string name = new AssemblyName(request.Name).Name;
            foreach (string dir in new string[] { args[3], args[1], args[2], Path.GetDirectoryName(args[0]) })
            {
                string path = Path.Combine(dir, name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        try
        {
            Type suite = Assembly.GetExecutingAssembly().GetType("TestNativePedestrians", true);
            string adaptivePath = Path.Combine(args[3], "AdaptiveRoads.dll");
            if (File.Exists(adaptivePath)) suite.GetField("AdaptiveFixture", All).SetValue(null, Assembly.LoadFrom(adaptivePath));
            suite.GetMethod("Run", All).Invoke(null, new object[] { Assembly.LoadFrom(args[0]) });
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}

public static class TestNativePedestrians
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static CitizenInfo resident;
    private static bool noLane, noPath, noPrefab;
    private static NetInfo sidewalk;
    private static BuildingInfo nodeBuilding;
    private static VehicleInfo crowdVehicle;
    internal static Assembly AdaptiveFixture = null;
    private static object adaptiveMetadata;
    private static NetLaneProps.Prop adaptiveLaneProp;
    private static object adaptiveLaneMetadata;
    private static bool adaptiveTrackVisible;
    private static bool adaptiveSlopeHeight;
    private sealed class FixtureExtendedProp : NetLaneProps.Prop { }
    private static int roadWaterSamples, roadGroundSamples;
    private static bool failedWorker, redirectNativeId;
    private static PathManager paths;

    private static readonly HashSet<uint> activePaths = new HashSet<uint>();
    private static readonly List<uint> ReleasedPaths = new List<uint>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(Assembly mod)
    {
        PlacedPropSweep(mod);
        CitizenManager cm = World<CitizenManager>();
        SimulationManager sm = World<SimulationManager>();
        paths = World<PathManager>();
        paths.m_pathUnits = new Array32<PathUnit>(128);
        uint reservedPath;
        Check(paths.m_pathUnits.CreateItem(out reservedPath) && reservedPath == 0, "Reserved path");
        NetManager net = World<NetManager>();
        net.m_segments = new Array16<NetSegment>(16);
        net.m_nodes = new Array16<NetNode>(16);
        net.m_lanes = new Array32<NetLane>(16);
        net.m_segments.m_buffer[1].m_flags = NetSegment.Flags.Created;
        net.m_segments.m_buffer[1].m_lanes = 1;
        net.m_segments.m_buffer[1].m_modifiedIndex = 42;
        net.m_lanes.m_buffer[1].m_bezier = new Bezier3 { a = Vector3.zero, b = new Vector3(85,0,0),
            c = new Vector3(170,0,0), d = new Vector3(255,0,0) };
        net.m_lanes.m_buffer[1].m_length = 255;
        sidewalk = Empty<NetInfo>();
        sidewalk.m_lanes = new NetInfo.Lane[] { new NetInfo.Lane { m_laneType = NetInfo.LaneType.Pedestrian, m_width = 2f } };
        GeneratedRoadPropStep(mod, net);
        AdaptiveRoadPropStep(mod, net);
        World<InstanceManager>();
        cm.m_instances = new Array16<CitizenInstance>(65536);
        cm.m_citizens = new Array32<Citizen>(2048);
        cm.m_citizenGrid = new ushort[2160 * 2160];
        typeof(SimulationManager).GetField("m_currentBuildIndex",All).SetValue(sm,100u);
        sm.m_randomizer = new Randomizer(1234);
        uint reservedCitizen; ushort reservedInstance;
        Check(cm.m_citizens.CreateItem(out reservedCitizen) && reservedCitizen == 0, "Reserved citizen");
        Check(cm.m_instances.CreateItem(out reservedInstance) && reservedInstance == 0, "Reserved instance");
        resident = Empty<CitizenInfo>();
        resident.m_prefabDataIndex = 7;
        resident.m_walkSpeed = 4f;
        resident.m_citizenAI = Empty<ResidentAI>();
        resident.m_citizenAI.m_info = resident;
        Type type = mod.GetType("MoreCitizenInstances.PedestrianSession", true);
        object session = Activator.CreateInstance(type, true);
        Vector3 start = new Vector3(1,0,0), end = new Vector3(7,0,0);
        noLane = true;
        CheckSelectionMissing(Call(session,"Spawn",start,0u), "unsnappable point");
        noLane = false;
        noPrefab = true;
        CheckSelectionMissing(Call(session,"Spawn",start,0u), "no resident model");
        noPrefab = false;
        Check(cm.m_instanceCount == 0 && cm.m_citizenCount == 0, "failed spawn rollback");
        object chosen = Selection(Call(session,"Spawn",start,0u));
        ushort id = (ushort)(uint)chosen.GetType().GetField("InstanceId",All).GetValue(chosen);
        uint citizen = (uint)chosen.GetType().GetField("CitizenId",All).GetValue(chosen);
        int cell = 1080 * 2160 + 1080;
        Check(id != 0 && citizen != 0 && cm.m_citizens.m_buffer[citizen].m_instance == id &&
            cm.m_instances.m_buffer[id].m_citizen == citizen && cm.m_citizenGrid[cell] == id, "native grid and mutual identity");
        CheckSelectionMissing(Call(session,"Spawn",start,(uint)id), "occupied explicit id");
        Check(cm.m_citizenCount == 1 && cm.m_instanceCount == 1, "occupied request allocated nothing");
        noPath = true;
        Call(session,"Walk",chosen,end);
        Check(cm.m_instances.m_buffer[id].m_path == 0, "path refusal");
        noPath = false;
        Call(session,"Walk",chosen,end);
        uint path = cm.m_instances.m_buffer[id].m_path;
        Check(path != 0 && (cm.m_instances.m_buffer[id].m_flags & CitizenInstance.Flags.WaitingPath) != 0, "walk path request");
        Call(session,"Walk",chosen,end);
        Check(cm.m_instances.m_buffer[id].m_path != path && ReleasedPaths.Contains(path), "replacement path ownership");
        // Advance the world frames explicitly. The city's AI and worker threads do not run in this test process.
        Position(cm,id,new Vector3(3,0,0));
        Call(session,"SampleWalk",8u);
        Check(ResultText(type.GetField("RouteResult",All).GetValue(session)).Contains("移动"), "observed movement");
        Position(cm,id,end);
        Call(session,"SampleWalk",16u);
        Check(ResultText(type.GetField("RouteResult",All).GetValue(session)).Contains("抵达") &&
            cm.m_instances.m_buffer[id].m_path == 0 && ReleasedPaths.Count == 2, "arrival and path release");
        object released = Call(session,"Delete",chosen);
        Check(ResultText(released).Contains("验证释放") && cm.m_citizens.m_buffer[citizen].m_flags == 0 &&
            cm.m_citizenGrid[cell] == 0 && cm.m_instanceCount == 0 && cm.m_citizenCount == 0, "native release");
        object exact = Selection(Call(session,"Spawn",start,(uint)id));
        Check((uint)exact.GetType().GetField("InstanceId",All).GetValue(exact) == id, "exact reuse");
        uint replacement = (uint)exact.GetType().GetField("CitizenId",All).GetValue(exact);
        Check(replacement != citizen, "fixture should allocate a new citizen identity");
        Call(session,"Delete",chosen);
        Check(cm.m_citizens.m_buffer[replacement].m_instance == id && cm.m_instanceCount == 1, "stale delete rejected");
        Call(session,"Delete",exact);
        Check(cm.m_instances.ItemCount() == 1 && cm.m_citizens.ItemCount() == 1 && cm.m_citizenGrid[cell] == 0, "restored reserved counts");
        Randomizer redirected = default(Randomizer);
        uint wanted = cm.m_instances.NextFreeItem(ref redirected) == 65535 ? 65534u : 65535u;
        redirectNativeId = true;
        object mismatch = Call(session,"Spawn",start,wanted);
        redirectNativeId = false;
        CheckSelectionMissing(mismatch,"allocator substitution produced no selection");
        Check(ResultText(mismatch).Contains("没有返回指定") && cm.m_citizenCount == 0 &&
            cm.m_instanceCount == 0 && cm.m_instances.ItemCount() == 1 && cm.m_citizens.ItemCount() == 1,
            "third-party allocator disagreement rolled back its actual instance");
        HighCases(mod,session,cm,sm);
        Console.WriteLine("PASS: actual PedestrianSession low spawn/walk/delete and shipped citizen allocators, bidirectional ownership and grid; failed spawn rollback, path rejection/replacement, sampled movement and arrival, stale delete and exact reuse (scene/prefabs/path worker and frame advancement supplied).");
    }

    private sealed class SaveChannel : ISerializableData
    {
        private readonly Dictionary<string,byte[]> saved = new Dictionary<string,byte[]>();
        public IManagers managers { get { return null; } }
        public string[] EnumerateData() { return new List<string>(saved.Keys).ToArray(); }
        public byte[] LoadData(string key) { byte[] bytes; return saved.TryGetValue(key,out bytes) ? (byte[])bytes.Clone() : null; }
        public void SaveData(string key, byte[] bytes) { saved[key] = (byte[])bytes.Clone(); }
        public void EraseData(string key) { saved.Remove(key); }
        public bool SaveGame(string name) { throw new NotSupportedException(); }
        public bool LoadGame(string name) { throw new NotSupportedException(); }
    }

    private static void HighCases(Assembly mod, object session, CitizenManager cm, SimulationManager sim)
    {
        Type hooks = mod.GetType("MoreCitizenInstances.OverflowHooks",true);
        Type loading = mod.GetType("MoreCitizenInstances.ProbeLoading",true);
        FieldInfo bound = loading.GetField("loadedCity",All);
        bound.SetValue(null,session);

        hooks.GetField("Ready",All).SetValue(null,true);
        mod.GetType("MoreCitizenInstances.Mod",true).GetField("Enabled",All).SetValue(null,true);
        loading.GetMethod("BindHighPool",All).Invoke(null,null);

        Vector3 start = new Vector3(1,0,0), target = new Vector3(51,0,0);
        object native = Selection(Call(session,"Spawn",start,1u));
        uint original = Owner(native);
        int cell = 1080 * 2160 + 1080;
        object high = HighPool(session);
        object chosen = Selection(Call(session,"Spawn",start,65537u));
        uint owner = Owner(chosen);
        Check(owner != original && cm.m_citizens.m_buffer[owner].m_instance == 0 &&
            cm.m_citizens.m_buffer[owner].CurrentLocation == Citizen.Location.Moving && cm.m_citizenCount == 2,
            "high citizen has independent identity");
        Check(LatestNatural(high) == null && (bool)Call(high,"IsCurrent",chosen),
            "fresh manual high walker is immediately selectable and excluded from natural lookup");
        ManualNativeLifecycle(hooks, session, cm, native, owner);
        CheckSelectionMissing(Call(session,"Spawn",start,65537u), "duplicate high ID rejected");
        Check(cm.m_citizenCount == 2 && cm.m_instanceCount == 1 && cm.m_citizenGrid[cell] == 1 &&
            cm.m_instances.m_buffer[1].m_citizen == original && cm.m_citizens.m_buffer[original].m_instance == 1,
            "coexisting low and high records");
        var collision = mod.GetType("MoreCitizenInstances.NativePedestrianCollision");
        collision.GetMethod("BindPair",All).Invoke(null,null);
        resident.m_radius = 0.4f;
        resident.m_height = 1.8f;
        object[] push = { resident.m_citizenAI, (ushort)1, cm.m_instances.m_buffer[1],
            new Vector3(0,0,0.2f), new Vector3(2,0,0.2f), Vector3.zero, 0f };
        collision.GetMethod("AfterScan",All).Invoke(null,push);
        Check(((Vector3)push[5]).sqrMagnitude > 0f && (float)push[6] > 0f &&
            cm.m_instances.m_buffer[1].m_citizen == original, "native pair solver accounts for a high pedestrian snapshot");
        Console.WriteLine("PASS: original citizen collision solver adds push from a high pedestrian without aliasing low instance 1.");
        CrowdParity(collision, session, high, cm, original);
        // Exercise the real allocation hook while the original pool still has free slots.
        MethodInfo alloc = typeof(CitizenManager).GetMethod("CreateCitizenInstance", All);
        MethodInfo guarded = Patched(alloc, hooks.GetMethod("AllowNativeAllocation",All), null);
        object[] arguments = { cm, (ushort)99, sim.m_randomizer, resident, owner };
        Check(!(bool)guarded.Invoke(null, arguments) && (ushort)arguments[1] == 0 && cm.m_instanceCount == 1 &&
            cm.m_instances.ItemCount() == 2, "patched native allocation cannot duplicate or alias a high owner");
        cm.m_instances.m_buffer[1].SetLastFrameData(new CitizenInstance.Frame { m_position = new Vector3(3.5f, 0, 0) });
        Call(session,"Walk",chosen,target);
        Check(activePaths.Count == 1, "submitted one high route");
        uint frame = 0;
        Step(high,sim,ref frame,8);
        Vector3 mid = HighPosition(high,65537u);
        Check(mid.x > start.x && mid.x < target.x && activePaths.Count == 0, "high step consumed real PathUnit and advanced along sidewalk");
        Check(mid.x < 3f && mid.z < -0.02f && mid.z >= -0.7f && cm.m_instances.m_buffer[1].GetLastFrameData().m_position.x == 3.5f,
            "high walker steers around the low slot without moving it or leaving the sidewalk");
        Console.WriteLine("PASS: a real high route adjusts stride and side in response to a low pedestrian without changing the low slot.");

        var backing = new SaveChannel();
        var extension = (ISerializableDataExtension)Activator.CreateInstance(mod.GetType("MoreCitizenInstances.HighPedestrianSave",true));
        extension.OnCreated(backing);
        extension.OnSaveData();
        Check(backing.LoadData("MoreCitizenInstances.HighPedestrians") != null, "high save data actually emitted");
        mod.GetType("MoreCitizenInstances.HighPedestrianSave",true).GetMethod("ClearPending",All).Invoke(null,null);
        session = Activator.CreateInstance(session.GetType(),true);
        bound.SetValue(null,session);
        extension.OnLoadData();
        loading.GetMethod("BindHighPool",All).Invoke(null,null);
        high = HighPool(session);
        Check((bool)Call(high,"OwnsCitizen",owner), "save restored to replacement city session");
        sidewalk.m_setCitizenFlags = CitizenInstance.Flags.Underground;
        Step(high,sim,ref frame,8);
        object restoredView = HighView(high,65537u);
        Vector3 restoredPosition = (Vector3)restoredView.GetType().GetField("Position",All).GetValue(restoredView);
        Check(Math.Abs(restoredPosition.x - mid.x) < 0.001f && activePaths.Count == 1,
            "restored in-flight walker resumed from saved position with a fresh path");
        Check((CitizenInstance.Flags)restoredView.GetType().GetField("CollisionFlags",All).GetValue(restoredView) ==
            CitizenInstance.Flags.Underground, "restored in-flight walker keeps its lane layer while waiting for a fresh path");
        sidewalk.m_setCitizenFlags = CitizenInstance.Flags.None;
        Console.WriteLine("PASS: an in-flight high walker restores its current lane layer before the replacement path is ready.");
        Step(high,sim,ref frame,512);
        Check((HighPosition(high,65537u) - target).sqrMagnitude <= 0.02f &&
            ResultText(high.GetType().GetField("RouteResult",All).GetValue(high)).Contains("抵达") &&
            paths.m_pathUnits.ItemCount() == 1, "high walk arrived and released path after save/load");

        failedWorker = true;
        Call(session,"Walk",chosen,start);
        Step(high,sim,ref frame,8);
        failedWorker = false;
        Check(ResultText(high.GetType().GetField("RouteResult",All).GetValue(high)).Contains("失败") &&
            activePaths.Count == 0 && (HighPosition(high,65537u) - target).sqrMagnitude < 0.02f,
            "failed path response preserves resident");
        Call(session,"Walk",chosen,start);
        Check(activePaths.Count == 1, "pending path to clean on delete");
        int releases = ReleasedPaths.Count;
        mod.GetType("MoreCitizenInstances.TmpeRecoveryCompatibility").GetMethod("AfterReset",All).Invoke(null,null);
        Check(ReleasedPaths.Count == releases, "TM:PE callback leaves path mutation to the simulation step");
        Step(high,sim,ref frame,8);
        Check(ReleasedPaths.Count == releases + 1 && activePaths.Count == 1 &&
            (bool)Call(high,"OwnsCitizen",owner) && cm.m_citizens.m_buffer[original].m_instance == 1,
            "recovery releases one pending high path and requests a fresh path with the same owner");
        Console.WriteLine("PASS: TM:PE recovery callback requeues a pending high path once on the simulation thread and preserves the native instance.");
        Check(ResultText(Call(session,"Delete",chosen)).Contains("验证释放") && activePaths.Count == 0 &&
            cm.m_citizens.m_buffer[owner].m_flags == 0 && cm.m_instanceCount == 1 && cm.m_citizenGrid[cell] == 1,
            "high delete releases pending path and preserves true low ID");
        object replacement = Selection(Call(session,"Spawn",start,65537u));
        Check(Owner(replacement) != owner, "new high owner");
        Call(session,"Delete",chosen);
        Call(high,"RemoveFromResidentPanel",chosen);
        Check((bool)Call(high,"IsCurrent",replacement) && cm.m_citizens.m_buffer[original].m_instance == 1, "stale high selection cannot release the replacement or legacy record");
        Check(PanelSelection(mod,session,original) == null, "the native panel operation falls through for a native owner");
        object panelSelection = PanelSelection(mod,session,Owner(replacement));
        Check(panelSelection != null && Owner(panelSelection) == Owner(replacement) &&
            (bool)Call(high,"IsCurrent",panelSelection), "resident panel resolves the high instance using the full citizen identity");
        Call(session,"Walk",replacement,target);
        Check(activePaths.Count == 1, "panel removal has a high path to release");
        Check(ResultText(Call(high,"RemoveFromResidentPanel",panelSelection)).Contains("验证释放") && activePaths.Count == 0 &&
            cm.m_citizens.m_buffer[Owner(replacement)].m_flags == 0 && cm.m_citizens.m_buffer[original].m_instance == 1,
            "panel removes the manual citizen and path without aliasing the native slot");
        Console.WriteLine("PASS: TM:PE panel resolves full-width high ownership, releases the manual citizen and path, preserves the low alias and rejects stale selections.");
        RealCommute(mod,session,cm,sim,ref frame);
        Call(session,"Delete",native);
        Check(paths.m_pathUnits.ItemCount() == 1 && activePaths.Count == 0 &&
            cm.m_citizens.ItemCount() == 1 && cm.m_instances.ItemCount() == 1 && cm.m_citizenGrid[cell] == 0,
            "no leaked citizens, instance slots, grid nodes or path leases");
        Console.WriteLine("PASS: actual high spawn/walk/delete at 65537 alongside low 1, native duplicate guard, ready/failed PathUnit, frame stepping to arrival over real lane, save callback/reload into new session mid-route, stale selection and exact reuse, no leaked path/citizen/grid entries.");
    }
    private static object HighPool(object session) { return session.GetType().GetField("High",All).GetValue(session); }
    private static uint Owner(object selection) { return (uint)selection.GetType().GetField("CitizenId",All).GetValue(selection); }
    private static object PanelSelection(Assembly mod, object session, uint citizen)
    {
        InstanceID id = InstanceID.Empty;
        id.Citizen = citizen;
        object[] args = { session, id, null };
        var type = mod.GetType("MoreCitizenInstances.TmpeRecoveryCompatibility",true);
        return (bool)type.GetMethod("TryGetPanelSelection",All).Invoke(null,args) ? args[2] : null;
    }
    private static object LatestNatural(object pool)
    {
        object[] args = { null };
        return (bool)Call(pool,"TryGetLatestNatural",args) ? args[0] : null;
    }

    private static void ManualNativeLifecycle(Type hooks, object session, CitizenManager cm, object selection, uint highOwner)
    {
        uint owner = Owner(selection);
        const ushort id = 1;
        MethodInfo residentUpdate = hooks.GetMethod("AllowResidentUpdate",All);
        MethodInfo locationUpdate = hooks.GetMethod("AllowLocationUpdate",All);
        Check(!(bool)residentUpdate.Invoke(null,new object[]{owner}) &&
            !(bool)locationUpdate.Invoke(null,new object[]{owner}) &&
            (bool)residentUpdate.Invoke(null,new object[]{800u}) &&
            (bool)locationUpdate.Invoke(null,new object[]{800u}), "only registered tests bypass native resident maintenance");
        MethodInfo status = hooks.GetMethod("HighCommuterStatus",All);
        foreach (uint citizen in new uint[]{owner,highOwner})
        {
            object[] args = { citizen, cm.m_citizens.m_buffer[citizen], InstanceID.Empty, null };
            Check(!(bool)status.Invoke(null,args) && ((string)args[3]).Contains("等待指定目的地"), "idle test status for both pools");
        }

        Type instanceRef = typeof(CitizenInstance).MakeByRefType();
        MethodInfo step = typeof(HumanAI).GetMethod("SimulationStep",All,null,new[]{typeof(ushort),instanceRef,typeof(Vector3)},null);
        MethodInfo protectedStep = Patched(step,hooks.GetMethod("AllowNativeTestStep",All),null);
        for (int i = 0; i < 32; ++i)
        {
            object[] args = { resident.m_citizenAI, id, cm.m_instances.m_buffer[id], Vector3.zero };
            protectedStep.Invoke(null,args);
            Check(((CitizenInstance)args[2]).m_citizen == owner && cm.m_citizens.m_buffer[owner].m_instance == id,
                "shipped idle AI cannot release the manual native walker");
        }

        foreach (string hook in new string[]{"KeepFailedNativeTest","KeepArrivedNativeTest"})
        {
            Call(session,"Walk",selection,new Vector3(51,0,0));
            uint path = cm.m_instances.m_buffer[id].m_path;
            object[] moving = { id, cm.m_instances.m_buffer[id] };
            Check(path != 0 && (bool)hooks.GetMethod("AllowNativeTestStep",All).Invoke(null,moving), "manual native walk runs the ordinary movement step");
            object[] args = hook == "KeepFailedNativeTest"
                ? moving : new object[]{ id, cm.m_instances.m_buffer[id], false };
            Check(!(bool)hooks.GetMethod(hook,All).Invoke(null,args) && cm.m_citizens.m_buffer[owner].m_instance == id &&
                cm.m_instances.m_buffer[id].m_path == 0 && !activePaths.Contains(path) &&
                (args.Length != 3 || (bool)args[2]), "manual native end of walk preserves resident and releases the path");
        }
        Console.WriteLine("PASS: generated low walker stays selectable across native idle steps, native arrival and path failure; both pools report a waiting test walker.");
    }
    private static Vector3 HighPosition(object high, uint id)
    {
        object view = HighView(high,id);
        return (Vector3)view.GetType().GetField("Position",All).GetValue(view);
    }
    private static object HighView(object high, uint id)
    {
        object[] args = { id, null };
        Check((bool)high.GetType().GetMethod("TryGetView",All).Invoke(high,args), "visible high record");
        return args[1];
    }

    private static void CrowdParity(Type collision, object session, object high, CitizenManager cm, uint original)
    {
        MethodInfo getView = high.GetType().GetMethod("TryGetView", All);
        object[] viewArgs = {65537u,null};
        Check((bool)getView.Invoke(high,viewArgs), "high collision subject exists");
        object view = viewArgs[1];
        MethodInfo calculate = collision.GetMethod("PushForHigh",All);
        Vector3 start = new Vector3(1,0,0), stride = new Vector3(2,0,0);
        var path = new Segment3(start, start + stride * 2f);
        CitizenInstance[] low = cm.m_instances.m_buffer;
        Vector3 otherPosition = new Vector3(3,0,0);
        low[1].SetLastFrameData(new CitizenInstance.Frame { m_position = otherPosition });
        Vector3 expected = NativeImpulse(path, low[1]);
        object[] query = {high,view,start,stride,0u};
        Vector3 mixed = (Vector3)calculate.Invoke(null,query);
        Check((mixed - expected).sqrMagnitude < 0.000001f && low[1].m_citizen == original &&
            low[1].GetLastFrameData().m_position.x == 3f, "high-to-low impulse matches native pair with aliasing IDs untouched");

        low[1].SetLastFrameData(new CitizenInstance.Frame { m_position = new Vector3(3,4,0) });
        Check(((Vector3)calculate.Invoke(null,query)).sqrMagnitude == 0f, "height and full-width self exclusion avoid false push");
        object peer = Selection(Call(session,"Spawn",otherPosition,65538u));
        Vector3 samePool = (Vector3)calculate.Invoke(null,query);
        Check((samePool - expected).sqrMagnitude < 0.000001f, "high-to-high impulse matches the same native pair");
        view.GetType().GetField("CollisionFlags",All).SetValue(view,CitizenInstance.Flags.Underground);
        Check(((Vector3)calculate.Invoke(null,query)).sqrMagnitude == 0f, "separate underground layer excludes the high neighbor");
        view.GetType().GetField("CollisionFlags",All).SetValue(view,CitizenInstance.Flags.Transition | CitizenInstance.Flags.Underground);
        Check(((Vector3)calculate.Invoke(null,query) - expected).sqrMagnitude < 0.000001f, "transition allows the overlapping surface neighbor");
        Call(session,"Delete",peer);
        Console.WriteLine("PASS: high-to-low and high-to-high impulses match the native pair, with height, layer, self and ID separation.");
        view.GetType().GetField("CollisionFlags",All).SetValue(view,CitizenInstance.Flags.None);
        VehiclePushParity(calculate, query, path);
    }

    private static Vector3 NativeImpulse(Segment3 path, object obstacle)
    {
        MethodInfo pair = typeof(CitizenAI).GetMethod("CheckCollisions",All,null, new Type[]{
            typeof(ushort),typeof(CitizenInstance).MakeByRefType(),typeof(Segment3),typeof(Vector3),typeof(Vector3),
            typeof(ushort),obstacle.GetType().MakeByRefType(),typeof(Vector3).MakeByRefType(),typeof(float).MakeByRefType()},null);
        object[] native = {(ushort)23,new CitizenInstance(),path,path.Min() - new Vector3(0.4f,0f,0.4f),
            path.Max() + new Vector3(0.4f,1.8f,0.4f),(ushort)1,obstacle,Vector3.zero,0f};
        pair.Invoke(resident.m_citizenAI,native);
        float divider = (float)native[8];
        Check(divider > 0.01f && ((Vector3)native[7]).sqrMagnitude > 0f, "native comparison scene produces an impulse");
        return Vector3.ClampMagnitude((Vector3)native[7] / divider, 3.6f) * 0.25f;
    }

    private static void VehiclePushParity(MethodInfo calculate, object[] query, Segment3 path)
    {
        VehicleManager world = World<VehicleManager>();
        const int size = VehicleManager.VEHICLEGRID_RESOLUTION;
        int cell = (size / 2) * size + size / 2;
        world.m_vehicleGrid = new ushort[size * size];
        world.m_parkedGrid = new ushort[size * size];
        world.m_vehicles = new Array16<Vehicle>(16);
        world.m_parkedVehicles = new Array16<VehicleParked>(16);
        crowdVehicle = Empty<VehicleInfo>();
        crowdVehicle.m_vehicleType = VehicleInfo.VehicleType.Car;
        crowdVehicle.m_generatedInfo = Empty<VehicleInfoGen>();
        crowdVehicle.m_generatedInfo.m_size = new Vector3(2f,2f,4f);
        var moving = new Vehicle {m_flags = Vehicle.Flags.Created | Vehicle.Flags.Spawned, m_infoIndex = 8,
            m_segment = new Segment3(new Vector3(2f,0,0.45f),new Vector3(4f,0,0.45f)),
            m_targetPos1 = new Vector4(4f,0,0.45f,0)};
        world.m_vehicles.m_buffer[1] = moving;
        world.m_vehicleGrid[cell] = 1;
        Vector3 expected = NativeImpulse(path, moving);
        Check(((Vector3)calculate.Invoke(null,query) - expected).sqrMagnitude < 0.000001f &&
            world.m_vehicles.m_buffer[1].m_flags == moving.m_flags, "high stride matches the shipped moving vehicle pair");
        crowdVehicle.m_vehicleType = VehicleInfo.VehicleType.Bicycle;
        Check(((Vector3)calculate.Invoke(null,query)).sqrMagnitude == 0f, "native moving vehicle solver excludes bicycles");
        crowdVehicle.m_vehicleType = VehicleInfo.VehicleType.Car;
        world.m_vehicles.m_buffer[1].m_flags |= Vehicle.Flags.Underground;
        Check(((Vector3)calculate.Invoke(null,query)).sqrMagnitude == 0f, "native moving vehicle solver excludes mismatched layers");
        world.m_vehicleGrid[cell] = 0;

        var parked = new VehicleParked {m_flags = (ushort)VehicleParked.Flags.Created, m_infoIndex = 8,
            m_position = new Vector3(3f,0,0.65f), m_rotation = Quaternion.identity};
        world.m_parkedVehicles.m_buffer[1] = parked;
        world.m_parkedGrid[cell] = 1;
        expected = NativeImpulse(path, parked);
        Check(((Vector3)calculate.Invoke(null,query) - expected).sqrMagnitude < 0.000001f &&
            world.m_parkedVehicles.m_buffer[1].m_position == parked.m_position, "high stride matches the shipped parked vehicle pair");
        world.m_parkedGrid[cell] = 0;
        crowdVehicle = null;
        Console.WriteLine("PASS: high walking uses original moving and parked vehicle impulses, layer separation and bicycle rules.");
    }
    private static void Step(object high, SimulationManager sim, ref uint frame, int frames)
    {
        for (int i=0; i<frames; i++)
        {
            typeof(SimulationManager).GetField("m_currentFrameIndex",All).SetValue(sim,frame);
            Call(high,"Step",frame++);
        }
    }

    private static void RealCommute(Assembly mod,object session,CitizenManager cm,SimulationManager sim,ref uint frame)
    {
        var occupied = new List<ushort>();
        ushort slot;
        while (cm.m_instances.CreateItem(out slot)) occupied.Add(slot);
        BuildingManager buildings = World<BuildingManager>();
        buildings.m_buildings = new Array16<Building>(16);
        buildings.m_buildings.m_buffer[5].m_flags = buildings.m_buildings.m_buffer[7].m_flags = Building.Flags.Active | Building.Flags.Created;
        buildings.m_buildings.m_buffer[5].m_position = new Vector3(1,0,0);
        buildings.m_buildings.m_buffer[7].m_position = new Vector3(51,0,0);
        uint owner;
        Check(cm.CreateCitizen(out owner,120,0,ref sim.m_randomizer),"native resident created");
        Citizen[] people = cm.m_citizens.m_buffer;
        people[owner].m_homeBuilding = 5;
        people[owner].m_workBuilding = 7;
        people[owner].CurrentLocation = Citizen.Location.Work;
        MethodInfo start = typeof(HumanAI).GetMethod("StartMoving",All,null,new Type[] {typeof(uint),typeof(Citizen).MakeByRefType(),typeof(ushort),typeof(ushort)},null);
        MethodInfo expanded = Patched(start, null, mod.GetType("MoreCitizenInstances.OverflowHooks",true).GetMethod("AddOverflowBranch",All));
        // Call Harmony's actual generated IL body directly so this test does not detour a copied game binary.
        object[] args = {resident.m_citizenAI,owner, people[owner], (ushort)7, (ushort)5};
        Check((bool)expanded.Invoke(null,args) && people[owner].CurrentLocation == Citizen.Location.Moving &&
            people[owner].m_instance == 0 && (bool)Call(HighPool(session),"OwnsCitizen",owner), "full native allocator waits without choosing a travel mode");
        Step(HighPool(session),sim,ref frame,8);
        Check(people[owner].CurrentLocation == Citizen.Location.Moving && (bool)Call(HighPool(session),"OwnsCitizen",owner) &&
            people[owner].m_instance == 0 && activePaths.Count == 0, "resident waits at the source without starting a forced walking path");
        object recentPool = HighPool(session);
        Check(Owner(LatestNatural(recentPool)) == owner, "natural locator sees the live departure wait");
        uint newer;
        Check(cm.CreateCitizen(out newer,120,0,ref sim.m_randomizer), "second natural resident created");
        people[newer].m_homeBuilding = 5;
        people[newer].m_workBuilding = 7;
        Check((bool)Call(recentPool,"TryStartTrip",newer,(ushort)7,(ushort)5,new Vector3(51,0,0),new Vector3(1,0,0)),
            "second resident naturally enters high pool");
        object newest = LatestNatural(recentPool);
        Check(Owner(newest) == newer, "natural locator uses creation order");
        var savedPool = Activator.CreateInstance(recentPool.GetType(),true);
        Call(savedPool,"Restore",Call(recentPool,"Save"));
        Step(savedPool,sim,ref frame,8);
        Check(Owner(LatestNatural(savedPool)) == newer, "natural order survives a saved city session");
        Check(ResultText(Call(recentPool,"RemoveFromResidentPanel",PanelSelection(mod,session,newer))).Contains("保留市民记录") &&
            people[newer].CurrentLocation == Citizen.Location.Work && (people[newer].m_flags & Citizen.Flags.Created) != 0 &&
            people[newer].m_instance == 0 && !(bool)Call(recentPool,"OwnsCitizen",newer),
            "panel cancels the natural trip and preserves its citizen at the source");
        people[newer].m_homeBuilding = people[newer].m_workBuilding = 0;
        cm.ReleaseCitizen(newer);
        Check(Owner(LatestNatural(recentPool)) == owner, "locator skips removed newer resident");
        Console.WriteLine("PASS: removing a naturally diverted high instance from the resident panel cancels the trip and preserves the resident.");
        Console.WriteLine("PASS: latest natural high resident excludes manual walkers, survives save order, and falls back after removal.");
        object waitingRows = mod.GetType("MoreCitizenInstances.HighPedestrianCodec").GetMethod("Decode",All)
            .Invoke(null,new object[]{Call(HighPool(session),"Save")});
        object waiting = ((Array)waitingRows).GetValue(0);
        Check((bool)waiting.GetType().GetField("WaitingForNative",All).GetValue(waiting) &&
            (bool)waiting.GetType().GetField("NativeWaitAtSource",All).GetValue(waiting), "the save preserves the departure wait");
        ushort freeSlot = occupied[occupied.Count - 1];
        occupied.RemoveAt(occupied.Count - 1);
        cm.m_instances.ReleaseItem(freeSlot);
        failCommuteSource = true;
        Step(HighPool(session),sim,ref frame,264);
        failCommuteSource = false;
        Check(people[owner].m_instance == 0 && cm.m_instances.ItemCount() == 65535 &&
            (bool)Call(HighPool(session),"OwnsCitizen",owner), "native setup failure restores high ownership and returns the raw slot: " +
            mod.GetType("MoreCitizenInstances.Diagnostics").GetMethod("EventSnapshot",All).Invoke(null,null));
        Step(HighPool(session),sim,ref frame,264);
        Check(people[owner].m_instance == freeSlot && people[owner].CurrentLocation == Citizen.Location.Moving &&
            cm.m_instances.m_buffer[freeSlot].m_citizen == owner && !(bool)Call(HighPool(session),"OwnsCitizen",owner),
            "freed slot lets the same citizen restart via the original allocator and retires the high record: " +
            freeSlot + "/" + people[owner].m_instance + " " + people[owner].CurrentLocation + " " +
            mod.GetType("MoreCitizenInstances.Diagnostics").GetMethod("EventSnapshot",All).Invoke(null,null));
        uint walkingPath;
        Check(EnqueueRoute(out walkingPath, 100u, new PathUnit.Position { m_segment = 1, m_offset = 1 },
            NetInfo.LaneType.Pedestrian, VehicleInfo.VehicleType.None), "native final walk path prepared");
        PrepareFinalWalk(ref cm.m_instances.m_buffer[freeSlot], walkingPath);
        object pool = HighPool(session);
        cm.m_instances.m_buffer[freeSlot].m_flags |= CitizenInstance.Flags.WaitingTransport;
        Check(!(bool)Call(pool, "TryAdoptNative", cm, freeSlot, cm.m_instances.m_buffer[freeSlot]),
            "waiting passenger retains the native instance and chain");
        cm.m_instances.m_buffer[freeSlot].m_flags &= ~CitizenInstance.Flags.WaitingTransport;
        sidewalk.m_lanes[0].m_laneType = NetInfo.LaneType.TransportVehicle;
        Check(!(bool)Call(pool, "TryAdoptNative", cm, freeSlot, cm.m_instances.m_buffer[freeSlot]) &&
            people[owner].m_instance == freeSlot && activePaths.Contains(walkingPath),
            "remaining transport lane stays native without releasing the path");
        sidewalk.m_lanes[0].m_laneType = NetInfo.LaneType.Pedestrian;
        NetManager network = Singleton<NetManager>.instance;
        network.m_segments.m_buffer[1].m_flags |= NetSegment.Flags.Collapsed;
        Check(!(bool)Call(pool, "TryAdoptNative", cm, freeSlot, cm.m_instances.m_buffer[freeSlot]) &&
            people[owner].m_instance == freeSlot && activePaths.Contains(walkingPath),
            "handoff rejects a collapsed route without consuming the caller's slot or path");
        network.m_segments.m_buffer[1].m_flags &= ~NetSegment.Flags.Collapsed;
        Check((bool)Call(pool, "TryAdoptNative", cm, freeSlot, cm.m_instances.m_buffer[freeSlot]) &&
            people[owner].m_instance == 0 && (bool)Call(pool, "OwnsCitizen", owner) &&
            !activePaths.Contains(walkingPath), "committed final walk frees the original slot and its path");
        Step(pool,sim,ref frame,512);
        Check(people[owner].CurrentLocation == Citizen.Location.Home && !(bool)Call(pool,"OwnsCitizen",owner),
            "adopted final walk arrives at the original destination");
        people[owner].m_homeBuilding = people[owner].m_workBuilding = 0;
        cm.ReleaseCitizen(owner);
        foreach (ushort id in occupied) cm.m_instances.ReleaseItem(id);
        Console.WriteLine("PASS: real commuter arrival, full-pool handoff wait, queued save state, rollback of failed native setup, retry and original slot allocation. Native scene/path selection supplied.");
        Console.WriteLine("PASS: original waiting passenger stays native; a verified remaining walking path moves into the high pool, releases the native slot and reaches home.");
    }

    private static void PrepareFinalWalk(ref CitizenInstance data, uint path)
    {
        data.m_sourceBuilding = 7;
        data.m_targetBuilding = 5;
        data.m_flags = CitizenInstance.Flags.Created | CitizenInstance.Flags.Character | CitizenInstance.Flags.OnPath;
        data.m_path = path;
        data.m_pathPositionIndex = 0;
        data.SetLastFrameData(new CitizenInstance.Frame { m_position = new Vector3(51, 0, 0) });
    }

    private static MethodInfo Patched(MethodInfo original, MethodInfo prefix, MethodInfo transpiler)
    {
        Type patcher = Assembly.Load("CitiesHarmony.Harmony").GetType("HarmonyLib.MethodPatcher",true);
        var prefixes = new List<MethodInfo>();
        var transpilers = new List<MethodInfo>();
        if (prefix != null) prefixes.Add(prefix);
        if (transpiler != null) transpilers.Add(transpiler);
        object generator = Activator.CreateInstance(patcher,All,null,new object[] {
            original,null,prefixes,new List<MethodInfo>(),transpilers,new List<MethodInfo>(),false },null);
        object[] compiled = { null };
        return (MethodInfo)patcher.GetMethod("CreateReplacement",All).Invoke(generator,compiled);
    }

    private static void Position(CitizenManager cm, ushort id, Vector3 position)
    {
        CitizenInstance.Frame frame = cm.m_instances.m_buffer[id].GetLastFrameData();
        frame.m_position = position;
        cm.m_instances.m_buffer[id].SetLastFrameData(frame);
    }
    private static object Call(object obj, string name, params object[] args) { return obj.GetType().GetMethod(name,All).Invoke(obj,args); }
    private static string ResultText(object obj) { return (string)obj.GetType().GetField("Text",All).GetValue(obj); }
    private static object Selection(object result)
    {
        object value = result.GetType().GetField("Selection",All).GetValue(result);
        if (value == null) throw new InvalidOperationException(ResultText(result));
        return value;
    }
    private static void CheckSelectionMissing(object result, string label) { Check(result.GetType().GetField("Selection",All).GetValue(result) == null, label); }
    private static void Check(bool success, string label) { if (!success) throw new InvalidOperationException(label); }
    private static T Empty<T>() { return (T)FormatterServices.GetUninitializedObject(typeof(T)); }
    private static T World<T>() where T : MonoBehaviour
    {
        T value = Empty<T>();
        typeof(Singleton<T>).GetField("sInstance",All).SetValue(null,value);
        return value;
    }

    // Models a competing allocator changing only the incoming exact-ID randomizer.
    public static void NativeAllocatorInput(ref Randomizer randomizer)
    {
        if (redirectNativeId) randomizer = default(Randomizer);
    }
    public static NetInfo SidewalkPrefab() { return sidewalk; }
    public static CitizenInfo ResidentPrefab() { return noPrefab ? null : resident; }
    private static bool failCommuteSource;
    public static void SetCommuteSource(ushort sourceBuilding)
    {
        if (failCommuteSource && sourceBuilding != 0) throw new InvalidOperationException("Supplied native source setup failure");
    }
    public static CitizenInfo InstancePrefab() { return resident; }
    public static VehicleInfo CrowdVehiclePrefab() { return crowdVehicle; }
    private static PropInfo placedProp;
    private static TreeInfo placedTree;
    public static PropInfo PlacedPropPrefab() { return placedProp; }
    public static TreeInfo PlacedTreePrefab() { return placedTree; }
    public static Vector3 PlacedPropPosition() { return Vector3.zero; }
    public static void RoadNodeState(ref NetNode nodeData, out NetNode.FlagsLong flags, out Color color)
    {
        flags = nodeData.flags;
        color = Color.white;
    }

    public static BuildingInfo NodeBuildingPrefab() { return nodeBuilding; }

    public static object AdaptiveMetadata() { return adaptiveMetadata; }
    public static bool AdaptiveTrackVisible() { return adaptiveTrackVisible; }
    public static object AdaptiveLaneMetadata(NetLaneProps.Prop prop) { return prop == adaptiveLaneProp ? adaptiveLaneMetadata : null; }

    private static void AdaptiveRoadPropStep(Assembly mod, NetManager net)
    {
        if (AdaptiveFixture == null) { Console.WriteLine("SKIP: reviewed Adaptive Roads build unavailable for node obstacle integration."); return; }
        Type type = AdaptiveFixture.GetType("AdaptiveRoads.Manager.NetworkExtensionManager", true);
        object manager = FormatterServices.GetUninitializedObject(type);
        FieldInfo singleton = type.GetField("instance_",All);
        Array nodes = FixtureArray(manager, "NodeBuffer", 4);
        FixtureArray(manager, "LaneBuffer", 4);
        Array segments = FixtureArray(manager, "SegmentBuffer", 4);
        object source = segments.GetValue(1);
        SetField(source, "SegmentID", (ushort)1);
        segments.SetValue(source, 1);
        FixtureArray(manager, "SegmentEndBuffer", 8);
        object node = nodes.GetValue(1);
        SetField(node, "NodeID", (ushort)1);
        Array transitions = FixtureArray(node, "transitions_", 1);
        object transition = transitions.GetValue(0);
        SetField(transition, "NodeID", (ushort)1);
        SetField(transition, "LaneIDSource", 1u);
        SetField(transition, "LaneIDTarget", 2u);
        object outline = GetField(transition, "OutLine");
        SetField(outline, "Center", new Bezier3 {a = Vector3.zero, d = Vector3.right});
        SetField(transition, "OutLine", outline);
        object shape = GetField(transition, "RenderData");
        SetField(shape, "Length", 20f);
        SetField(transition, "RenderData", shape);
        Array positions = FixtureArray(transition, "PropRenderDatas", 4);
        for (int i = 0; i < positions.Length; i++)
        {
            object pos = positions.GetValue(i);
            SetField(pos, "Position", new Vector3(127.5f + 10f * i, i == 2 ? 8f : 0f, 0f));
            positions.SetValue(pos, i);
        }
        transitions.SetValue(transition, 0);
        nodes.SetValue(node, 1);
        adaptiveMetadata = FormatterServices.GetUninitializedObject(AdaptiveFixture.GetType("AdaptiveRoads.Manager.NetInfoExtionsion+Net", true));
        SetField(adaptiveMetadata, "TrackLaneCount", 1);
        Array tracks = FixtureArray(adaptiveMetadata, "Tracks", 1);
        object track = FormatterServices.GetUninitializedObject(tracks.GetType().GetElementType());
        tracks.SetValue(track, 0);
        Array props = FixtureArray(track, "Props", 3);
        Type specType = props.GetType().GetElementType();
        object conditional = FormatterServices.GetUninitializedObject(specType);
        SetField(conditional, "m_finalProp", placedProp);
        SetField(conditional, "m_repeatDistance", 10f);
        SetField(conditional, "m_probability", 100);
        object conditions = GetField(conditional, "NodeFlags");
        FieldInfo required = conditions.GetType().GetField("Required",All);
        object custom = Enum.Parse(required.FieldType, "Custom0");
        required.SetValue(conditions, custom);
        SetField(conditional, "NodeFlags", conditions);
        props.SetValue(conditional, 0);
        object visible = FormatterServices.GetUninitializedObject(specType);
        SetField(visible, "m_finalProp", placedProp);
        SetField(visible, "m_probability", 100);
        props.SetValue(visible, 1);
        object tree = FormatterServices.GetUninitializedObject(specType);
        SetField(tree, "m_finalTree", placedTree);
        SetField(tree, "m_probability", 100);
        props.SetValue(tree, 2);

        net.m_segments.m_buffer[1].m_startNode = net.m_segments.m_buffer[2].m_endNode = 1;
        net.m_segments.m_buffer[1].m_endNode = 2;
        net.m_segments.m_buffer[2].m_flags = NetSegment.Flags.Created;
        net.m_lanes.m_buffer[1].m_segment = 1;
        net.m_lanes.m_buffer[2].m_segment = 2;
        adaptiveTrackVisible = true;
        singleton.SetValue(null, manager);
        Type readerType = mod.GetType("MoreCitizenInstances.AdaptiveRoadObstacles+Reader",true);
        object reader = Activator.CreateInstance(readerType, All, null, new object[]{AdaptiveFixture}, null);
        var collect = (RoadObstacleApi.Provider)Delegate.CreateDelegate(typeof(RoadObstacleApi.Provider), reader,
            readerType.GetMethod("Collect",All));
        Type roads = mod.GetType("MoreCitizenInstances.RoadPropAvoidance",true);
        MethodInfo find = mod.GetType("MoreCitizenInstances.BuildingPropAvoidance",true).GetMethod("FindStep",All);
        object[] args = {(ushort)0,(ushort)0,(ushort)7,new Vector3(126,0,0),new Vector3(129,0,0),
            new Vector3(3,0,0),0f,Vector3.zero,Activator.CreateInstance(roads,true),(ushort)1,(ushort)1,160u};
        using (RoadObstacleApi.Register("Adaptive fixture", collect))
        {
            Check(CustomRoadStep(find, args, 127.5f, 0f) && CustomRoadStep(find, args, 137.5f, 0f),
                "adaptive node flags hide both conditional copies");
            Check(!CustomRoadStep(find, args, 147.5f, 8f) && CustomRoadStep(find, args, 147.5f, 0f) &&
                !CustomRoadStep(find, args, 157.5f, 0f), "remaining cached slots retain their positions, layers and tree geometry");
            SetField(node, "m_flags", custom);
            nodes.SetValue(node, 1);
            RoadObstacleApi.Invalidate();
            Check(!CustomRoadStep(find, args, 127.5f, 0f) && !CustomRoadStep(find, args, 137.5f, 0f),
                "real Adaptive Roads flag rule enables both copies");
            adaptiveTrackVisible = false;
            RoadObstacleApi.Invalidate();
            Check(CustomRoadStep(find, args, 147.5f, 8f), "disabled track contributes no obstacle");
        }
        AdaptiveLanePropStep(mod, net, nodes, node, custom, manager, find, args);
        singleton.SetValue(null, null);
        adaptiveMetadata = null;
        net.m_segments.m_buffer[1].m_startNode = net.m_segments.m_buffer[1].m_endNode = 0;
        net.m_segments.m_buffer[2] = default(NetSegment);
        net.m_lanes.m_buffer[1].m_segment = 0;
        net.m_lanes.m_buffer[2] = default(NetLane);
        Console.WriteLine("PASS: real Adaptive Roads node-prop conditions, cached repeat slots and height, tree collision and hidden track exclusion (scene metadata supplied).");
    }

    private static void AdaptiveLanePropStep(Assembly mod, NetManager net, Array nodes, object node, object custom,
        object manager, MethodInfo find, object[] args)
    {
        SetField(node, "m_flags", Enum.ToObject(custom.GetType(), 0));
        nodes.SetValue(node, 1);
        adaptiveLaneProp = new FixtureExtendedProp {m_finalProp = placedProp, m_probability = 100,
            m_colorMode = (NetLaneProps.ColorMode)1};
        Type type = AdaptiveFixture.GetType("AdaptiveRoads.Manager.NetInfoExtionsion+LaneProp",true);
        adaptiveLaneMetadata = FormatterServices.GetUninitializedObject(type);
        object startFlags = GetField(adaptiveLaneMetadata, "StartNodeFlags");
        SetField(startFlags, "Required", custom);
        SetField(adaptiveLaneMetadata, "StartNodeFlags", startFlags);
        var props = Empty<NetLaneProps>();
        props.m_props = new NetLaneProps.Prop[]{adaptiveLaneProp};
        sidewalk.m_lanes[0].m_finalDirection = NetInfo.Direction.Forward;
        sidewalk.m_lanes[0].m_laneProps = props;
        sidewalk.m_segments = new NetInfo.Segment[1];
        sidewalk.m_netAI = Empty<RoadAI>();
        FieldInfo binding = mod.GetType("MoreCitizenInstances.AdaptiveRoadObstacles",true).GetField("LaneRules",All);
        Type rules = binding.FieldType;
        binding.SetValue(null, Activator.CreateInstance(rules,All,null,new object[]{AdaptiveFixture},null));
        try
        {
            RoadObstacleApi.Invalidate();
            Check(CustomRoadStep(find, args, 127.5f, 0f), "extended lane rule hides the ordinary generated prop");
            SetField(node, "m_flags", custom);
            nodes.SetValue(node, 1);
            RoadObstacleApi.Invalidate();
            Check(!CustomRoadStep(find, args, 127.5f, 0f), "real lane state and flag rule expose the ordinary prop");
            adaptiveLaneProp.m_probability = 50;
            var native = new Randomizer(1);
            bool nativeAllowed = native.Int32(100u) < 50;
            int alternate = 2;
            for (; alternate < 128; alternate++)
            {
                var adaptive = new Randomizer(alternate);
                if ((adaptive.Int32(100u) < 50) != nativeAllowed) break;
            }
            Check(alternate < 128, "fixture found an alternate seed with opposite spawn probability");
            SetField(adaptiveLaneMetadata, "SeedIndex", alternate);
            RoadObstacleApi.Invalidate();
            Check(CustomRoadStep(find, args, 127.5f, 0f) == nativeAllowed, "extended seed controls the ordinary prop outcome");
            Console.WriteLine("PASS: real Adaptive Roads lane rule and state, custom node flag visibility, and alternate deterministic seed.");
            AdaptiveLanePlacement(net, manager, props, find, args);
        }
        finally
        {
            binding.SetValue(null,null);
            adaptiveLaneProp = null;
            adaptiveLaneMetadata = null;
            sidewalk.m_lanes[0].m_laneProps = null;
            sidewalk.m_segments = null;
            sidewalk.m_netAI = null;
        }
    }

    private static void AdaptiveLanePlacement(NetManager net, object manager, NetLaneProps props, MethodInfo find, object[] args)
    {
        NetLane saved = net.m_lanes.m_buffer[1];
        NetNode.Flags nodeFlags = net.m_nodes.m_buffer[1].m_flags;
        try
        {
            net.m_lanes.m_buffer[1].m_length = 20f;
            net.m_lanes.m_buffer[1].m_bezier = new Bezier3 {a = new Vector3(100,0,0), b = new Vector3(100 + 20f/3,0,0),
                c = new Vector3(100 + 40f/3,0,0), d = new Vector3(120,0,0)};
            net.m_nodes.m_buffer[1].m_flags |= NetNode.Flags.Junction;
            SetField(adaptiveLaneMetadata, "SeedIndex", 0);
            SetField(adaptiveLaneMetadata, "JunctionDistance", 8f);
            SetField(adaptiveLaneMetadata, "Catenary", true);
            adaptiveLaneProp.m_probability = 100;
            adaptiveLaneProp.m_repeatDistance = 5f;
            adaptiveLaneProp.m_segmentOffset = 0.1f;
            SetField(adaptiveMetadata, "CatenaryHeight", 4f);
            var extSegments = (Array)GetField(manager, "SegmentBuffer");
            object source = extSegments.GetValue(1);
            SetField(source, "NetInfoExt", adaptiveMetadata);
            extSegments.SetValue(source, 1);
            var ends = (Array)GetField(manager, "SegmentEndBuffer");
            for (int i = 2; i < 4; i++)
            {
                object end = ends.GetValue(i);
                SetField(end, "Angle0", (i == 2 ? 1f : -1f) * Mathf.PI / 6f);
                ends.SetValue(end, i);
            }
            RoadObstacleApi.Invalidate();
            const float first = 106.5f + 14.5f / 6f;
            Check(CustomRoadStep(find, args, 103.5f, 0f, 2f) &&
                !CustomRoadStep(find, args, first, 0f, 2f) && CustomRoadStep(find, args, first, 0f, 0f),
                "junction setback remaps the repeat fraction before the offset, and the catenary uses the raw tangent");

            sidewalk.m_segments = new NetInfo.Segment[0];
            props.m_props = new NetLaneProps.Prop[]{adaptiveLaneProp, new NetLaneProps.Prop {
                m_finalProp = placedProp, m_probability = 100, m_colorMode = (NetLaneProps.ColorMode)1}};
            adaptiveSlopeHeight = true;
            RoadObstacleApi.Invalidate();
            Check(!CustomRoadStep(find, args, first, 3.5f, 2f) && CustomRoadStep(find, args, first, 8.9f, 2f) &&
                !CustomRoadStep(find, args, 110f, 18.5f, 0f) && CustomRoadStep(find, args, 110f, 10f, 0f),
                "meshless renderer heights preserve refresh and render slot ordering after the count changes");
        }
        finally
        {
            adaptiveSlopeHeight = false;
            net.m_lanes.m_buffer[1] = saved;
            net.m_nodes.m_buffer[1].m_flags = nodeFlags;
        }
        Console.WriteLine("PASS: actual Adaptive Roads junction setback and catenary displacement, plus original refresh height slots on a meshless road.");
    }

    private static bool CustomRoadStep(MethodInfo find, object[] args, float x, float y)
    {
        return CustomRoadStep(find, args, x, y, 0f);
    }

    private static bool CustomRoadStep(MethodInfo find, object[] args, float x, float y, float z)
    {
        args[3] = new Vector3(x - 1.5f,y,z);
        args[4] = new Vector3(x + 1.5f,y,z);
        return (bool)find.Invoke(null,args);
    }

    private static Array FixtureArray(object row, string field, int count)
    {
        FieldInfo info = row.GetType().GetField(field,All);
        Array values = Array.CreateInstance(info.FieldType.GetElementType(), count);
        info.SetValue(row, values);
        return values;
    }

    private static object GetField(object row, string field) { return row.GetType().GetField(field,All).GetValue(row); }
    private static void SetField(object row, string field, object value) { row.GetType().GetField(field,All).SetValue(row,value); }

    public static float RoadWaterHeight(Vector3 worldPos, bool timeLerp, float waterOffset)
    {
        Check(!timeLerp && waterOffset == 0f, "simulation uses the original water sample options");
        roadWaterSamples++;
        return 17.337f;
    }

    public static float RoadGroundHeight(Vector3 worldPos)
    {
        roadGroundSamples++;
        return adaptiveSlopeHeight ? worldPos.x - 100f : 4.1f;
    }

    private static void GeneratedRoadPropStep(Assembly mod, NetManager net)
    {
        sidewalk.m_netAI = Empty<RoadAI>();
        var streetTree = new NetLaneProps.Prop {m_finalTree = placedTree, m_probability = 100};
        placedTree.m_minRoadScale = placedTree.m_maxRoadScale = 1f;
        var laneProps = Empty<NetLaneProps>();
        laneProps.m_props = new NetLaneProps.Prop[]{streetTree};
        sidewalk.m_lanes[0].m_laneProps = laneProps;
        net.m_segments.m_buffer[1].m_startNode = 1;
        net.m_segments.m_buffer[1].m_endNode = 2;
        Type type = mod.GetType("MoreCitizenInstances.RoadPropAvoidance",true);
        object runtime = Activator.CreateInstance(type, true);
        MethodInfo find = mod.GetType("MoreCitizenInstances.BuildingPropAvoidance",true).GetMethod("FindStep",All);
        object[] args = {(ushort)0,(ushort)0,(ushort)7,new Vector3(126,0,0),new Vector3(129,0,0),
            new Vector3(3,0,0),0f,Vector3.zero,runtime,(ushort)1,(ushort)1,160u};
        Check(!(bool)find.Invoke(null,args), "normal avoidance step sees a generated tree on its current segment");
        streetTree.m_probability = 0;
        net.m_segments.m_buffer[1].m_modifiedIndex++;
        Check((bool)find.Invoke(null,args), "road edit invalidates cached obstacle without waiting for the next frame");
        Console.WriteLine("PASS: generated road tree reaches the normal avoidance step; editing the road invalidates cached geometry.");

        World<TerrainManager>();
        streetTree.m_probability = 100;
        sidewalk.m_segments = new NetInfo.Segment[1];
        var prop = new NetLaneProps.Prop {m_finalProp = placedProp, m_probability = 100,
            m_colorMode = (NetLaneProps.ColorMode)1};
        placedProp.m_hasRenderer = true;
        placedProp.m_requireWaterMap = true;
        laneProps.m_props = new NetLaneProps.Prop[]{prop};
        sidewalk.m_netAI = Empty<RoadBridgeAI>();
        SetLaneHeight(net, 23f);
        net.m_segments.m_buffer[1].m_modifiedIndex++;
        Check(!RoadStep(find, args, 23f) && RoadStep(find, args, 17.34375f) && roadWaterSamples == 0,
            "elevated bridge uses curve height even for a water-mapped prop, without blocking a lower road");
        sidewalk.m_netAI = Empty<RoadTunnelAI>();
        SetLaneHeight(net, -12f);
        net.m_segments.m_buffer[1].m_modifiedIndex++;
        Check(!RoadStep(find, args, -12f) && RoadStep(find, args, 0f) && roadWaterSamples == 0,
            "tunnel obstacles follow their underground path, without blocking the surface");
        sidewalk.m_netAI = Empty<RoadAI>();
        sidewalk.m_segments = new NetInfo.Segment[0];
        net.m_segments.m_buffer[1].m_modifiedIndex++;
        Check(!RoadStep(find, args, 17.34375f) && RoadStep(find, args, 4.09375f) &&
            roadWaterSamples == 1 && roadGroundSamples == 0, "meshless water prop uses the water sample cache");
        var cached = (System.Collections.IList)type.GetMethod("Get",All).Invoke(runtime, new object[]{(ushort)1,160u});
        object wet = cached[0];
        Check(((Vector3)wet.GetType().GetField("Position",All).GetValue(wet)).y == 17.34375f,
            "cached water height is quantized to native 1/64 world units");
        placedProp.m_requireWaterMap = false;
        net.m_segments.m_buffer[1].m_modifiedIndex++;
        Check(!RoadStep(find, args, 4.09375f) && RoadStep(find, args, 17.34375f) &&
            roadWaterSamples == 1 && roadGroundSamples == 1, "meshless normal prop keeps ordinary terrain height");
        var position = (Vector3)type.GetMethod("Position",All).Invoke(null, new object[]{
            net.m_lanes.m_buffer[1].m_bezier, Vector3.zero, 0.5f, false, false, 0f, 0f, null, false });
        Check(Math.Abs(position.y + 12f) < 0.001f, "curve sampling preserves signed heights");
        Console.WriteLine("PASS: bridge deck, underground tunnel, cached water and ground heights reach the same swept collision.");

        laneProps.m_props = new NetLaneProps.Prop[0];
        net.m_segments.m_buffer[1].m_modifiedIndex++;
        var bridge = Empty<RoadBridgeAI>();
        sidewalk.m_netAI = bridge;
        sidewalk.m_segments = new NetInfo.Segment[1];
        BuildingManager manager = World<BuildingManager>();
        manager.m_buildings = new Array16<Building>(16);
        nodeBuilding = Empty<BuildingInfo>();
        nodeBuilding.m_generatedInfo = Empty<BuildingInfoGen>();
        nodeBuilding.m_generatedInfo.m_min = new Vector3(-1,0,-1);
        nodeBuilding.m_generatedInfo.m_max = new Vector3(1,8,1);
        bridge.m_bridgePillarInfo = nodeBuilding;
        manager.m_buildings.m_buffer[3] = new Building {m_flags = Building.Flags.Created, m_infoIndex = 1,
            m_position = new Vector3(127.5f,0f,0f)};
        net.m_nodes.m_buffer[1].m_flags = NetNode.Flags.Created;
        net.m_nodes.m_buffer[1].m_building = 3;
        Check(!RoadStep(find, args, 0f) && RoadStep(find, args, 12f),
            "node-linked pillar is checked even when it is absent from the building grid");
        bridge.m_bridgePillarInfo = null;
        nodeBuilding.m_props = new BuildingInfo.Prop[]{new BuildingInfo.Prop {m_finalProp = placedProp,
            m_fixedHeight = true, m_probability = 100}};
        FieldInfo registry = typeof(PrefabCollection<CitizenInfo>).GetField("m_simulationPrefabs",All);
        object stockRegistry = registry.GetValue(null);
        registry.SetValue(null, FixtureCitizenPrefabs(registry.FieldType, 7));
        try
        {
            Check(!RoadStep(find, args, 0f), "node-linked building props reach native prefab collision outside the grid");
            net.m_nodes.m_buffer[1].m_building = 0;
            Check(RoadStep(find, args, 0f), "node unlink removes its obstacle immediately");
        }
        finally { registry.SetValue(null, stockRegistry); }
        nodeBuilding.m_props = null;
        var elevatedRail = Empty<TrainTrackBridgeAI>();
        elevatedRail.m_bridgePillarInfo = nodeBuilding;
        sidewalk.m_netAI = elevatedRail;
        const int nodeGrid = NetManager.NODEGRID_RESOLUTION;
        net.m_nodeGrid = new ushort[nodeGrid * nodeGrid];
        net.m_nodes.m_buffer[3] = new NetNode {m_position = new Vector3(127.5f,12f,0f),
            m_flags = NetNode.Flags.Created, m_building = 3};
        int nodeCell = nodeGrid * (nodeGrid / 2) + nodeGrid / 2 + 1;
        net.m_nodeGrid[nodeCell] = 3;
        Check(!RoadStep(find, args, 0f) && RoadStep(find, args, 12f),
            "an elevated rail node outside the walking road supplies its pillar at ground level");
        net.m_nodes.m_buffer[3].m_flags |= NetNode.Flags.Deleted;
        Check(RoadStep(find, args, 0f), "node grid no longer obstructs the ground once the bridge node is deleted");
        net.m_nodeGrid = null;
        net.m_nodes.m_buffer[3] = default(NetNode);
        sidewalk.m_netAI = bridge;
        Console.WriteLine("PASS: an unconnected elevated railway pillar is found through the node grid, with vertical isolation and deletion.");
        nodeBuilding = null;
        Console.WriteLine("PASS: node-linked bridge pillars and building props are found outside the building grid and removed after unlink.");

        int providerCalls = 0;
        float customHeight = 3f;
        using (RoadObstacleApi.Register("failing fixture", delegate(ushort road, ushort start, ushort end,
            IList<RoadObstacleApi.Obstacle> obstacles)
        {
            obstacles.Add(new RoadObstacleApi.Obstacle(new Vector3(127.5f,0f,0f), 1f, 5f));
            throw new InvalidOperationException("fixture");
        }))
        using (RoadObstacleApi.Register("node fixture", delegate(ushort road, ushort start, ushort end,
            IList<RoadObstacleApi.Obstacle> obstacles)
        {
            Check(road == 1 && start == 1 && end == 2, "provider receives current segment and node IDs");
            providerCalls++;
            obstacles.Add(new RoadObstacleApi.Obstacle(new Vector3(127.5f,customHeight,0f), 1f, 2f));
            obstacles.Add(new RoadObstacleApi.Obstacle(new Vector3(127.5f,0f,0f), float.PositiveInfinity, 2f));
        }))
        {
            Check(!RoadStep(find, args, 3f) && RoadStep(find, args, 0f) && providerCalls == 1,
                "provider result reaches collision, isolating errors and invalid entries");
            customHeight = 10f;
            RoadObstacleApi.Invalidate();
            Check(RoadStep(find, args, 3f) && !RoadStep(find, args, 10f) && providerCalls == 2,
                "explicit invalidation replaces cached geometry before the next simulated frame");
            net.m_segments.m_buffer[1].m_flags |= NetSegment.Flags.Collapsed;
            Check(RoadStep(find, args, 10f) && providerCalls == 2, "collapsed segments do not sample intact obstacles");
            net.m_segments.m_buffer[1].m_flags = NetSegment.Flags.Created;
            Check(!RoadStep(find, args, 10f) && providerCalls == 3, "restored segment refreshes obstacles");
        }
        Check(RoadStep(find, args, 10f) && providerCalls == 3, "disposing providers removes cached geometry");
        Console.WriteLine("PASS: external node and road obstacle registration, collision, fault isolation, invalidation and removal.");
        sidewalk.m_lanes[0].m_laneProps = null;
        sidewalk.m_netAI = null;
        sidewalk.m_segments = null;
        SetLaneHeight(net, 0f);
        net.m_segments.m_buffer[1].m_startNode = net.m_segments.m_buffer[1].m_endNode = 0;
    }

    private static bool RoadStep(MethodInfo find, object[] args, float height)
    {
        args[3] = new Vector3(126,height,0);
        args[4] = new Vector3(129,height,0);
        return (bool)find.Invoke(null,args);
    }

    private static object FixtureCitizenPrefabs(Type listType, int id)
    {
        object list = Activator.CreateInstance(listType);
        FieldInfo buffer = listType.GetField("m_buffer",All);
        Type type = buffer.FieldType.GetElementType();
        Array entries = Array.CreateInstance(type, id + 1);
        object entry = Activator.CreateInstance(type);
        var person = Empty<CitizenInfo>();
        person.m_radius = 0.22f;
        person.m_height = 1.65f;
        type.GetField("m_prefab",All).SetValue(entry, person);
        entries.SetValue(entry, id);
        buffer.SetValue(list, entries);
        return list;
    }

    private static void SetLaneHeight(NetManager net, float height)
    {
        net.m_lanes.m_buffer[1].m_bezier = new Bezier3 {a = new Vector3(0,height,0),
            b = new Vector3(85,height,0), c = new Vector3(170,height,0), d = new Vector3(255,height,0)};
    }

    private static void PlacedPropSweep(Assembly mod)
    {
        PropManager manager = World<PropManager>();
        manager.m_props = new Array16<PropInstance>(16);
        int size = PropManager.PROPGRID_RESOLUTION;
        manager.m_propGrid = new ushort[size * size];
        int cell = (size / 2) * size + size / 2;
        manager.m_propGrid[cell] = 1;
        manager.m_props.m_buffer[1].m_flags = 1;
        placedProp = Empty<PropInfo>();
        placedProp.m_minScale = placedProp.m_maxScale = 1f;
        placedProp.m_generatedInfo = Empty<PropInfoGen>();
        placedProp.m_generatedInfo.m_size = new Vector3(1f, 2f, 1f);
        MethodInfo blocks = mod.GetType("MoreCitizenInstances.BuildingPropAvoidance").GetMethod("PlacedObstacleBlocks",All);
        Check((bool)blocks.Invoke(null, new object[]{manager,null,new Vector3(-2,0,0),new Vector3(2,0,0)}),
            "shipped placed-prop collision blocks a swept step");
        Check(!(bool)blocks.Invoke(null, new object[]{manager,null,new Vector3(-2,5,0),new Vector3(2,5,0)}),
            "placed prop below the pedestrian does not block");
        Check(!(bool)blocks.Invoke(null, new object[]{manager,null,Vector3.zero,new Vector3(2,0,0)}),
            "can leave already intersecting prop");
        manager.m_props.m_buffer[1].m_flags |= 4; // PropInstance.Hidden
        Check(!(bool)blocks.Invoke(null, new object[]{manager,null,new Vector3(-2,0,0),new Vector3(2,0,0)}),
            "hidden prop follows the game's collision exclusion");
        manager.m_propGrid[cell] = 0;
        Console.WriteLine("PASS: real PropManager grid and collider for a placed prop, hidden prop, vertical separation and escape from overlap.");
        TreeManager trees = World<TreeManager>();
        trees.m_trees = new Array32<TreeInstance>(16);
        int treeSize = TreeManager.TREEGRID_RESOLUTION;
        trees.m_treeGrid = new uint[treeSize * treeSize];
        int treeCell = (treeSize / 2) * treeSize + treeSize / 2;
        trees.m_treeGrid[treeCell] = 1;
        trees.m_trees.m_buffer[1].m_flags = 1;
        placedTree = Empty<TreeInfo>();
        placedTree.m_minScale = placedTree.m_maxScale = 1f;
        placedTree.m_generatedInfo = Empty<TreeInfoGen>();
        placedTree.m_generatedInfo.m_size = new Vector3(1f, 4f, 1f);
        Check((bool)blocks.Invoke(null, new object[]{null,trees,new Vector3(-2,0,0),new Vector3(2,0,0)}) &&
            !(bool)blocks.Invoke(null, new object[]{null,trees,new Vector3(-2,8,0),new Vector3(2,8,0)}),
            "native tree grid blocks at ground height and allows walking above");
        trees.m_treeGrid[treeCell] = 0;
        Console.WriteLine("PASS: real TreeManager grid and collider for a standalone tree, with a clear crossing above it.");
    }
    public static bool FindLane(Vector3 position, ItemClass.Service service, NetInfo.LaneType laneType,
        out PathUnit.Position pathPos)
    {
        Check(laneType == NetInfo.LaneType.Pedestrian, "pedestrian lane request");
        pathPos = new PathUnit.Position { m_segment = 1, m_offset = (byte)position.x };
        return !noLane && service == ItemClass.Service.Road;
    }
    public static Vector3 ProjectLane(PathUnit.Position pathPos) { return new Vector3(pathPos.m_offset,0,0); }
    public static bool EnqueueRoute(out uint unit, uint buildIndex, PathUnit.Position endPos, NetInfo.LaneType laneTypes, VehicleInfo.VehicleType vehicleTypes)
    {
        Check(laneTypes == NetInfo.LaneType.Pedestrian && vehicleTypes == VehicleInfo.VehicleType.None, "pedestrian route");
        unit = 0;
        if (noPath || !paths.m_pathUnits.CreateItem(out unit)) return false;
        Check(unit != 0 && activePaths.Add(unit), "unique path lease");
        PathUnit[] units = paths.m_pathUnits.m_buffer;
        units[unit].m_pathFindFlags = (byte)(failedWorker ? 8 : 4);
        units[unit].m_buildIndex = buildIndex;
        units[unit].m_positionCount = 1;
        units[unit].m_position00 = endPos;
        return true;
    }
    public static void ReleaseRoute(uint unit)
    {
        Check(activePaths.Remove(unit), "each path released exactly once");
        paths.m_pathUnits.m_buffer[unit] = default(PathUnit);
        paths.m_pathUnits.ReleaseItem(unit);
        ReleasedPaths.Add(unit);
    }
}







