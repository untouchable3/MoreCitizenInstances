using System;

namespace MoreCitizenInstances
{
    internal sealed class NativeInstanceReserve
    {
        internal const int Minimum = 2048, Initial = 4096, Maximum = 8192;
        private const uint SampleInterval = 4096;
        private int target = Initial, lowSamples, quietSamples;
        private uint lastSample;
        private bool sampling;
        private volatile int published = Initial;
        private volatile int diverted;
        private volatile int lowestFree = -1;
        private volatile int blockedHandoffs;
        private int lastBlockedHandoffs;
        private int windowWait;
        private volatile int longestWait, completedHandoffs, expiredHandoffs;

        internal int Target { get { return published; } }
        internal int Diverted { get { return diverted; } }
        internal int LowestFree { get { return lowestFree; } }
        internal int BlockedHandoffs { get { return blockedHandoffs; } }
        internal int LongestWait { get { return longestWait; } }
        internal int CompletedHandoffs { get { return completedHandoffs; } }
        internal int ExpiredHandoffs { get { return expiredHandoffs; } }
        internal void RecordDiversion() { diverted++; }
        internal void RecordBlockedHandoff() { blockedHandoffs++; }
        internal void RecordWait(uint frames, bool completed, bool expired)
        {
            int elapsed = (int)Math.Min(frames, 4096u);
            windowWait = Math.Max(windowWait, elapsed);
            longestWait = Math.Max(longestWait, elapsed);
            if (completed) completedHandoffs++;
            if (expired) expiredHandoffs++;
        }

        internal void Sample(uint frame, int free)
        {
            if (sampling && unchecked(frame - lastSample) < SampleInterval) return;
            sampling = true;
            lastSample = frame;
            if (free < 0) return;
            if (lowestFree < 0 || free < lowestFree) lowestFree = free;
            bool blocked = blockedHandoffs != lastBlockedHandoffs || windowWait >= 1024;
            windowWait = 0;
            lastBlockedHandoffs = blockedHandoffs;
            lowSamples = blocked || free <= target / 4 ? lowSamples + 1 : 0;
            quietSamples = !blocked && free >= target + target / 2 ? quietSamples + 1 : 0;
            if (lowSamples >= 2)
            {
                target = Math.Min(Maximum, target + 1024);
                lowSamples = 0;
            }
            if (quietSamples >= 8)
            {
                target = Math.Max(Minimum, target - 512);
                quietSamples = 0;
            }
            published = target;
        }

        internal static int Free(Array16<CitizenInstance> pool)
        {
            return pool != null && pool.m_size == HighInstancePool.FirstId
                ? (int)pool.m_size - (int)pool.ItemCount() : -1;
        }
    }
}
