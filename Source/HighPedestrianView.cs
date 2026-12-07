using System;
using System.Collections.Generic;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class HighPedestrianRenderer
    {
        private static readonly List<HighPedestrianView> Visible = new List<HighPedestrianView>();
        private static readonly List<HighPedestrianView> Candidates = new List<HighPedestrianView>();
        private static readonly HashSet<CitizenInfo> LodBatches = new HashSet<CitizenInfo>();
        private static readonly HashSet<ushort> FailedPrefabs = new HashSet<ushort>();

        internal static void Detach()
        {
            Visible.Clear();
            Candidates.Clear();
            LodBatches.Clear();
            FailedPrefabs.Clear();
        }

        internal static bool TryGetPosition(PedestrianSelection selection, out Vector3 position)
        {
            HighPedestrianView view;
            bool found = TryGetDisplayView(selection, out view);
            position = found ? view.Position : Vector3.zero;
            return found;
        }

        internal static bool TryGetDisplayView(PedestrianSelection selection, out HighPedestrianView view)
        {
            PedestrianSession session = ProbeLoading.Pedestrians;
            if (session != null && session.High.TryGetView(selection.InstanceId, out view)
                && view.CitizenId == selection.CitizenId)
            {
                SimulationManager clock = Singleton<SimulationManager>.instance;
                view.Position = DisplayPosition(view, clock.m_referenceFrameIndex, clock.m_referenceTimer);
                return true;
            }
            view = default(HighPedestrianView);
            return false;
        }

        internal static bool TryPick(Ray ray, float maxDistance, out PedestrianSelection selection, out float distance)
        {
            selection = default(PedestrianSelection);
            distance = maxDistance;
            PedestrianSession session = ProbeLoading.Pedestrians;
            RenderManager.CameraInfo camera = Singleton<RenderManager>.instance.CurrentCameraInfo;
            if (session == null || camera == null || !ShowsCitizens(camera) || maxDistance <= 0f)
                return false;

            float range = Mathf.Min(maxDistance, RenderManager.LevelOfDetailFactor * 800f);
            Segment3 line = new Segment3(ray.origin, ray.GetPoint(range));
            Candidates.Clear();
            session.High.VisitCells(Mathf.Min(line.a.x, line.b.x) - 0.5f, Mathf.Min(line.a.z, line.b.z) - 0.5f,
                Mathf.Max(line.a.x, line.b.x) + 0.5f, Mathf.Max(line.a.z, line.b.z) + 0.5f, Candidates);
            SimulationManager clock = Singleton<SimulationManager>.instance;
            foreach (HighPedestrianView candidate in Candidates)
            {
                HighPedestrianView view = candidate;
                view.Position = DisplayPosition(view, clock.m_referenceFrameIndex, clock.m_referenceTimer);
                float fraction;
                if (!HitBody(line, view.Position, out fraction) || fraction * range >= distance)
                    continue;
                CitizenInfo info = PrefabCollection<CitizenInfo>.GetPrefab(view.PrefabIndex);
                if (!IsVisible(camera, view, info, RenderManager.LevelOfDetailFactor * 800f))
                    continue;
                distance = fraction * range;
                selection = new PedestrianSelection(view.InstanceId, view.CitizenId);
            }
            return selection.CitizenId != 0;
        }

        // Same two-metre body segment and half-metre radius as CitizenInstance.RayCast.
        internal static bool HitBody(Segment3 ray, Vector3 feet, out float rayFraction)
        {
            Segment3 body = new Segment3(feet, new Vector3(feet.x, feet.y + 2f, feet.z));
            float bodyFraction;
            return ray.DistanceSqr(body, out rayFraction, out bodyFraction) < 0.25f;
        }

        internal static Vector3 DisplayPosition(HighPedestrianView view, uint frame, float timer)
        {
            float elapsed = unchecked((int)(frame - view.LastStepFrame)) + timer;
            float remaining = HighPedestrians.Stripes - Mathf.Clamp(elapsed, 0f, HighPedestrians.Stripes);
            return view.Position - view.Velocity * remaining;
        }

        private static bool ShowsCitizens(RenderManager.CameraInfo camera)
        {
            return (camera.m_layerMask & (1 << Singleton<CitizenManager>.instance.m_citizenLayer)) != 0;
        }

        private static bool IsVisible(RenderManager.CameraInfo camera, HighPedestrianView view, CitizenInfo info,
            float range)
        {
            return info != null && info.m_prefabInitialized && !FailedPrefabs.Contains(view.PrefabIndex)
                && camera.CheckRenderDistance(view.Position, Mathf.Min(range, info.m_maxRenderDistance + camera.m_height * 0.5f))
                && camera.Intersect(view.Position, 10f);
        }

        // Postfix on CitizenManager.EndRenderingImpl, after the game's own citizen batches have flushed.
        internal static void AfterRender(RenderManager.CameraInfo __0)
        {
            PedestrianSession session = ProbeLoading.Pedestrians;
            if (session == null || __0 == null || !ShowsCitizens(__0))
                return;
            float range = RenderManager.LevelOfDetailFactor * 800f;
            Visible.Clear();
            // Use the live camera corners, including wide FOV and off-axis projection.
            // The forward-centred approximation excluded visible residents at the screen edges.
            Vector3 min, max;
            ViewBounds(__0, range, out min, out max);
            session.High.VisitCells(min.x - 10f, min.z - 10f, max.x + 10f, max.z + 10f, Visible);
            SimulationManager clock = Singleton<SimulationManager>.instance;
            foreach (HighPedestrianView candidate in Visible)
            {
                HighPedestrianView view = candidate;
                view.Position = DisplayPosition(view, clock.m_referenceFrameIndex, clock.m_referenceTimer);
                CitizenInfo info = PrefabCollection<CitizenInfo>.GetPrefab(view.PrefabIndex);
                if (!IsVisible(__0, view, info, range))
                    continue;
                try
                {
                    Draw(__0, view, info);
                }
                catch (Exception error)
                {
                    ReportPrefabFailure(info, error);
                }
            }
            foreach (CitizenInfo prefab in LodBatches)
                if (prefab.m_lodCount != 0) FlushLod(__0, prefab);
            LodBatches.Clear();
        }

        internal static void ViewBounds(RenderManager.CameraInfo camera, float range, out Vector3 min, out Vector3 max)
        {
            float far = Mathf.Min(range, camera.m_far);
            Vector3 a = camera.m_directionA * far, b = camera.m_directionB * far;
            Vector3 c = camera.m_directionC * far, d = camera.m_directionD * far;
            min = camera.m_position + Vector3.Min(Vector3.zero, Vector3.Min(Vector3.Min(a, b), Vector3.Min(c, d)));
            max = camera.m_position + Vector3.Max(Vector3.zero, Vector3.Max(Vector3.Max(a, b), Vector3.Max(c, d)));
        }

        private static void Draw(RenderManager.CameraInfo camera, HighPedestrianView view, CitizenInfo info)
        {
            Quaternion rotation = view.Direction.sqrMagnitude > 0.0001f
                ? Quaternion.LookRotation(view.Direction) : Quaternion.identity;
            Randomizer seed = new Randomizer((int)view.CitizenId);
            Color color = info.GetColor(ref seed);
            if (camera.CheckRenderDistance(view.Position, info.m_lodRenderDistance))
            {
                // The prefab cache keys on the whole typed InstanceID. A resident's citizen ID is
                // 32-bit and is disjoint from the CitizenInstance keys used by the low pool.
                InstanceID key = InstanceID.Empty;
                key.Citizen = view.CitizenId;
                CitizenInfo model = info.ObtainPrefabInstance<CitizenInfo>(key, 255);
                if (model != null)
                {
                    // CitizenInfo expects displacement over one native animation frame (16 simulation frames).
                    model.SetRenderParameters(view.Position, rotation, view.Velocity * 16f, color,
                        CitizenInfo.AnimationState.Default, false, false);
                    if (info.m_hasFourColorChannels)
                        model.SetExtraRenderParameters(info.m_color1, info.m_color2, info.m_color3);
                    return;
                }
            }

            if (info.m_lodLocations == null || info.m_lodLocations.Length == 0 || info.m_lodMaterialCombined == null)
                return;

            int slot = info.m_lodCount;
            info.m_lodLocations[slot].SetTRS(view.Position, rotation, Vector3.one);
            int index = info.m_hasFourColorChannelsLod ? slot * 4 : slot;
            info.m_lodColors[index] = color.linear;
            if (info.m_hasFourColorChannelsLod)
            {
                info.m_lodColors[index + 1] = info.m_color1.linear;
                info.m_lodColors[index + 2] = info.m_color2.linear;
                info.m_lodColors[index + 3] = info.m_color3.linear;
            }
            info.m_lodMin = Vector3.Min(info.m_lodMin, view.Position);
            info.m_lodMax = Vector3.Max(info.m_lodMax, view.Position);
            info.m_lodCount++;
            if (info.m_lodCount == info.m_lodLocations.Length)
                FlushLod(camera, info);
            else
                LodBatches.Add(info);
        }

        private static void FlushLod(RenderManager.CameraInfo camera, CitizenInfo info)
        {
            try { CitizenInstance.RenderLod(camera, info); }
            catch (Exception error)
            {
                // RenderLod normally resets these fields after issuing the draw call.
                info.m_lodCount = 0;
                info.m_lodMin = Vector3.one * 100000f;
                info.m_lodMax = Vector3.one * -100000f;
                ReportPrefabFailure(info, error);
            }
        }

        private static void ReportPrefabFailure(CitizenInfo info, Exception error)
        {
            if (!FailedPrefabs.Add((ushort)info.m_prefabDataIndex)) return;
            string message = "高位市民模型绘制失败 · " + info.name + " · " + error;
            Diagnostics.Record(message);
            Debug.LogError("[MoreCitizenInstances] " + message);
        }
    }
}
