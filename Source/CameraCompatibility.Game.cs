using System;
using System.Reflection;
using ColossalFramework;
using HarmonyLib;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static partial class CameraCompatibility
    {
        private const string GameCameraOwner = "morecitizeninstances.gamecamera";
        private static Harmony gameCamera;

        private static void InstallGameCamera()
        {
            if (gameCamera != null) return;
            var patches = new Harmony(GameCameraOwner);
            try
            {
                ConfigureGameCamera(Apply(patches));
                gameCamera = patches;
            }
            catch (Exception ex)
            {
                patches.UnpatchAll(GameCameraOwner);
                Diagnostics.Record("原版相机高位行人跟随未加载 · " + ex.GetBaseException().Message);
            }
        }

        private static void ConfigureGameCamera(CameraPatch patch)
        {
            patch(AccessTools.DeclaredMethod(typeof(CameraController), "FollowTarget", new[] {typeof(bool)}),
                Hook("FollowHighCitizen"), null, null);
        }

        private static bool FollowHighCitizen(bool __0, InstanceID ___m_targetInstance, ref Vector3 ___m_targetPosition,
            ref Quaternion ___m_currentTargetRotation, ref Vector2 ___m_targetAngle, ref float ___m_targetSize, ref bool __result)
        {
            Vector3 position, size;
            Quaternion rotation;
            if (!TryHighPose(___m_targetInstance, out position, out rotation, out size)) return true;
            ___m_targetPosition = position;
            ___m_currentTargetRotation = rotation;
            if (__0)
            {
                ___m_targetAngle.y = 45f;
                ___m_targetSize = 40f + size.magnitude;
            }
            __result = true;
            return false;
        }

        internal static bool TryHighPose(InstanceID target, out Vector3 position, out Quaternion rotation, out Vector3 size)
        {
            position = size = Vector3.zero;
            rotation = Quaternion.identity;
            HighPedestrianView view;
            if (!Mod.Enabled || target.Type != InstanceType.Citizen || !TryView(target.Citizen, out view)) return false;
            CitizenInfo prefab = PrefabCollection<CitizenInfo>.GetPrefab(view.PrefabIndex);
            if (ReferenceEquals(prefab, null)) return false;
            SimulationManager clock = Singleton<SimulationManager>.instance;
            position = HighPedestrianRenderer.DisplayPosition(view, clock.m_referenceFrameIndex, clock.m_referenceTimer);
            if (view.Direction.sqrMagnitude > 0.0001f) rotation = Quaternion.LookRotation(view.Direction);
            size = new Vector3(2f * prefab.m_radius, prefab.m_height, 2f * prefab.m_radius);
            return true;
        }
    }
}
