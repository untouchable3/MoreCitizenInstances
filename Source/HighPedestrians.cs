using System;
using System.Collections.Generic;
using ColossalFramework;
using UnityEngine;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("MCI.HighPedestrianTests")]

namespace MoreCitizenInstances
{
    internal struct HighPedestrianView
    {
        internal uint InstanceId, CitizenId, LastStepFrame;
        internal ushort PrefabIndex;
        internal CitizenInstance.Flags CollisionFlags;
        internal Vector3 Position, Direction, Velocity;
    }

    internal sealed class HighWalker
    {
        internal HighPedestrianView View;
        internal ushort Source, Target;
        internal bool HasDestination, NeedsValidation, AnnounceMovement, Detour;
        internal Vector3 Destination, CityDestination;
        internal uint Path, Submitted;
        internal byte CrossingReplans;
        internal float Speed;
        internal HighPedestrianRoute Route;
        internal long Cell;
        internal Vector3 PassingOffset;
        internal bool WaitingForNative, NativeWaitAtSource, NativeWaitStarted;
        internal uint NativeWaitSince, NativeLastAttempt;
        internal LinkedListNode<HighWalker> NaturalOrder;
    }

    internal sealed partial class HighPedestrians
    {
        internal const uint FirstId = 65536, LastId = 131071;
        private const int Capacity = (int)(LastId - FirstId + 1);
        internal const int Stripes = 8;
        private readonly object gate = new object();
        private readonly RoadPropAvoidance roadProps = new RoadPropAvoidance();
        private readonly HighWalker[] records = new HighWalker[Capacity];
        private readonly int[] free = new int[Capacity], freeIndex = new int[Capacity];
        private int freeCount = Capacity;
        private volatile int occupied;
        private float largestStride;
        private readonly Dictionary<uint, HighWalker> citizens = new Dictionary<uint, HighWalker>();
        private readonly LinkedList<HighWalker> naturalWalkers = new LinkedList<HighWalker>();
        private readonly Dictionary<long, HashSet<HighWalker>> cells = new Dictionary<long, HashSet<HighWalker>>();
        private readonly HashSet<HighWalker>[] stripes = new HashSet<HighWalker>[Stripes];
        private readonly List<HighWalker> stepping = new List<HighWalker>();
        private byte[] unreadSave;
        private bool recoveryRequested;
        internal volatile PedestrianResult RouteResult;
        internal volatile Action<uint, ushort, ushort, bool> TripEnded;
        internal volatile Func<uint, ushort, ushort, Vector3?, bool> ResumeNativeTrip;
        internal int Count { get { return occupied; } }

        internal HighPedestrians()
        {
            for (int i = 0; i < Capacity; i++)
                free[i] = freeIndex[i] = Capacity - 1 - i;
            for (int i = 0; i < Stripes; i++) stripes[i] = new HashSet<HighWalker>();
        }

        private uint Choose(uint requested)
        {
            if (freeCount == 0 || unreadSave != null) return 0;
            if (requested == 0) return FirstId + (uint)free[freeCount - 1];
            return requested >= FirstId && requested <= LastId && records[requested - FirstId] == null ? requested : 0;
        }

        private void Insert(HighWalker w)
        {
            int slot = (int)(w.View.InstanceId - FirstId);
            int at = freeIndex[slot];
            int last = free[--freeCount];
            free[at] = last;
            freeIndex[last] = at;
            records[slot] = w;
            citizens.Add(w.View.CitizenId, w);
            if (w.Source != 0) w.NaturalOrder = naturalWalkers.AddLast(w);
            TrackBuildingTrip(w, 1);
            stripes[slot % Stripes].Add(w);
            w.Cell = CellKey(w.View.Position);
            AddCell(w);
            occupied = citizens.Count;
        }

