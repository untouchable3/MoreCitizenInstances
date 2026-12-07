using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal struct PedestrianSelection
    {
        internal readonly uint InstanceId;
        internal readonly uint CitizenId;

        internal PedestrianSelection(uint instanceId, uint citizenId)
        {
            InstanceId = instanceId;
            CitizenId = citizenId;
        }

        internal string Label { get { return ModLanguage.Text("实例 #", "Instance #") + InstanceId + ModLanguage.Text(" · 市民 #", " · Citizen #") + CitizenId; } }

        internal static bool TryRead(CitizenManager manager, ushort id, out PedestrianSelection selection)
        {
            selection = default(PedestrianSelection);
            CitizenInstance[] instances = manager.m_instances.m_buffer;
            if (id == 0 || id >= instances.Length)
                return false;

            CitizenInstance data = instances[id];
            const CitizenInstance.Flags mask = CitizenInstance.Flags.Created | CitizenInstance.Flags.Character
                | CitizenInstance.Flags.Deleted | CitizenInstance.Flags.InsideBuilding
                | CitizenInstance.Flags.RidingBicycle | CitizenInstance.Flags.EnteringVehicle
                | CitizenInstance.Flags.WaitingTransport | CitizenInstance.Flags.WaitingTaxi
                | CitizenInstance.Flags.Underground | CitizenInstance.Flags.Transition
                | CitizenInstance.Flags.Blown | CitizenInstance.Flags.Floating;
            const CitizenInstance.Flags required = CitizenInstance.Flags.Created | CitizenInstance.Flags.Character;
            if ((data.m_flags & mask) != required)
                return false;
            CitizenInfo info = data.Info;
            if (info == null || !(info.m_citizenAI is ResidentAI))
                return false;

            Citizen[] citizens = manager.m_citizens.m_buffer;
            uint citizenId = data.m_citizen;
            if (citizenId == 0 || citizenId >= citizens.Length || citizens[citizenId].m_instance != id
                || (citizens[citizenId].m_flags & (Citizen.Flags.Created | Citizen.Flags.Dead)) != Citizen.Flags.Created
                || citizens[citizenId].m_vehicle != 0)
                return false;

            selection = new PedestrianSelection(id, citizenId);
            return true;
        }

        internal bool IsCurrent(CitizenManager manager)
        {
            PedestrianSelection current;
            return InstanceId < HighInstancePool.FirstId && TryRead(manager, (ushort)InstanceId, out current)
                && current.CitizenId == CitizenId;
        }
    }

    internal sealed class PedestrianResult
    {
        internal readonly string Text;
        internal readonly PedestrianSelection? Selection;

        internal PedestrianResult(string text) : this(text, null) { }

        internal PedestrianResult(string text, PedestrianSelection? selection)
        {
            Text = text;
            Selection = selection;
        }
    }

    internal sealed class PedestrianSession
    {
        private const float SnapDistance = 32f;
        private const float ArrivalDistanceSquared = 9f;
        private const uint RouteTimeoutFrames = 16384;

        private sealed class WalkingTest
        {
            internal PedestrianSelection Pedestrian;
            internal Vector3 Destination;
            internal Vector3 Origin;
            internal uint StartedAt;
            internal bool ReportedMovement;
        }

        private readonly Dictionary<uint, ushort> testCitizens = new Dictionary<uint, ushort>();
        private volatile bool hasNativeTests;
        internal bool HasNativeTests { get { return hasNativeTests; } }
        private WalkingTest walking;
        internal readonly HighPedestrians High = new HighPedestrians();
        internal readonly NativeInstanceReserve Reserve = new NativeInstanceReserve();
        internal readonly NativeTrafficOccupancy Traffic = new NativeTrafficOccupancy();
        private readonly uint[] resumedOwners = new uint[65536], resumeFrames = new uint[65536];

        internal void MarkNativeResume(ushort instance, uint citizen, uint frame)
        {
            resumedOwners[instance] = citizen;
            resumeFrames[instance] = frame;
        }

        internal bool RecentlyResumed(ushort instance, uint citizen, uint frame)
        {
            return citizen != 0 && resumedOwners[instance] == citizen &&
                unchecked(frame - resumeFrames[instance]) < 4096;
        }
        internal volatile PedestrianResult RouteResult;

        internal bool IsManualNative(uint citizen, ushort instance)
        {
            if (!hasNativeTests || citizen == 0 || instance == 0) return false;
            ushort tracked;
            lock (testCitizens) return testCitizens.TryGetValue(citizen, out tracked) && tracked == instance;
        }

        internal void ForgetNativeTest(uint citizen)
        {
            if (!hasNativeTests) return;
            lock (testCitizens)
            {
                testCitizens.Remove(citizen);
                hasNativeTests = testCitizens.Count != 0;
            }
        }

        internal PedestrianResult Spawn(Vector3 point, uint instanceId)
        {
            if (instanceId >= HighInstancePool.FirstId || (instanceId == 0 && OverflowHooks.Ready
                && OverflowHooks.NativePoolFull(Singleton<CitizenManager>.instance.m_instances)))
                return OverflowHooks.Ready ? High.Spawn(point, instanceId) : new PedestrianResult(ModLanguage.Text("高位行人功能未就绪，请查看兼容列表和诊断包。", "The high-ID pool is unavailable. Check compatibility and diagnostics."));
            return SpawnNative(point, (ushort)instanceId);
        }

        private PedestrianResult SpawnNative(Vector3 point, ushort requestedId)
        {
            PathUnit.Position lane;
            if (!FindLane(point, out lane))
                return new PedestrianResult(ModLanguage.Text("点位附近 32 米内没有可用的人行道。", "No usable sidewalk within 32 m of the point."));

            Vector3 position = PathManager.CalculatePosition(lane);
            CitizenManager manager = Singleton<CitizenManager>.instance;
            SimulationManager simulation = Singleton<SimulationManager>.instance;
            Randomizer exact;
            if (requestedId != 0 && !ExactInstanceId.TryChoose(manager.m_instances, requestedId, out exact))
                return new PedestrianResult(ModLanguage.Text("实例 #", "Instance #") + requestedId + ModLanguage.Text(" 无法分配。请选择已确认空闲的原版实例 ID。", " could not be allocated. Choose a free native instance ID."));

            const int age = 120;
            uint citizenId;
            if (!manager.CreateCitizen(out citizenId, age, 0, ref simulation.m_randomizer))
                return new PedestrianResult(ModLanguage.Text("市民记录池没有空闲槽位。", "No free citizen record slots."));

            ushort instanceId = 0;
            bool spawned = false;
            try
            {
                CitizenInfo info = manager.m_citizens.m_buffer[citizenId].GetCitizenInfo(citizenId);
                if (info == null || !(info.m_citizenAI is ResidentAI))
                    return new PedestrianResult(ModLanguage.Text("找不到普通居民行人模型。", "No pedestrian model found for an ordinary resident."));

                if (requestedId == 0)
                {
                    if (!manager.CreateCitizenInstance(out instanceId, ref simulation.m_randomizer, info, citizenId))
                        return new PedestrianResult(ModLanguage.Text("原版实例池已满。", "The native instance pool is full."));
                }
                else
                {
                    if (!ExactInstanceId.TryChoose(manager.m_instances, requestedId, out exact)
                        || !manager.CreateCitizenInstance(out instanceId, ref exact, info, citizenId)
                        || instanceId != requestedId)
                        return new PedestrianResult(ModLanguage.Text("原版分配器没有返回指定实例 ID。", "The native allocator did not return the requested instance ID."));
                }

                CitizenInstance[] instances = manager.m_instances.m_buffer;
                CitizenInstance.Frame frame = new CitizenInstance.Frame
                {
                    m_position = position,
                    m_rotation = Quaternion.identity
                };
                instances[instanceId].m_frame0 = instances[instanceId].m_frame1 =
                    instances[instanceId].m_frame2 = instances[instanceId].m_frame3 = frame;
                instances[instanceId].m_lastFrame = 0;
                instances[instanceId].m_targetPos = new Vector4(position.x, position.y, position.z, 1f);
                instances[instanceId].m_flags |= CitizenInstance.Flags.HangAround;
                manager.m_citizens.m_buffer[citizenId].CurrentLocation = Citizen.Location.Moving;
                instances[instanceId].Spawn(instanceId);

                PedestrianSelection selection;
                if (!PedestrianSelection.TryRead(manager, instanceId, out selection) || selection.CitizenId != citizenId)
                    return new PedestrianResult(ModLanguage.Text("生成后无法确认市民和行人实例的双向引用，已撤销。", "The citizen and instance could not be matched. Spawn reverted."));

                lock (testCitizens)
                {
                    testCitizens[citizenId] = instanceId;
                    hasNativeTests = true;
                }
                spawned = true;
                return new PedestrianResult(ModLanguage.Text("已生成并选中 ", "Spawned and selected ") + selection.Label + ModLanguage.Text(" · 请选择另一个点位开始步行。", " · Pick another point to start walking."), selection);
            }
            finally
            {
                if (!spawned)
                    manager.ReleaseCitizen(citizenId);
            }
        }

        internal PedestrianResult Walk(PedestrianSelection selection, Vector3 target)
        {
            if (selection.InstanceId >= HighInstancePool.FirstId)
                return High.Walk(selection, target);
            CitizenManager manager = Singleton<CitizenManager>.instance;
            if (!selection.IsCurrent(manager))
                return new PedestrianResult(ModLanguage.Text("所选行人已离开或实例被复用，请重新选择。", "The pedestrian left or its instance was reused. Select again."), default(PedestrianSelection));

            CitizenInstance[] instances = manager.m_instances.m_buffer;
            ushort id = checked((ushort)selection.InstanceId);
            Vector3 origin = instances[id].GetLastFramePosition();
            PathUnit.Position start, end;
            if (!FindLane(origin, out start) || !FindLane(target, out end))
                return new PedestrianResult(ModLanguage.Text("起点或终点附近没有可用的人行道。", "No usable sidewalk near the start or destination."));

            Vector3 destination = PathManager.CalculatePosition(end);
            if ((origin - destination).sqrMagnitude <= ArrivalDistanceSquared)
                return new PedestrianResult(ModLanguage.Text("所选行人已在目标附近，请选择更远的点位。", "The pedestrian is already near the destination. Pick a point farther away."));

            PathManager paths = Singleton<PathManager>.instance;
            SimulationManager simulation = Singleton<SimulationManager>.instance;
            uint path;
            if (!paths.CreatePath(out path, ref simulation.m_randomizer, simulation.m_currentBuildIndex, start, end,
                NetInfo.LaneType.Pedestrian, VehicleInfo.VehicleType.None, VehicleInfo.VehicleCategory.None, 20000f))
                return new PedestrianResult(ModLanguage.Text("游戏未能提交寻路请求。", "The game could not submit the path request."));

            uint previousPath = instances[id].m_path;
            instances[id].m_path = path;
            if (previousPath != 0)
                paths.ReleasePath(previousPath);

            instances[id].m_pathPositionIndex = byte.MaxValue;
            instances[id].m_lastPathOffset = start.m_offset;
            instances[id].m_waitCounter = 0;
            instances[id].m_targetPos = new Vector4(origin.x, origin.y, origin.z, 1f);
            instances[id].m_targetDir = Vector2.zero;
            instances[id].m_flags &= ~(CitizenInstance.Flags.TargetFlags | CitizenInstance.Flags.OnPath
                | CitizenInstance.Flags.SittingDown | CitizenInstance.Flags.WaitingTransport | CitizenInstance.Flags.WaitingTaxi
                | CitizenInstance.Flags.HangAround);
            instances[id].m_flags |= CitizenInstance.Flags.WaitingPath;
            walking = new WalkingTest
            {
                Pedestrian = selection,
                Destination = destination,
                Origin = origin,
                StartedAt = simulation.m_currentFrameIndex
            };
            RouteResult = null;
            return new PedestrianResult(ModLanguage.Text("已提交步行寻路 · ", "Walking path requested · ") + selection.Label + " · Path #" + path);
        }

        internal PedestrianResult Delete(PedestrianSelection selection)
        {
            if (selection.InstanceId >= HighInstancePool.FirstId)
                return High.Delete(selection);
            CitizenManager manager = Singleton<CitizenManager>.instance;
            if (!selection.IsCurrent(manager))
                return new PedestrianResult(ModLanguage.Text("所选行人已离开或实例被复用，未删除。", "The pedestrian left or its instance was reused. Nothing was deleted."), default(PedestrianSelection));

            manager.ReleaseCitizen(selection.CitizenId);
            ushort id = checked((ushort)selection.InstanceId);
            ForgetNativeTest(selection.CitizenId);
            if (walking != null && walking.Pedestrian.InstanceId == selection.InstanceId)
            {
                walking = null;
                RouteResult = null;
            }

            Randomizer unused;
            bool instanceReleased = ExactInstanceId.TryChoose(manager.m_instances, id, out unused);
            bool citizenReleased = manager.m_citizens.m_buffer[selection.CitizenId].m_flags == Citizen.Flags.None;
            return new PedestrianResult(instanceReleased && citizenReleased
                ? ModLanguage.Text("已删除并验证释放 ", "Deleted and verified release of ") + selection.Label
                : ModLanguage.Text("已调用原版删除，但记录未同时清空。请检查游戏日志。", "Native deletion ran, but both records could not be verified as cleared. Check the game log."), default(PedestrianSelection));
        }

        internal void SampleWalk(uint frame)
        {
            if (walking == null || (frame & 7) != 0)
                return;

            CitizenManager manager = Singleton<CitizenManager>.instance;
            PedestrianSelection selection = walking.Pedestrian;
            if (!selection.IsCurrent(manager))
            {
                EndWalk(ModLanguage.Text("步行结束前行人离开、换乘或已释放，未确认抵达。", "The pedestrian left, transferred, or was released before arrival could be confirmed."));
                return;
            }

            CitizenInstance data = manager.m_instances.m_buffer[selection.InstanceId];
            Vector3 position = data.GetLastFramePosition();
            float remainingSquared = (walking.Destination - position).sqrMagnitude;
            if (remainingSquared <= ArrivalDistanceSquared)
            {
                if (IsManualNative(selection.CitizenId, (ushort)selection.InstanceId))
                    HoldAtDestination(manager, selection, position);
                EndWalk(ModLanguage.Text("已步行抵达目标约 3 米内 · ", "Walked to within about 3 m of the destination · ") + selection.Label);
            }
            else if (data.m_path == 0 || unchecked(frame - walking.StartedAt) >= RouteTimeoutFrames)
            {
                if (IsManualNative(selection.CitizenId, (ushort)selection.InstanceId))
                    HoldAtDestination(manager, selection, position);
                EndWalk(ModLanguage.Text("寻路中断或超时 · 距目标约 ", "Route interrupted or timed out · About ") + Mathf.Sqrt(remainingSquared).ToString("F1") + ModLanguage.Text(" 米。", " m to the destination."));
            }
            else if (!walking.ReportedMovement && (position - walking.Origin).sqrMagnitude >= 1f)
            {
                walking.ReportedMovement = true;
                RouteResult = new PedestrianResult(ModLanguage.Text("已观察到行人移动 · ", "Pedestrian movement detected · ") + selection.Label);
                Diagnostics.Record(RouteResult.Text);
                Debug.Log("[MoreCitizenInstances] " + RouteResult.Text);
            }
        }

        internal bool FinishNativeTest(ushort instance, ref CitizenInstance data, bool arrived)
        {
            if (!IsManualNative(data.m_citizen, instance)) return false;
            var selection = new PedestrianSelection(instance, data.m_citizen);
            var manager = Singleton<CitizenManager>.instance;
            HoldAtDestination(manager, selection, data.GetLastFramePosition());
            if (walking != null && walking.Pedestrian.InstanceId == instance && walking.Pedestrian.CitizenId == selection.CitizenId)
                EndWalk((arrived ? ModLanguage.Text("已步行抵达目标 · ", "Reached the destination · ") : ModLanguage.Text("寻路失败，测试行人留在原地 · ", "Pathfinding failed. The test pedestrian is waiting in place · ")) + selection.Label);
            return true;
        }

        private static void HoldAtDestination(CitizenManager manager, PedestrianSelection selection, Vector3 position)
        {
            CitizenInstance[] instances = manager.m_instances.m_buffer;
            ushort id = checked((ushort)selection.InstanceId);
            uint path = instances[id].m_path;
            instances[id].m_path = 0;
            instances[id].m_flags &= ~(CitizenInstance.Flags.TargetFlags | CitizenInstance.Flags.OnPath
                | CitizenInstance.Flags.WaitingPath);
            instances[id].m_flags |= CitizenInstance.Flags.HangAround;
            instances[id].m_targetPos = new Vector4(position.x, position.y, position.z, 1f);
            instances[id].m_targetDir = Vector2.zero;

            CitizenInstance.Frame frame = instances[id].GetLastFrameData();
            frame.m_velocity = Vector3.zero;
            instances[id].SetLastFrameData(frame);
            if (path != 0)
                Singleton<PathManager>.instance.ReleasePath(path);
        }

        private void EndWalk(string result)
        {
            walking = null;
            RouteResult = new PedestrianResult(result);
            Diagnostics.Record(result);
            Debug.Log("[MoreCitizenInstances] " + result);
        }

        internal static bool FindLane(Vector3 point, out PathUnit.Position lane)
        {
            PathUnit.Position road, footpath;
            bool foundRoad = PathManager.FindPathPosition(point, ItemClass.Service.Road, NetInfo.LaneType.Pedestrian,
                VehicleInfo.VehicleType.None, VehicleInfo.VehicleCategory.None, false, true, SnapDistance,
                false, false, out road);
            bool foundFootpath = PathManager.FindPathPosition(point, ItemClass.Service.Beautification,
                NetInfo.LaneType.Pedestrian, VehicleInfo.VehicleType.None, VehicleInfo.VehicleCategory.None,
                false, true, SnapDistance, false, false, out footpath);
            lane = foundFootpath && (!foundRoad || (PathManager.CalculatePosition(footpath) - point).sqrMagnitude
                < (PathManager.CalculatePosition(road) - point).sqrMagnitude) ? footpath : road;
            return foundRoad || foundFootpath;
        }
    }
}
