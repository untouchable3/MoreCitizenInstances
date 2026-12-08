# MCI integration guide for mod developers

[简体中文](MCI_COMPATIBILITY_GUIDE.md)

This guide covers More Citizen Instances (MCI) **0.2.25-experimental** for Cities: Skylines 1. Statistics panels, cameras, and map tools can query expanded-pool pedestrians. Watch It! can also take over its own combined instance counts.

## Build locally

You need Windows, a local installation of Cities: Skylines 1, and Harmony 2. Replace the example path with your installation path. The build looks for Harmony 2 in the corresponding Steam Workshop directory. Use `-HarmonyDirectory` to specify another directory, or `-HarmonyApiPath` to specify the API DLL directly.

```powershell
powershell -NoProfile -File .\build.ps1 -GameDirectory "D:\SteamLibrary\steamapps\common\Cities_Skylines"
```

Add `-RunSelfTest` to run the offline regression suite. Some tests require the corresponding third-party Workshop mods. Build output goes to `dist/`.

## Choose the right ID

A resident has a citizen ID (`citizenId`). While walking, the resident also has a pedestrian instance ID (`instanceId`). Both fit in a `uint` and identify different records.

| Input | Lookup |
| --- | --- |
| Native instance ID, 1–65,535 | Use the game's existing instance lookup. |
| Expanded-pool instance ID, 65,536–131,071 | Call `TryGetHighPedestrian` to get its citizen ID and position. |
| Citizen ID | Call `TryGetHighInstanceId` to look up that citizen's current high-ID instance. If it returns `false`, continue with your existing logic. |

Keep instance IDs as `uint` in fields, parameters, and caches. Casting instance `65537` to `ushort` yields `1`, which can select a different pedestrian. The expanded pool supports ordinary residents on foot. Transit waiting, tourists, and animals use the original game systems.

## Public citizen instance API

The assembly is `MoreCitizenInstances.dll`. The public type is `MoreCitizenInstances.CitizenInstanceApi`. These query members are static and read-only.

| Member | Result |
| --- | --- |
| `uint FirstHighId`, `uint LastHighId` | Inclusive bounds of the expanded-pool instance ID range. |
| `int HighInstanceCount` | Number of occupied slots in the expanded pool. Returns zero without a city session. |
| `bool TryGetHighInstanceUsage(out int used, out int capacity)` | Added in 0.2.3. Returns occupancy and capacity when MCI and the expanded pool are active in a city. Otherwise returns `false` and sets both outputs to zero. |
| `bool TryGetHighPedestrian(uint instanceId, out uint citizenId, out Vector3 position)` | Returns the citizen ID and simulation position from the same lookup. On failure it returns `false`, citizen ID zero, and a zero vector. |
| `bool TryGetHighInstanceId(uint citizenId, out uint instanceId)` | Returns the citizen's current high-ID instance. On failure it returns `false` and instance ID zero. |
| `bool TryPickHighPedestrian(Ray ray, float maxDistance, out uint instanceId, out uint citizenId, out float distance)` | Added in 0.2.10. On the main thread, picks a high-ID pedestrian visible to the camera. Distances are in game world units. Perform your existing scene raycast first. Pass the nearest native hit distance as a finite, positive upper bound, or use your tool's normal ray distance when there is no native hit. |

EManagersLib's `RaycastOutput.m_citizenInstance` and CSUtil's `GoToCitizenInstance` use 16-bit instance IDs. Store both IDs as `uint` in the map tool's selection state. Pass the citizen ID via `InstanceID.Citizen` to use the stock camera's `SetTarget`, `InstanceManager.GetPosition`, and `DefaultTool.OpenWorldInfoPanel`. A high-ID pedestrian hit from `DefaultTool.GetHoverInstance` also returns a citizen-typed ID. Continue using the existing raycast result and native instance ID for low-ID targets.