        private void Remove(HighWalker w)
        {
            int slot = (int)(w.View.InstanceId - FirstId);
            records[slot] = null;
            freeIndex[slot] = freeCount;
            free[freeCount++] = slot;
            citizens.Remove(w.View.CitizenId);
            if (w.NaturalOrder != null) naturalWalkers.Remove(w.NaturalOrder);
            TrackBuildingTrip(w, -1);
            stripes[slot % Stripes].Remove(w);
            RemoveCell(w);
            occupied = citizens.Count;
            ReleasePath(w);
        }

        private static int Cell(float coordinate) { return (int)Math.Floor(coordinate / 8f); }
        private static long CellKey(int x, int z) { return ((long)x << 32) | (uint)z; }
        private static long CellKey(Vector3 position) { return CellKey(Cell(position.x), Cell(position.z)); }
        private void AddCell(HighWalker w)
        {
            HashSet<HighWalker> set;
            if (!cells.TryGetValue(w.Cell, out set)) cells.Add(w.Cell, set = new HashSet<HighWalker>());
            set.Add(w);
        }
        private void RemoveCell(HighWalker w)
        {
            HashSet<HighWalker> set = cells[w.Cell];
            set.Remove(w);
            if (set.Count == 0) cells.Remove(w.Cell);
        }

        internal void VisitCells(float minX, float minZ, float maxX, float maxZ, List<HighPedestrianView> result)
        {
            lock (gate)
            {
                if (citizens.Count == 0) return;
                int left = Cell(minX - largestStride), right = Cell(maxX + largestStride);
                int bottom = Cell(minZ - largestStride), top = Cell(maxZ + largestStride);
                if (((double)right - left + 1) * ((double)top - bottom + 1) > cells.Count * 2)
                {
                    foreach (HighWalker w in citizens.Values) AddVisible(w, minX, minZ, maxX, maxZ, result);
                    return;
                }
                for (int z = bottom; z <= top; z++)
                    for (int x = left; x <= right; x++)
                    {
                        HashSet<HighWalker> set;
                        if (cells.TryGetValue(CellKey(x, z), out set))
                            foreach (HighWalker w in set) AddVisible(w, minX, minZ, maxX, maxZ, result);
                    }
            }
        }
        private static void AddVisible(HighWalker w, float minX, float minZ, float maxX, float maxZ,
            List<HighPedestrianView> result)
        {
            Vector3 position = w.View.Position;
            Vector3 previous = position - w.View.Velocity * Stripes;
            if (!w.NeedsValidation && Math.Max(position.x, previous.x) >= minX && Math.Min(position.x, previous.x) <= maxX
                && Math.Max(position.z, previous.z) >= minZ && Math.Min(position.z, previous.z) <= maxZ)
                result.Add(w.View);
        }
        internal bool TryGetView(uint id, out HighPedestrianView view)
        {
            lock (gate)
            {
                HighWalker w = Find(id);
                return ReadView(w, out view);
            }
        }
        internal bool TryGetCitizenView(uint citizenId, out HighPedestrianView view)
        {
            lock (gate)
            {
                HighWalker w;
                citizens.TryGetValue(citizenId, out w);
                return ReadView(w, out view);
            }
        }
        internal bool TryGetLatestNatural(out PedestrianSelection selection)
        {
            lock (gate)
            {
                for (LinkedListNode<HighWalker> node = naturalWalkers.Last; node != null; node = node.Previous)
                {
                    HighWalker w = node.Value;
                    if (w.NeedsValidation || !HasOwner(w)) continue;
                    selection = new PedestrianSelection(w.View.InstanceId, w.View.CitizenId);
                    return true;
                }
                selection = default(PedestrianSelection);
                return false;
            }
        }
        private static bool ReadView(HighWalker w, out HighPedestrianView view)
        {
            if (w != null && !w.NeedsValidation)
            {
                view = w.View;
                return true;
            }
            view = default(HighPedestrianView);
            return false;
        }
        private HighWalker Find(uint id)
        {
            return id >= FirstId && id <= LastId ? records[id - FirstId] : null;
        }
        internal bool IsCurrent(PedestrianSelection selection)
        {
            HighPedestrianView v;
            return TryGetView(selection.InstanceId, out v) && v.CitizenId == selection.CitizenId;
        }
        internal bool OwnsCitizen(uint citizenId)
        {
            if (occupied == 0) return false;
            lock (gate) return citizens.ContainsKey(citizenId);
        }
        internal ushort CommuteTarget(uint citizenId)
        {
            if (occupied == 0) return 0;
            lock (gate)
            {
                HighWalker walker;
                if (!citizens.TryGetValue(citizenId, out walker) || walker.NeedsValidation ||
                    !walker.HasDestination || walker.Detour || walker.Source == 0) return 0;
                return walker.Target;
            }
        }
        internal bool IsTestCitizen(uint citizenId)
        {
            if (occupied == 0) return false;
            lock (gate)
            {
                HighWalker w;
                return citizens.TryGetValue(citizenId, out w) && w.Source == 0;
            }
        }

