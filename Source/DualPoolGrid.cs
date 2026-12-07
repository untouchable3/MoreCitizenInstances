using System;
using System.Collections.Generic;

namespace MoreCitizenInstances
{
    internal sealed class DualPoolGrid
    {
        private readonly CitizenInstance[] lowInstances;
        private readonly ushort[] lowHeads;
        private readonly HighInstancePool highPool;

        internal DualPoolGrid(CitizenInstance[] lowInstances, ushort[] lowHeads, HighInstancePool highPool)
        {
            this.lowInstances = lowInstances;
            this.lowHeads = lowHeads;
            this.highPool = highPool;
        }

        internal bool TryGet(uint id, out CitizenInstance instance)
        {
            if (id >= HighInstancePool.FirstId)
                return highPool.TryGet(id, out instance);

            if (id != 0 && id < (uint)lowInstances.Length)
            {
                instance = lowInstances[id];
                return instance.m_flags != CitizenInstance.Flags.None;
            }

            instance = default(CitizenInstance);
            return false;
        }

        internal void CollectCell(int cell, List<uint> ids)
        {
            ushort lowId = lowHeads[cell];
            int remaining = lowInstances.Length - 1;
            while (lowId != 0)
            {
                if (lowId >= lowInstances.Length || remaining-- == 0)
                    throw new InvalidOperationException("Invalid legacy grid chain in cell " + cell + ".");

                ids.Add(lowId);
                lowId = lowInstances[lowId].m_nextGridInstance;
            }

            for (uint highId = highPool.GetHead(cell); highId != 0; highId = highPool.GetNext(highId))
                ids.Add(highId);
        }
    }
}
