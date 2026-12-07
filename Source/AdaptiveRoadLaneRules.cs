using System;
using System.Reflection;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal sealed class AdaptiveRoadLaneRules
    {
        internal struct Placement
        {
            internal float RepeatLength;
            internal int Seed;
            internal bool Setback, Catenary;
        }

        private delegate float AdjustSpacing(float value, NetLaneProps.Prop prop, uint lane);
        private delegate void Displace(ref Vector3 point, Vector3 tangent, float fraction, uint id, NetInfo.Lane lane,
            NetLaneProps.Prop prop);
        private readonly FieldInfo manager, seedIndex, junctionDistance, catenary;
        private readonly AdjustSpacing shorten, rescale;
        private readonly Displace displace;
        private readonly Type stateType;
        private readonly MethodInfo metadata, initialize, check;
        private readonly FieldInfo[] fields;
        private bool loggedFailure;

        internal AdaptiveRoadLaneRules(Assembly assembly)
        {
            Type extensions = assembly.GetType("AdaptiveRoads.Manager.Extensions", true);
            metadata = AdaptiveRoadObstacles.Reader.Method(extensions, "GetMetaData", typeof(NetLaneProps.Prop));
            seedIndex = AdaptiveRoadObstacles.Reader.Field(metadata.ReturnType, "SeedIndex");
            junctionDistance = AdaptiveRoadObstacles.Reader.Field(metadata.ReturnType, "JunctionDistance");
            catenary = AdaptiveRoadObstacles.Reader.Field(metadata.ReturnType, "Catenary");
            Type setback = assembly.GetType("AdaptiveRoads.Patches.Lane.RenderInstance_JunctionDistancePatch", true);
            shorten = Bind<AdjustSpacing>(setback, "ModifyLenght", typeof(float), typeof(NetLaneProps.Prop), typeof(uint));
            rescale = Bind<AdjustSpacing>(setback, "ModifyT", typeof(float), typeof(NetLaneProps.Prop), typeof(uint));
            Type displacement = assembly.GetType("AdaptiveRoads.Patches.Track.NetLanePatches.PropDisplacementPatch", true);
            displace = Bind<Displace>(displacement, "CalculatePropPos", typeof(Vector3).MakeByRefType(), typeof(Vector3),
                typeof(float), typeof(uint), typeof(NetInfo.Lane), typeof(NetLaneProps.Prop));
            Type managerType = assembly.GetType("AdaptiveRoads.Manager.NetworkExtensionManager", true);
            manager = AdaptiveRoadObstacles.Reader.Field(managerType, "instance_");
            stateType = assembly.GetType("AdaptiveRoads.Patches.Lane.CheckPropFlagsCommons+StateT", true);
            initialize = AdaptiveRoadObstacles.Reader.Method(stateType, "Init", typeof(NetInfo.Lane), typeof(uint));
            string[] names = {"laneFlags", "segmentFlags", "vanillaSegmentFlags", "startNodeFlags", "endNodeFlags",
                "segmentStartFags", "segmentEndFlags", "laneSpeed", "forwardSpeed", "backwardSpeed", "SegmentCurve",
                "laneCurve", "SegmentUserData"};
            fields = Array.ConvertAll(names, delegate(string name) { return AdaptiveRoadObstacles.Reader.Field(stateType, name); });
            Type[] parameters = Array.ConvertAll(fields, delegate(FieldInfo field) { return field.FieldType; });
            check = AdaptiveRoadObstacles.Reader.Method(metadata.ReturnType, "Check", parameters);
        }

        private static T Bind<T>(Type type, string name, params Type[] parameters) where T : class
        {
            return (T)(object)Delegate.CreateDelegate(typeof(T), AdaptiveRoadObstacles.Reader.Method(type, name, parameters));
        }

        internal bool Evaluate(NetLaneProps.Prop prop, NetInfo.Lane lane, uint laneId, bool allowed,
            ref object[] flags, ref Placement placement)
        {
            if (prop.GetType() == typeof(NetLaneProps.Prop)) return allowed;
            try
            {
                if (manager.GetValue(null) == null) return allowed;
                object extended = metadata.Invoke(null, new object[]{prop});
                if (extended == null) return allowed;
                placement.Setback = (float)junctionDistance.GetValue(extended) > prop.m_repeatDistance * 0.5f;
                if (placement.Setback && prop.m_repeatDistance > 1f)
                    placement.RepeatLength = shorten(placement.RepeatLength, prop, laneId);
                if (!allowed) return false;
                if (flags == null)
                {
                    // Use the mod's per-lane state without the renderer's shared profiling timers.
                    object state = Activator.CreateInstance(stateType);
                    initialize.Invoke(state, new object[]{lane, laneId});
                    flags = Array.ConvertAll(fields, delegate(FieldInfo field) { return field.GetValue(state); });
                }
                if (!(bool)check.Invoke(extended, flags)) return false;
                int alternate = (int)seedIndex.GetValue(extended);
                if (alternate != 0) placement.Seed = unchecked((int)laneId + alternate - 1);
                placement.Catenary = (bool)catenary.GetValue(extended);
            }
            catch (Exception ex) { Report(ex); }
            return allowed;
        }

        internal float SetbackFraction(float fraction, NetLaneProps.Prop prop, uint id)
        {
            try { return rescale(fraction, prop, id); }
            catch (Exception ex) { Report(ex); return fraction; }
        }

        internal void DisplaceProp(ref Vector3 point, Vector3 tangent, float fraction, uint id, NetInfo.Lane lane,
            NetLaneProps.Prop prop)
        {
            try { displace(ref point, tangent, fraction, id, lane, prop); }
            catch (Exception ex) { Report(ex); }
        }

        private void Report(Exception ex)
        {
            if (!loggedFailure)
            {
                loggedFailure = true;
                Diagnostics.Record("Adaptive Roads 车道道具规则读取失败 · " + ex.GetBaseException().Message);
            }
        }
    }
}