        internal string TestCitizenStatus(uint citizenId)
        {
            lock (gate)
            {
                HighWalker w;
                if (!citizens.TryGetValue(citizenId, out w) || w.Source != 0) return null;
                return w.HasDestination ? ModLanguage.Text("测试行人 · 前往指定点位", "Test pedestrian · Walking to destination") : ModLanguage.Text("测试行人 · 等待指定目的地", "Test pedestrian · Waiting for a destination");
            }
        }
        internal void ForgetCitizen(uint citizenId)
        {
            if (occupied == 0) return;
            lock (gate)
            {
                HighWalker w;
                if (citizens.TryGetValue(citizenId, out w)) Remove(w);
            }
        }

        private static bool ResidentPrefab(uint citizen, out ushort prefab, out float speed)
        {
            CitizenInfo info = Singleton<CitizenManager>.instance.m_citizens.m_buffer[citizen].GetCitizenInfo(citizen);
            prefab = 0;
            speed = 0;
            if (info == null || !(info.m_citizenAI is ResidentAI) || info.m_prefabDataIndex < 0 ||
                info.m_prefabDataIndex > ushort.MaxValue || !(info.m_walkSpeed > 0) || float.IsInfinity(info.m_walkSpeed)) return false;
            prefab = (ushort)info.m_prefabDataIndex;
            speed = info.m_walkSpeed / 16f;
            return true;
        }

        private static HighWalker New(uint id, uint citizen, ushort prefab, float speed, PathUnit.Position lane)
        {
            return new HighWalker { Speed = speed, View = new HighPedestrianView { InstanceId = id, CitizenId = citizen,
                PrefabIndex = prefab, Position = PathManager.CalculatePosition(lane), Direction = Vector3.forward,
                CollisionFlags = HighPedestrianRoute.LayerFlags(lane.m_segment) }};
        }
        internal PedestrianResult Spawn(Vector3 point, uint requestedId)
        {
            lock (gate)
            {
                uint id = Choose(requestedId);
                if (id == 0) return new PedestrianResult(ModLanguage.Text("高位实例不可分配。请检查 ID、空闲容量和存档诊断。", "The high instance could not be allocated. Check the ID, free capacity, and save diagnostics."));
                PathUnit.Position lane;
                if (!PedestrianSession.FindLane(point, out lane)) return new PedestrianResult(ModLanguage.Text("点位附近 32 米内没有可用的人行道。", "No usable sidewalk within 32 m of the point."));
                CitizenManager manager = Singleton<CitizenManager>.instance;
                uint citizen;
                if (!manager.CreateCitizen(out citizen, 120, 0, ref Singleton<SimulationManager>.instance.m_randomizer))
                    return new PedestrianResult(ModLanguage.Text("市民记录池没有空闲槽位。", "No free citizen record slots."));
                bool committed = false;
                try
                {
                    ushort prefab;
                    float speed;
                    if (!ResidentPrefab(citizen, out prefab, out speed)) return new PedestrianResult(ModLanguage.Text("找不到可步行的普通居民模型。", "No pedestrian model found for an ordinary resident."));
                    Insert(New(id, citizen, prefab, speed, lane));
                    manager.m_citizens.m_buffer[citizen].CurrentLocation = Citizen.Location.Moving;
                    committed = true;
                    PedestrianSelection selection = new PedestrianSelection(id, citizen);
                    return new PedestrianResult(ModLanguage.Text("已生成并选中高位行人 · ", "Spawned and selected a high-ID pedestrian · ") + selection.Label + ModLanguage.Text(" · 请选择另一个点位开始步行。", " · Pick another point to start walking."), selection);
                }
                finally { if (!committed) manager.ReleaseCitizen(citizen); }
            }
        }

