using System;
using System.Reflection;
using System.Runtime.Serialization;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

internal static class TestTmpeTraffic
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    internal static void Run(Assembly mci, CitizenManager cm)
    {
        var vehicles = (VehicleManager)FormatterServices.GetUninitializedObject(typeof(VehicleManager));
        typeof(Singleton<VehicleManager>).GetField("sInstance", All).SetValue(null, vehicles);
        vehicles.m_vehicleGrid = new ushort[540 * 540];
        cm.m_citizenGrid = new ushort[2160 * 2160];
        cm.m_instances = new Array16<CitizenInstance>(64);
        CitizenInfo info = (CitizenInfo)FormatterServices.GetUninitializedObject(typeof(CitizenInfo));
        info.m_radius = 0.4f; info.m_height = 1.8f;
        SeedPrefab(typeof(PrefabCollection<CitizenInfo>), info);

        FieldInfo active = mci.GetType("MoreCitizenInstances.ProbeLoading",true).GetField("loadedCity",All);
        object city = Activator.CreateInstance(active.FieldType,true);
        active.SetValue(null,city);
        object high = city.GetType().GetField("High",All).GetValue(city);
        Type walker = mci.GetType("MoreCitizenInstances.HighWalker",true), view = mci.GetType("MoreCitizenInstances.HighPedestrianView",true);
        object row = Activator.CreateInstance(walker,true), current = Activator.CreateInstance(view);
        Vector3 position = new Vector3(9,0,0);
        view.GetField("InstanceId",All).SetValue(current,65537u);
        view.GetField("CitizenId",All).SetValue(current,70001u);
        view.GetField("Position",All).SetValue(current,position);
        walker.GetField("View",All).SetValue(row,current);
        high.GetType().GetMethod("Insert",All).Invoke(high,new object[] {row});
        MethodInfo after = mci.GetType("MoreCitizenInstances.HighPedestrianTraffic",true).GetMethod("AfterCheckOtherVehicles",All);
        MethodInfo original = typeof(CarAI).GetMethod("CheckOtherVehicles",All);
        Vehicle car = new Vehicle();
        car.m_segment = new Segment3(new Vector3(-1,0,0), Vector3.zero);
        car.m_targetPos0 = new Vector4(5,0,0,0); car.m_targetPos1 = new Vector4(10,0,0,0);
        car.m_targetPos2 = new Vector4(15,0,0,0); car.m_targetPos3 = new Vector4(20,0,0,0);
        var nativeWalker = new CitizenInstance {m_flags = CitizenInstance.Flags.Created | CitizenInstance.Flags.Character};
        nativeWalker.Info = info;
        nativeWalker.SetLastFrameData(new CitizenInstance.Frame {m_position = position});
        cm.m_instances.m_buffer[1] = nativeWalker;
        int cell = (1080 + (int)(position.z / 8f)) * 2160 + 1080 + (int)(position.x / 8f);
        cm.m_citizenGrid[cell] = 1;
        object[] low = {(ushort)4,car,new Vehicle.Frame(),100f,false,Vector3.zero,20f,1f,0};
        original.Invoke(null,low);
        float expected = (float)low[3];
        if (!(expected < 100f)) throw new InvalidOperationException("Native car did not brake in fixture");
        cm.m_citizenGrid[cell] = 0;
        low[3] = 100f;
        original.Invoke(null,low);
        if ((float)low[3] != 100f) throw new InvalidOperationException("Vanilla car saw an absent native pedestrian");
        AssertSpeed(after, car, 100, 0, expected);
        AssertSpeed(after, car, 0.5f, 0, 0.5f);
        AssertSpeed(after, car, 100, 1, 100);
        car.m_flags |= Vehicle.Flags.Underground;
        AssertSpeed(after, car, 100, 0, 100);
        view.GetField("CollisionFlags",All).SetValue(current,CitizenInstance.Flags.Transition);
        walker.GetField("View",All).SetValue(row,current);
        AssertSpeed(after, car, 100, 0, expected);
        view.GetField("CollisionFlags",All).SetValue(current,CitizenInstance.Flags.InsideBuilding);
        walker.GetField("View",All).SetValue(row,current);
        AssertSpeed(after, car, 100, 0, 100);
        view.GetField("CollisionFlags",All).SetValue(current,CitizenInstance.Flags.Underground);
        view.GetField("Position",All).SetValue(current,new Vector3(9,8,0));
        walker.GetField("View",All).SetValue(row,current);
        AssertSpeed(after, car, 100, 0, 100);
        active.SetValue(null,null);
        AssertSpeed(after, car, 100, 0, 100);
        Console.WriteLine("PASS: CarAI braking for high 65537 matches shipped native scan for low 1, second target segment, existing lower limit, physics LOD, underground/transition/indoor, overpass and unloaded city");

        VehicleInfo vehicleInfo = (VehicleInfo)FormatterServices.GetUninitializedObject(typeof(VehicleInfo));
        vehicleInfo.m_vehicleType = VehicleInfo.VehicleType.Car;
        SeedPrefab(typeof(PrefabCollection<VehicleInfo>),vehicleInfo);
        vehicles.m_vehicles = new Array16<Vehicle>(16);
        car.m_flags = Vehicle.Flags.Created | Vehicle.Flags.Spawned;
        car.m_segment = new Segment3(new Vector3(3,0,-1),new Vector3(3,0,1));
        vehicles.m_vehicles.m_buffer[5] = car;
        int vehicleCell = 270 * 540 + 270;
        vehicles.m_vehicleGrid[vehicleCell] = 5;
        MethodInfo occupied = after.DeclaringType.GetMethod("VehicleOnJoin",All);
        object[] join = {(ushort)0, Vector3.zero, new Vector3(10,0,0), (CitizenInstance.Flags)0};
        if (!(bool)occupied.Invoke(null,join)) throw new InvalidOperationException("High pedestrian entered an occupied crossing");
        join[3] = CitizenInstance.Flags.Underground;
        if ((bool)occupied.Invoke(null,join)) throw new InvalidOperationException("Surface vehicle blocked tunnel");
        join[3] = CitizenInstance.Flags.Transition;
        if (!(bool)occupied.Invoke(null,join)) throw new InvalidOperationException("Transition missed car");
        vehicleInfo.m_vehicleType = VehicleInfo.VehicleType.Bicycle;
        if ((bool)occupied.Invoke(null,join)) throw new InvalidOperationException("Bicycle incorrectly blocked crossing");
        vehicleInfo.m_vehicleType = VehicleInfo.VehicleType.Car;
        car.m_segment = new Segment3(new Vector3(3,0,4),new Vector3(3,0,6));
        car.m_targetPos1 = new Vector4(3,0,-1,0); // target still overlaps, but the car body is clear
        vehicles.m_vehicles.m_buffer[5] = car;
        if ((bool)occupied.Invoke(null,join)) throw new InvalidOperationException("Cleared vehicle still blocked crossing");
        Console.WriteLine("PASS: high pedestrian yields to an actual vehicle-grid occupant until its body clears the join, layer/transition and bicycle cases");
    }

    private static void SeedPrefab(Type collection, object prefab)
    {
        var prefabs = collection.GetField("m_simulationPrefabs", All).GetValue(null);
        FieldInfo buffer = prefabs.GetType().GetField("m_buffer", All);
        Array data = Array.CreateInstance(buffer.FieldType.GetElementType(),1);
        object entry = data.GetValue(0);
        entry.GetType().GetField("m_prefab", All).SetValue(entry, prefab);
        data.SetValue(entry,0); buffer.SetValue(prefabs,data);
    }

    private static void AssertSpeed(MethodInfo after, Vehicle car, float speed, int lod, float expected)
    {
        object[] args = {car, speed, 1f, lod};
        after.Invoke(null,args);
        if (Math.Abs((float)args[1] - expected) > 0.00001f)
            throw new InvalidOperationException("Expected vehicle speed " + expected + ", got " + args[1]);
    }
}