When updating a camera or map selection, recheck who owns the instance. Save the citizen ID when the pedestrian is first selected. Clear the selection when the lookup fails, the instance is assigned to another citizen, or the city changes. Both IDs can be reused.

```csharp
using MoreCitizenInstances;
using UnityEngine;

internal static class PedestrianTracking
{
    internal static bool TryFollow(uint instanceId, uint expectedCitizenId, out Vector3 position)
    {
        uint citizenId;
        if (CitizenInstanceApi.TryGetHighPedestrian(instanceId, out citizenId, out position)
            && citizenId == expectedCitizenId)
            return true;
        position = default(Vector3);
        return false;
    }
}
```

For statistics that read `CitizenManager.m_instanceCount` directly, add `HighInstanceCount` to get the combined active count. The expanded pool has 65,536 slots. The Watch It! **Citizen Instances** figure already includes both pools when MCI's counting adapter is active.

## Make MCI an optional dependency

If MCI is required, reference its DLL at compile time. To support players without MCI, reference the game assemblies and bind the API at runtime. This example binds only the position lookup.

```csharp
using System;
using System.Reflection;
using UnityEngine;

internal static class OptionalMci
{
    internal delegate bool Lookup(uint instanceId, out uint citizenId, out Vector3 position);

    internal static Lookup Bind(Assembly assembly)
    {
        if (assembly == null || assembly.GetName().Name != "MoreCitizenInstances") return null;
        Type api = assembly.GetType("MoreCitizenInstances.CitizenInstanceApi", false);
        if (api == null) return null;
        Type[] signature = {
            typeof(uint), typeof(uint).MakeByRefType(), typeof(Vector3).MakeByRefType()
        };
        MethodInfo method = api.GetMethod("TryGetHighPedestrian",
            BindingFlags.Public | BindingFlags.Static, null, signature, null);
        if (method == null || method.ReturnType != typeof(bool)) return null;
        return (Lookup)Delegate.CreateDelegate(typeof(Lookup), method, false);
    }
}
```

Enumerate enabled plugins with `PluginManager.instance.GetPluginsInfo()`. For entries where `plugin.isEnabled` is true, pass assemblies from `plugin.GetAssemblies()` to `Bind` and cache the delegate it returns. Use your existing logic if binding fails. Bind again when entering a city or when the enabled mods change. Clear the delegate when the integration is disabled. Your package can ship its own integration code and use the copy of MCI installed by the player.

## Provide solid road or node objects

Register a provider with `MoreCitizenInstances.RoadObstacleApi.Register(string owner, RoadObstacleApi.Provider provider)`. Keep the returned `IDisposable`. MCI calls the provider on the simulation thread for the current pedestrian segment and the next segment. Report nearby solid objects that obstruct walking, such as custom railing posts, street furniture, or columns. Each entry takes a world-space base position, radius, and height in game units.

```csharp
IDisposable registration = RoadObstacleApi.Register("Your Mod", (segment, startNode, endNode, obstacles) =>
{
    Vector3 basePosition;
    if (TryGetSolidNodeObject(startNode, out basePosition))
        obstacles.Add(new RoadObstacleApi.Obstacle(basePosition, 0.4f, 1.8f));
});
```

Your mod implements `TryGetSolidNodeObject`. Check either endpoint as appropriate for the objects and walking path. Avoid reporting stock lane or building props a second time. Read only layout data safe for the simulation thread. Use the output list only during the callback. Each provider can submit up to 128 entries per call, and MCI accepts up to 1,024 custom obstacles per segment. Radius must be greater than zero and at most 32. Height must be greater than zero and at most 128.

Normal segment changes, flag changes, registration, and disposal invalidate the cache. Call `RoadObstacleApi.Invalidate()` after independent layout changes. Routine queries are cached for up to 32 simulation frames. Dispose the registration and clear city data when unloading. If a provider throws, MCI discards its output for that call and records the first exception for that registration.

## Work with MCI's existing integrations