        internal bool TryStartTrip(uint citizenId, ushort source, ushort target, Vector3 start, Vector3 destination)
        {
            lock (gate)
            {
                uint id = Choose(0);
                if (id == 0 || source == 0 || target == 0 || source == target || TripEnded == null ||
                    citizens.ContainsKey(citizenId)) return false;
                Citizen[] buffer = Singleton<CitizenManager>.instance.m_citizens.m_buffer;
                if (citizenId == 0 || citizenId >= buffer.Length || buffer[citizenId].m_instance != 0 ||
                    buffer[citizenId].m_vehicle != 0 || !Healthy(buffer[citizenId].m_flags)) return false;
                ushort prefab;
                float speed;
                PathUnit.Position lane;
                if (!ResidentPrefab(citizenId, out prefab, out speed) || !PedestrianSession.FindLane(start, out lane)) return false;
                HighWalker w = New(id, citizenId, prefab, speed, lane);
                w.Source = source;
                w.Target = target;
                w.Destination = destination;
                if (ResumeNativeTrip != null)
                    w.HasDestination = w.WaitingForNative = w.NativeWaitAtSource = true;
                else return false;
                Insert(w);
                buffer[citizenId].CurrentLocation = Citizen.Location.Moving;
                return true;
            }
        }

        private static bool Healthy(Citizen.Flags flags)
        {
            const Citizen.Flags mask = Citizen.Flags.Created | Citizen.Flags.Dead | Citizen.Flags.Sick |
                Citizen.Flags.Arrested | Citizen.Flags.Criminal | Citizen.Flags.Collapsed | Citizen.Flags.Evacuating;
            return (flags & mask) == Citizen.Flags.Created;
        }
        private static bool HasOwner(HighWalker w)
        {
            Citizen[] buffer = Singleton<CitizenManager>.instance.m_citizens.m_buffer;
            uint id = w.View.CitizenId;
            return id != 0 && id < buffer.Length && (buffer[id].m_flags & Citizen.Flags.Created) != 0 &&
                buffer[id].m_vehicle == 0 && buffer[id].m_instance == 0 && buffer[id].CurrentLocation == Citizen.Location.Moving;
        }

