using Game.Buildings;
using Game.Citizens;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace Time2Work.Utils
{
    internal static class LocationVisitLifecycle
    {
        internal static bool MayContinueRoundBeforeObligation(Entity citizen, uint frame,
            ref ComponentLookup<Leisure> leisure, ref ComponentLookup<AreaVisitor> visitors,
            ref ComponentLookup<LeisureState> states)
        {
            return leisure.TryGetComponent(citizen, out var current) && frame < current.m_LastPossibleFrame &&
                LeisureUtils.IsOnLeisureDistrictRound(citizen, ref leisure, ref visitors, ref states);
        }

        // Keep arrival accounting identical to vanilla: duplicate arrivals do
        // not consume capacity or inflate visit statistics a second time.
        internal static void RegisterArrival(Entity citizen, Entity building, uint frame,
            ref BufferLookup<LocationVisitor> visitors, ref ComponentLookup<ParkVisitorCounter> counters,
            ref ComponentLookup<CurrentVisit> currentVisits)
        {
            if (!visitors.HasBuffer(building)) return;
            var present = visitors[building];
            bool alreadyPresent = false;
            for (int i = 0; i < present.Length; i++)
                if (present[i].m_Visitor == citizen) { alreadyPresent = true; break; }
            if (!alreadyPresent)
            {
                present.Add(new LocationVisitor { m_Visitor = citizen });
                if (counters.TryGetComponent(building, out var counter))
                {
                    counter.m_CurrentMonthVisitors = math.min(counter.m_CurrentMonthVisitors + 1, 2147483646);
                    counter.m_CurrentYearVisitors = math.min(counter.m_CurrentYearVisitors + 1, 2147483646);
                    if (counter.m_FirstVisitFrame == 0) counter.m_FirstVisitFrame = frame;
                    counters[building] = counter;
                }
            }
            if (currentVisits.HasComponent(citizen)) currentVisits.SetComponentEnabled(citizen, true);
        }

        internal static void NotifyLeaving(Entity citizen, ref ComponentLookup<CurrentVisit> visits,
            ref ComponentLookup<CurrentBuilding> buildings, NativeQueue<VisitorLeftEvent>.ParallelWriter queue)
        {
            if (visits.HasComponent(citizen) && visits.IsComponentEnabled(citizen) &&
                buildings.TryGetComponent(citizen, out var building))
                queue.Enqueue(new VisitorLeftEvent { m_Citizen = citizen, m_Building = building.m_CurrentBuilding });
        }
    }
}
