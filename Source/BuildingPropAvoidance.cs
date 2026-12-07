using System;
using System.Collections.Generic;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class BuildingPropAvoidance
    {
        private delegate Vector3 MeshPosition(BuildingInfo info, Vector3 position, float angle, int length);
        private static readonly MeshPosition MeshOrigin = BindMeshOrigin();
        [ThreadStatic] private static List<ushort> nearby;
        [ThreadStatic] private static List<RoadPropAvoidance.Obstacle> roadObstacles;
        [ThreadStatic] private static HashSet<ushort> pillars;

        private static MeshPosition BindMeshOrigin()
        {
            MethodInfo method = typeof(Building).GetMethod("CalculateMeshPosition",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null,
                new Type[] {typeof(BuildingInfo),typeof(Vector3),typeof(float),typeof(int)}, null);
            return method == null ? null : (MeshPosition)Delegate.CreateDelegate(typeof(MeshPosition), method, false);
        }

        internal static bool FindStep(ushort source, ushort target, ushort prefab, Vector3 previous, Vector3 center,
            Vector3 movement, float room, ref Vector3 offset, RoadPropAvoidance roads, ushort firstRoad, ushort lastRoad, uint frame)
        {
            if (movement.sqrMagnitude < 0.00001f) return true;
            BuildingManager manager = Singleton<BuildingManager>.instance;
            Building[] buildings = ReferenceEquals(manager, null) || manager.m_buildings == null ? null : manager.m_buildings.m_buffer;
            List<ushort> candidates = nearby ?? (nearby = new List<ushort>());
            candidates.Clear();
            List<RoadPropAvoidance.Obstacle> generated = roadObstacles ??
                (roadObstacles = new List<RoadPropAvoidance.Obstacle>());
            generated.Clear();
            IList<RoadPropAvoidance.Obstacle> first = roads.Get(firstRoad, frame);
            if (first != null) generated.AddRange(first);
            IList<RoadPropAvoidance.Obstacle> last = lastRoad == firstRoad ? null : roads.Get(lastRoad, frame);
            if (last != null) generated.AddRange(last);
            if (MeshOrigin != null && buildings != null)
            {
                if (source != 0) candidates.Add(source);
                if (target != 0 && target != source) candidates.Add(target);
                CollectNearby(manager.m_buildingGrid, buildings, source, target, previous, center, candidates);
                NetManager nets = Singleton<NetManager>.instance;
                if (!ReferenceEquals(nets, null) && nets.m_segments != null && nets.m_nodes != null)
                {
                    var segments = nets.m_segments.m_buffer;
                    var nodes = nets.m_nodes.m_buffer;
                    HashSet<ushort> seenPillars = pillars ?? (pillars = new HashSet<ushort>());
                    seenPillars.Clear();
                    CollectRoadNodes(firstRoad, segments, nodes, buildings, candidates, generated, seenPillars);
                    if (lastRoad != firstRoad)
                        CollectRoadNodes(lastRoad, segments, nodes, buildings, candidates, generated, seenPillars);
                    CollectNearbyPillars(nets.m_nodeGrid, nodes, buildings, previous, center, candidates, generated, seenPillars);
                }
            }
            PropManager props = Singleton<PropManager>.instance;
            if (!ReferenceEquals(props, null) && (props.m_props == null || props.m_propGrid == null)) props = null;
            TreeManager trees = Singleton<TreeManager>.instance;
            if (!ReferenceEquals(trees, null) && (trees.m_trees == null || trees.m_treeGrid == null)) trees = null;
            if (generated.Count == 0 && candidates.Count == 0 && ReferenceEquals(props, null) && ReferenceEquals(trees, null)) return true;
            Vector3 planned = center + offset;
            if (Clear(buildings, candidates, props, trees, generated, previous, planned, prefab)) return true;
            Vector3 side = new Vector3(movement.z, 0f, -movement.x).normalized;
            float width = Math.Min(0.65f, room);
            foreach (float factor in Offsets)
            {
                if (width <= 0f) break;
                Vector3 alternative = side * (width * factor);
                if (!Clear(buildings, candidates, props, trees, generated, previous, center + alternative, prefab)) continue;
                offset = alternative;
                return true;
            }
            return false;
        }

        private static readonly float[] Offsets = {0.5f, -0.5f, 1f, -1f};

        private static void CollectRoadNodes(ushort road, NetSegment[] segments, NetNode[] nodes, Building[] buildings,
            List<ushort> candidates, List<RoadPropAvoidance.Obstacle> generated, HashSet<ushort> seen)
        {
            if (road == 0 || road >= segments.Length) return;
            NetSegment segment = segments[road];
            const NetSegment.Flags mask = NetSegment.Flags.Created | NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed;
            if ((segment.m_flags & mask) != NetSegment.Flags.Created) return;
            CollectNodeBuilding(segment.m_startNode, nodes, buildings, candidates, generated, seen, true);
            if (segment.m_endNode != segment.m_startNode)
                CollectNodeBuilding(segment.m_endNode, nodes, buildings, candidates, generated, seen, true);
        }

        private static void CollectNearbyPillars(ushort[] grid, NetNode[] nodes, Building[] buildings, Vector3 from, Vector3 to,
            List<ushort> candidates, List<RoadPropAvoidance.Obstacle> generated, HashSet<ushort> seen)
        {
            const int size = NetManager.NODEGRID_RESOLUTION;
            const float search = 32f;
            if (grid == null || grid.Length != size * size) return;
            float left = Math.Min(from.x, to.x) - search, right = Math.Max(from.x, to.x) + search;
            float bottom = Math.Min(from.z, to.z) - search, top = Math.Max(from.z, to.z) + search;
            int endX = NodeCell(right), endZ = NodeCell(top);
            for (int z = NodeCell(bottom); z <= endZ; z++)
                for (int x = NodeCell(left); x <= endX; x++)
                {
                    ushort id = grid[z * size + x];
                    for (int visited = 0; id != 0 && id < nodes.Length && visited < nodes.Length; visited++)
                    {
                        NetNode node = nodes[id];
                        Vector3 point = node.m_position;
                        if (node.m_building != 0 && point.x >= left && point.x <= right && point.z >= bottom && point.z <= top)
                            CollectNodeBuilding(id, nodes, buildings, candidates, generated, seen, false);
                        if (node.m_nextGridNode == id) break;
                        id = node.m_nextGridNode;
                    }
                }
        }

        private static int NodeCell(float position)
        {
            const int size = NetManager.NODEGRID_RESOLUTION;
            return Mathf.Clamp((int)(position / NetManager.NODEGRID_CELL_SIZE + size / 2), 0, size - 1);
        }

        private static void CollectNodeBuilding(ushort id, NetNode[] nodes, Building[] buildings,
            List<ushort> candidates, List<RoadPropAvoidance.Obstacle> generated, HashSet<ushort> seen, bool attached)
        {
            if (id == 0 || id >= nodes.Length) return;
            NetNode node = nodes[id];
            const NetNode.Flags nodeMask = NetNode.Flags.Created | NetNode.Flags.Deleted;
            if ((node.m_flags & nodeMask) != NetNode.Flags.Created || node.m_building == 0 ||
                node.m_building >= buildings.Length) return;
            Building building = buildings[node.m_building];
            const Building.Flags buildingMask = Building.Flags.Created | Building.Flags.Deleted | Building.Flags.Collapsed;
            if ((building.m_flags & buildingMask) != Building.Flags.Created || building.m_infoIndex == 0) return;
            if (attached && !candidates.Contains(node.m_building)) candidates.Add(node.m_building);
            if (seen.Contains(node.m_building)) return;

            NetInfo network = node.Info;
            if (ReferenceEquals(network, null)) return;
            BuildingInfo info = building.Info;
            if (ReferenceEquals(info, null) || !IsBridgePillar(network.m_netAI, info)) return;
            seen.Add(node.m_building);
            if (!attached && !candidates.Contains(node.m_building)) candidates.Add(node.m_building);
            if (ReferenceEquals(info.m_generatedInfo, null)) return;
            Vector3 min = info.m_generatedInfo.m_min, max = info.m_generatedInfo.m_max;
            float radius = Math.Min(max.x - min.x, max.z - min.z) * 0.5f;
            float height = max.y - min.y;
            if (!(radius > 0f && height > 0f) || !RoadPropAvoidance.Finite(radius) || !RoadPropAvoidance.Finite(height)) return;
            Vector3 center = new Vector3((min.x + max.x) * 0.5f, min.y, (min.z + max.z) * 0.5f);
            Vector3 origin = MeshOrigin(info, building.m_position, building.m_angle, building.Length);
            float sin = Mathf.Sin(building.m_angle), cos = Mathf.Cos(building.m_angle);
            Vector3 position = origin + new Vector3(center.x * cos - center.z * sin, center.y, center.x * sin + center.z * cos);
            if (RoadPropAvoidance.Finite(position.x) && RoadPropAvoidance.Finite(position.y) &&
                RoadPropAvoidance.Finite(position.z))
                generated.Add(new RoadPropAvoidance.Obstacle {Position = position, Radius = radius, Height = height});
        }

        private static bool IsBridgePillar(NetAI network, BuildingInfo info)
        {
            var road = network as RoadBridgeAI;
            if (!ReferenceEquals(road, null))
                return ReferenceEquals(info, road.m_bridgePillarInfo) || ReferenceEquals(info, road.m_middlePillarInfo);
            var train = network as TrainTrackBridgeAI;
            if (!ReferenceEquals(train, null))
                return ReferenceEquals(info, train.m_bridgePillarInfo) || ReferenceEquals(info, train.m_middlePillarInfo);
            var metro = network as MetroTrackBridgeAI;
            if (!ReferenceEquals(metro, null))
                return ReferenceEquals(info, metro.m_bridgePillarInfo) || ReferenceEquals(info, metro.m_middlePillarInfo);
            var monorail = network as MonorailTrackAI;
            if (!ReferenceEquals(monorail, null))
                return ReferenceEquals(info, monorail.m_bridgePillarInfo) || ReferenceEquals(info, monorail.m_middlePillarInfo)
                    || ReferenceEquals(info, monorail.m_bridgePillarInfo2) || ReferenceEquals(info, monorail.m_bridgePillarInfo3);
            var pedestrian = network as PedestrianBridgeAI;
            return !ReferenceEquals(pedestrian, null) && (ReferenceEquals(info, pedestrian.m_bridgePillarInfo) ||
                (pedestrian.m_bridgePillarInfos != null && Array.IndexOf(pedestrian.m_bridgePillarInfos, info) >= 0));
        }

        private static bool Clear(Building[] buildings, List<ushort> candidates, PropManager props, TreeManager trees,
            List<RoadPropAvoidance.Obstacle> generated, Vector3 from, Vector3 to, ushort prefab)
        {
            if (RoadPropAvoidance.Blocks(generated, from, to)) return false;
            foreach (ushort id in candidates)
                if (Blocked(buildings, id, from, to, prefab)) return false;
            return !PlacedObstacleBlocks(props, trees, from, to);
        }

        internal static void CollectNearby(ushort[] grid, Building[] buildings, ushort source, ushort target,
            Vector3 from, Vector3 to, List<ushort> result)
        {
            const int size = BuildingManager.BUILDINGGRID_RESOLUTION;
            const float search = 64f;
            if (grid == null || grid.Length != size * size) return;
            int left = BuildingCell(Math.Min(from.x,to.x) - search), right = BuildingCell(Math.Max(from.x,to.x) + search);
            int bottom = BuildingCell(Math.Min(from.z,to.z) - search), top = BuildingCell(Math.Max(from.z,to.z) + search);
            for (int z = bottom; z <= top; z++)
                for (int x = left; x <= right; x++)
                {
                    ushort id = grid[z * size + x];
                    // Bound one grid chain even if a mod leaves a cyclic link.
                    for (int n = 0; id != 0 && id < buildings.Length && n < 1024; n++)
                    {
                        Building building = buildings[id];
                        Vector3 delta = building.m_position - to;
                        if (id != source && id != target && building.m_infoIndex != 0 &&
                            Math.Abs(delta.x) <= search && Math.Abs(delta.z) <= search) result.Add(id);
                        if (building.m_nextGridBuilding == id) break;
                        id = building.m_nextGridBuilding;
                    }
                }
        }

        private static int BuildingCell(float position)
        {
            const int size = BuildingManager.BUILDINGGRID_RESOLUTION;
            return Mathf.Clamp((int)(position / BuildingManager.BUILDINGGRID_CELL_SIZE + size / 2), 0, size - 1);
        }

        private static bool PlacedObstacleBlocks(PropManager props, TreeManager trees, Vector3 from, Vector3 to)
        {
            if (ReferenceEquals(props, null) && ReferenceEquals(trees, null)) return false;
            if (!OverlapsPlaced(props, trees, from, to)) return false;
            // A prop may have been placed on an existing pedestrian. Allow an exit step.
            return OverlapsPlaced(props, trees, to, to) || !OverlapsPlaced(props, trees, from, from);
        }

        private static bool OverlapsPlaced(PropManager props, TreeManager trees, Vector3 from, Vector3 to)
        {
            Quad2 quad = SweptQuad(from, to, 0.22f);
            float min = Math.Min(from.y,to.y), max = Math.Max(from.y,to.y) + 1.65f;
            const ItemClass.CollisionType type = ItemClass.CollisionType.Undefined;
            const int layer = (int)ItemClass.Layer.Default;
            return (!ReferenceEquals(props, null) && props.OverlapQuad(quad, min, max, type, layer, 0)) ||
                (!ReferenceEquals(trees, null) && trees.OverlapQuad(quad, min, max, type, layer, 0));
        }

        internal static Quad2 SweptQuad(Vector3 from, Vector3 to, float radius)
        {
            Vector2 start = new Vector2(from.x,from.z), end = new Vector2(to.x,to.z);
            Vector2 along = end - start;
            along = (along.sqrMagnitude > 0.000001f ? along.normalized : Vector2.right) * radius;
            Vector2 side = new Vector2(-along.y,along.x);
            return new Quad2(start - along - side, start - along + side, end + along + side, end + along - side);
        }

        private static bool Blocked(Building[] buildings, ushort id, Vector3 from, Vector3 to, ushort prefab)
        {
            if (id == 0 || id >= buildings.Length) return false;
            Building building = buildings[id];
            const Building.Flags relevant = Building.Flags.Created | Building.Flags.Deleted | Building.Flags.Collapsed;
            if ((building.m_flags & relevant) != Building.Flags.Created ||
                building.m_infoIndex == 0 || (building.m_position - to).sqrMagnitude > 160f * 160f) return false;
            BuildingInfo info = building.Info;
            if (ReferenceEquals(info, null) || info.m_props == null || info.m_props.Length == 0) return false;
            CitizenInfo person = PrefabCollection<CitizenInfo>.GetPrefab(prefab);
            if (ReferenceEquals(person, null)) return false;
            int length = building.Length;
            Vector3 origin = MeshOrigin(info, building.m_position, building.m_angle, length);
            float sin = Mathf.Sin(building.m_angle), cos = Mathf.Cos(building.m_angle);
            foreach (BuildingInfo.Prop spec in info.m_props)
            {
                if (spec == null || length < spec.m_requiredLength) continue;
                Vector3 local = spec.m_position;
                Vector3 position = origin + new Vector3(local.x * cos - local.z * sin, local.y, local.x * sin + local.z * cos);
                if (position.x < Math.Min(from.x,to.x) - 2f || position.x > Math.Max(from.x,to.x) + 2f ||
                    position.z < Math.Min(from.z,to.z) - 2f || position.z > Math.Max(from.z,to.z) + 2f) continue;
                var random = new Randomizer((id << 6) | spec.m_index);
                if (random.Int32(100u) >= spec.m_probability) continue;
                float radius, height;
                PropInfo prop = spec.m_finalProp;
                if (!ReferenceEquals(prop, null))
                {
                    prop = prop.GetVariation(ref random);
                    if (ReferenceEquals(prop, null) || prop.m_isMarker || prop.m_isDecal || !prop.m_hasRenderer) continue;
                    radius = prop.m_generatedInfo.m_size.x * 0.5f;
                    height = prop.m_generatedInfo.m_size.y;
                }
                else
                {
                    TreeInfo tree = spec.m_finalTree;
                    if (ReferenceEquals(tree, null)) continue;
                    tree = tree.GetVariation(ref random);
                    if (ReferenceEquals(tree, null)) continue;
                    Vector3 size = tree.m_generatedInfo.m_size;
                    radius = (size.x + size.z) * 0.125f;
                    height = size.y;
                }
                if (!spec.m_fixedHeight || info.m_requireHeightMap)
                    position.y = Singleton<TerrainManager>.instance.SampleDetailHeight(position)
                        + (spec.m_fixedHeight ? local.y : 0f);
                if (BlocksStep(from, to, position, radius + person.m_radius, height, person.m_height)) return true;
            }
            return false;
        }

        internal static bool BlocksStep(Vector3 from, Vector3 to, Vector3 prop, float radius, float height, float personHeight)
        {
            if (radius <= 0f || height <= 0f || Math.Min(from.y,to.y) >= prop.y + height ||
                Math.Max(from.y,to.y) + personHeight <= prop.y) return false;
            from.y = to.y = prop.y;
            float radiusSquared = radius * radius;
            Vector3 start = from - prop, movement = to - from;
            if (start.sqrMagnitude < radiusSquared && Vector3.Dot(start, movement) >= 0f) return false;
            float travel = movement.sqrMagnitude;
            float nearest = travel > 0f ? Mathf.Clamp01(-Vector3.Dot(start,movement) / travel) : 0f;
            return (start + movement * nearest).sqrMagnitude < radiusSquared;
        }
    }
}
