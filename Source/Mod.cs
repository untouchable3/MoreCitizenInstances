using System;
using System.Reflection;
using CitiesHarmony.API;
using ColossalFramework;
using ColossalFramework.Threading;
using ICities;
using UnityEngine;

[assembly: AssemblyVersion("0.2.25.0")]

namespace MoreCitizenInstances
{
    public sealed class Mod : IUserMod
    {
        internal const string Version = "0.2.25-experimental";
        private const string LogPrefix = "[MoreCitizenInstances " + Version + "] ";
        private static int generation;
        internal static volatile bool Enabled;
        public string Name { get { return "More Citizen Instances " + Version; } }
        public string Description { get { return "Adds an independent pool for ordinary walking residents, pedestrian tools and diagnostics."; } }

        public void OnEnabled()
        {
            ModLanguage.Load();
            Enabled = true;
            int current = ++generation;
            HarmonyHelper.DoOnHarmonyReady(delegate
            {
                if (!Enabled || current != generation) return;
                OverflowHooks.Install();
                OverflowHooks.InstallLoadRecovery();
                OverflowHooks.InstallWatchIt();
                InstallPedestrianAdapters();
                ProbeLoading.BindHighPool();
            });
        }

        public void OnDisabled()
        {
            Enabled = false;
            int current = ++generation;
            PedestrianSession city = ProbeLoading.Pedestrians;
            PedestrianTool.Close();
            if (city != null && OverflowHooks.Ready)
            {
                Singleton<SimulationManager>.instance.AddAction(delegate
                {
                    if (current != generation) return;
                    if (city == ProbeLoading.Pedestrians) city.High.Close();
                    ThreadHelper.dispatcher.Dispatch(delegate
                    {
                        if (current == generation) DisableHooks();
                    });
                });
            }
            else DisableHooks();
        }

        private static void DisableHooks()
        {
            // A disabled mod may be enabled again without a new OnLevelLoaded callback.
            // The simulation action drained this city's high pool. Level unload owns its lifetime.
            HighPedestrianRenderer.Detach();
            if (HarmonyHelper.IsHarmonyInstalled)
            {
                ResidentSelection.Uninstall();
                NativePedestrianHandoff.Uninstall();
                TmpeRecoveryCompatibility.Uninstall();
                CameraCompatibility.Uninstall();
                PopulationCompatibility.Uninstall();
                OverflowHooks.Uninstall();
            }
            TmpePedestrians.Clear();
            NodeControllerPedestrians.Clear();
            AdaptiveRoadObstacles.Clear();
        }

        internal static void InstallPedestrianAdapters()
        {
            if (!OverflowHooks.Ready) return;
            ResidentSelection.Install();
            NativePedestrianHandoff.Install();
            TmpeRecoveryCompatibility.Install();
            CameraCompatibility.Install();
            PopulationCompatibility.Install();
        }

        public void OnSettingsUI(UIHelperBase helper)
        {
            SettingsPage.Add(helper, RunSelfTest, QueueLiveProbe);
        }

        private static void RunSelfTest()
        {
            RunAndLog(DualPoolExperiment.RunSelfTest);
        }

        private static void QueueLiveProbe()
        {
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (city == null)
            {
                RunAndLog(delegate { return ModLanguage.Text("SKIP: 请先加载城市。", "SKIP: Load a city first."); });
                return;
            }

            Singleton<SimulationManager>.instance.AddAction(delegate
            {
                if (city != ProbeLoading.LoadedCity)
                    return;

                RunAndLog(delegate
                {
                    CitizenManager manager = Singleton<CitizenManager>.instance;
                    return DualPoolExperiment.RunLiveProbe(manager) + ModLanguage.Text(" 实际低位实例 ", " Live native instances: ") + manager.m_instanceCount
                        + ModLanguage.Text("，实际高位行人 ", ", live high pedestrians: ") + city.High.Count + ModLanguage.Text("。", ".");
                });
            });
        }

        private static void RunAndLog(Func<string> run)
        {
            try
            {
                string text = run();
                Diagnostics.RecordProbe(text);
                Debug.Log(LogPrefix + text);
            }
            catch (Exception exception)
            {
                Diagnostics.RecordProbe("FAIL: " + exception);
                Debug.LogError(LogPrefix + "FAIL: " + exception);
            }
        }
    }

    public sealed class ProbeLoading : LoadingExtensionBase
    {
        private static volatile PedestrianSession loadedCity;

        internal static object LoadedCity { get { return loadedCity; } }
        internal static PedestrianSession Pedestrians { get { return loadedCity; } }

        public override void OnCreated(ILoading loading)
        {
            base.OnCreated(loading);
            if (OverflowHooks.Ready) OverflowHooks.InstallLoadRecovery();
        }

        public override void OnLevelLoaded(LoadMode mode)
        {
            bool isCity = mode == LoadMode.NewGame || mode == LoadMode.LoadGame || mode == LoadMode.NewGameFromScenario;
            ClearCity();
            if (!isCity) return;
            Mod.InstallPedestrianAdapters();
            PedestrianSession session = new PedestrianSession();
            InitializeHighPool(session);
            loadedCity = session;
        }

        internal static void BindHighPool() { InitializeHighPool(loadedCity); }

        private static void InitializeHighPool(PedestrianSession session)
        {
            if (!OverflowHooks.Ready || session == null) return;
            CitizenSignals.BindBridge();
            TmpePedestrians.Bind();
            NodeControllerPedestrians.Bind();
            AdaptiveRoadObstacles.Bind();
            HighPedestrianSave.Restore(session.High);
            session.High.TripEnded = OverflowHooks.EndTrip;
            session.High.ResumeNativeTrip = OverflowHooks.ResumeNativeTrip;
            OverflowHooks.InstallLoadRecovery();
            OverflowHooks.InstallWatchIt();
        }

        public override void OnLevelUnloading() { ClearCity(); HighPedestrianSave.ClearPending(); }
        public override void OnReleased() { ClearCity(); HighPedestrianSave.ClearPending(); }

        internal static void ClearCity()
        {
            loadedCity = null;
            CitizenSignals.ClearBridge();
            TmpePedestrians.Clear();
            NodeControllerPedestrians.Clear();
            AdaptiveRoadObstacles.Clear();
            HighPedestrianRenderer.Detach();
            PedestrianTool.Close();
        }
    }

    public sealed class PedestrianThreading : ThreadingExtensionBase
    {
        public override void OnAfterSimulationFrame()
        {
            PedestrianSession session = ProbeLoading.Pedestrians;
            if (session == null || !Mod.Enabled) return;
            uint frame = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            if (OverflowHooks.Ready && session.High.TripEnded != null)
            {
                CitizenManager manager = Singleton<CitizenManager>.instance;
                session.Reserve.Sample(frame, NativeInstanceReserve.Free(manager.m_instances));
                session.Traffic.Step(frame, manager);
                session.High.Step(frame);
            }
            session.SampleWalk(frame);
        }
    }
}
