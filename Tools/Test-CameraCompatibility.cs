using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using ColossalFramework;
using HarmonyLib;
using UnityEngine;

internal static class CameraTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static void Check(bool success, string text) { if (!success) throw new Exception(text); }

    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request)
        {
            string name = new AssemblyName(request.Name).Name + ".dll";
            foreach (string folder in new[] {args[5],args[1], args[2], Path.GetDirectoryName(args[0]), Path.GetDirectoryName(args[3]), Path.GetDirectoryName(args[4])})
            {
                string path = Path.Combine(folder, name);
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        try { Assembly.LoadFrom(Path.Combine(args[5], "ColossalManaged.dll")); Run(args); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string[] args)
    {
        Assembly mod = Assembly.LoadFrom(args[0]), fps = Assembly.LoadFrom(args[3]), bnd = Assembly.LoadFrom(args[4]);
        Type adapter = mod.GetType("MoreCitizenInstances.CameraCompatibility");
        if (fps.ManifestModule.ModuleVersionId != new Guid("ece4799c-8f9e-4c30-80a3-d15a126e7329") ||
            bnd.ManifestModule.ModuleVersionId != new Guid("2a55def8-7aa9-490d-9811-932d34162313"))
        {
            Console.WriteLine("SKIP: the local camera build differs from the reviewed build");
            return;
        }
        Delegate register = Delegate.CreateDelegate(adapter.GetNestedType("CameraPatch",All),typeof(CameraTests).GetMethod("Capture",All));
        adapter.GetMethod("ConfigureGameCamera",All).Invoke(null,new object[]{register});
        adapter.GetMethod("ConfigureFps",All).Invoke(null,new object[] {fps,register});
        adapter.GetMethod("ConfigureBrokenNodes",All).Invoke(null,new object[] {bnd,register});
        Check(targetCount == 10, "Unexpected number of installed-version bindings");
        adapter.GetField("broken",All).SetValue(null,new Harmony("mci.offline.camera.bindings"));

        var manager = (CitizenManager)FormatterServices.GetUninitializedObject(typeof(CitizenManager));
        typeof(Singleton<CitizenManager>).GetField("sInstance",All).SetValue(null,manager);
        manager.m_instances = new Array16<CitizenInstance>(2);
        manager.m_instances.m_buffer[1].m_flags = CitizenInstance.Flags.Created | CitizenInstance.Flags.Character;
        manager.m_instances.m_buffer[1].m_citizen = 3;
        manager.m_citizens = new Array32<Citizen>(128);
        manager.m_citizens.m_buffer[9].m_flags = Citizen.Flags.Created;
        manager.m_citizens.m_buffer[3].m_flags = Citizen.Flags.Created;
        manager.m_citizens.m_buffer[3].m_instance = 1;
        var clock = (SimulationManager)FormatterServices.GetUninitializedObject(typeof(SimulationManager));
        typeof(Singleton<SimulationManager>).GetField("sInstance",All).SetValue(null,clock);
        clock.m_referenceFrameIndex = 8;
        object session = Activator.CreateInstance(mod.GetType("MoreCitizenInstances.PedestrianSession"),true);
        mod.GetType("MoreCitizenInstances.ProbeLoading").GetField("loadedCity",All).SetValue(null,session);
        mod.GetType("MoreCitizenInstances.Mod").GetField("Enabled",All).SetValue(null,true);
        object high = session.GetType().GetField("High",All).GetValue(session);
        Type rowType = mod.GetType("MoreCitizenInstances.HighWalker");
        object row = Activator.CreateInstance(rowType,true), view = Activator.CreateInstance(mod.GetType("MoreCitizenInstances.HighPedestrianView"));
        view.GetType().GetField("InstanceId",All).SetValue(view,65537u);
        view.GetType().GetField("CitizenId",All).SetValue(view,9u);
        view.GetType().GetField("PrefabIndex",All).SetValue(view,(ushort)1);
        view.GetType().GetField("Position",All).SetValue(view,new Vector3(12,2,63));
        view.GetType().GetField("Velocity",All).SetValue(view,new Vector3(0,0,0.5f));
        rowType.GetField("View",All).SetValue(row,view);
        high.GetType().GetMethod("Insert",All).Invoke(high,new[] { row });
        object[] gameCamera = GameCamera(mod, clock);
        DefaultToolOutline(mod, clock);

        Type cam = fps.GetType("FPSCamera.Cam.CitizenCam");
        object camera = FormatterServices.GetUninitializedObject(cam);
        cam.GetProperty("FollowID",All).SetValue(camera,9u,null);
        DynamicMethod read = copies[cam.GetMethod("GetCitizenInstance",All)];
        CitizenInstance result = (CitizenInstance)read.Invoke(null,new[] {camera});
        Check(result.m_citizen == 9 && result.GetLastFramePosition().z == 63, "High follow returned another record");
        Check((float)Copy(cam.GetMethod("GetSpeed",All),null).Invoke(null,new[] {camera}) == 8f,"Camera velocity in native units");
        object p = copies[cam.GetMethod("GetPositioning",All)].Invoke(null,new[] {camera});
        bool positionOK = false;
        foreach (FieldInfo field in p.GetType().GetFields(All))
            if (field.FieldType == typeof(Vector3) && ((Vector3)field.GetValue(p)).z == 63) positionOK = true;
        Check(positionOK, "Camera positioning");
        Type walk = fps.GetType("FPSCamera.Cam.WalkThruCam");
        Func<CitizenInstance,bool> filter = delegate(CitizenInstance c) { return c.m_citizen == 9; };
        MethodInfo candidates = walk.GetMethod("GetCitizenInstances",All);
        IEnumerable<InstanceID> ids = (IEnumerable<InstanceID>)candidates.Invoke(candidates.IsStatic ? null :
            FormatterServices.GetUninitializedObject(walk),new object[] {filter});
        object[] post = {filter,ids};
        callbacks["AddWalkThruResidents"].Invoke(null,post);
        ids = (IEnumerable<InstanceID>)post[1];
        int matches = 0;
        foreach (InstanceID id in ids) { Check(id.Citizen == 9 && id.CitizenInstance == 0,"WalkThru target identity"); matches++; }
        Check(matches == 1,"Missing or duplicate WalkThru resident");

        Type serviceType = bnd.GetType("BrokenNodeDetector.ModService");
        object service = FormatterServices.GetUninitializedObject(serviceType);
        serviceType.GetField("<Instance>k__BackingField",All).SetValue(null,service);
        Dictionary<uint,int> failed = new Dictionary<uint,int>();
        serviceType.GetField("_pfFailPerInstance",All).SetValue(service,failed);
        serviceType.GetProperty("IsWorkingCimPf",All).SetValue(service,true,null);
        adapter.GetMethod("ReportPathFailure",All).Invoke(null,new object[] {9u});
        Check(failed.Count == 1 && failed[9] == 1,"Missing Broken Nodes diagnostic event");
        Type data = bnd.GetType("BrokenNodeDetector.HighlightData"), overlay = bnd.GetType("BrokenNodeDetector.Highlighter.CitizenHighlight");
        object marker = Activator.CreateInstance(data,true), highlight = Activator.CreateInstance(overlay,true);
        adapter.GetMethod("SetHighlight",All).Invoke(null,new object[] {marker,0u,9u});
        overlay.GetMethod("SetHighlightData",All).Invoke(highlight,new[] {marker});
        object[] valid = {marker,false};
        Check(!(bool)callbacks["ValidHighlight"].Invoke(null,valid) && (bool)valid[1] &&
            (uint)data.GetField("CitizenInstanceID",All).GetValue(marker) == 0, "High highlight crossed into native storage");
        high.GetType().GetMethod("Remove",All).Invoke(high,new[] {row});
        Check((bool)callbacks["FollowHighCitizen"].Invoke(null,gameCamera), "released high citizen resumes original camera dispatch");
        Check(!(bool)callbacks["ValidHighlight"].Invoke(null,valid) && !(bool)valid[1],"Released high highlight still active");
        Check(!(bool)Copy(cam.GetMethod("IsValid",All),null).Invoke(null,new[] {camera}),"Released high camera remained valid");
        manager.m_citizens.m_buffer[9].m_instance = 1;
        manager.m_instances.m_buffer[1].m_citizen = 9;
        Check(((CitizenInstance)read.Invoke(null,new[] {camera})).m_citizen == 9 &&
            (ushort)cam.GetProperty("CitizenInstanceID",All).GetValue(camera,null) == 0,
            "FPS Camera follows the current native slot even when its stored slot was zero");
        manager.m_instances.m_buffer[1].m_citizen = 3;
        Check(((CitizenInstance)read.Invoke(null,new[] {camera})).m_citizen == 0,
            "FPS Camera rejects a native slot reused by another citizen");
        cam.GetProperty("FollowID",All).SetValue(camera,3u,null);
        cam.GetProperty("CitizenInstanceID",All).SetValue(camera,(ushort)1,null);
        Check(((CitizenInstance)read.Invoke(null,new[] {camera})).m_citizen == 3, "Legacy follow changed");
        Console.WriteLine("PASS: FPS Camera follows a high citizen into its newly assigned native slot and rejects a slot reused by another citizen.");
        Console.WriteLine("PASS: offline transformed installed FPS Camera methods for high/low follow, speed, pose and WalkThru filters; installed Broken Nodes failure counter and MCI highlight/release hooks. Unity detours and overlay rendering require a game scene.");
    }

    private static void DefaultToolOutline(Assembly mod, SimulationManager clock)
    {
        Type selection = mod.GetType("MoreCitizenInstances.ResidentSelection", true);
        Type keyType = mod.GetType("MoreCitizenInstances.PedestrianSelection", true);
        object identity = Activator.CreateInstance(keyType, All, null, new object[]{65537u,9u}, null);
        MethodInfo display = mod.GetType("MoreCitizenInstances.HighPedestrianRenderer",true).GetMethod("TryGetDisplayView", All);
        clock.m_referenceFrameIndex = 4;
        object[] args = {identity,null};
        Check((bool)display.Invoke(null,args), "matched high selection resolves to a display snapshot");
        var snapshot = (CitizenInstance)selection.GetMethod("OverlaySnapshot",All).Invoke(null,new[]{args[1]});
        foreach (CitizenInstance.Frame frame in new[]{snapshot.m_frame0,snapshot.m_frame1,snapshot.m_frame2,snapshot.m_frame3})
            Check(frame.m_position == new Vector3(12,2,61) && frame.m_velocity == Vector3.zero,
                "every native outline frame uses the selection's interpolated display position");
        Check(snapshot.m_infoIndex == 1 && snapshot.m_citizen == 0, "native outline uses only the prefab and local frames");
        args[0] = Activator.CreateInstance(keyType, All, null, new object[]{65537u,3u}, null);
        Check(!(bool)display.Invoke(null,args), "stale selection cannot outline another citizen");
        clock.m_referenceFrameIndex = 8;

        MethodInfo target = typeof(DefaultTool).GetMethod("RenderOverlay",All);
        MethodInfo draw = selection.GetMethod("TryRenderHighOverlay",All);
        var probe = new DynamicMethod("DefaultToolOverlayProbe",typeof(void),new[]{typeof(DefaultTool),typeof(RenderManager.CameraInfo)});
        ILGenerator il = probe.GetILGenerator();
        var original = new List<CodeInstruction>(PatchProcessor.GetOriginalInstructions(target,il));
        MethodInfo patch = selection.GetMethod("PatchOverlay",All);
        MethodInfo nativeDraw = typeof(CitizenInstance).GetMethod("RenderOverlay",All);
        MethodInfo baseDraw = AccessTools.DeclaredMethod(typeof(ToolBase), "RenderOverlay", new[]{typeof(RenderManager.CameraInfo)});
        for (int pass = 0; pass < 2; ++pass)
        {
            if (pass == 1) original.Insert(original.Count - 1,new CodeInstruction(OpCodes.Nop));
            var input = original.ConvertAll(delegate(CodeInstruction op) { return new CodeInstruction(op); });
            var patched = new List<CodeInstruction>((IEnumerable<CodeInstruction>)patch.Invoke(null,new object[]{input}));
            int index = patched.FindIndex(delegate(CodeInstruction op) { return op.Calls(draw); });
            Check(index > 0 && patched[index + 1].opcode == OpCodes.Brtrue, "outline uses a conditional diversion");
            int nativeIndex = patched.FindIndex(delegate(CodeInstruction op) { return op.Calls(nativeDraw); });
            Check(nativeIndex > index && Equals(patched[nativeIndex + 1].operand,patched[index + 1].operand),
                "high and native outlines share the original continuation");
            Label done = (Label)patched[index + 1].operand;
            int tail = patched.FindIndex(delegate(CodeInstruction op) { return op.labels.Contains(done); });
            Check(tail > nativeIndex && patched[tail + 2].Calls(baseDraw), "high outline keeps the base tool's render pass");
            Check(patched[index + 3].Calls(AccessTools.PropertyGetter(typeof(InstanceID), "Type")),
                "a missed high outline keeps the native dispatch");
        }
        Console.WriteLine("PASS: default-tool outline uses the original citizen branch continuation with and without added closing instructions, and an owner-checked full-width interpolated snapshot.");
    }

    private static object[] GameCamera(Assembly mod, SimulationManager clock)
    {
        FieldInfo registry = typeof(PrefabCollection<CitizenInfo>).GetField("m_simulationPrefabs",All);
        object list = Activator.CreateInstance(registry.FieldType);
        FieldInfo buffer = list.GetType().GetField("m_buffer",All);
        Type type = buffer.FieldType.GetElementType();
        Array entries = Array.CreateInstance(type, 2);
        object entry = Activator.CreateInstance(type);
        var prefab = (CitizenInfo)FormatterServices.GetUninitializedObject(typeof(CitizenInfo));
        prefab.m_radius = 0.4f;
        prefab.m_height = 1.8f;
        type.GetField("m_prefab",All).SetValue(entry,prefab);
        entries.SetValue(entry,1);
        buffer.SetValue(list,entries);
        registry.SetValue(null,list);

        InstanceID high = InstanceID.Empty;
        high.Citizen = 9u;
        Check(InstanceManager.IsValid(high), "the actual vanilla follow registration accepts the full citizen key");
        clock.m_referenceFrameIndex = 4;
        object[] camera = {true,high,Vector3.zero,Quaternion.identity,Vector2.zero,0f,false};
        MethodInfo follow = callbacks["FollowHighCitizen"];
        Check(!(bool)follow.Invoke(null,camera) && (bool)camera[6] && ((Vector3)camera[2]).z == 61f &&
            ((Vector2)camera[4]).y == 45f && (float)camera[5] > 41f, "vanilla camera follows interpolated high pose with the native zoom convention");
        camera[0] = false;
        camera[4] = new Vector2(30f,25f);
        camera[5] = 123f;
        Check(!(bool)follow.Invoke(null,camera) && ((Vector2)camera[4]).y == 25f && (float)camera[5] == 123f,
            "ongoing follow preserves manual camera settings");
        InstanceID low = InstanceID.Empty;
        low.CitizenInstance = 1;
        object[] ordinary = {true,low,Vector3.zero,Quaternion.identity,Vector2.zero,0f,false};
        Check((bool)follow.Invoke(null,ordinary) && (Vector3)ordinary[2] == Vector3.zero, "ordinary native instance continues through stock follow");
        MethodInfo getPosition = mod.GetType("MoreCitizenInstances.OverflowHooks").GetMethod("PositionOfHighCitizen",All);
        object[] pose = {high,Vector3.zero,Quaternion.identity,Vector3.zero,false};
        Check(!(bool)getPosition.Invoke(null,pose) && (bool)pose[4] && ((Vector3)pose[1]).z == 61f,
            "public game position and follow see the same point");
        clock.m_referenceFrameIndex = 8;
        Console.WriteLine("PASS: native camera accepts the 32-bit citizen key and follows its interpolated high pose, preserving native IDs and manual zoom.");
        return camera;
    }

    private static readonly Dictionary<MethodInfo,DynamicMethod> copies = new Dictionary<MethodInfo,DynamicMethod>();
    private static readonly Dictionary<string,MethodInfo> callbacks = new Dictionary<string,MethodInfo>();
    private static int targetCount;
    private static void Capture(MethodInfo target, HarmonyMethod prefix, HarmonyMethod postfix, HarmonyMethod transpiler)
    {
        Check(target != null,"Missing patch target");
        targetCount++;
        if (prefix != null) callbacks.Add(prefix.method.Name,prefix.method);
        if (postfix != null) callbacks.Add(postfix.method.Name,postfix.method);
        if (transpiler != null) copies.Add(target,Copy(target,transpiler.method));
    }

    private static DynamicMethod Copy(MethodInfo target, MethodInfo transpiler)
    {
        List<Type> parameters = new List<Type>();
        if (!target.IsStatic) parameters.Add(target.DeclaringType);
        foreach (ParameterInfo p in target.GetParameters()) parameters.Add(p.ParameterType);
        DynamicMethod copy = new DynamicMethod("CameraTest_" + target.Name,target.ReturnType,parameters.ToArray(),typeof(CameraTests).Module,true);
        ILGenerator il = copy.GetILGenerator();
        IEnumerable<CodeInstruction> code = PatchProcessor.GetOriginalInstructions(target,il);
        if (transpiler != null)
            code = (IEnumerable<CodeInstruction>)transpiler.Invoke(null,transpiler.GetParameters().Length == 2 ?
                new object[]{code,target} : new object[]{code});
        var emit = (Action<ILGenerator,CodeInstruction>)Delegate.CreateDelegate(typeof(Action<ILGenerator,CodeInstruction>),
            typeof(RuntimeHookCases).GetMethod("Emit",All));
        foreach (CodeInstruction instruction in code)
        {
            Check(instruction.blocks.Count == 0,"Unexpected exception block in " + target.Name);
            foreach (Label label in instruction.labels) il.MarkLabel(label);
            DynamicMethod nested;
            MethodInfo method = instruction.operand as MethodInfo;
            if (method != null && instruction.Calls(method) && copies.TryGetValue(method,out nested)) il.Emit(OpCodes.Call,nested);
            else if (instruction.operand is float) il.Emit(instruction.opcode,(float)instruction.operand);
            else if (instruction.operand is Label[]) il.Emit(instruction.opcode,(Label[])instruction.operand);
            else emit(il,instruction);
        }
        return copy;
    }
}
