using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal sealed class RoadPropAvoidance
    {
        internal delegate float HeightSampler(Vector3 position, bool water);
        private static readonly HeightSampler SampleHeight = SampleTerrainHeight;
        private const NetSegment.Flags LiveMask = NetSegment.Flags.Created | NetSegment.Flags.Deleted |
            NetSegment.Flags.Collapsed;

        internal struct Obstacle
        {
            internal Vector3 Position;
            internal float Radius, Height;
        }

        private sealed class PlacementHeights
        {
            internal RenderManager.Instance Data;
            internal int RenderSlot;
        }

        private sealed class Entry
        {
            internal ushort Segment;
            internal uint Frame, Modified;
            internal NetSegment.Flags Flags;
            internal int ProviderRevision;
            internal readonly List<Obstacle> Obstacles = new List<Obstacle>();
        }

        private readonly Entry[] cache = new Entry[2048];
        private bool loggedSamplingFailure, loggedHeightFailure;

        internal IList<Obstacle> Get(ushort id, uint frame)
        {
            if (id == 0) return null;
            NetManager nets = Singleton<NetManager>.instance;
            if (ReferenceEquals(nets, null) || nets.m_segments == null || nets.m_nodes == null || nets.m_lanes == null) return null;
            NetSegment[] segments = nets.m_segments.m_buffer;
            if (id >= segments.Length) return null;
            int key = id % cache.Length;
            Entry entry = cache[key] ?? (cache[key] = new Entry());
            uint modified = segments[id].m_modifiedIndex;
            NetSegment.Flags flags = segments[id].m_flags;
            int revision = RoadObstacleApi.Revision;
            if (entry.Segment == id && entry.Modified == modified && entry.Flags == flags &&
                entry.ProviderRevision == revision &&
                unchecked(frame - entry.Frame) < 32) return entry.Obstacles;
            entry.Segment = id;
            entry.Frame = frame;
            entry.Modified = modified;
            entry.Flags = flags;
            entry.ProviderRevision = revision;
            entry.Obstacles.Clear();
            if ((flags & LiveMask) != NetSegment.Flags.Created) return entry.Obstacles;
            try { CollectSegment(nets, id, ref segments[id], entry.Obstacles); }
            catch (Exception ex)
            {
                entry.Obstacles.Clear();
                if (!loggedSamplingFailure)
                {
                    loggedSamplingFailure = true;
                    Diagnostics.Record("道路道具采样失败 · 路段 #" + id + " · " + ex.GetBaseException().Message);
                }
            }
            RoadObstacleApi.Collect(id, segments[id].m_startNode, segments[id].m_endNode, entry.Obstacles);
            return entry.Obstacles;
        }

        internal static bool Blocks(IList<Obstacle> obstacles, Vector3 from, Vector3 to)
        {
            if (obstacles == null) return false;
            foreach (Obstacle obstacle in obstacles)
                if (BuildingPropAvoidance.BlocksStep(from, to, obstacle.Position, obstacle.Radius + 0.22f,
                    obstacle.Height, 1.65f)) return true;
            return false;
        }

        private void CollectSegment(NetManager nets, ushort id, ref NetSegment segment, List<Obstacle> result)
        {
            if (segment.m_lanes == 0) return;
            NetInfo road = segment.Info;
            if (ReferenceEquals(road, null) || !(road.m_netAI is RoadBaseAI) || road.m_lanes == null) return;
            NetNode[] nodes = nets.m_nodes.m_buffer;
            if (segment.m_startNode == 0 || segment.m_endNode == 0 ||
                segment.m_startNode >= nodes.Length || segment.m_endNode >= nodes.Length) return;
            bool invert = road.m_netAI.ShowLanesInverted(ref segment);
            ushort renderStart = invert ? segment.m_endNode : segment.m_startNode;
            ushort renderEnd = invert ? segment.m_startNode : segment.m_endNode;
            NetInfo startInfo = nodes[renderStart].Info, endInfo = nodes[renderEnd].Info;
            if (ReferenceEquals(startInfo, null) || ReferenceEquals(endInfo, null) ||
                ReferenceEquals(startInfo.m_netAI, null) || ReferenceEquals(endInfo.m_netAI, null)) return;
            NetNode.FlagsLong start, end;
            Color ignored;
            startInfo.m_netAI.GetNodeState(renderStart, ref nodes[renderStart],
                id, ref segment, out start, out ignored);
            endInfo.m_netAI.GetNodeState(renderEnd, ref nodes[renderEnd],
                id, ref segment, out end, out ignored);

            const float angleUnit = 0.024543693f;
            float startAngle = segment.m_cornerAngleStart * angleUnit, endAngle = segment.m_cornerAngleEnd * angleUnit;
            HeightSampler height = UsesCachedHeight(road) && !ReferenceEquals(Singleton<TerrainManager>.instance, null)
                ? SampleHeight : null;
            uint laneId = segment.m_lanes;
            NetLane[] lanes = nets.m_lanes.m_buffer;
            AdaptiveRoadLaneRules extension = AdaptiveRoadObstacles.LaneRules;
            PlacementHeights cached = null;
            if (height != null && extension != null && HasExtendedProps(road))
            {
                try { cached = RefreshPlacementHeights(id, laneId, road, lanes, startAngle, endAngle, invert); }
                catch (Exception ex)
                {
                    if (!loggedHeightFailure)
                    {
                        loggedHeightFailure = true;
                        Diagnostics.Record("道路道具高度缓存采样失败 · 路段 #" + id + " · " + ex.GetBaseException().Message);
                    }
                }
            }
            foreach (NetInfo.Lane info in road.m_lanes)
            {
                if (laneId == 0 || laneId >= lanes.Length) break;
                NetLane lane = lanes[laneId];
                if (info != null && !ReferenceEquals(info.m_laneProps, null) && info.m_laneProps.m_props != null)
                    CollectLane(laneId, ref lane, info, start, end, invert, startAngle, endAngle, ref segment,
                        height, cached, extension, result);
                laneId = lane.m_nextLane;
            }
        }

        private static bool HasExtendedProps(NetInfo road)
        {
            foreach (NetInfo.Lane lane in road.m_lanes)
            {
                if (lane == null || ReferenceEquals(lane.m_laneProps, null) || lane.m_laneProps.m_props == null) continue;
                foreach (NetLaneProps.Prop spec in lane.m_laneProps.m_props)
                    if (spec != null && spec.GetType() != typeof(NetLaneProps.Prop)) return true;
            }
            return false;
        }

        private static PlacementHeights RefreshPlacementHeights(ushort segment, uint id, NetInfo road, NetLane[] lanes,
            float startAngle, float endAngle, bool invert)
        {
            // Recreate the renderer's height slots in a local instance, independently of camera visibility.
            var cached = new PlacementHeights();
            int index = 0;
            foreach (NetInfo.Lane info in road.m_lanes)
            {
                if (id == 0 || id >= lanes.Length) break;
                NetLane lane = lanes[id];
                if (info != null && !ReferenceEquals(info.m_laneProps, null) && info.m_laneProps.m_props != null)
                    lane.RefreshInstance(segment, id, info, startAngle, endAngle, invert, ref cached.Data, ref index);
                id = lane.m_nextLane;
            }
            return cached;
        }

        internal static void CollectLane(uint laneId, ref NetLane lane, NetInfo.Lane info, NetNode.FlagsLong start,
            NetNode.FlagsLong end, bool invert, float startAngle, float endAngle, ref NetSegment segment,
            HeightSampler height, List<Obstacle> result)
        {
            CollectLane(laneId, ref lane, info, start, end, invert, startAngle, endAngle, ref segment, height, null,
                AdaptiveRoadObstacles.LaneRules, result);
        }

        private static void CollectLane(uint laneId, ref NetLane lane, NetInfo.Lane info, NetNode.FlagsLong start,
            NetNode.FlagsLong end, bool invert, float startAngle, float endAngle, ref NetSegment segment,
            HeightSampler height, PlacementHeights cached, AdaptiveRoadLaneRules extension, List<Obstacle> result)
        {
            int direction = (int)info.m_finalDirection;
            bool backward = (direction & 3) == 2 || (direction & 15) == 11;
            bool reverse = backward != invert;
            NetLaneProps.Prop[] specs = info.m_laneProps.m_props;
            object[] extendedFlags = null;
            for (int i = 0; i < specs.Length; i++)
            {
                NetLaneProps.Prop spec = specs[i];
                if (spec == null || lane.m_length < spec.m_minLength) continue;
                bool allowed = spec.CheckFlags((NetLane.Flags)lane.m_flags, backward ? end : start, backward ? start : end);
                var placement = new AdaptiveRoadLaneRules.Placement {RepeatLength = lane.m_length, Seed = unchecked((int)laneId + i)};
                if (extension != null)
                    allowed = extension.Evaluate(spec, info, laneId, allowed, ref extendedFlags, ref placement);
                int count = spec.m_repeatDistance > 1f
                    ? Math.Max(1, Mathf.RoundToInt(placement.RepeatLength / spec.m_repeatDistance)) : 1;
                int heightIndex = cached == null ? 0 : cached.RenderSlot;
                if (cached != null) cached.RenderSlot += count;
                if (!allowed || count > 2048) continue;
                PropInfo prop = spec.m_finalProp;
                TreeInfo tree = spec.m_finalTree;
                bool isTree = ReferenceEquals(prop, null);
                if (isTree)
                {
                    if (ReferenceEquals(tree, null)) continue;
                    if (spec.m_upgradable && !ReferenceEquals(segment.TreeInfo, null)) tree = segment.TreeInfo;
                }

                float bias = spec.m_segmentOffset * 0.5f;
                if (lane.m_length != 0f) bias = Mathf.Clamp(bias + spec.m_position.z / lane.m_length, -0.5f, 0.5f);
                if (reverse) bias = -bias;
                var random = new Randomizer(placement.Seed);
                for (int slot = 0; slot < count; slot++)
                {
                    if (result.Count >= 1024) return;
                    if (random.Int32(100u) >= spec.m_probability) continue;
                    int slotHeight = heightIndex++;
                    float fraction = (slot * 2 + 1) / (count * 2f);
                    if (!isTree && placement.Setback) fraction = extension.SetbackFraction(fraction, spec, laneId);
                    fraction += bias;
                    Vector3 size;
                    float scale, radius;
                    bool water = false;
                    if (isTree)
                    {
                        TreeInfo variation = tree.GetVariation(ref random);
                        if (ReferenceEquals(variation, null)) continue;
                        scale = Scale(ref random, variation.m_minRoadScale, variation.m_maxRoadScale);
                        random.Int32(10000u); // Render brightness consumes the next draw.
                        if (ReferenceEquals(variation.m_generatedInfo, null)) continue;
                        size = variation.m_generatedInfo.m_size;
                        radius = (size.x + size.z) * 0.125f;
                    }
                    else
                    {
                        PropInfo variation = prop.GetVariation(ref random);
                        if (ReferenceEquals(variation, null)) continue;
                        scale = Scale(ref random, variation.m_minScale, variation.m_maxScale);
                        if ((int)spec.m_colorMode == 0) variation.GetColor(ref random);
                        if (variation.m_isMarker || variation.m_isDecal || !variation.m_hasRenderer ||
                            ReferenceEquals(variation.m_generatedInfo, null)) continue;
                        water = variation.m_requireWaterMap;
                        size = variation.m_generatedInfo.m_size;
                        radius = Math.Min(size.x, size.z) * 0.5f;
                    }
                    if (fraction < 0f || fraction > 1f || radius <= 0f || size.y <= 0f || !(scale > 0f)) continue;
                    Vector3 position = Position(lane.m_bezier, spec.m_position, fraction, reverse,
                        isTree, startAngle, endAngle, cached == null ? height : null, water);
                    if (cached != null) position.y = cached.Data.m_extraData.GetUShort(slotHeight) / 64f + spec.m_position.y;
                    if (!isTree && placement.Catenary)
                        extension.DisplaceProp(ref position, lane.m_bezier.Tangent(fraction), fraction, laneId, info, spec);
                    if (Finite(position.x) && Finite(position.y) && Finite(position.z))
                        result.Add(new Obstacle {Position = position, Radius = radius * scale, Height = size.y * scale});
                }
            }
        }

        internal static bool Finite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        internal static bool UsesCachedHeight(NetInfo road)
        {
            return road.m_segments == null || road.m_segments.Length == 0;
        }

        private static float SampleTerrainHeight(Vector3 position, bool water)
        {
            TerrainManager terrain = Singleton<TerrainManager>.instance;
            return water ? terrain.SampleRawHeightSmoothWithWater(position, false, 0f)
                : terrain.SampleDetailHeight(position);
        }

        private static float Scale(ref Randomizer random, float min, float max)
        {
            return min + random.Int32(10000u) * (max - min) * 0.0001f;
        }

        internal static Vector3 Position(Bezier3 line, Vector3 local, float fraction, bool reverse, bool tree,
            float startAngle, float endAngle, HeightSampler height, bool water)
        {
            Vector3 position = line.Position(fraction);
            // NetLane.RefreshInstance samples ground height at the lateral offset before corner alignment.
            Vector3 tangent = line.Tangent(fraction);
            tangent.y = 0f;
            tangent = (reverse ? -tangent : tangent).normalized;
            position += new Vector3(tangent.z, 0f, -tangent.x) * local.x;
            if (height != null)
            {
                float sampled = height(position, water);
                position.y = Finite(sampled) ? Mathf.Clamp(Mathf.RoundToInt(sampled * 64f), 0, ushort.MaxValue) / 64f
                    : sampled;
            }
            position.y += local.y;
            if (!tree && local.x != 0f)
            {
                float segmentAngle = startAngle + WrapAngle(endAngle - startAngle) * fraction;
                float tangentAngle = Mathf.Atan2(tangent.x, -tangent.z);
                position += tangent * (Mathf.Tan(WrapAngle(segmentAngle - tangentAngle)) * local.x);
            }
            return position;
        }

        private static float WrapAngle(float angle)
        {
            if (angle > Mathf.PI) return angle - 2f * Mathf.PI;
            if (angle < -Mathf.PI) return angle + 2f * Mathf.PI;
            return angle;
        }
    }
}
