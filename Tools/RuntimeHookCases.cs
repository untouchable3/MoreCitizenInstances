using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using ColossalFramework;
using ColossalFramework.Math;
using HarmonyLib;
using UnityEngine;

internal static class RuntimeHookCases
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static int accepted;
    private static void Require(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Run(Assembly mod)
    {
        Type hooks = mod.GetType("MoreCitizenInstances.OverflowHooks", true);
        mod.GetType("MoreCitizenInstances.CitizenSignals", true).GetMethod("BindTrafficSignals", All).Invoke(null, null);
        Type tool = mod.GetType("MoreCitizenInstances.PedestrianTool", true);
        MethodInfo parse = tool.GetMethod("TryParseInstanceId", All);
        foreach (string text in new string[] { "", "1", "32768", "65535", "65536", "65537", "131071" })
        {
            object[] args = { text, 0u };
            Require((bool)parse.Invoke(null, args) && (uint)args[1] == (text == "" ? 0u : uint.Parse(text)), "Parse valid ID " + text);
        }
        foreach (string text in new string[] { "0", "131072", "-1", "1.5", "1e2", "4294967296", "abc" })
            Require(!(bool)parse.Invoke(null, new object[] { text, 0u }), "Reject invalid ID " + text);

        Array16<CitizenInstance> pool = new Array16<CitizenInstance>(65536);
        MethodInfo full = hooks.GetMethod("NativePoolFull", All);
        ushort allocated;
        while (pool.ItemCount() < 65535) Require(pool.CreateItem(out allocated), "fill native pool");
        Require(!(bool)full.Invoke(null, new object[] { pool }), "last native slot remains available");
        Require(pool.CreateItem(out allocated) && (bool)full.Invoke(null, new object[] { pool }), "exhausted native allocator");
        Require(!pool.CreateItem(out allocated), "native rejection at capacity");
        Citizen citizen = new Citizen();
        citizen.m_homeBuilding = 5; citizen.m_workBuilding = 7; citizen.m_flags = Citizen.Flags.Created;
        citizen.CurrentLocation = Citizen.Location.Home;
        MethodInfo ordinary = hooks.GetMethod("OrdinaryTrip", All);
        Require((bool)ordinary.Invoke(null, new object[] { citizen, (ushort)5, (ushort)7 }), "ordinary commute");
        foreach (Citizen.Flags flag in new Citizen.Flags[] { Citizen.Flags.Sick, Citizen.Flags.Dead, Citizen.Flags.Tourist,
            Citizen.Flags.DummyTraffic, Citizen.Flags.Criminal, Citizen.Flags.Evacuating, Citizen.Flags.Collapsed })
        {
            Citizen changed = citizen; changed.m_flags |= flag;
            Require(!(bool)ordinary.Invoke(null, new object[] { changed, (ushort)5, (ushort)7 }), "special trip " + flag);
        }
        Console.WriteLine("PASS: optional ID input, boundaries, exhausted native allocator and ordinary trip criteria.");

        RunCommute(mod, hooks, citizen, pool);
    }

    private delegate bool StartTrip(HumanAI ai, uint citizenId, ref Citizen citizen, ushort source, ushort target);
    private static CitizenManager cm;
    private static BuildingManager bm;
    private static SimulationManager sm;
    private static int lowSources, lowTargets;
    private static bool pathAvailable = true;
    private static readonly HashSet<MethodBase> targets = new HashSet<MethodBase>();

    private static void RunCommute(Assembly mod, Type hooks, Citizen citizen, Array16<CitizenInstance> pool)
    {
        Type high = mod.GetType("MoreCitizenInstances.HighPedestrians", true);
        Type loading = mod.GetType("MoreCitizenInstances.ProbeLoading", true);
        FieldInfo session = loading.GetField("loadedCity", All);
        Type self = typeof(RuntimeHookCases);
        Dictionary<MethodBase, MethodInfo> world = new Dictionary<MethodBase, MethodInfo>();
        MethodInfo patchApi = typeof(Harmony).GetMethod("Patch", All);
        world.Add(patchApi, self.GetMethod("VerifyPatch", All));
        // No machine-code detours: run the production registration logic and capture the requests.
        world.Add(typeof(Harmony).GetConstructor(new Type[] {typeof(string)}), self.GetMethod("NoDetours", All));
        MethodInfo registration = hooks.GetMethod("Patch", All);
        world.Add(registration, Copy(registration, world, null));
        Copy(hooks.GetMethod("InstallCore", All), world, null).Invoke(null, null);
        MethodInfo original = AccessTools.DeclaredMethod(typeof(HumanAI), "StartMoving",
            new Type[] {typeof(uint), typeof(Citizen).MakeByRefType(), typeof(ushort), typeof(ushort)});
        Require(targets.Contains(original), "registration must include ordinary resident travel");
        foreach (string name in new string[] { "ResidentAI.UpdateLocation", "ResidentAI.SimulationStep",
            "CitizenManager.ReleaseCitizenImplementation", "CitizenManager.CreateCitizenInstance",
            "PathManager+Data.Serialize", "CitizenManager.EndRenderingImpl", "InstanceManager.GetPosition", "ResidentAI.GetLocalizedStatus",
            "HumanAI.SimulationStep", "HumanAI.ArriveAtTarget", "HumanAI.PathfindFailure", "CarAI.CheckOtherVehicles" })
        {
            bool found = false;
            foreach (MethodBase target in targets)
                if (target.DeclaringType.FullName + "." + target.Name == name) found = true;
            Require(found, "missing production hook registration: " + name);
        }
        Console.WriteLine("PASS: verified " + targets.Count + " core registration targets and hook parameter types on shipped assemblies.");

        world.Add(AccessTools.PropertyGetter(typeof(Singleton<CitizenManager>), "instance"), self.GetMethod("Citizens", All));
        world.Add(AccessTools.PropertyGetter(typeof(Singleton<BuildingManager>), "instance"), self.GetMethod("Buildings", All));
        world.Add(AccessTools.PropertyGetter(typeof(Singleton<SimulationManager>), "instance"), self.GetMethod("Simulation", All));
        world.Add(AccessTools.DeclaredMethod(typeof(Building), "CalculateSidewalkPosition", Type.EmptyTypes), self.GetMethod("Sidewalk", All));
        world.Add(high.GetMethod("TryStartTrip", All), self.GetMethod("RequestPath", All));
        MethodInfo overflow = hooks.GetMethod("TryOverflow", All);
        world.Add(overflow, Copy(overflow, world, null));
        Type[] allocation = { typeof(ushort).MakeByRefType(), typeof(Randomizer).MakeByRefType(), typeof(CitizenInfo), typeof(uint) };
        Type[] address = { typeof(ushort), typeof(CitizenInstance).MakeByRefType(), typeof(ushort) };
        world.Add(AccessTools.DeclaredMethod(typeof(CitizenManager), "CreateCitizenInstance", allocation), self.GetMethod("Allocate", All));
        world.Add(AccessTools.DeclaredMethod(typeof(CitizenAI), "SetSource", address), self.GetMethod("SetSource", All));
        world.Add(AccessTools.DeclaredMethod(typeof(CitizenAI), "SetTarget", address), self.GetMethod("SetTarget", All));
        MethodInfo setNativeTarget = hooks.GetMethod("SetNativeTripTarget", All);
        world.Add(setNativeTarget, Copy(setNativeTarget, world, null));
        DynamicMethod moved = Copy(original, world, hooks.GetMethod("AddOverflowBranch", All));
        StartTrip start = (StartTrip)moved.CreateDelegate(typeof(StartTrip));
        Action<uint,ushort,ushort,bool> end = (Action<uint,ushort,ushort,bool>)Copy(hooks.GetMethod("EndTrip", All), world, null)
            .CreateDelegate(typeof(Action<uint,ushort,ushort,bool>));

        cm = Empty<CitizenManager>(); bm = Empty<BuildingManager>(); sm = Empty<SimulationManager>();
        cm.m_instances = pool; cm.m_citizens = new Array32<Citizen>(16);
        bm.m_buildings = new Array16<Building>(16);
        bm.m_buildings.m_buffer[5].m_flags = bm.m_buildings.m_buffer[7].m_flags = Building.Flags.Active | Building.Flags.Created;
        ResidentAI ai = Empty<ResidentAI>();
        ai.m_info = Empty<CitizenInfo>();
        ai.m_info.m_citizenAI = ai;
        session.SetValue(null, Activator.CreateInstance(session.FieldType, true));
        FieldInfo enabled = mod.GetType("MoreCitizenInstances.Mod").GetField("Enabled", All);
        hooks.GetField("Ready", All).SetValue(null, true);
        enabled.SetValue(null, true);
        try
        {
            pool.ReleaseItem(65535);
            Citizen low = citizen;
            Require(start(ai, 12, ref low, 5, 7) && low.CurrentLocation == Citizen.Location.Moving
                && lowSources == 1 && lowTargets == 1 && accepted == 0, "last native slot is available for original route selection");
            pathAvailable = true;
            Citizen fromHome = citizen;
            Require(start(ai, 12, ref fromHome, 5, 7) && accepted == 1 && lowSources == 1 && lowTargets == 1,
                "exhaustion reaches high request and skips native ushort callbacks");
            Require(!start(ai, 12, ref citizen, 5, 5) && accepted == 1, "same building rejects before allocation");
            bm.m_buildings.m_buffer[7].m_flags = Building.Flags.Created;
            Require(!start(ai, 12, ref citizen, 5, 7) && accepted == 1, "inactive target retains native rejection");
            bm.m_buildings.m_buffer[7].m_flags |= Building.Flags.Active;
            pathAvailable = false;
            Require(!start(ai, 12, ref citizen, 5, 7) && accepted == 2, "queue refusal returns false");
            enabled.SetValue(null, false);
            Require(!start(ai, 12, ref citizen, 5, 7) && accepted == 2, "disabled MCI preserves original failure");
            enabled.SetValue(null, true);
            cm.m_citizens.m_buffer[12] = citizen;
            cm.m_citizens.m_buffer[12].CurrentLocation = Citizen.Location.Moving;
            end(12, 5, 7, true);
            Require(cm.m_citizens.m_buffer[12].CurrentLocation == Citizen.Location.Work, "arrived at work");
            cm.m_citizens.m_buffer[12].CurrentLocation = Citizen.Location.Moving;
            end(12, 5, 7, false);
            Require(cm.m_citizens.m_buffer[12].CurrentLocation == Citizen.Location.Home, "failed commute returns to origin");
            pool.ReleaseItem(65535);
            Vector3 streetPosition = new Vector3(100, 2, 20);
            hooks.GetField("nativeHandoffCitizen", All).SetValue(null, 12u);
            hooks.GetField("nativeHandoffPosition", All).SetValue(null, streetPosition);
            Citizen restart = citizen;
            Require(start(ai, 12, ref restart, 5, 7) && (Vector3)pool.m_buffer[65535].m_targetPos == streetPosition &&
                pool.m_buffer[65535].m_frame0.m_position == streetPosition && accepted == 2,
                "handoff skips the overflow branch and presents the current coordinates to the native target callback");
            Console.WriteLine("PASS: executed the transformed native travel entry using current street coordinates after source setup.");
            Console.WriteLine("PASS: executed transpiled game commute against the original Array16; native success, high route, rejection, disabled, arrival and return. Scene endpoints substituted; no live hook installation.");
        }
        finally
        {
            hooks.GetField("nativeHandoffCitizen", All).SetValue(null, 0u);
            hooks.GetField("nativeHandoffPosition", All).SetValue(null, null);
            hooks.GetField("Ready", All).SetValue(null, false);
            enabled.SetValue(null, false);
            session.SetValue(null, null);
        }
    }

    private static T Empty<T>() { return (T)FormatterServices.GetUninitializedObject(typeof(T)); }
    private static CitizenManager Citizens() { return cm; }
    private static BuildingManager Buildings() { return bm; }
    private static SimulationManager Simulation() { return sm; }
    private static Harmony NoDetours(string owner) { return null; }

    private static MethodInfo VerifyPatch(Harmony ignored, MethodBase target, HarmonyMethod prefix, HarmonyMethod postfix,
        HarmonyMethod transpiler, HarmonyMethod finalizer)
    {
        Require(target != null && target.DeclaringType.Assembly == typeof(HumanAI).Assembly, "game hook target");
        Require(targets.Add(target), "duplicate core hook " + target);
        foreach (HarmonyMethod requested in new HarmonyMethod[] { prefix, postfix, transpiler, finalizer })
        {
            if (requested == null) continue;
            MethodInfo method = requested.method;
            Require(method != null && method.IsStatic, "missing hook on " + target);
            if (requested == transpiler) continue;
            ParameterInfo[] original = target.GetParameters();
            foreach (ParameterInfo arg in method.GetParameters())
            {
                Type actual = arg.ParameterType.IsByRef ? arg.ParameterType.GetElementType() : arg.ParameterType;
                Type expected = null;
                if (arg.Name == "__result") expected = ((MethodInfo)target).ReturnType;
                else if (arg.Name == "__instance") expected = target.DeclaringType;
                else
                {
                    int position;
                    if (arg.Name.StartsWith("__") && Int32.TryParse(arg.Name.Substring(2), out position))
                        expected = original[position].ParameterType;
                    else foreach (ParameterInfo source in original)
                        if (source.Name == arg.Name) expected = source.ParameterType;
                    if (expected != null && expected.IsByRef) expected = expected.GetElementType();
                }
                Require(actual == expected, "hook ABI " + method + " parameter " + arg.Name + " on " + target);
            }
        }
        return null;
    }

    // Copy ordinary managed IL into a new method with the same stack shape. Substitute only
    // listed endpoints (scene access or detour writers), leaving the branch and its labels intact.
    private static DynamicMethod Copy(MethodInfo source, Dictionary<MethodBase,MethodInfo> replacements, MethodInfo transpiler)
    {
        var signature = new List<Type>();
        if (!source.IsStatic) signature.Add(source.DeclaringType);
        foreach (ParameterInfo parameter in source.GetParameters()) signature.Add(parameter.ParameterType);
        var copy = new DynamicMethod("Offline_" + source.Name, source.ReturnType, signature.ToArray(), typeof(RuntimeHookCases).Module, true);
        ILGenerator il = copy.GetILGenerator();
        IEnumerable<CodeInstruction> code = PatchProcessor.GetOriginalInstructions(source, il);
        if (transpiler != null) code = (IEnumerable<CodeInstruction>)transpiler.Invoke(null, new object[] {code, il});
        foreach (CodeInstruction instruction in code)
        {
            Require(instruction.blocks.Count == 0, "unsupported exception block in " + source);
            foreach (Label label in instruction.labels) il.MarkLabel(label);
            MethodInfo replacement;
            MethodBase method = instruction.operand as MethodBase;
            if (method != null && (instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt
                || instruction.opcode == OpCodes.Newobj) && replacements.TryGetValue(method, out replacement))
                il.Emit(OpCodes.Call, replacement);
            else Emit(il, instruction);
        }
        return copy;
    }

    private static void Emit(ILGenerator il, CodeInstruction i)
    {
        object op = i.operand;
        if (op == null) il.Emit(i.opcode);
        else if (op is MethodInfo) il.Emit(i.opcode, (MethodInfo)op);
        else if (op is ConstructorInfo) il.Emit(i.opcode, (ConstructorInfo)op);
        else if (op is FieldInfo) il.Emit(i.opcode, (FieldInfo)op);
        else if (op is Type) il.Emit(i.opcode, (Type)op);
        else if (op is Label) il.Emit(i.opcode, (Label)op);
        else if (op is LocalBuilder) il.Emit(i.opcode, (LocalBuilder)op);
        else if (op is string) il.Emit(i.opcode, (string)op);
        else if (i.opcode.OperandType == OperandType.ShortInlineVar) il.Emit(i.opcode, Convert.ToByte(op));
        else if (i.opcode.OperandType == OperandType.ShortInlineI) il.Emit(i.opcode, Convert.ToSByte(op));
        else if (op is int) il.Emit(i.opcode, (int)op);
        else if (op is float) il.Emit(i.opcode, (float)op);
        else throw new InvalidOperationException("Unsupported offline instruction " + i);
    }

    private static Vector3 Sidewalk(ref Building building) { return new Vector3(); }
    private static bool RequestPath(object high, uint citizenId, ushort source, ushort target, Vector3 start, Vector3 finish)
    {
        Require(citizenId == 12 && source == 5 && target == 7, "unchanged trip identity");
        accepted++;
        return pathAvailable;
    }
    private static bool Allocate(CitizenManager manager, out ushort instance, ref Randomizer randomizer, CitizenInfo info, uint citizen)
    {
        if (!manager.m_instances.CreateItem(out instance, ref randomizer)) return false;
        manager.m_instances.m_buffer[instance].m_citizen = citizen;
        return true;
    }
    private static void SetSource(CitizenAI ai, ushort id, ref CitizenInstance data, ushort building)
    {
        Require(id == 65535 && building == 5, "native source kept ushort identity"); lowSources++;
    }
    private static void SetTarget(CitizenAI ai, ushort id, ref CitizenInstance data, ushort building)
    {
        Require(id == 65535 && building == 7, "native target kept ushort identity"); lowTargets++;
    }
}