| Feature | Behavior |
| --- | --- |
| Watch It! instance counts | MCI supplies combined counts by default. Watch It! can register for protocol 1 and count them itself. A separate statistics panel can query the pool without registering. |
| Loading Screen Mod Revisited recovery | MCI requests removal from the expanded pool when LSM Revisited runs its remove-instances operation. The cleanup entry point is internal to MCI. |
| Movable Bridge crossings | MCI queries the bridge's crossing rules. The integration does not install a patch on Movable Bridge that it needs to withdraw. |

The Compatibility tab shows active features. The diagnostics bundle's `compatibility.txt` includes build checks and registered Harmony patches with their owners and build IDs. MCI also adapts specific features in TM:PE, Transfer Manager CE, More Citizen Units, FPS Camera, and Broken Nodes Detector. Walking to a parked car, waiting for transit, and transferring continue to use the original pool.

### Watch It! counting handoff (protocol 1)

Use `CitizenInstanceApi.TrySetWatchItNativeCounting(Assembly provider, int protocolVersion, bool enabled)` from the main-thread enable and disable callbacks, outside a statistics update. Pass Watch It!'s own assembly. For older MCI versions, use the optional-binding pattern above. Continue using the existing count when the signature is unavailable. Compile this example inside the Watch It! assembly.

```csharp
using MoreCitizenInstances;

internal static class WatchItMciCounts
{
    private static bool native;

    internal static void Enable()
    {
        native = CitizenInstanceApi.TrySetWatchItNativeCounting(typeof(WatchItMciCounts).Assembly, 1, true);
    }

    // Call once after computing the original Citizen Instances usage and capacity.
    internal static void AddHighPool(ref int amount, ref int capacity, ref bool modded)
    {
        int used, slots;
        if (native && CitizenInstanceApi.TryGetHighInstanceUsage(out used, out slots))
        {
            amount += used;
            capacity += slots;
            modded = true;
        }
    }

    internal static void Disable()
    {
        if (native && CitizenInstanceApi.TrySetWatchItNativeCounting(typeof(WatchItMciCounts).Assembly, 1, false))
            native = false;
    }
}
```

- **Take over counting.** Add expanded-pool counts after registration succeeds. If Watch It! loads first, MCI records the registration and skips its counting patch. If MCI loads first, it withdraws its own counting postfix before returning success. An unknown protocol or multiple loaded Watch It! assemblies on first registration cause it to return `false`.
- **Return counting to MCI.** Call `Disable` when turning off native counting or disabling Watch It!. On success, MCI clears the registration and restores its counting patch when enabled and the target is available. If the target signature changed, the diagnostic event log records the failure.
- **Account for lifecycle changes.** Registering or releasing the same assembly more than once is safe. Registration follows Watch It!'s enabled state and survives city changes and re-enabling MCI. Query pool availability each time the panel refreshes. The Compatibility tab shows **Native count** when Watch It! has taken over and **Instance count** when MCI's adapter is active.

## Verify the integration

- **Optional installation.** Exercise the feature with MCI absent, installed but disabled, and enabled. Confirm the first two cases can still handle native pedestrians.
- **Identity and reuse.** Use the MCI pedestrian test tool to request free instance IDs `1` and `65537`. Follow and delete the high-ID pedestrian, then confirm the camera stops following it. Spawn another resident at `65537` and confirm the old selection stays cleared.
- **Counts and saves.** Record both pool counts. Spawn one high-ID pedestrian, confirm the combined total increases by one, and delete it to restore the previous total. Check that selection clears when returning to the main menu or changing cities. While restoring a saved city, honor the query's Boolean return value before showing a pedestrian.

[Citizen instance API](Source/CitizenInstanceApi.cs) · [Watch It! and LSM hooks](Source/OverflowHooks.cs) · [Bridge crossing integration](Source/CitizenSignals.cs) · [Road obstacle API](Source/RoadObstacleApi.cs)
