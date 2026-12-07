using System;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.Math;
using ColossalFramework.Plugins;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class CitizenSignals
    {
        private delegate bool CheckSignal(HumanAI ai, ushort node, ushort segment);
        private delegate bool CheckBridge(ushort previous, ushort next, byte from, byte to);
        private static volatile CheckBridge bridge;
        internal static bool BridgeActive { get { return bridge != null; } }

        internal static void BindBridge()
        {
            bridge = null;
            try
            {
                foreach (PluginManager.PluginInfo plugin in PluginManager.instance.GetPluginsInfo())
                {
                    if (!plugin.isEnabled) continue;
                    foreach (Assembly assembly in plugin.GetAssemblies())
                    {
                        if (assembly.GetName().Name != "MovableBridge") continue;
                        Type rules = assembly.GetType("MovableBridge.CitizenGetPathTargetPositionPatch", true);
                        MethodInfo test = rules.GetMethod("MustStopAtMovableBridge", BindingFlags.Static | BindingFlags.Public |
                            BindingFlags.NonPublic, null, new Type[] {typeof(ushort), typeof(ushort), typeof(byte), typeof(byte)}, null);
                        bridge = (CheckBridge)Delegate.CreateDelegate(typeof(CheckBridge), test);
                        return;
                    }
                }
            }
            catch (Exception error) { Diagnostics.Record("活动桥通行适配未加载：" + error.Message); }
        }

        internal static void ClearBridge() { bridge = null; }
        private static CheckSignal check;

        internal static void BindTrafficSignals()
        {
            MethodInfo rule = typeof(HumanAI).GetMethod("CheckTrafficLights", BindingFlags.Instance | BindingFlags.NonPublic,
                null, new Type[] { typeof(ushort), typeof(ushort) }, null);
            if (rule == null) throw new MissingMethodException("HumanAI", "CheckTrafficLights");
            check = (CheckSignal)Delegate.CreateDelegate(typeof(CheckSignal), rule);
        }

        internal static HighPedestrianRoute.Crossing CanEnter(ushort prefab, ushort previousSegment, ushort nextSegment, float previousOffset,
            float nextOffset, Vector3 start, Vector3 end, byte previousLane, byte nextLane, CitizenInstance.Flags layer)
        {
            HighPedestrianRoute.Crossing rule = JunctionRule(prefab, previousSegment, nextSegment,
                previousOffset, nextOffset, start, end, previousLane, nextLane);
            if (rule == HighPedestrianRoute.Crossing.Proceed &&
                HighPedestrianTraffic.VehicleOnJoin(prefab, start, end, layer)) return HighPedestrianRoute.Crossing.Wait;
            return rule;
        }

        private static HighPedestrianRoute.Crossing JunctionRule(ushort prefab, ushort previousSegment, ushort nextSegment, float previousOffset,
            float nextOffset, Vector3 start, Vector3 end, byte previousLane, byte nextLane)
        {
            NetManager nets = Singleton<NetManager>.instance;
            NetSegment previous = nets.m_segments.m_buffer[previousSegment];
            NetSegment next = nets.m_segments.m_buffer[nextSegment];
            ushort nodeId = previousOffset < 0.5f ? previous.m_startNode : previous.m_endNode;
            if (nodeId == 0 || nodeId != (nextOffset < 0.5f ? next.m_startNode : next.m_endNode)) return HighPedestrianRoute.Crossing.Proceed;
            NetNode node = nets.m_nodes.m_buffer[nodeId];
            CheckBridge movable = bridge;
            if (movable != null && previousSegment != nextSegment && (node.m_flags & NetNode.Flags.CustomTrafficLights) != 0
                && movable(previousSegment, nextSegment, (byte)Mathf.Clamp(Mathf.RoundToInt(previousOffset * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(nextOffset * 255f), 0, 255))) return HighPedestrianRoute.Crossing.Wait;
            bool lights = (node.m_flags & NetNode.Flags.TrafficLights) != 0;
            if (!lights && !TmpePedestrians.CrossingsActive) return HighPedestrianRoute.Crossing.Proceed;
            if (previousSegment == nextSegment)
            {
                if (Math.Min(previousOffset, 1f - previousOffset) > 0.1f) return HighPedestrianRoute.Crossing.Proceed;
                NetInfo.Lane[] lanes = previous.Info.m_lanes;
                if (previousLane >= lanes.Length || nextLane >= lanes.Length) return HighPedestrianRoute.Crossing.Reroute;
                float a = lanes[previousLane].m_position, b = lanes[nextLane].m_position;
                foreach (NetInfo.Lane lane in lanes)
                    if ((lane.m_laneType & (NetInfo.LaneType.Vehicle | NetInfo.LaneType.TransportVehicle)) != 0
                        && lane.m_position > Math.Min(a, b) && lane.m_position < Math.Max(a, b))
                        return RoadCrossing(prefab, nodeId, previousSegment, nodeId == previous.m_startNode, lights);
                return HighPedestrianRoute.Crossing.Proceed;
            }
            Segment3 crossing = new Segment3(start, end);
            HighPedestrianRoute.Crossing result = HighPedestrianRoute.Crossing.Proceed;
            for (int i = 0; i < 8; i++)
            {
                ushort road = node.GetSegment(i);
                if (road == 0 || road == previousSegment || road == nextSegment) continue;
                NetSegment segment = nets.m_segments.m_buffer[road];
                Vector3 direction = nodeId == segment.m_startNode ? segment.m_startDirection : segment.m_endDirection;
                Segment3 arm = new Segment3(node.m_position, node.m_position + direction * 1000f);
                float onPath, onArm;
                if (arm.DistanceSqr(crossing, out onArm, out onPath) >= 1f) continue;
                NetInfo armInfo = segment.Info;
                if (armInfo == null || !HasTrafficLane(armInfo.m_lanes)) continue;
                HighPedestrianRoute.Crossing decision = RoadCrossing(prefab, nodeId, road, nodeId == segment.m_startNode, lights);
                if (decision == HighPedestrianRoute.Crossing.Reroute) return decision;
                if (decision == HighPedestrianRoute.Crossing.Wait) result = decision;
            }
            return result;
        }

        private static bool HasTrafficLane(NetInfo.Lane[] lanes)
        {
            foreach (NetInfo.Lane lane in lanes)
                if ((lane.m_laneType & (NetInfo.LaneType.Vehicle | NetInfo.LaneType.TransportVehicle)) != 0) return true;
            return false;
        }

        private static HighPedestrianRoute.Crossing RoadCrossing(ushort prefab, ushort node, ushort segment, bool startNode, bool lights)
        {
            if (!TmpePedestrians.CrossingAllowed(segment, startNode)) return HighPedestrianRoute.Crossing.Reroute;
            if (!lights) return HighPedestrianRoute.Crossing.Proceed;
            CitizenInfo info = PrefabCollection<CitizenInfo>.GetPrefab(prefab);
            HumanAI ai = info == null ? null : info.m_citizenAI as HumanAI;
            return ai != null && check(ai, node, segment) ? HighPedestrianRoute.Crossing.Proceed : HighPedestrianRoute.Crossing.Wait;
        }
    }
}
