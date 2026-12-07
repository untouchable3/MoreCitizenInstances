using System;
using System.Collections.Generic;
using System.IO;
using ICities;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class HighPedestrianCodec
    {
        private const uint Magic = 0x4849434D;
        private const int Version = 3, RowSize = 62;

        internal static byte[] Encode(ICollection<HighWalker> walkers)
        {
            using (MemoryStream stream = new MemoryStream(16 + walkers.Count * RowSize))
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(walkers.Count);
                foreach (HighWalker w in walkers)
                {
                    writer.Write(w.View.InstanceId);
                    writer.Write(w.View.CitizenId);
                    writer.Write(w.Source);
                    writer.Write(w.Target);
                    writer.Write((byte)(w.WaitingForNative ? (w.NativeWaitAtSource ? 3 : 2) : w.HasDestination ? 1 : 0));
                    writer.Write(w.Detour);
                    WriteVector(writer, w.View.Position);
                    WriteVector(writer, w.View.Direction);
                    WriteVector(writer, w.Destination);
                    WriteVector(writer, w.CityDestination);
                }
                writer.Flush();
                writer.Write(Checksum(stream.GetBuffer(), (int)stream.Length));
                return stream.ToArray();
            }
        }

        internal static HighWalker[] Decode(byte[] bytes)
        {
            using (MemoryStream stream = new MemoryStream(bytes, false))
            using (BinaryReader reader = new BinaryReader(stream))
            {
                if (bytes.Length < 16 || reader.ReadUInt32() != Magic)
                    throw new InvalidDataException("Unknown MCI pedestrian save format.");
                int version = reader.ReadInt32();
                if (version < 1 || version > Version) throw new InvalidDataException("Unknown MCI pedestrian save version.");
                int count = reader.ReadInt32();
                if (count < 0 || count > HighPedestrians.LastId - HighPedestrians.FirstId + 1 ||
                    bytes.Length != 16 + count * RowSize)
                    throw new InvalidDataException("Invalid MCI pedestrian record count or length.");
                stream.Position = bytes.Length - 4;
                if (Checksum(bytes, bytes.Length - 4) != reader.ReadUInt32())
                    throw new InvalidDataException("MCI pedestrian save checksum mismatch.");
                stream.Position = 12;
                HighWalker[] rows = new HighWalker[count];
                var ids = new HashSet<uint>();
                var citizens = new HashSet<uint>();
                for (int i = 0; i < count; i++)
                {
                    HighWalker w = new HighWalker();
                    w.View.InstanceId = reader.ReadUInt32();
                    w.View.CitizenId = reader.ReadUInt32();
                    w.Source = reader.ReadUInt16();
                    w.Target = reader.ReadUInt16();
                    byte active = reader.ReadByte();
                    byte detour = reader.ReadByte();
                    if (w.View.InstanceId < HighPedestrians.FirstId || w.View.InstanceId > HighPedestrians.LastId ||
                        w.View.CitizenId == 0 || !ids.Add(w.View.InstanceId) || !citizens.Add(w.View.CitizenId) ||
                        active > version || (active >= 2 && (w.Source == 0 || detour != 0)) ||
                        detour > 1 || (detour != 0 && w.Source == 0) || ((w.Source == 0) != (w.Target == 0)) ||
                        (w.Source != 0 && (w.Source == w.Target || active == 0)))
                        throw new InvalidDataException("Invalid or duplicate MCI pedestrian identity or trip.");
                    w.HasDestination = active != 0;
                    w.WaitingForNative = active >= 2;
                    w.NativeWaitAtSource = active == 3;
                    w.Detour = detour != 0;
                    w.View.Position = ReadVector(reader);
                    w.View.Direction = ReadVector(reader);
                    w.Destination = ReadVector(reader);
                    w.CityDestination = ReadVector(reader);
                    w.NeedsValidation = true;
                    rows[i] = w;
                }
                return rows;
            }
        }
        private static void WriteVector(BinaryWriter writer, Vector3 value)
        {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
        }
        private static Vector3 ReadVector(BinaryReader reader)
        {
            var value = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            if (!Coordinate(value.x) || !Coordinate(value.y) || !Coordinate(value.z))
                throw new InvalidDataException("Invalid pedestrian map coordinate.");
            return value;
        }
        private static bool Coordinate(float value) { return value >= -1000000f && value <= 1000000f; }
        private static uint Checksum(byte[] bytes, int count)
        {
            uint result = 2166136261;
            for (int i = 0; i < count; i++) result = unchecked((result ^ bytes[i]) * 16777619);
            return result;
        }
    }

    public sealed class HighPedestrianSave : SerializableDataExtensionBase
    {
        internal const string DataKey = "MoreCitizenInstances.HighPedestrians";
        private static readonly object Gate = new object();
        private static HighPedestrians bound;
        private static byte[] pending;
        private static bool applied, loadSeen, recoveryOnLoad;

        public override void OnLoadData()
        {
            byte[] data = serializableDataManager.LoadData(DataKey);
            lock (Gate)
            {
                if (applied && SameData(pending, data)) return;
                loadSeen = true;
                pending = data;
                applied = false;
                Apply();
                PropagateRecovery();
            }
        }
        private static bool SameData(byte[] left, byte[] right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) return false;
            return true;
        }
        internal static void Restore(HighPedestrians city)
        {
            lock (Gate)
            {
                bound = city;
                Apply();
                PropagateRecovery();
            }
        }
        internal static void RequestRecoveryClear()
        {
            lock (Gate)
            {
                recoveryOnLoad = true;
                if (bound != null)
                {
                    bound.ScheduleRecoveryClear();
                    if (loadSeen) recoveryOnLoad = false;
                }
            }
        }
        private static void PropagateRecovery()
        {
            if (recoveryOnLoad && bound != null && loadSeen)
            {
                bound.ScheduleRecoveryClear();
                recoveryOnLoad = false;
            }
        }
        private static void Apply()
        {
            if (bound == null || applied || pending == null) return;
            applied = true;
            try { bound.Restore(pending); }
            catch (Exception exception)
            {
                Diagnostics.Record("高位行人存档读取失败，已保留原始数据：" + exception.Message);
                Debug.LogError("[MoreCitizenInstances] Cannot restore high pedestrians. Retaining saved data. " + exception);
            }
        }
        internal static void ClearPending()
        {
            lock (Gate)
            {
                pending = null;
                bound = null;
                applied = false;
                recoveryOnLoad = false;
                loadSeen = false;
            }
        }
        public override void OnSaveData()
        {
            byte[] bytes;
            lock (Gate) bytes = bound == null ? pending : bound.Save();
            if (bytes != null) serializableDataManager.SaveData(DataKey, bytes);
        }
    }
}
