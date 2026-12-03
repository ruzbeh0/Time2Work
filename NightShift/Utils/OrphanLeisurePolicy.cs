using System;
using System.Collections.Generic;

namespace Time2Work.Utils
{
    internal static class OrphanLeisurePolicy
    {
        internal static bool CanRecover(bool validBuilding, int queuedTrips, bool activeVisit,
            bool activeAreaVisitor, bool arrived, bool eventVenue, bool householdMovingAway)
            => validBuilding && queuedTrips == 0 && !activeVisit && !activeAreaVisitor &&
                !arrived && !eventVenue && !householdMovingAway;
    }

    // Managed, bounded observation state; never serialized into the city.
    internal sealed class OrphanLeisureTracker
    {
        internal const int Capacity = 256;
        private struct Observation
        {
            internal long Building, FirstTicks;
            internal bool Recovered;
        }
        private Dictionary<long, Observation> m_Previous = new Dictionary<long, Observation>(Capacity);
        private Dictionary<long, Observation> m_Current = new Dictionary<long, Observation>(Capacity);
        private long m_LastTicks = -1, m_Now;
        internal int Count => m_Current.Count;

        internal void BeginSample(long ticks)
        {
            if (m_LastTicks < 0 || ticks <= m_LastTicks ||
                ticks / TimeSpan.TicksPerHour != m_LastTicks / TimeSpan.TicksPerHour + 1)
                m_Previous.Clear();
            else
            {
                var old = m_Previous;
                m_Previous = m_Current;
                m_Current = old;
            }
            m_Current.Clear();
            m_Now = m_LastTicks = ticks;
        }

        internal bool Observe(long citizen, long building)
        {
            if (m_Current.ContainsKey(citizen) || m_Current.Count >= Capacity) return false;
            long first = m_Previous.TryGetValue(citizen, out var previous) && previous.Building == building && !previous.Recovered
                ? previous.FirstTicks : m_Now;
            bool ready = m_Now - first >= TimeSpan.TicksPerHour;
            m_Current.Add(citizen, new Observation { Building = building, FirstTicks = first, Recovered = ready });
            return ready;
        }

        internal void Reset()
        {
            m_Previous.Clear();
            m_Current.Clear();
            m_LastTicks = -1;
        }
    }
}