        internal PedestrianResult Walk(PedestrianSelection selection, Vector3 target)
        {
            lock (gate)
            {
                HighWalker w = Find(selection.InstanceId);
                if (w == null || w.View.CitizenId != selection.CitizenId || !HasOwner(w)) return Gone();
                if (w.WaitingForNative) return new PedestrianResult(ModLanguage.Text("该居民正在等待原版交通实例。", "This resident is waiting for a native transport instance."));
                Vector3 originalDestination = w.Detour ? w.CityDestination : w.Destination;
                if (!Request(w, target)) return new PedestrianResult(ModLanguage.Text("高位行人未能提交步行寻路，请检查道路点位和寻路容量。", "Could not submit a walking path. Check the road points and pathfinding capacity."));
                if (w.Source != 0)
                {
                    w.Detour = true;
                    w.CityDestination = originalDestination;
                }
                w.AnnounceMovement = true;
                w.CrossingReplans = 0;
                RouteResult = null;
                return new PedestrianResult(ModLanguage.Text("已提交高位步行寻路 · ", "High-ID walking path requested · ") + selection.Label + " · Path #" + w.Path);
            }
        }
        private static bool Request(HighWalker w, Vector3 target)
        {
            uint path;
            Vector3 destination;
            if (!HighPedestrianRoute.Submit(w.View.Position, target, out path, out destination)) return false;
            ReleasePath(w);
            w.Path = path;
            w.Route = null;
            w.PassingOffset = Vector3.zero;
            w.Destination = destination;
            w.HasDestination = true;
            w.Submitted = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            return true;
        }
        private static void ReleasePath(HighWalker w)
        {
            uint path = w.Path;
            w.Path = 0;
            if (path != 0) Singleton<PathManager>.instance.ReleasePath(path);
        }
        private static PedestrianResult Gone()
        {
            return new PedestrianResult(ModLanguage.Text("所选高位行人已离开或实例被复用，请重新选择。", "The high-ID pedestrian left or its instance was reused. Select again."), default(PedestrianSelection));
        }
        internal PedestrianResult Delete(PedestrianSelection selection)
        {
            return RemoveSelected(selection, false);
        }
        internal PedestrianResult RemoveFromResidentPanel(PedestrianSelection selection)
        {
            return RemoveSelected(selection, true);
        }
        private PedestrianResult RemoveSelected(PedestrianSelection selection, bool keepNaturalResident)
        {
            lock (gate)
            {
                HighWalker w = Find(selection.InstanceId);
                if (w == null || w.View.CitizenId != selection.CitizenId || !HasOwner(w)) return Gone();
                if (keepNaturalResident && w.Source != 0)
                {
                    Drop(w);
                    return new PedestrianResult(ModLanguage.Text("已移除高位行人实例，保留市民记录", "Removed the high instance and kept the citizen record"), default(PedestrianSelection));
                }
                Remove(w);
                Singleton<CitizenManager>.instance.ReleaseCitizen(selection.CitizenId);
                bool released = Singleton<CitizenManager>.instance.m_citizens.m_buffer[selection.CitizenId].m_flags == Citizen.Flags.None;
                return new PedestrianResult((released ? ModLanguage.Text("已删除并验证释放高位行人 · ", "Deleted and verified release of a high-ID pedestrian · ") : ModLanguage.Text("已移除高位实例，市民记录未清空 · ", "Removed the high instance, but the citizen record was not cleared · ")) +
                    selection.Label, default(PedestrianSelection));
            }
        }

        internal void Step(uint frame)
        {
            lock (gate)
            {
                if (recoveryRequested)
                {
                    recoveryRequested = false;
                    if (unreadSave == null) Close();
                }
                ResetPendingPaths();
                if (citizens.Count == 0) return;
                stepping.Clear();
                stepping.AddRange(stripes[frame % Stripes]);
                int restoredRequests = 0;
                foreach (HighWalker w in stepping)
                {
                    if (Find(w.View.InstanceId) != w) continue;
                    try { Advance(w, frame, ref restoredRequests); }
                    catch (Exception ex)
                    {
                        Diagnostics.Record("高位行人 #" + w.View.InstanceId + " 模拟失败：" + ex.Message);
                        Debug.LogError("[MoreCitizenInstances] High pedestrian #" + w.View.InstanceId + ": " + ex);
                        if (Find(w.View.InstanceId) == w) Finish(w, false);
                    }
                }
                stepping.Clear();
            }
        }

