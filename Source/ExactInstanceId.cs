using System;
using System.Reflection;
using ColossalFramework.Math;

namespace MoreCitizenInstances
{
    internal static class ExactInstanceId
    {
        private static readonly FieldInfo UnusedItems = typeof(Array16<CitizenInstance>).GetField(
            "m_unusedItems", BindingFlags.Instance | BindingFlags.NonPublic);

        internal static bool TryChoose(Array16<CitizenInstance> pool, ushort id, out Randomizer randomizer)
        {
            randomizer = default(Randomizer);
            if (id == 0 || id >= pool.m_buffer.Length || pool.m_buffer[id].m_flags != CitizenInstance.Flags.None)
                return false;

            if (UnusedItems == null || UnusedItems.FieldType != typeof(ushort[]))
                return false;

            ushort[] slots = (ushort[])UnusedItems.GetValue(pool);
            uint freeCount = pool.m_size - pool.ItemCount();
            if (slots == null || freeCount == 0 || freeCount > slots.Length)
                return false;

            int position = Array.IndexOf(slots, id, 0, (int)freeCount);
            if (position < 0)
                return false;

            // Randomizer.Int32(n) returns floor((seed >> 32) * n / 2^32).
            const ulong range = 1UL << 32;
            randomizer.seed = (((ulong)position * range + freeCount - 1) / freeCount) << 32;
            Randomizer preview = randomizer;
            return pool.NextFreeItem(ref preview) == id;
        }
    }
}
