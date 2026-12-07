using System;
using System.Collections.Generic;
using ColossalFramework.Math;

namespace MoreCitizenInstances
{
    internal static class DualPoolExperiment
    {
        internal static string RunSelfTest()
        {
            const int cell = 1;
            CitizenInstance[] low = new CitizenInstance[HighInstancePool.FirstId];
            ushort[] heads = new ushort[3];
            for (int index = 1; index < low.Length; index++)
                low[index] = MakeInstance((uint)index);

            heads[cell] = ushort.MaxValue;
            low[ushort.MaxValue].m_nextGridInstance = 1;

            HighInstancePool high = new HighInstancePool(3);
            DualPoolGrid grid = new DualPoolGrid(low, heads, high);
            uint first = Create(high, cell, 100001);
            uint second = Create(high, cell, 100002);
            uint third = Create(high, cell, 100003);
            Require(first == 65536 && second == 65537 && third == 65538, "High ID allocation boundary");
            int occupied = low.Length - 1 + high.Count;
            Require(occupied == 65538, "Occupied records across both pools");
            AssertCell(grid, cell, 65535, 1, third, second, first);
            AssertInstance(grid, 1, 1);
            AssertInstance(grid, first, 100001);
            AssertInstance(grid, second, 100002);

            uint failedId;
            Require(!high.TryCreate(cell, MakeInstance(100004), out failedId) && failedId == 0,
                "Full high pool rejects allocation");
            Require(!high.Release(1) && !high.Release(uint.MaxValue), "Invalid high release is rejected");
            Require(high.Release(second) && !high.Release(second), "Middle release and double release");
            CitizenInstance unused;
            Require(!grid.TryGet(second, out unused) && !grid.TryGet(0, out unused), "Released and empty IDs");
            AssertCell(grid, cell, 65535, 1, third, first);

            uint reused = Create(high, cell + 1, 100004);
            Require(reused == second, "Released slot reuse");
            AssertCell(grid, cell + 1, second);
            AssertInstance(grid, second, 100004);
            Require(high.Release(first), "Tail release");
            AssertCell(grid, cell, 65535, 1, third);
            Require(high.Release(third) && high.Release(reused) && high.Count == 0, "Drain high pool");
            AssertCell(grid, cell, 65535, 1);
            AssertCell(grid, cell + 1);
            AssertInstance(grid, 1, 1);

            return "PASS: 65,538 occupied fixture records, IDs 1/65536/65537, mixed-cell traversal, "
                + "capacity rejection, release and slot reuse.";
        }

        internal static string RunLiveProbe(CitizenManager manager)
        {
            CitizenInstance[] low = manager.m_instances.m_buffer;
            ushort[] heads = manager.m_citizenGrid;
            Require(low.Length == HighInstancePool.FirstId, "Unexpected legacy buffer length: " + low.Length);
            int cell = Array.FindIndex(heads, delegate(ushort id) { return id != 0; });
            if (cell < 0)
                return "SKIP: the loaded city has no occupied legacy citizen grid cells.";

            ushort head = heads[cell];
            int lowCount = manager.m_instanceCount;
            HighInstancePool high = new HighInstancePool(2);
            DualPoolGrid grid = new DualPoolGrid(low, heads, high);
            List<uint> before = new List<uint>();
            grid.CollectCell(cell, before);

            uint first = Create(high, cell, 100001);
            uint second = Create(high, cell, 100002);
            List<uint> mixed = new List<uint>();
            grid.CollectCell(cell, mixed);
            Require(mixed.Count == before.Count + 2 && mixed[before.Count] == second
                && mixed[before.Count + 1] == first, "Mixed live-cell traversal");
            for (int index = 0; index < before.Count; index++)
                Require(mixed[index] == before[index], "Legacy traversal order changed");

            AssertInstance(grid, first, 100001);
            AssertInstance(grid, second, 100002);
            Require(high.Release(first) && high.Release(second), "High fixture release");
            AssertCell(grid, cell, before.ToArray());
            Require(heads[cell] == head && manager.m_instanceCount == lowCount, "Legacy head or count changed");

            return "PASS: live cell " + cell + ", legacy head " + head + ", " + before.Count
                + " legacy entries + 2 fixture high entries. Legacy pool count " + lowCount + ".";
        }

        internal static string RunExactIdSelfTest()
        {
            Array16<CitizenInstance> pool = new Array16<CitizenInstance>(65536);
            ushort zero;
            Require(pool.CreateItem(out zero) && zero == 0, "Native reserved slot");
            uint originalCount = pool.ItemCount();

            ushort[] requested = { 1, 32768, 65535 };
            foreach (ushort id in requested)
            {
                Randomizer randomizer;
                Require(ExactInstanceId.TryChoose(pool, id, out randomizer), "Native free slot " + id);
                Require(pool.ItemCount() == originalCount, "ID preview leaves native free count intact");
                ushort actual;
                Require(pool.CreateItem(out actual, ref randomizer) && actual == id, "Native exact allocation " + id);
                Require(!ExactInstanceId.TryChoose(pool, id, out randomizer), "Native occupied slot " + id);
                pool.ReleaseItem(id);
                Require(pool.ItemCount() == originalCount, "Native count after release");
                Require(ExactInstanceId.TryChoose(pool, id, out randomizer), "Native reuse " + id);
            }

            Randomizer unused;
            Require(!ExactInstanceId.TryChoose(pool, 0, out unused), "Reserved ID stays unavailable");
            return "PASS: native Array16 exact allocation and reuse of IDs 1/32768/65535; occupied and zero rejected.";
        }

        private static CitizenInstance MakeInstance(uint citizenId)
        {
            CitizenInstance instance = new CitizenInstance();
            instance.m_flags = CitizenInstance.Flags.Created;
            instance.m_citizen = citizenId;
            return instance;
        }

        private static uint Create(HighInstancePool pool, int cell, uint citizenId)
        {
            uint id;
            Require(pool.TryCreate(cell, MakeInstance(citizenId), out id), "High instance allocation");
            return id;
        }

        private static void AssertInstance(DualPoolGrid grid, uint id, uint citizenId)
        {
            CitizenInstance instance;
            Require(grid.TryGet(id, out instance) && instance.m_citizen == citizenId, "Wrong record for ID " + id);
        }

        private static void AssertCell(DualPoolGrid grid, int cell, params uint[] expected)
        {
            List<uint> actual = new List<uint>();
            grid.CollectCell(cell, actual);
            Require(actual.Count == expected.Length, "Unexpected grid count in cell " + cell);
            for (int index = 0; index < expected.Length; index++)
                Require(actual[index] == expected[index], "Unexpected grid order in cell " + cell);
        }

        private static void Require(bool condition, string description)
        {
            if (!condition)
                throw new InvalidOperationException(description);
        }
    }
}
