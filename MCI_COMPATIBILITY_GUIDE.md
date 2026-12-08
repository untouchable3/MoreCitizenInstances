# MCI 第三方模组兼容指南

[English](MCI_COMPATIBILITY_GUIDE.en.md)

适用于《城市：天际线》一代的 More Citizen Instances **0.2.25-experimental**。统计面板、相机和市民工具可以查询高位行人。Watch It! 还可以主动接管自己的实例计数。

## 本地构建

构建需要 Windows、已安装的《城市：天际线》一代和 Harmony 2。请将下例中的游戏目录换为自己的安装目录。Steam 工坊的 Harmony 2 依赖可通过游戏安装目录查找，也可用 `-HarmonyDirectory` 指定。若 API DLL 位于其他目录，用 `-HarmonyApiPath` 指定文件。

```powershell
powershell -NoProfile -File .\build.ps1 -GameDirectory "D:\SteamLibrary\steamapps\common\Cities_Skylines"
```

加上 `-RunSelfTest` 可执行离线回归。部分用例需要对应的第三方工坊模组。构建结果在 `dist/`。

## 第三方道路和节点道具

通过 `MoreCitizenInstances.RoadObstacleApi.Register(string owner, RoadObstacleApi.Provider provider)` 登记一个提供方，并保存返回的 `IDisposable`。MCI 在模拟线程查询高位行人当前步行路段及接续路段时调用提供方。报送当前路段或其端点附近会阻挡该路段行人的实物，例如自定义护栏柱、节点家具或立柱。填写底部世界坐标、半径和高度，单位与游戏世界坐标一致。

```csharp
IDisposable registration = RoadObstacleApi.Register("Your Mod", (segment, startNode, endNode, obstacles) =>
{
    Vector3 basePosition;
    if (TryGetSolidNodeObject(startNode, out basePosition))
        obstacles.Add(new RoadObstacleApi.Obstacle(basePosition, 0.4f, 1.8f));
});
```

`TryGetSolidNodeObject` 由适配模组实现。根据物体和通行路线的关系处理两个节点，避免重复提交原版车道和建筑道具。回调只应读取模拟线程可以访问的布局快照，且只在调用期间使用输出列表。提供方每次最多提交 128 项，单条路段合计最多采纳 1,024 个自定义障碍。半径可取大于 0 至 32，高度可取大于 0 至 128。

常规路段修改、标志变化、注册和释放都会使缓存失效。独立布局变更后调用 `RoadObstacleApi.Invalidate()`，使下一次查询重新读取。普通查询最多缓存 32 模拟帧。卸载城市时释放注册并清理城市数据。提供方发生异常时，它本次返回的道具会被丢弃，诊断记录该注册首次报错。

## 先选对 ID

一个居民有市民 ID（`citizenId`），步行时还会有行人实例 ID（`instanceId`）。两个值在代码里都可以是 `uint`，含义各自独立。

| 手上有什么 | 应该怎样查 |
|---|---|
| 原版实例 ID，1–65,535 | 沿用游戏原有的实例查询 |
| 高位实例 ID，65,536–131,071 | 调用 `TryGetHighPedestrian`，取得所属市民和位置 |
| 市民 ID | 调用 `TryGetHighInstanceId` 查这个市民当前的高位行人。返回 `false` 时继续原有逻辑 |

实例 ID 在字段、参数和缓存中都要保留为 `uint`。例如，把高位实例 `65537` 截成 `ushort` 会得到 `1`，可能选中另一个人。当前高位池覆盖普通步行居民，公交候车、游客和动物仍走原版路径。

## 已发布的接口

程序集为 `MoreCitizenInstances.dll`，公开类型为 `MoreCitizenInstances.CitizenInstanceApi`。以下成员均为静态，只读。

| 成员 | 返回什么 |
|---|---|
| `uint FirstHighId`、`uint LastHighId` | 高位实例 ID 的起止值，包含两端，可用于分流查询 |
| `int HighInstanceCount` | 当前高位池占用数。没有城市会话时返回 0 |
| `bool TryGetHighInstanceUsage(out int used, out int capacity)` | 0.2.3 新增。MCI 和高位池已启用且有城市会话时，返回占用数与容量；其余情况返回 `false`，两个输出均为 0 |
| `bool TryGetHighPedestrian(uint instanceId, out uint citizenId, out Vector3 position)` | 成功时返回同一次读取的市民 ID 和模拟位置。失败时输出 0 和零向量 |
| `bool TryGetHighInstanceId(uint citizenId, out uint instanceId)` | 成功时返回该市民当前的高位实例 ID。失败时输出 0 |
| `bool TryPickHighPedestrian(Ray ray, float maxDistance, out uint instanceId, out uint citizenId, out float distance)` | 0.2.10 新增。在主线程拾取摄像机可见的高位行人。距离以游戏世界单位计。先执行现有场景射线查询，再把最近原版命中的距离作为有限的正数上限传入。 |

EManagersLib 的 `RaycastOutput.m_citizenInstance` 和 CSUtil 的 `GoToCitizenInstance` 使用 16 位实例 ID。地图工具接入高位拾取时在自己的选择状态中保存两个 `uint`。通过 `InstanceID.Citizen` 传递市民 ID，可调用原版相机 `SetTarget`、`InstanceManager.GetPosition` 和 `DefaultTool.OpenWorldInfoPanel` 跟随、定位及打开居民面板，`DefaultTool.GetHoverInstance` 对高位命中也返回该市民类型。旧射线结果结构和原版实例 ID 继续用于低位对象。

