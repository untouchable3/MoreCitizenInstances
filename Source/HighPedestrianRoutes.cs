using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace MoreCitizenInstances
{
    // A native path is leased only until its pedestrian lane sequence has been copied.
    // Keep terrain height and sidewalk curvature by evaluating the current lane's Bezier.
    internal sealed class HighPedestrianRoute
    {
        internal struct Leg
        {
            internal uint Lane;
            internal byte LaneIndex;
            internal ushort Segment;
            internal uint ModifiedIndex;
            internal float From, To, Width;
            internal CitizenInstance.Flags Flags;
        }

        internal struct Cursor
        {
            internal int Index;
            internal float Offset, JunctionOffset;
            internal bool Joined, CrossingGranted, FollowJunctionCurve;
            internal Bezier3 Junction;
        }

        internal enum Crossing { Proceed, Wait, Reroute }
        internal const int RestrictedCrossing = -2;
        internal float PassingRoom { get; private set; }
        internal ushort FirstStepSegment { get; private set; }
        internal ushort LastStepSegment { get; private set; }
        internal delegate Crossing CheckCrossing(ushort prefab, ushort previousSegment, ushort nextSegment,
            float previousOffset, float nextOffset, Vector3 start, Vector3 end, byte previousLane, byte nextLane, CitizenInstance.Flags layer);
        private static readonly CheckCrossing Signal = CitizenSignals.CanEnter;
        private const NetSegment.Flags UnusableSegment = NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed;
        private readonly Leg[] legs;
        private int index;
        private float offset;
        private bool joined, crossingGranted;
        private Bezier3 junction;
        private float junctionOffset;
        private bool followJunctionCurve;

        internal Cursor SaveCursor()
        {
            return new Cursor {Index = index, Offset = offset, JunctionOffset = junctionOffset, Joined = joined,
                CrossingGranted = crossingGranted, FollowJunctionCurve = followJunctionCurve, Junction = junction};
        }

        internal void RestoreCursor(Cursor cursor)
        {
            index = cursor.Index;
            offset = cursor.Offset;
            junctionOffset = cursor.JunctionOffset;
            joined = cursor.Joined;
            crossingGranted = cursor.CrossingGranted;
            followJunctionCurve = cursor.FollowJunctionCurve;
            junction = cursor.Junction;
        }

        internal static CitizenInstance.Flags LayerFlags(ushort segment)
        {
            NetInfo info = Singleton<NetManager>.instance.m_segments.m_buffer[segment].Info;
            return ReferenceEquals(info, null) ? 0 : info.m_setCitizenFlags;
        }

        internal CitizenInstance.Flags CollisionFlags
        {
            get
            {
                if (index >= legs.Length) return legs[legs.Length - 1].Flags;
                CitizenInstance.Flags next = legs[index].Flags;
                if (joined || index == 0) return next;
                CitizenInstance.Flags previous = legs[index - 1].Flags;
                CitizenInstance.Flags flags = (next & previous) | ((next | previous) & CitizenInstance.Flags.Transition);
                if (((next ^ previous) & CitizenInstance.Flags.Underground) != 0) flags |= CitizenInstance.Flags.Transition;
                return flags;
            }
        }

        internal HighPedestrianRoute(Leg[] legs)
        {
            this.legs = legs;
            offset = legs[0].From;
        }

        internal static bool Submit(Vector3 origin, Vector3 target, out uint path, out Vector3 destination)
        {
            path = 0;
            destination = target;
            PathUnit.Position start, end;
            if (!PedestrianSession.FindLane(origin, out start) || !PedestrianSession.FindLane(target, out end))
                return false;
            destination = PathManager.CalculatePosition(end);
            SimulationManager simulation = Singleton<SimulationManager>.instance;
            return Singleton<PathManager>.instance.CreatePath(out path, ref simulation.m_randomizer,
                simulation.m_currentBuildIndex, start, end, NetInfo.LaneType.Pedestrian, VehicleInfo.VehicleType.None,
                VehicleInfo.VehicleCategory.None, 20000f);
        }

        internal static HighPedestrianRoute Read(uint path, Vector3 start, Vector3 end)
        {
            return ReadRemaining(path, 0, start, end, false);
        }

        internal static HighPedestrianRoute ReadRemaining(uint path, int firstPosition, Vector3 start, Vector3 end, bool requireNearbyStart)
        {
            PathUnit[] units = Singleton<PathManager>.instance.m_pathUnits.m_buffer;
            NetManager nets = Singleton<NetManager>.instance;
            NetSegment[] segments = nets.m_segments.m_buffer;
            NetLane[] lanes = nets.m_lanes.m_buffer;
            var legs = new List<Leg>();
            var seen = new HashSet<uint>();
            Vector3 previousEnd = start;
            while (path != 0)
            {
                if (path >= units.Length || !seen.Add(path)) return null;
                PathUnit unit = units[path];
                if (unit.m_positionCount == 0 || unit.m_positionCount > 12) return null;
                if (firstPosition < 0 || firstPosition >= unit.m_positionCount) return null;
                for (int i = firstPosition; i < unit.m_positionCount; i++)
                {
                    if (requireNearbyStart && legs.Count >= 96) return null;
                    PathUnit.Position pos;
                    if (!unit.GetPosition(i, out pos)) return null;
                    if (pos.m_segment == 0 || pos.m_segment >= segments.Length) return null;
                    NetSegment segment = segments[pos.m_segment];
                    if (!Walkable(segment)) return null;
                    NetInfo info = segment.Info;
                    if (info == null || info.m_lanes == null || pos.m_lane >= info.m_lanes.Length) return null;
                    NetInfo.Lane laneInfo = info.m_lanes[pos.m_lane];
                    if (laneInfo == null) return null;
                    NetInfo.LaneType type = laneInfo.m_laneType;
                    if ((type & NetInfo.LaneType.Pedestrian) == 0 ||
                        (requireNearbyStart && type != NetInfo.LaneType.Pedestrian)) return null;
                    uint lane = PathManager.GetLaneID(pos);
                    if (lane == 0 || lane >= lanes.Length) return null;
                    if (requireNearbyStart && legs.Count == 0)
                    {
                        Vector3 nearestStart;
                        float offset;
                        lanes[lane].GetClosestPosition(start, out nearestStart, out offset);
                        if ((nearestStart - start).sqrMagnitude > 16f) return null;
                    }
                    Append(legs, ref previousEnd, pos, lane, segments, lanes, nets.m_nodes.m_buffer, info.m_setCitizenFlags);
                    Leg appended = legs[legs.Count - 1];
                    appended.Width = laneInfo.m_width;
                    legs[legs.Count - 1] = appended;
                }
                path = unit.m_nextPathUnit;
                firstPosition = 0;
            }
            if (legs.Count == 0) return null;
            Leg final = legs[legs.Count - 1];
            Vector3 nearest;
            lanes[final.Lane].GetClosestPosition(end, out nearest, out final.To);
            if ((nearest - end).sqrMagnitude > 9f) return null;
            legs[legs.Count - 1] = final;
            return new HighPedestrianRoute(legs.ToArray());
        }

        internal static void Append(List<Leg> legs, ref Vector3 previousEnd, PathUnit.Position pos, uint lane,
            NetSegment[] segments, NetLane[] lanes, NetNode[] nodes, CitizenInstance.Flags flags)
        {
            NetSegment segment = segments[pos.m_segment];
            float exit = pos.m_offset / 255f;
            if (legs.Count > 0)
            {
                // Paths can store the entrance rather than the exit of a lane. Resolve the
                // adjoining node before starting the next Bezier.
                int last = legs.Count - 1;
                Leg prior = legs[last];
                ushort shared = SharedNode(prior.Segment, pos.m_segment, segments[prior.Segment], segment);
                Vector3 connection = shared == 0 ? lanes[lane].CalculatePosition(exit) : nodes[shared].m_position;
                lanes[prior.Lane].GetClosestPosition(connection, out previousEnd, out prior.To);
                legs[last] = prior;
            }
            float entry;
            Vector3 entryPoint;
            lanes[lane].GetClosestPosition(previousEnd, out entryPoint, out entry);
            legs.Add(new Leg { Lane = lane, LaneIndex = pos.m_lane, Segment = pos.m_segment,
                ModifiedIndex = segment.m_modifiedIndex, From = entry, To = exit, Flags = flags });
            previousEnd = lanes[lane].CalculatePosition(exit);
        }

        private static ushort SharedNode(ushort previousId, ushort currentId, NetSegment previous, NetSegment current)
        {
            if (previousId == currentId) return 0;
            if (previous.m_startNode == current.m_startNode || previous.m_startNode == current.m_endNode)
                return previous.m_startNode;
            if (previous.m_endNode == current.m_startNode || previous.m_endNode == current.m_endNode)
                return previous.m_endNode;
            return 0;
        }

        private static bool Walkable(NetSegment segment)
        {
            return (segment.m_flags & (NetSegment.Flags.Created | UnusableSegment)) == NetSegment.Flags.Created;
        }

        // -1 when a road was replaced, 0 while walking, 1 on arrival.
        internal int Advance(ref Vector3 position, float distance, ushort prefab)
        {
            NetManager nets = Singleton<NetManager>.instance;
            return Advance(ref position, distance, prefab, nets.m_segments.m_buffer, nets.m_lanes.m_buffer, Signal);
        }

        internal int Advance(ref Vector3 position, float distance, ushort prefab, NetSegment[] segments, NetLane[] lanes,
            CheckCrossing canEnter)
        {
            PassingRoom = 0f;
            FirstStepSegment = LastStepSegment = 0;
            while (index < legs.Length && distance > 0.001f)
            {
                Leg leg = legs[index];
                if (FirstStepSegment == 0) FirstStepSegment = !joined && index > 0 ? legs[index - 1].Segment : leg.Segment;
                LastStepSegment = leg.Segment;
                NetSegment segment = segments[leg.Segment];
                if (!Walkable(segment) || segment.m_modifiedIndex != leg.ModifiedIndex)
                    return -1;
                NetLane lane = lanes[leg.Lane];
                if (!joined)
                {
                    Vector3 entry = lane.CalculatePosition(leg.From);
                    if (index > 0)
                    {
                        Leg previous = legs[index - 1];
                        NetSegment approach = segments[previous.Segment];
                        if (!Walkable(approach) || approach.m_modifiedIndex != previous.ModifiedIndex)
                            return -1;
                        if (!crossingGranted && previous.Segment != leg.Segment)
                        {
                            float gap = BuildJunction(lanes[previous.Lane], previous, lane, leg, out junction);
                            var endpoint = new PathUnit.Position {m_segment = previous.Segment,
                                m_lane = previous.LaneIndex, m_offset = previous.To < 0.5f ? (byte)0 : (byte)255};
                            if (gap > NodeControllerPedestrians.MaximumGap(endpoint)) return RestrictedCrossing;
                            followJunctionCurve = gap >= 1f;
                        }
                        if (!crossingGranted)
                        {
                            Crossing decision = canEnter(prefab, previous.Segment, leg.Segment,
                                previous.To, leg.From, position, entry, previous.LaneIndex, leg.LaneIndex, CollisionFlags);
                            if (decision == Crossing.Reroute) return RestrictedCrossing;
                            crossingGranted = decision == Crossing.Proceed;
                            if (!crossingGranted) break;
                        }
                    }
                    joined = followJunctionCurve
                        ? AdvanceJunction(ref position, ref distance)
                        : Move(ref position, entry, ref distance);
                    if (!joined || distance < 0.001f) break;
                }
                float next = lane.m_bezier.Travel(offset, leg.To >= offset ? distance : -distance);
                next = leg.To >= offset ? Math.Min(leg.To, next) : Math.Max(leg.To, next);
                Vector3 point = lane.CalculatePosition(next);
                float moved = (point - position).magnitude;
                if (next == offset && next != leg.To) return -1;
                position = point;
                offset = next;
                distance -= moved;
                if (offset != leg.To)
                {
                    float remaining = Math.Min(Math.Abs(offset - leg.From), Math.Abs(offset - leg.To)) * lane.m_length;
                    PassingRoom = Math.Max(0f, Math.Min((leg.Width - 0.6f) * 0.5f, remaining - 0.6f));
                    break;
                }
                index++;
                if (index < legs.Length) offset = legs[index].From;
                joined = false;
                crossingGranted = false;
                followJunctionCurve = false;
                junctionOffset = 0f;
            }
            return index == legs.Length ? 1 : 0;
        }

        internal static float BuildJunction(NetLane previousLane, Leg previous, NetLane nextLane, Leg next, out Bezier3 curve)
        {
            curve = default(Bezier3);
            Vector3 from, to;
            previousLane.CalculatePositionAndDirection(previous.To, out curve.a, out from);
            nextLane.CalculatePositionAndDirection(next.From, out curve.d, out to);
            if (previous.To < 0.5f) from = -from;
            if (next.From < next.To) to = -to;
            float gap;
            NetSegment.CalculateMiddlePoints(curve.a, from.normalized, curve.d, to.normalized, true, true,
                out curve.b, out curve.c, out gap);
            return gap;
        }

        private bool AdvanceJunction(ref Vector3 position, ref float distance)
        {
            junctionOffset = junction.Travel(junctionOffset, distance);
            Vector3 point = junction.Position(junctionOffset);
            distance -= (point - position).magnitude;
            position = point;
            return junctionOffset >= 1f;
        }

        internal static bool Move(ref Vector3 position, Vector3 target, ref float budget)
        {
            Vector3 delta = target - position;
            float distance = delta.magnitude;
            if (distance <= budget)
            {
                position = target;
                budget -= distance;
                return true;
            }
            position += delta * (budget / distance);
            budget = 0;
            return false;
        }
    }
}