        private void Advance(HighWalker w, uint frame, ref int restoredRequests)
        {
            if (!HasOwner(w)) { Remove(w); return; }
            Citizen.Flags flags = Singleton<CitizenManager>.instance.m_citizens.m_buffer[w.View.CitizenId].m_flags;
            if (!Healthy(flags) || (w.NeedsValidation && !ResidentPrefab(w.View.CitizenId, out w.View.PrefabIndex, out w.Speed)))
            {
                Drop(w);
                return;
            }
            if (w.NeedsValidation)
            {
                PathUnit.Position lane;
                if (PedestrianSession.FindLane(w.View.Position, out lane))
                    w.View.CollisionFlags = HighPedestrianRoute.LayerFlags(lane.m_segment);
            }
            w.NeedsValidation = false;
            if (!w.HasDestination) return;
            if (w.WaitingForNative)
            {
                AdvanceNativeWait(w, frame);
                return;
            }
            if (w.Path == 0 && w.Route == null)
            {
                if (restoredRequests >= 32) return;
                restoredRequests++;
                if (!Request(w, w.Destination) && !QueueNativeWait(w, frame)) Finish(w, false);
                return;
            }
            if (w.Path != 0)
            {
                PathUnit[] units = Singleton<PathManager>.instance.m_pathUnits.m_buffer;
                byte state = units[w.Path].m_pathFindFlags;
                if ((state & 8) != 0)
                {
                    CameraCompatibility.ReportPathFailure(w.View.CitizenId);
                    PopulationCompatibility.ReportPathFailure(w);
                    if (!QueueNativeWait(w, frame)) Finish(w, false);
                    return;
                }
                if (unchecked(frame - w.Submitted) > 16384) { Finish(w, false); return; }
                if ((state & 4) == 0) return;
                w.Route = HighPedestrianRoute.Read(w.Path, w.View.Position, w.Destination);
                ReleasePath(w);
                if (w.Route == null) { if (!QueueNativeWait(w, frame)) Finish(w, false); return; }
            }
            Vector3 previous = w.View.Position;
            Vector3 center = previous - w.PassingOffset;
            Vector3 lastCenter = center;
            int progress = AdvanceWithCrowd(w, ref center, frame);
            if (!BuildingPropAvoidance.FindStep(w.Source, w.Target, w.View.PrefabIndex, previous, center,
                center - lastCenter, w.Route.PassingRoom, ref w.PassingOffset, roadProps,
                w.Route.FirstStepSegment, w.Route.LastStepSegment, frame))
            {
                if (!QueueNativeWait(w, frame)) Finish(w, false);
                return;
            }
            w.View.Position = center + w.PassingOffset;
            Vector3 delta = w.View.Position - previous;
            w.View.Velocity = delta / Stripes;
            w.View.LastStepFrame = frame;
            largestStride = Math.Max(largestStride, Math.Max(Math.Abs(delta.x), Math.Abs(delta.z)));
            if (delta.sqrMagnitude > 0.00001f)
            {
                w.View.Direction = delta.normalized;
                if (w.AnnounceMovement)
                {
                    w.AnnounceMovement = false;
                    Report(ModLanguage.Text("已观察到高位行人移动 · 实例 #", "High-ID pedestrian movement detected · Instance #") + w.View.InstanceId);
                }
            }
            long cell = CellKey(w.View.Position);
            if (cell != w.Cell) { RemoveCell(w); w.Cell = cell; AddCell(w); }
            if (progress == HighPedestrianRoute.RestrictedCrossing && w.CrossingReplans < 2)
            {
                ++w.CrossingReplans;
                if (Request(w, w.Destination)) return;
            }
            if (progress < 0 && QueueNativeWait(w, frame)) return;
            if (progress != 0) Finish(w, progress == 1 && (w.View.Position - w.Destination).sqrMagnitude <= 9f);
        }

        private bool QueueNativeWait(HighWalker w, uint frame)
        {
            if (ResumeNativeTrip == null || w.Source == 0 || w.Detour ||
                (w.View.CollisionFlags & (CitizenInstance.Flags.Underground | CitizenInstance.Flags.Transition |
                    CitizenInstance.Flags.InsideBuilding)) != 0) return false;
            ReleasePath(w);
            w.Route = null;
            w.View.Velocity = Vector3.zero;
            w.PassingOffset = Vector3.zero;
            w.WaitingForNative = true;
            w.NativeWaitAtSource = false;
            AdvanceNativeWait(w, frame);
            return true;
        }

