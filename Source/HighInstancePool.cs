using System;
using System.Collections.Generic;

namespace MoreCitizenInstances
{
    internal sealed class HighInstancePool
    {
        internal const uint FirstId = 65536;

        private struct Slot
        {
            internal CitizenInstance Instance;
            internal int Cell;
            internal uint Next;
            internal uint Previous;
            internal bool Occupied;
        }

        private readonly Slot[] slots;
        private readonly int[] freeSlots;
        private readonly Dictionary<int, uint> gridHeads = new Dictionary<int, uint>();
        private int nextSlot;
        private int freeCount;

        internal HighInstancePool(int capacity)
        {
            if (capacity <= 0)
                throw new ArgumentOutOfRangeException("capacity");

            slots = new Slot[capacity];
            freeSlots = new int[capacity];
        }

        internal int Count { get; private set; }

        internal bool TryCreate(int cell, CitizenInstance instance, out uint id)
        {
            if (cell < 0)
                throw new ArgumentOutOfRangeException("cell");

            id = 0;
            if (Count == slots.Length)
                return false;

            int index = freeCount == 0 ? nextSlot++ : freeSlots[--freeCount];
            id = FirstId + (uint)index;
            uint previousHead = GetHead(cell);
            instance.m_nextGridInstance = 0;
            instance.m_nextSourceInstance = 0;
            instance.m_nextTargetInstance = 0;
            slots[index] = new Slot
            {
                Instance = instance,
                Cell = cell,
                Next = previousHead,
                Occupied = true
            };
            if (previousHead != 0)
                slots[GetIndex(previousHead)].Previous = id;

            gridHeads[cell] = id;
            Count++;
            return true;
        }

        internal bool Release(uint id)
        {
            int index = GetIndex(id);
            if (index < 0 || !slots[index].Occupied)
                return false;

            Slot slot = slots[index];
            if (slot.Previous != 0)
                slots[GetIndex(slot.Previous)].Next = slot.Next;
            else if (slot.Next != 0)
                gridHeads[slot.Cell] = slot.Next;
            else
                gridHeads.Remove(slot.Cell);

            if (slot.Next != 0)
                slots[GetIndex(slot.Next)].Previous = slot.Previous;

            slots[index] = default(Slot);
            freeSlots[freeCount++] = index;
            Count--;
            return true;
        }

        internal bool TryGet(uint id, out CitizenInstance instance)
        {
            int index = GetIndex(id);
            if (index >= 0 && slots[index].Occupied)
            {
                instance = slots[index].Instance;
                return true;
            }

            instance = default(CitizenInstance);
            return false;
        }

        internal uint GetHead(int cell)
        {
            uint head;
            gridHeads.TryGetValue(cell, out head);
            return head;
        }

        internal uint GetNext(uint id)
        {
            return slots[GetIndex(id)].Next;
        }

        private int GetIndex(uint id)
        {
            if (id < FirstId)
                return -1;

            uint offset = id - FirstId;
            return offset < (uint)slots.Length ? (int)offset : -1;
        }
    }
}
