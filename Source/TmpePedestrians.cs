using System;
using System.Linq.Expressions;
using System.Reflection;
using ColossalFramework.Plugins;

namespace MoreCitizenInstances
{
    internal sealed class TmpePedestrians
    {
        private static volatile TmpePedestrians current;
        internal static readonly Guid ReviewedBuild = new Guid("6f31e6d4-8a7a-4e56-9a18-c488269d0eb7");
        private delegate void NotifyArrival(uint citizenId, ref Citizen citizen, ref CitizenInstance instance);
        private Func<bool> restrictionsEnabled, parkingEnabled;
        private Func<ushort, bool, bool> allowCrossing;
        private NotifyArrival arrive;
        private Func<ushort, int> pathMode;
        private static bool unknownTrafficManager;

        internal static bool CrossingsActive { get { var rules = current; return rules != null && rules.allowCrossing != null; } }
        internal static bool ArrivalActive { get { var rules = current; return rules != null && rules.arrive != null; } }
        internal static void Clear() { current = null; unknownTrafficManager = false; }

        internal static void Bind()
        {
            Clear();
            try
            {
                foreach (PluginManager.PluginInfo plugin in PluginManager.instance.GetPluginsInfo())
                {
                    if (!plugin.isEnabled) continue;
                    foreach (Assembly assembly in plugin.GetAssemblies())
                    {
                        if (assembly.GetName().Name != "TrafficManager") continue;
                        unknownTrafficManager = true;
                        BindAssembly(assembly);
                        return;
                    }
                }
            }
            catch (Exception ex) { Diagnostics.Record("TM:PE 行人适配加载失败：" + ex.GetBaseException().Message); }
        }

        private static void BindAssembly(Assembly assembly)
        {
            if (assembly.ManifestModule.ModuleVersionId != ReviewedBuild)
            {
                Diagnostics.Record("TM:PE 版本待核对，高位行人保留当前寻路器和信号规则。");
                return;
            }
            PropertyInfo factory = assembly.GetType("TrafficManager.Constants", true).GetProperty("ManagerFactory");
            object managers = factory.GetValue(null, null);
            object junctions = factory.PropertyType.GetProperty("JunctionRestrictionsManager").GetValue(managers, null);
            object citizens = factory.PropertyType.GetProperty("ExtCitizenManager").GetValue(managers, null);
            Type options = assembly.GetType("TrafficManager.State.SavedGameOptions", true);
            var rules = new TmpePedestrians();
            rules.restrictionsEnabled = ReadOption(options, "junctionRestrictionsEnabled");
            rules.parkingEnabled = ReadOption(options, "parkingAI");
            rules.allowCrossing = (Func<ushort, bool, bool>)Delegate.CreateDelegate(typeof(Func<ushort, bool, bool>),
                junctions, junctions.GetType().GetMethod("IsPedestrianCrossingAllowed", new Type[] {typeof(ushort), typeof(bool)}));
            rules.arrive = (NotifyArrival)Delegate.CreateDelegate(typeof(NotifyArrival), citizens,
                citizens.GetType().GetMethod("OnArriveAtDestination", new Type[] {typeof(uint),
                    typeof(Citizen).MakeByRefType(), typeof(CitizenInstance).MakeByRefType()}));
            PropertyInfo instances = factory.PropertyType.GetProperty("ExtCitizenInstanceManager");
            if (instances != null)
            {
                object manager = instances.GetValue(managers, null);
                PropertyInfo entries = instances.PropertyType.GetProperty("ExtInstances");
                if (manager != null && entries != null && entries.PropertyType.IsArray)
                {
                    FieldInfo mode = entries.PropertyType.GetElementType().GetField("pathMode");
                    if (mode != null)
                    {
                        var index = Expression.Parameter(typeof(ushort), "index");
                        var item = Expression.ArrayIndex(Expression.Property(Expression.Constant(manager, instances.PropertyType), entries),
                            Expression.Convert(index, typeof(int)));
                        rules.pathMode = Expression.Lambda<Func<ushort, int>>(
                            Expression.Convert(Expression.Field(item, mode), typeof(int)), index).Compile();
                    }
                }
            }
            current = rules;
            unknownTrafficManager = false;
        }

        internal static bool CanReleaseWalkingInstance(ushort instance)
        {
            if (unknownTrafficManager) return false;
            var rules = current;
            if (rules == null) return true;
            try
            {
                if (!rules.parkingEnabled()) return true;
                if (rules.pathMode == null) return false;
                int mode = rules.pathMode(instance);
                // ExtPathMode.None and WalkingToTarget in the reviewed TM:PE build.
                return mode == 0 || mode == 15;
            }
            catch (Exception ex)
            {
                unknownTrafficManager = true;
                Diagnostics.Record("TM:PE 停车状态检查失败 · " + ex.GetBaseException().Message);
                return false;
            }
        }

        internal static bool OccupiesParkingSlot(ushort instance)
        {
            var rules = current;
            if (rules == null || rules.pathMode == null || unknownTrafficManager) return false;
            try
            {
                if (!rules.parkingEnabled()) return false;
                int mode = rules.pathMode(instance);
                // From RequiresWalkingPathToParkedCar through CalculatingWalkingPathToTarget.
                return (mode >= 1 && mode <= 14) || mode == 18;
            }
            catch (Exception ex)
            {
                unknownTrafficManager = true;
                Diagnostics.Record("TM:PE 停车状态采样失败 · " + ex.GetBaseException().Message);
                return false;
            }
        }

        private static Func<bool> ReadOption(Type options, string field)
        {
            return Expression.Lambda<Func<bool>>(Expression.Field(Expression.Property(null, options.GetProperty("Instance")), field)).Compile();
        }

        internal static bool CrossingAllowed(ushort segment, bool startNode)
        {
            var rules = current;
            if (rules == null || rules.allowCrossing == null) return true;
            try { return !rules.restrictionsEnabled() || rules.allowCrossing(segment, startNode); }
            catch (Exception ex)
            {
                rules.allowCrossing = null;
                Diagnostics.Record("TM:PE 过街复核已停用：" + ex.GetBaseException().Message);
                return true;
            }
        }

        internal static bool TryArrive(uint citizenId, ref Citizen citizen, ushort target)
        {
            var rules = current;
            if (rules == null || rules.arrive == null) return false;
            // The reviewed callback indexes ExtCitizens by uint and reads only m_targetBuilding
            // from the instance. It performs the game's SetLocationByBuilding itself.
            CitizenInstance trip = new CitizenInstance { m_citizen = citizenId, m_targetBuilding = target };
            try
            {
                if (!rules.parkingEnabled()) return false;
                rules.arrive(citizenId, ref citizen, ref trip);
                return true;
            }
            catch (Exception ex)
            {
                rules.arrive = null;
                Diagnostics.Record("TM:PE 到达同步已停用：" + ex.GetBaseException().Message);
                return false;
            }
        }
    }
}
