using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using ColossalFramework.Math;
using ICities;
using MoreCitizenInstances;
using UnityEngine;

internal static class HighPedestrianTests
{
    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
    }

    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request)
        {
            string name = new AssemblyName(request.Name).Name;
            string path = name == "MoreCitizenInstances" ? args[0] : Path.Combine(args[1], name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        try { Run(); return 0; }
        catch (Exception exception) { Console.Error.WriteLine(exception); return 1; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        PoolAndSave();
        WalkCurves();
        WalkConnectedSidewalks();
        NodeCrossingGap();
        ReserveSamples();
        BuildingProps();
        RoadProps();
        SaveExtensionCallbacks();
        NativeWaitPositionRoundTrip();
    }

    private static void RoadProps()
    {
        var prop = (PropInfo)FormatterServices.GetUninitializedObject(typeof(PropInfo));
        prop.m_hasRenderer = true;
        prop.m_minScale = prop.m_maxScale = 1f;
        prop.m_generatedInfo = (PropInfoGen)FormatterServices.GetUninitializedObject(typeof(PropInfoGen));
        prop.m_generatedInfo.m_size = new Vector3(1f, 2f, 1f);
        var tree = (TreeInfo)FormatterServices.GetUninitializedObject(typeof(TreeInfo));
        tree.m_minRoadScale = tree.m_maxRoadScale = 2f;
        tree.m_generatedInfo = (TreeInfoGen)FormatterServices.GetUninitializedObject(typeof(TreeInfoGen));
        tree.m_generatedInfo.m_size = new Vector3(1f, 3f, 1f);
        var laneProps = (NetLaneProps)FormatterServices.GetUninitializedObject(typeof(NetLaneProps));
        var lamppost = new NetLaneProps.Prop {m_finalProp = prop, m_repeatDistance = 10f, m_probability = 100,
            m_colorMode = (NetLaneProps.ColorMode)1, m_position = new Vector3(1f,0f,0f)};
        var streetTree = new NetLaneProps.Prop {m_finalTree = tree, m_probability = 100,
            m_position = new Vector3(0f,0f,0f)};
        laneProps.m_props = new NetLaneProps.Prop[] {lamppost,streetTree};
        var info = new NetInfo.Lane {m_laneProps = laneProps, m_finalDirection = NetInfo.Direction.Forward};
        var lane = new NetLane { m_length = 20f, m_bezier = new Bezier3 {a = Vector3.zero,
            b = new Vector3(20f / 3f,0,0), c = new Vector3(40f / 3f,0,0), d = new Vector3(20,0,0)} };
        var segment = new NetSegment();
        var obstacles = new List<RoadPropAvoidance.Obstacle>();
        RoadPropAvoidance.CollectLane(101, ref lane, info, 0, 0, false, Mathf.PI * 0.5f,
            Mathf.PI * 0.5f, ref segment, null, obstacles);
        Check(obstacles.Count == 3 && (obstacles[0].Position - new Vector3(5,0,-1)).sqrMagnitude < 0.001f &&
            (obstacles[1].Position - new Vector3(15,0,-1)).sqrMagnitude < 0.001f &&
            Math.Abs(obstacles[2].Position.x - 10f) < 0.001f && obstacles[2].Height == 6f,
            "road repeat spacing, lateral offset and native tree scale");
        Check(RoadPropAvoidance.Blocks(obstacles, new Vector3(4,0,-1), new Vector3(6,0,-1)) &&
            !RoadPropAvoidance.Blocks(obstacles, new Vector3(4,4,-1), new Vector3(6,4,-1)),
            "road obstacle collision is height-aware");
        lamppost.m_startFlagsRequired = NetNode.Flags.Junction;
        streetTree.m_probability = 0;
        obstacles.Clear();
        RoadPropAvoidance.CollectLane(101, ref lane, info, 0, 0, false, 0f, 0f, ref segment, null, obstacles);
        Check(obstacles.Count == 0, "required node flags and zero probability exclude objects");
        lamppost.m_startFlagsRequired = NetNode.Flags.None;
        lamppost.m_segmentOffset = 0.2f;
        RoadPropAvoidance.CollectLane(101, ref lane, info, 0, 0, true, -Mathf.PI * 0.5f,
            -Mathf.PI * 0.5f, ref segment, null, obstacles);
        Check(obstacles.Count == 2 && (obstacles[0].Position - new Vector3(3,0,1)).sqrMagnitude < 0.001f,
            "inverted lane flips bias and lateral side");
        Console.WriteLine("PASS: generated road props and trees, spacing, lateral placement, inversion, node flags and collision height.");
    }

    private static void BuildingProps()
    {
        Vector3 start = new Vector3(-2,0,0), end = new Vector3(2,0,0);
        Check(BuildingPropAvoidance.BlocksStep(start, end, Vector3.zero, 0.6f, 1.5f, 1.8f),
            "a long step cannot tunnel through a prop");
        Check(!BuildingPropAvoidance.BlocksStep(start, end, new Vector3(0,4,0), 0.6f, 1.5f, 1.8f),
            "prop at another height does not block");
        Check(!BuildingPropAvoidance.BlocksStep(new Vector3(0.1f,0,0), end, Vector3.zero, 0.6f, 1.5f, 1.8f),
            "resident already intersecting can walk out");
        int size = BuildingManager.BUILDINGGRID_RESOLUTION;
        var grid = new ushort[size * size];
        var buildings = new Building[5];
        grid[(size / 2) * size + size / 2 + 1] = 3;
        buildings[3].m_position = new Vector3(64f,0,1f);
        buildings[3].m_infoIndex = 1;
        buildings[3].m_nextGridBuilding = 1;
        buildings[1].m_infoIndex = 1;
        var found = new List<ushort>();
        BuildingPropAvoidance.CollectNearby(grid, buildings, 1, 2, start, end, found);
        Check(found.Count == 1 && found[0] == 3, "neighbor one cell away is included and already-known source is skipped");
        Console.WriteLine("PASS: building obstacle swept collision, vertical separation and escape from existing overlap.");
    }

    private static void ReserveSamples()
    {
        var reserve = new NativeInstanceReserve();
        uint frame = uint.MaxValue - 4095u;
        reserve.Sample(frame, 0);
        reserve.Sample(frame + 1, 0);
        Check(reserve.Target == 4096, "Reserve requires sustained pressure");
        reserve.Sample(0, 0);
        Check(reserve.Target == 5120, "Reserve grows across frame wrap");
        for (frame = 4096; frame <= 20 * 4096; frame += 4096) reserve.Sample(frame, 0);
        Check(reserve.Target == 8192 && reserve.LowestFree == 0, "Reserve upper bound and minimum sampled capacity");
        for (int i = 0; i < 7; i++, frame += 4096) reserve.Sample(frame, 20000);
        Check(reserve.Target == 8192, "Reserve contraction waits for eight samples");
        reserve.Sample(frame, 20000);
        Check(reserve.Target == 7680, "Reserve contracts in smaller increments");
        for (int i = 0; i < 160; i++, frame += 4096) reserve.Sample(frame, 20000);
        Check(reserve.Target == 2048, "Reserve lower bound");
        var city = new PedestrianSession();
        city.MarkNativeResume(1, 200u, uint.MaxValue - 7u);
        Check(city.RecentlyResumed(1, 200u, 5u) && !city.RecentlyResumed(1, 201u, 5u) &&
            !city.RecentlyResumed(1, 200u, 4096u), "handoff cooldown survives frame wrap and does not apply after slot reuse");
        Console.WriteLine("PASS: dynamic reserve sampling interval, frame wrap, sustained pressure, slow recovery and bounds.");
    }

    private static uint Choose(HighPedestrians store, uint id)
    {
        return (uint)typeof(HighPedestrians).GetMethod("Choose", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(store, new object[] { id });
    }

    private static void PoolAndSave()
    {
        PedestrianSession session = new PedestrianSession();
        HighPedestrians store = session.High;
        Check(Choose(store, 0) == 65536 && Choose(store, 1) == 0 && Choose(store, 131072) == 0,
            "First auto ID and both rejected bounds");
        MethodInfo insert = typeof(HighPedestrians).GetMethod("Insert", BindingFlags.Instance | BindingFlags.NonPublic);
        Action<HighPedestrians, HighWalker> add = (Action<HighPedestrians, HighWalker>)Delegate.CreateDelegate(
            typeof(Action<HighPedestrians, HighWalker>), insert);
        Array16<CitizenInstance> low = new Array16<CitizenInstance>(65536);
        ushort lowId;
        Check(low.CreateItem(out lowId) && lowId == 0, "Reserved native slot");
        while (low.CreateItem(out lowId))
        {
            low.m_buffer[lowId].m_flags = CitizenInstance.Flags.Created;
            low.m_buffer[lowId].m_citizen = lowId;
        }
        for (uint id = 65536; id <= 131071; id++)
        {
            HighWalker walker = new HighWalker();
            walker.View = new HighPedestrianView { InstanceId = id, CitizenId = id + 12345,
                Position = new Vector3(id - 65536, 0, -72), Direction = Vector3.forward };
            if (id == 65537)
            {
                walker.Source = 42; walker.Target = 101; walker.Detour = walker.HasDestination = true;
                walker.Destination = new Vector3(3, 4, 5); walker.CityDestination = new Vector3(6, 7, 8);
            }
            add(store, walker);
        }
        Check(store.Count == 65536 && Choose(store, 0) == 0, "Full supplemental capacity");
        Check(low.ItemCount() - 1 + store.Count == 131071, "Simultaneous native and high capacity");
        Check(store.OwnsCitizen(65537 + 12345) && !store.IsTestCitizen(65537 + 12345) &&
            store.IsTestCitizen(65536 + 12345), "City and test ownership are disjoint");
        var matches = new List<HighPedestrianView>();
        store.VisitCells(0.5f, -72.5f, 1.5f, -71.5f, matches);
        Check(matches.Count == 1 && matches[0].InstanceId == 65537, "Precise grid hit in negative-Z cell");
        HighPedestrianView found;
        Check(!store.TryGetView(1, out found) && store.TryGetView(65537, out found) &&
            found.CitizenId == 65537 + 12345, "No low-ID alias");
        Check(store.TryGetCitizenView(65537 + 12345, out found) && found.InstanceId == 65537,
            "City camera can resolve the native 32-bit resident key");
        FieldInfo active = typeof(ProbeLoading).GetField("loadedCity", BindingFlags.Static | BindingFlags.NonPublic);
        active.SetValue(null, session);
        try
        {
            uint id;
            Vector3 position;
            Check(CitizenInstanceApi.HighInstanceCount == 65536 && CitizenInstanceApi.TryGetHighInstanceId(found.CitizenId, out id)
                && id == 65537 && CitizenInstanceApi.TryGetHighPedestrian(id, out id, out position)
                && id == found.CitizenId && position.x == found.Position.x, "Public high-ID lookup round trip");
            Check(!CitizenInstanceApi.TryGetHighPedestrian(1, out id, out position), "Low ID rejected by high lookup");
        }
        finally { active.SetValue(null, null); }
        byte[] citySave = store.Save();
        HighPedestrians restored = new HighPedestrians();
        restored.Restore(citySave);
        Check(restored.Count == store.Count && restored.OwnsCitizen(found.CitizenId) &&
            !restored.TryGetView(65537, out found), "Restored owners guarded before first visual validation");
        HighWalker[] records = HighPedestrianCodec.Decode(restored.Save());
        HighWalker trip = Array.Find(records, delegate(HighWalker w) { return w.Detour; });
        Check(trip != null && trip.Source == 42 && trip.Target == 101 && trip.Destination.y == 4 &&
            trip.CityDestination.z == 8 && trip.Path == 0, "User waypoint and original destination survive round trip");
        store.ForgetCitizen(trip.View.CitizenId);
        Check(low.m_buffer[1].m_citizen == 1 && low.m_buffer[1].m_flags == CitizenInstance.Flags.Created &&
            !low.CreateItem(out lowId), "Removal of high ID 65537 preserves full native allocator and low ID 1");
        Check(store.Count == 65535 && Choose(store, 0) == 65537 && Choose(store, 65537) == 65537,
            "Released exact ID available to both exact and automatic allocator");
        uint oldCitizen = trip.View.CitizenId;
        trip.NeedsValidation = false;
        trip.View.CitizenId = 987654;
        add(store, trip);
        store.ForgetCitizen(oldCitizen);
        Check(store.Count == 65536 && !store.IsCurrent(new PedestrianSelection(65537, oldCitizen)) &&
            store.IsCurrent(new PedestrianSelection(65537, 987654)), "Stale selection and old citizen release survive reuse");
        matches.Clear();
        store.VisitCells(-1, -1000, 100000, 1000, matches);
        Check(matches.Count == 65536, "All high grid records unique after reuse");

        HighWalker duplicate = new HighWalker { View = new HighPedestrianView { InstanceId = 65536, CitizenId = 1 } };
        RejectSave(HighPedestrianCodec.Encode(new HighWalker[] { duplicate, duplicate }));
        duplicate.View.Position.x = float.NaN;
        RejectSave(HighPedestrianCodec.Encode(new HighWalker[] { duplicate }));
        RejectSave(new byte[] { 1, 2, 3 });
        RejectSave(new byte[0]);
        byte[] damaged = (byte[])citySave.Clone();
        damaged[19] ^= 1;
        RejectSave(damaged);
        damaged = (byte[])citySave.Clone();
        damaged[4] = 100;
        RejectSave(damaged);
        Console.WriteLine("PASS: production high-pool storage with 65,536/65,536 offline records; split ID/owner, grid lookup, stale release, " +
            "save/load of test/commuter/detour, exact reuse, malformed/future/duplicate saves preserved.");
        Console.WriteLine("PASS: 131,071 simultaneous offline instance records across both real allocators and unchanged native #1 after high #65537 release.");
    }
    private static void RejectSave(byte[] payload)
    {
        HighPedestrians store = new HighPedestrians();
        bool rejected = false;
        try { store.Restore(payload); } catch (InvalidDataException) { rejected = true; }
        Check(rejected && store.Count == 0 && Choose(store, 0) == 0 && ReferenceEquals(store.Save(), payload),
            "Invalid payload blocks mutation and is retained byte-for-byte");
    }

    private sealed class SaveMemory : ISerializableData
    {
        internal byte[] Data;
        public IManagers managers { get { return null; } }
        public string[] EnumerateData() { return new string[] { HighPedestrianSave.DataKey }; }
        public byte[] LoadData(string key)
        {
            Check(key == HighPedestrianSave.DataKey, "Scoped save key");
            return Data == null ? null : (byte[])Data.Clone();
        }
        public void SaveData(string key, byte[] value)
        {
            Check(key == HighPedestrianSave.DataKey, "Scoped save key");
            Data = value;
        }
        public void EraseData(string key) { throw new NotSupportedException(); }
        public bool LoadGame(string name) { throw new NotSupportedException(); }
        public bool SaveGame(string name) { throw new NotSupportedException(); }
    }

    private static void SaveExtensionCallbacks()
    {
        HighPedestrianSave extension = new HighPedestrianSave();
        SaveMemory data = new SaveMemory();
        extension.OnCreated(data);
        for (int order = 0; order < 2; order++)
        {
            HighPedestrianSave.ClearPending();
            HighPedestrians store = new HighPedestrians();
            var sample = new HighWalker { View = new HighPedestrianView { InstanceId = 65537, CitizenId = 42 } };
            byte[] original = HighPedestrianCodec.Encode(new HighWalker[] { sample });
            data.Data = original;
            if (order == 0) HighPedestrianSave.Restore(store);
            extension.OnLoadData();
            if (order == 1) HighPedestrianSave.Restore(store);
            HighPedestrianSave.Restore(store);
            extension.OnLoadData(); // Loaded bytes cloned; repeated callback must not reinsert or quarantine.
            Check(store.Count == 1 && Choose(store, 0) != 0, "Both load/bind callback orders and repeat invocation");
            store.ForgetCitizen(42);
            extension.OnSaveData();
            Check(HighPedestrianCodec.Decode(data.Data).Length == 0, "Released owner removed from next city save");
            HighPedestrianSave.ClearPending();
            data.Data = original;
            extension.OnLoadData();
            extension.OnSaveData();
            Check(HighPedestrianCodec.Decode(data.Data).Length == 1, "Unavailable runtime retains pending payload");
        }
        HighPedestrianSave.ClearPending();
        data.Data = null;
        extension.OnLoadData();
        HighPedestrians empty = new HighPedestrians();
        HighPedestrianSave.Restore(empty);
        extension.OnSaveData();
        Check(HighPedestrianCodec.Decode(data.Data).Length == 0, "Unmodified old city begins empty");
        HighPedestrianSave.ClearPending();
        Console.WriteLine("PASS: ICities save callbacks in either order; repeated load, runtime unavailable, new city and post-release save.");
        RecoveryCallbacks(extension, data);
    }

    private static void RecoveryCallbacks(HighPedestrianSave extension, SaveMemory data)
    {
        FieldInfo recovery = typeof(HighPedestrians).GetField("recoveryRequested", BindingFlags.Instance | BindingFlags.NonPublic);
        for (int order = 0; order < 3; order++)
        {
            HighPedestrianSave.ClearPending();
            HighPedestrians store = new HighPedestrians();
            if (order == 0) HighPedestrianSave.RequestRecoveryClear();
            if (order == 1) HighPedestrianSave.Restore(store);
            data.Data = HighPedestrianCodec.Encode(new HighWalker[] {
                new HighWalker { View = new HighPedestrianView { InstanceId = 65537, CitizenId = 42 }}
            });
            extension.OnLoadData();
            if (order == 1) HighPedestrianSave.RequestRecoveryClear();
            else HighPedestrianSave.Restore(store);
            if (order == 2) HighPedestrianSave.RequestRecoveryClear();
            Check(store.OwnsCitizen(42) && (bool)recovery.GetValue(store), "Recovery queued without touching city manager on load thread");
            // The city manager itself requires Unity. Remove the fixture owner before running
            // the actual simulation Step to verify it consumes the recovery request once.
            store.ForgetCitizen(42);
            store.Step(0);
            Check(!(bool)recovery.GetValue(store), "First simulation callback consumes recovery");
        }
        HighPedestrianSave.ClearPending();
        HighPedestrianSave.RequestRecoveryClear();
        HighPedestrianSave.ClearPending();
        HighPedestrians fresh = new HighPedestrians();
        HighPedestrianSave.Restore(fresh);
        data.Data = null;
        extension.OnLoadData();
        Check(!(bool)recovery.GetValue(fresh), "Recovery request never crosses city boundary");
        HighPedestrianSave.ClearPending();
        Console.WriteLine("PASS: recovery scheduled across loading/binding order, consumed on simulation step and cleared on unload.");
    }

    private static HighPedestrianRoute Arc(float from, float to)
    {
        return new HighPedestrianRoute(new HighPedestrianRoute.Leg[] {
            new HighPedestrianRoute.Leg { Segment = 1, Lane = 1, ModifiedIndex = 42, From = from, To = to }
        });
    }
    private static void WalkCurves()
    {
        NetLane[] lanes = new NetLane[2];
        NetSegment[] segments = new NetSegment[2];
        segments[1].m_modifiedIndex = 42;
        segments[1].m_flags = NetSegment.Flags.Created;
        lanes[1].m_bezier = new Bezier3 { a = Vector3.zero, b = new Vector3(0, 10, 0),
            c = new Vector3(20, 10, 0), d = new Vector3(20, 0, 0) };
        for (int direction = 0; direction < 2; direction++)
        {
            HighPedestrianRoute curve = Arc(direction, 1 - direction);
            Vector3 position = lanes[1].m_bezier.Position(direction);
            Vector3 target = lanes[1].m_bezier.Position(1 - direction);
            float peak = 0;
            int current = 0;
            for (int i = 0; i < 80 && current == 0; i++)
            {
                Vector3 prior = position;
                current = curve.Advance(ref position, 0.6f, 0, segments, lanes, null);
                Check((position - prior).magnitude < 0.61f, "Maximum stride along Bezier");
                peak = Math.Max(peak, position.y);
            }
            Check(current == 1 && peak > 7 && (position - target).sqrMagnitude < 0.001f, "Curved lane arrives in both directions");
        }
        HighPedestrianRoute join = Arc(0, 1);
        Vector3 outside = new Vector3(-1, 0, 0);
        Check(join.Advance(ref outside, 1, 0, segments, lanes, null) == 0 && outside.sqrMagnitude == 0,
            "Exact distance to lane entry does not invalidate route");
        segments[1].m_flags |= NetSegment.Flags.Collapsed;
        Vector3 before = outside;
        Check(join.Advance(ref outside, 1, 0, segments, lanes, null) == -1 && outside == before,
            "An already joined lane stops when its segment collapses without changing its revision");
        segments[1].m_flags &= ~NetSegment.Flags.Collapsed;
        segments[1].m_modifiedIndex++;
        Check(join.Advance(ref outside, 1, 0, segments, lanes, null) == -1, "Replaced lane safely aborts");
        Console.WriteLine("PASS: native Bezier sidewalk movement, entry interpolation, road replacement and mid-walk collapse.");
    }

    private static void NativeWaitPositionRoundTrip()
    {
        var source = new HighWalker {Source = 7, Target = 5, HasDestination = true,
            WaitingForNative = true, NativeWaitAtSource = true,
            View = new HighPedestrianView {InstanceId = 65537, CitizenId = 19, Position = new Vector3(50,0,0)}};
        var mid = new HighWalker {Source = 7, Target = 5, HasDestination = true, WaitingForNative = true,
            View = new HighPedestrianView {InstanceId = 65538, CitizenId = 20, Position = new Vector3(43,0,0)}};
        var rows = HighPedestrianCodec.Decode(HighPedestrianCodec.Encode(new[]{source,mid}));
        Check(rows[0].NativeWaitAtSource && !rows[1].NativeWaitAtSource, "save distinguishes departure wait from mid-walk handoff");
        byte[] v2 = HighPedestrianCodec.Encode(new[]{mid});
        v2[4] = 2;
        MethodInfo checksum = typeof(HighPedestrianCodec).GetMethod("Checksum", BindingFlags.Static | BindingFlags.NonPublic);
        uint hash = (uint)checksum.Invoke(null, new object[]{v2,v2.Length - 4});
        Buffer.BlockCopy(BitConverter.GetBytes(hash),0,v2,v2.Length - 4,4);
        HighWalker legacy = HighPedestrianCodec.Decode(v2)[0];
        Check(legacy.WaitingForNative && !legacy.NativeWaitAtSource, "legacy pending handoff keeps the position stored in the save");
        var observed = new List<Vector3?>();
        var pool = new HighPedestrians();
        pool.ResumeNativeTrip = delegate(uint citizen, ushort from, ushort to, Vector3? position)
        {
            Check(from == 7 && to == 5 && (citizen == 19 || citizen == 20), "handoff identity and destination");
            observed.Add(position);
            return false;
        };
        MethodInfo retry = typeof(HighPedestrians).GetMethod("AdvanceNativeWait", BindingFlags.Instance | BindingFlags.NonPublic);
        foreach (HighWalker row in new[]{rows[0],rows[1],legacy})
            retry.Invoke(pool, new object[]{row,512u});
        Check(observed.Count == 3 && !observed[0].HasValue && observed[1] == mid.View.Position && observed[2] == mid.View.Position,
            "an ongoing trip only seven metres from its source hands off using saved feet, while a departure waits for stock initialization");
        Console.WriteLine("PASS: departure and mid-walk handoffs preserve their position semantics across current and legacy saves.");
    }

    private static void WalkConnectedSidewalks()
    {
        NetNode[] nodes = new NetNode[4];
        NetSegment[] segments = new NetSegment[3];
        NetLane[] lanes = new NetLane[3];
        nodes[2].m_position = new Vector3(12, 0, 0);
        segments[1].m_startNode = 1;
        segments[1].m_endNode = segments[2].m_startNode = 2;
        segments[2].m_endNode = 3;
        segments[1].m_flags = segments[2].m_flags = NetSegment.Flags.Created;
        lanes[1].m_bezier = new Bezier3 { a = Vector3.zero, b = new Vector3(3, 0, 0),
            c = new Vector3(6, 0, 0), d = new Vector3(9, 0, 0) };
        lanes[2].m_bezier = new Bezier3 { a = new Vector3(15, 0, 0), b = new Vector3(18, 0, 0),
            c = new Vector3(21, 0, 0), d = new Vector3(24, 0, 0) };
        List<HighPedestrianRoute.Leg> legs = new List<HighPedestrianRoute.Leg>();
        Vector3 position = Vector3.zero;
        Vector3 anchor = position;
        HighPedestrianRoute.Append(legs, ref anchor,
            new PathUnit.Position { m_segment = 1, m_lane = 0, m_offset = 0 }, 1, segments, lanes, nodes, 0);
        HighPedestrianRoute.Append(legs, ref anchor,
            new PathUnit.Position { m_segment = 2, m_lane = 3, m_offset = 255 }, 2, segments, lanes, nodes, CitizenInstance.Flags.Underground);
        HighPedestrianRoute route = new HighPedestrianRoute(legs.ToArray());
        int checks = 0;
        bool green = false;
        HighPedestrianRoute.CheckCrossing check = delegate(ushort prefab, ushort previous, ushort next,
            float a, float b, Vector3 origin, Vector3 entry, byte priorLane, byte nextLane, CitizenInstance.Flags layer)
        {
            checks++;
            Check(prefab == 98 && previous == 1 && next == 2 && a > 0.99f && b < 0.01f &&
                priorLane == 0 && nextLane == 3 && layer == CitizenInstance.Flags.Transition, "Traffic light receives the real crossing location, lanes and layer");
            return green ? HighPedestrianRoute.Crossing.Proceed : HighPedestrianRoute.Crossing.Wait;
        };
        int status = 0;
        for (int i = 0; i < 15; i++) status = route.Advance(ref position, 1, 98, segments, lanes, check);
        Check(status == 0 && Math.Abs(position.x - 9) < 0.02 && checks > 1, "Waits at red light");
        Check(route.CollisionFlags == CitizenInstance.Flags.Transition, "Surface to underground join marks a transition");
        Vector3 blockedPosition = position;
        Check(route.Advance(ref position, 1, 98, segments, lanes,
            delegate { return HighPedestrianRoute.Crossing.Reroute; }) == HighPedestrianRoute.RestrictedCrossing &&
            (position - blockedPosition).sqrMagnitude == 0, "Restricted crossing requests a new route before entering");
        green = true;
        route.Advance(ref position, 1, 98, segments, lanes, check);
        int granted = checks;
        green = false;
        for (int i = 0; i < 20 && status == 0; i++) status = route.Advance(ref position, 1, 98, segments, lanes, check);
        Check(checks == granted && status == 1 && position.x > 23.99f, "Crossing clears even when light turns red behind resident");
        Check(route.CollisionFlags == CitizenInstance.Flags.Underground, "Final tunnel lane retains its collision layer");
        Console.WriteLine("PASS: native lane endpoints across two streets; red signal waits and green crossing completes without stranding.");
    }

    private static void NodeCrossingGap()
    {
        var segments = new NetSegment[3];
        segments[1].m_flags = segments[2].m_flags = NetSegment.Flags.Created;
        var lanes = new NetLane[3];
        lanes[1].m_bezier = new Bezier3 {a = Vector3.zero, b = new Vector3(3,0,0),
            c = new Vector3(6,0,0), d = new Vector3(9,0,0)};
        lanes[2].m_bezier = new Bezier3 {a = new Vector3(160,0,20), b = new Vector3(160,0,23),
            c = new Vector3(160,0,26), d = new Vector3(160,0,29)};
        var legs = new HighPedestrianRoute.Leg[]{
            new HighPedestrianRoute.Leg {Lane = 1, LaneIndex = 4, Segment = 1, To = 1f},
            new HighPedestrianRoute.Leg {Lane = 2, LaneIndex = 5, Segment = 2, To = 1f}
        };
        HighPedestrianRoute.CheckCrossing proceed = delegate { return HighPedestrianRoute.Crossing.Proceed; };
        var route = new HighPedestrianRoute(legs);
        Vector3 position = Vector3.zero;
        Check(route.Advance(ref position, 12f, 0, segments, lanes, proceed) == HighPedestrianRoute.RestrictedCrossing &&
            (position - lanes[1].m_bezier.d).sqrMagnitude < 0.001f, "vanilla threshold rejects a crossing wider than 128");
        FieldInfo binding = typeof(NodeControllerPedestrians).GetField("rule", BindingFlags.Static | BindingFlags.NonPublic);
        int calls = 0;
        binding.SetValue(null, (NodeControllerPedestrians.GapRule)delegate(PathUnit.Position endpoint)
        {
            Check(endpoint.m_segment == 1 && endpoint.m_lane == 4 && endpoint.m_offset == 255, "passes the departure lane and node end");
            calls++;
            return 250f;
        });
        try
        {
            Check(route.Advance(ref position, 40f, 0, segments, lanes, proceed) == 0 && calls == 1 &&
                position.x > 40f && Math.Abs(position.z - (position.x - 9f) * 20f / 151f) > 0.25f,
                "custom gap allows a wide crossing and the walker leaves the straight chord");
            Check(route.Advance(ref position, 240f, 0, segments, lanes, proceed) == 1 && calls == 1 &&
                (position - lanes[2].m_bezier.d).sqrMagnitude < 0.001f, "curve arrives without repeatedly querying the rule");
        }
        finally { NodeControllerPedestrians.Clear(); }
        Check(NodeControllerPedestrians.MaximumGap(default(PathUnit.Position)) == 128f, "unload clears the custom rule");
        Console.WriteLine("PASS: node gap uses the departure endpoint, enforces the native limit, and supports a modded wide crossing along a curved junction.");
    }
}
