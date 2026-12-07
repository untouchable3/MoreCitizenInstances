using System;
using ColossalFramework;

namespace MoreCitizenInstances
{
    internal sealed class NativeTrafficOccupancy
    {
        private int cursor, waiting, riding, parking;
        private uint nextScan;
        private bool scheduled;
        private volatile int publishedWaiting, publishedRiding, publishedParking;

        internal int Waiting { get { return publishedWaiting; } }
        internal int Riding { get { return publishedRiding; } }
        internal int Parking { get { return publishedParking; } }

        // Spread the census across simulation frames. These are sampled counts, not a simultaneous snapshot.
        internal void Step(uint frame, CitizenManager manager)
        {
            if (cursor == 0)
            {
                if (scheduled && unchecked((int)(frame - nextScan)) < 0) return;
                nextScan = unchecked(frame + 4096);
                scheduled = true;
                cursor = 1;
                waiting = riding = parking = 0;
            }
            CitizenInstance[] instances = manager.m_instances.m_buffer;
            Citizen[] citizens = manager.m_citizens.m_buffer;
            Vehicle[] vehicles = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            int limit = Math.Min(cursor + 256, instances.Length);
            for (; cursor < limit; cursor++)
            {
                CitizenInstance entry = instances[cursor];
                uint owner = entry.m_citizen;
                if (!IsCountable(ref entry) || owner == 0 || owner >= citizens.Length || citizens[owner].m_instance != cursor) continue;
                if ((entry.m_flags & CitizenInstance.Flags.WaitingTransport) != 0) waiting++;
                else
                {
                    ushort vehicle = citizens[owner].m_vehicle;
                    VehicleInfo info = vehicle != 0 && vehicle < vehicles.Length ? vehicles[vehicle].Info : null;
                    if (!ReferenceEquals(info, null) && info.m_class != null &&
                        info.m_class.m_service == ItemClass.Service.PublicTransport) riding++;
                    else if (TmpePedestrians.OccupiesParkingSlot((ushort)cursor)) parking++;
                }
            }
            if (cursor < instances.Length) return;
            publishedWaiting = waiting;
            publishedRiding = riding;
            publishedParking = parking;
            cursor = 0;
        }

        internal static bool IsCountable(ref CitizenInstance entry)
        {
            const CitizenInstance.Flags flags = CitizenInstance.Flags.Created | CitizenInstance.Flags.Deleted;
            return (entry.m_flags & flags) == CitizenInstance.Flags.Created;
        }
    }
}
