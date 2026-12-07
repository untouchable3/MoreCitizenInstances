using System;
using System.Collections.Generic;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.Math;
using ColossalFramework.Plugins;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class AdaptiveRoadObstacles
    {
        internal const string AssemblyName = "AdaptiveRoads";
        internal const string ReviewedBuild = "d5142901-a400-4b06-b39b-f1828a94cfd5";
        private static volatile IDisposable registration;
        internal static volatile AdaptiveRoadLaneRules LaneRules;
        internal static bool Active { get { return registration != null; } }

        internal static void Bind()
        {
            Clear();
            try
            {
                Assembly target = null;
                foreach (PluginManager.PluginInfo plugin in PluginManager.instance.GetPluginsInfo())
                {
                    if (!plugin.isEnabled) continue;
                    foreach (Assembly assembly in plugin.GetAssemblies())
                    {
                        if (assembly.GetName().Name != AssemblyName) continue;
                        if (target != null && target != assembly)
                        {
                            Diagnostics.Record("检测到多个已启用的 Adaptive Roads 构建，未启用节点道具适配。");
                            return;
                        }
                        target = assembly;
                    }
                }
                if (target == null) return;
                if (target.ManifestModule.ModuleVersionId != new Guid(ReviewedBuild))
                {
                    Diagnostics.Record("Adaptive Roads 版本待核对，未启用节点道具适配。");
                    return;
                }
                var reader = new Reader(target);
                registration = RoadObstacleApi.Register(AssemblyName, reader.Collect);
                try { LaneRules = new AdaptiveRoadLaneRules(target); }
                catch (Exception ex) { Diagnostics.Record("Adaptive Roads 车道道具适配未加载 · " + ex.GetBaseException().Message); }
            }
            catch (Exception ex) { Diagnostics.Record("Adaptive Roads 节点道具适配未加载 · " + ex.GetBaseException().Message); }
        }

        internal static void Clear()
        {
            IDisposable previous = registration;
            registration = null;
            LaneRules = null;
            if (previous != null) previous.Dispose();
        }

        internal sealed class Reader
        {
            private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Instance | BindingFlags.Static;
            private readonly FieldInfo manager, nodeBuffer, laneBuffer, segmentBuffer, endBuffer;
            private readonly FieldInfo nodeId, nodeFlags, transitions, sourceLane, targetLane, transitionNode;
            private readonly FieldInfo antiFlicker, vanillaExtraFlags, transitionFlags, positions, ordinary, wire;
            private readonly FieldInfo segmentFlags, segmentData, endFlags, laneFlags;
            private readonly FieldInfo trackLaneCount, tracks, trackProps, windy, length, curve, position;
            private readonly FieldInfo minLength, repeat, probability, finalProp, finalTree, upgradable;
            private readonly MethodInfo metadata, nodeless, trackCheck, propCheck;

            internal Reader(Assembly assembly)
            {
                Type managerType = assembly.GetType("AdaptiveRoads.Manager.NetworkExtensionManager", true);
                manager = Field(managerType, "instance_");
                nodeBuffer = Field(managerType, "NodeBuffer");
                laneBuffer = Field(managerType, "LaneBuffer");
                segmentBuffer = Field(managerType, "SegmentBuffer");
                endBuffer = Field(managerType, "SegmentEndBuffer");
                Type node = nodeBuffer.FieldType.GetElementType();
                nodeId = Field(node, "NodeID");
                nodeFlags = Field(node, "m_flags");
                transitions = Field(node, "transitions_");
                Type transition = transitions.FieldType.GetElementType();
                sourceLane = Field(transition, "LaneIDSource");
                targetLane = Field(transition, "LaneIDTarget");
                transitionNode = Field(transition, "NodeID");
                antiFlicker = Field(transition, "AntiFlickerIndex");
                vanillaExtraFlags = Field(transition, "DCFlags");
                transitionFlags = Field(transition, "m_flags");
                positions = Field(transition, "PropRenderDatas");
                ordinary = Field(transition, "RenderData");
                wire = Field(transition, "WireRenderData");
                length = Field(ordinary.FieldType, "Length");
                curve = Field(ordinary.FieldType, "Curve");
                position = Field(positions.FieldType.GetElementType(), "Position");
                Type segment = segmentBuffer.FieldType.GetElementType();
                segmentFlags = Field(segment, "m_flags");
                segmentData = Field(segment, "UserData");
                endFlags = Field(endBuffer.FieldType.GetElementType(), "m_flags");
                laneFlags = Field(laneBuffer.FieldType.GetElementType(), "m_flags");
                metadata = Method(transition, "get_InfoExtA");
                nodeless = Method(transition, "get_Nodeless");
                trackLaneCount = Field(metadata.ReturnType, "TrackLaneCount");
                tracks = Field(metadata.ReturnType, "Tracks");
                Type track = tracks.FieldType.GetElementType();
                trackCheck = Method(transition, "Check", track);
                trackProps = Field(track, "Props");
                windy = Field(track, "m_requireWindSpeed");
                Type prop = trackProps.FieldType.GetElementType();
                minLength = Field(prop, "m_minLength");
                repeat = Field(prop, "m_repeatDistance");
                probability = Field(prop, "m_probability");
                finalProp = Field(prop, "m_finalProp");
                finalTree = Field(prop, "m_finalTree");
                upgradable = Field(prop, "m_upgradable");
                propCheck = Method(prop, "Check", typeof(NetNode.FlagsLong), nodeFlags.FieldType, endFlags.FieldType,
                    typeof(NetSegment.Flags), segmentFlags.FieldType, segmentData.FieldType, transitionFlags.FieldType,
                    laneFlags.FieldType, typeof(float));
            }

            internal static FieldInfo Field(Type type, string name)
            {
                FieldInfo field = type.GetField(name, Members);
                if (field == null) throw new MissingFieldException(type.FullName, name);
                return field;
            }

            internal static MethodInfo Method(Type type, string name, params Type[] parameters)
            {
                MethodInfo method = type.GetMethod(name, Members, null, parameters, null);
                if (method == null) throw new MissingMethodException(type.FullName, name);
                return method;
            }

            internal void Collect(ushort segment, ushort start, ushort end, IList<RoadObstacleApi.Obstacle> result)
            {
                object instance = manager.GetValue(null);
                NetManager network = Singleton<NetManager>.instance;
                if (instance == null || ReferenceEquals(network, null) || network.m_nodes == null ||
                    network.m_segments == null || network.m_lanes == null) return;
                Array extNodes = (Array)nodeBuffer.GetValue(instance);
                Array extSegments = (Array)segmentBuffer.GetValue(instance);
                Array extEnds = (Array)endBuffer.GetValue(instance);
                Array extLanes = (Array)laneBuffer.GetValue(instance);
                if (extNodes == null || extSegments == null || extEnds == null || extLanes == null) return;
                CollectNode(start, network, extNodes, extSegments, extEnds, extLanes, result);
                if (end != start && result.Count < 128)
                    CollectNode(end, network, extNodes, extSegments, extEnds, extLanes, result);
            }

            private void CollectNode(ushort id, NetManager network, Array extNodes, Array extSegments, Array extEnds,
                Array extLanes, IList<RoadObstacleApi.Obstacle> result)
            {
                NetNode[] nodes = network.m_nodes.m_buffer;
                NetLane[] lanes = network.m_lanes.m_buffer;
                NetSegment[] segments = network.m_segments.m_buffer;
                if (id == 0 || id >= extNodes.Length || id >= nodes.Length ||
                    (nodes[id].m_flags & (NetNode.Flags.Created | NetNode.Flags.Deleted)) != NetNode.Flags.Created) return;
                object extNode = extNodes.GetValue(id);
                if ((ushort)nodeId.GetValue(extNode) != id) return;
                Array connections = (Array)transitions.GetValue(extNode);
                if (connections == null) return;
                foreach (object transition in connections)
                {
                    if (result.Count >= 128) return;
                    Array data = (Array)positions.GetValue(transition);
                    if (data == null || data.Length == 0 || (ushort)transitionNode.GetValue(transition) != id) continue;
                    uint from = (uint)sourceLane.GetValue(transition), to = (uint)targetLane.GetValue(transition);
                    if (from == 0 || to == 0 || from >= lanes.Length || to >= lanes.Length || from >= extLanes.Length) continue;
                    ushort a = lanes[from].m_segment, d = lanes[to].m_segment;
                    if (a == 0 || d == 0 || a >= segments.Length || d >= segments.Length || a >= extSegments.Length) continue;
                    NetSegment source = segments[a];
                    if (!LiveEnd(source, id) || !LiveEnd(segments[d], id) ||
                        (bool)nodeless.Invoke(transition, null)) continue;
                    object info = metadata.Invoke(transition, null);
                    if (info == null || (int)trackLaneCount.GetValue(info) == 0) continue;
                    Array availableTracks = (Array)tracks.GetValue(info);
                    int sourceEnd = a * 2 + (source.m_startNode == id ? 0 : 1);
                    if (availableTracks == null || sourceEnd >= extEnds.Length) continue;
                    object extSegment = extSegments.GetValue(a);
                    var args = new object[] {nodes[id].flags | (NetNode.FlagsLong)(NetNode.Flags)vanillaExtraFlags.GetValue(transition),
                        nodeFlags.GetValue(extNode), endFlags.GetValue(extEnds.GetValue(sourceEnd)), source.m_flags,
                        segmentFlags.GetValue(extSegment), segmentData.GetValue(extSegment), transitionFlags.GetValue(transition),
                        laneFlags.GetValue(extLanes.GetValue(from)), 0f};
                    int seed = unchecked((int)from + (int)antiFlicker.GetValue(transition));
                    CollectTracks(transition, source, availableTracks, data, args, seed, result);
                }
            }

            private static bool LiveEnd(NetSegment segment, ushort node)
            {
                const NetSegment.Flags live = NetSegment.Flags.Created | NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed;
                return (segment.m_flags & live) == NetSegment.Flags.Created &&
                    (segment.m_startNode == node || segment.m_endNode == node);
            }

            private void CollectTracks(object transition, NetSegment source, Array availableTracks, Array data,
                object[] flagArgs, int seed, IList<RoadObstacleApi.Obstacle> result)
            {
                int cursor = 0;
                var trackArgs = new object[1];
                foreach (object track in availableTracks)
                {
                    if (cursor >= data.Length || result.Count >= 128) break;
                    trackArgs[0] = track;
                    if (track == null || !(bool)trackCheck.Invoke(transition, trackArgs)) continue;
                    Array props = (Array)trackProps.GetValue(track);
                    if (props == null || props.Length == 0) continue;
                    object shape = ((bool)windy.GetValue(track) ? wire : ordinary).GetValue(transition);
                    float meters = (float)length.GetValue(shape);
                    if (!(meters >= 0f) || float.IsInfinity(meters)) continue;
                    flagArgs[8] = curve.GetValue(shape);
                    for (int i = 0; i < props.Length && cursor < data.Length && result.Count < 128; i++)
                    {
                        object spec = props.GetValue(i);
                        if (spec == null || !(meters >= (float)minLength.GetValue(spec))) continue;
                        float spacing = (float)repeat.GetValue(spec);
                        int count = spacing > 1f ? Math.Max(1, Mathf.RoundToInt(meters / spacing)) : 1;
                        int limit = cursor + Math.Min(count, data.Length - cursor);
                        if ((bool)propCheck.Invoke(spec, flagArgs))
                        {
                            PropInfo prop = (PropInfo)finalProp.GetValue(spec);
                            TreeInfo tree = (TreeInfo)finalTree.GetValue(spec);
                            if (ReferenceEquals(prop, null) && !ReferenceEquals(tree, null) && (bool)upgradable.GetValue(spec))
                            {
                                TreeInfo replacement = source.TreeInfo;
                                if (!ReferenceEquals(replacement, null)) tree = replacement;
                            }
                            CollectSlots(prop, tree, unchecked(seed + i), (int)probability.GetValue(spec), data,
                                cursor, limit, result);
                        }
                        // The renderer reserves every repeat slot, including failed probability and flag checks.
                        cursor = limit;
                    }
                }
            }

            private void CollectSlots(PropInfo prop, TreeInfo tree, int seed, int chance, Array data, int cursor,
                int limit, IList<RoadObstacleApi.Obstacle> result)
            {
                if (ReferenceEquals(prop, null) && ReferenceEquals(tree, null)) return;
                var random = new Randomizer(seed);
                for (int slot = cursor; slot < limit && result.Count < 128; slot++)
                {
                    if (random.Int32(100u) >= chance) continue;
                    float radius, height, scale;
                    if (!ReferenceEquals(prop, null))
                    {
                        PropInfo variation = prop.GetVariation(ref random);
                        if (ReferenceEquals(variation, null)) continue;
                        scale = Scale(ref random, variation.m_minScale, variation.m_maxScale);
                        variation.GetColor(ref random);
                        if (variation.m_isMarker || variation.m_isDecal || !variation.m_hasRenderer ||
                            (variation.m_requireHeightMap && !variation.m_requireWaterMap) ||
                            ReferenceEquals(variation.m_generatedInfo, null)) { cursor++; continue; }
                        Vector3 size = variation.m_generatedInfo.m_size;
                        radius = Math.Min(size.x, size.z) * 0.5f;
                        height = size.y;
                    }
                    else
                    {
                        TreeInfo variation = tree.GetVariation(ref random);
                        if (ReferenceEquals(variation, null)) continue;
                        scale = Scale(ref random, variation.m_minScale, variation.m_maxScale);
                        random.Int32(10000u); // Tree brightness also consumes a native draw.
                        if (ReferenceEquals(variation.m_generatedInfo, null)) { cursor++; continue; }
                        Vector3 size = variation.m_generatedInfo.m_size;
                        radius = (size.x + size.z) * 0.125f;
                        height = size.y;
                    }
                    Vector3 feet = (Vector3)position.GetValue(data.GetValue(cursor++));
                    if (radius > 0f && height > 0f && scale > 0f)
                        result.Add(new RoadObstacleApi.Obstacle(feet, radius * scale, height * scale));
                }
            }

            private static float Scale(ref Randomizer random, float min, float max)
            {
                return min + random.Int32(10000u) * (max - min) * 0.0001f;
            }
        }
    }
}