**相机和选取工具**可以在更新时复核归属。示例中的 `expectedCitizenId` 是初次选中行人时记下的市民 ID。若实例槽位已分配给另一个市民 ID，就结束跟随。两个编号都有复用的可能，发现查询失败或切换城市时应清掉选取状态。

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

**统计工具**若直接读取原版的 `CitizenManager.m_instanceCount`，活动实例总数为该值加上 `HighInstanceCount`。高位池提供 65,536 个槽位。Watch It! 的 `Citizen Instances` 结果在 MCI 计数补丁生效时已经包含两池，对这个结果再累加会重复计数。

## 将 MCI 作为可选依赖

如果你的模组要求安装 MCI，可以在编译时引用它的 DLL，直接使用上面的示例。若希望未安装 MCI 的玩家也能使用你的模组，可以只引用游戏程序集，在运行时绑定所需方法。下面是仅绑定位置查询的完整示例。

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

从游戏的 `PluginManager.instance.GetPluginsInfo()` 枚举已启用的插件（`plugin.isEnabled`），将 `plugin.GetAssemblies()` 中的程序集传给 `Bind`，缓存成功返回的委托。若没有匹配项，就继续走原版功能。在进城或模组启用状态变更时重新绑定，停用时清掉委托。这样每帧跟随行人只需要调用委托。将 MCI 作为可选依赖时，发行包只需包含你自己的集成代码。

## 与 MCI 现有适配共存

| 功能 | 当前处理方式 | 第三方接入时要注意什么 |
|---|---|---|
| Watch It! 实例计数 | 默认由 MCI 汇总；Watch It! 注册协议 1 后自行统计 | 自建面板可独立查询用量，无需注册 |
| LSM Revisited 读档清理 | LSM 执行「移除行人实例」时，MCI 的后置补丁请求清理高位池 | 清理入口属于 MCI 内部 |
| Movable Bridge 桥梁通行 | MCI 主动查询活动桥的停行规则 | 这是 MCI 调用桥梁模组的规则，该集成没有要撤下的第三方补丁 |

兼容列表显示当前启用的适配功能。版本核对结果可在诊断包的 `compatibility.txt` 中查看。统计交接以 Watch It! 的显式注册为准。

MCI 还接入了 TM:PE 的行人横道规则与抵达记录、车辆近距离让行、Transfer Manager CE 的建筑通勤统计与定位、More Citizen Units 读档重建、FPS Camera 跟随和 Broken Nodes Detector 的寻路诊断。高位池模拟普通居民步行。停车找车、公交候车和换乘使用原版池。诊断包的 `compatibility.txt` 附当前实际注册的 Harmony 方法、来源与构建标识，可用来对照其他版本或动态安装的补丁。

## Watch It! 实例计数交接（协议 1）

入口为 `CitizenInstanceApi.TrySetWatchItNativeCounting(Assembly provider, int protocolVersion, bool enabled)`。在 Watch It! 的主线程启停回调中调用，避开正在执行的计数方法。传入 Watch It! 自身的程序集。适配旧版 MCI 时，按上节的可选依赖方式探测这个签名；找不到时沿用原有统计。以下示例应编译在 Watch It! 程序集内。

```csharp
using MoreCitizenInstances;

internal static class WatchItMciCounts
{
    private static bool native;

    internal static void Enable()
    {
        native = CitizenInstanceApi.TrySetWatchItNativeCounting(typeof(WatchItMciCounts).Assembly, 1, true);
    }

    // 在 Citizen Instances 一栏算完原版用量和容量后调用一次。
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

- **接管。** 注册成功才开始自行累加。Watch It! 先加载时，MCI 记下声明并跳过后续的计数补丁。MCI 先加载时，它仅撤下自己的计数后置补丁，再返回成功。未知协议或首次注册时存在多个 WatchIt 程序集会返回 `false`。
- **交还。** 关闭原生计数或停用 Watch It! 时调用 `Disable`。返回成功表示声明已解除，MCI 在启用且适配目标可用时恢复计数补丁。若目标签名已变，诊断事件会记录安装失败。
- **生命周期。** 同一程序集重复注册或交还均可。声明跟随 Watch It! 的启停，可跨城市及 MCI 的重新启用；高位池是否可统计，应在刷新面板时查询。兼容列表显示「原生计数」或「实例计数」，分别对应 Watch It! 接管和 MCI 补丁生效。

## 接入验收

- **可选安装**：分别在 MCI 缺席、已安装但停用、已启用时打开自己的功能，确认前两种仍能处理原版行人。
- **身份与复用**：用 MCI 行人测试工具分别指定实例 `1` 和 `65537`（需空闲槽位）。选中高位行人，删除后确认相机结束跟随。再次生成实例 `65537`，确认工具不会恢复之前的选取。
- **统计与读档**：记录两池计数，单独生成一个高位行人，总数应增加 1；删除后应恢复。回主菜单或切换城市后，确认旧选取已清空。读档恢复期间，按查询返回的布尔值决定是否显示行人。

公开签名和现有适配可在 MCI 源码中核对。[查询 API](Source/CitizenInstanceApi.cs) · [Watch It! 与 LSM 补丁](Source/OverflowHooks.cs) · [活动桥接入](Source/CitizenSignals.cs)