        private void AdvanceNativeWait(HighWalker w, uint frame)
        {
            if (!w.NativeWaitStarted)
            {
                w.NativeWaitStarted = true;
                w.NativeWaitSince = frame;
                w.NativeLastAttempt = unchecked(frame - 256u);
            }
            uint waited = unchecked(frame - w.NativeWaitSince);
            PedestrianSession city = ProbeLoading.Pedestrians;
            if (waited >= 4096)
            {
                if (city != null) city.Reserve.RecordWait(waited, false, true);
                Finish(w, false);
                return;
            }
            if (unchecked(frame - w.NativeLastAttempt) < 256) return;
            w.NativeLastAttempt = frame;
            Func<uint, ushort, ushort, Vector3?, bool> resume = ResumeNativeTrip;
            Vector3? position = w.NativeWaitAtSource ? (Vector3?)null : w.View.Position;
            bool resumed = resume != null && resume(w.View.CitizenId, w.Source, w.Target, position);
            if (city != null) city.Reserve.RecordWait(waited, resumed, false);
            if (resumed)
                Remove(w);
        }

        private void Finish(HighWalker w, bool success)
        {
            ReleasePath(w);
            w.HasDestination = false;
            w.Route = null;
            w.PassingOffset = Vector3.zero;
            w.View.Velocity = Vector3.zero;
            if (w.Detour)
            {
                w.Detour = false;
                w.CrossingReplans = 0;
                Report((success ? ModLanguage.Text("已步行抵达自选目标", "Reached the selected point") : ModLanguage.Text("自选路线中断", "The route to the selected point was interrupted")) + ModLanguage.Text("，恢复原城市行程 · 高位实例 #", ". Resuming original city journey · High instance #") + w.View.InstanceId);
                if (Request(w, w.CityDestination)) return;
                success = false;
            }
            if (w.Source != 0)
            {
                Remove(w);
                if (TripEnded != null) TripEnded(w.View.CitizenId, w.Source, w.Target, success);
            }
            else Report((success ? ModLanguage.Text("已步行抵达目标 · 高位实例 #", "Reached the destination · High instance #") : ModLanguage.Text("高位行人寻路失败或道路已变更 · 实例 #", "High-ID pathfinding failed or a road changed · Instance #")) + w.View.InstanceId);
        }
        private void Report(string message)
        {
            RouteResult = new PedestrianResult(message);
            Diagnostics.Record(message);
            Debug.Log("[MoreCitizenInstances] " + message);
        }
        private void Drop(HighWalker w)
        {
            w.Detour = false;
            if (w.Source != 0) Finish(w, false);
            else
            {
                Remove(w);
                Singleton<CitizenManager>.instance.ReleaseCitizen(w.View.CitizenId);
            }
        }
        internal void Close()
        {
            lock (gate)
                foreach (HighWalker w in new List<HighWalker>(citizens.Values))
                    if (HasOwner(w)) Drop(w); else Remove(w);
        }
        internal void ScheduleRecoveryClear()
        {
            lock (gate) recoveryRequested = true;
        }
        internal void BeforeNativePathSave()
        {
            lock (gate)
                foreach (HighWalker w in citizens.Values) ReleasePath(w);
        }

        internal byte[] Save()
        {
            lock (gate)
            {
                if (unreadSave != null) return unreadSave;
                var rows = new List<HighWalker>(citizens.Count);
                foreach (HighWalker w in citizens.Values)
                    if (w.Source == 0) rows.Add(w);
                rows.AddRange(naturalWalkers);
                return HighPedestrianCodec.Encode(rows);
            }
        }
        internal void Restore(byte[] bytes)
        {
            if (bytes == null) return;
            lock (gate)
            {
                try
                {
                    if (citizens.Count != 0)
                        throw new InvalidOperationException("Cannot merge saved pedestrians into a populated city session.");
                    HighWalker[] rows = HighPedestrianCodec.Decode(bytes);
                    foreach (HighWalker w in rows) Insert(w);
                }
                catch { unreadSave = bytes; throw; }
            }
        }
    }
}
