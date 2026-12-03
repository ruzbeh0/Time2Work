using System.Collections.Generic;

namespace Time2Work.Utils
{
    // Bounded to one workday. Entity index AND version identify a citizen.
    internal sealed class WorkAttendanceTracker
    {
        private struct Record
        {
            internal int Sector;
            internal bool Scheduled, Working, Going;
            internal int ConfirmedSector;
            internal bool Confirmed, ConfirmedScheduled, ConfirmedWorking, ConfirmedGoing, LastConfirmedOnsite;
        }
        internal struct Totals
        {
            internal int WorkersSeen, Scheduled, Working, Going;
            internal int NotObserved => Scheduled - Working;
        }
        private readonly Dictionary<long, Record> m_Records = new Dictionary<long, Record>();
        internal int ConfirmedOnsiteTransitions { get; private set; }
        internal void Reset() { m_Records.Clear(); ConfirmedOnsiteTransitions = 0; }
        internal void Observe(long citizen, int sector, bool scheduledOnsite, bool working, bool going)
            => Observe(citizen, sector, scheduledOnsite, working, going, false);

        internal void Observe(long citizen, int sector, bool scheduledOnsite, bool working, bool going, bool refreshConfirmed)
        {
            m_Records.TryGetValue(citizen, out var record);
            if (!record.Scheduled) record.Sector = sector;
            record.Scheduled |= scheduledOnsite;
            record.Working |= working;
            record.Going |= going;
            if (refreshConfirmed)
            {
                if (record.Confirmed && record.LastConfirmedOnsite != scheduledOnsite) ConfirmedOnsiteTransitions++;
                if (!record.ConfirmedScheduled) record.ConfirmedSector = sector;
                record.Confirmed = true;
                record.LastConfirmedOnsite = scheduledOnsite;
                record.ConfirmedScheduled |= scheduledOnsite;
                // Earlier off-day/WFH work evidence cannot be inherited by a
                // later onsite assignment in the refreshed series.
                record.ConfirmedWorking |= scheduledOnsite && working;
                record.ConfirmedGoing |= scheduledOnsite && going;
            }
            m_Records[citizen] = record;
        }

        internal Totals SummarizeConfirmed(int sector = -1)
        {
            var totals = new Totals();
            foreach (var record in m_Records.Values)
            {
                if (!record.Confirmed || sector >= 0 && sector != record.ConfirmedSector) continue;
                totals.WorkersSeen++;
                if (!record.ConfirmedScheduled) continue;
                totals.Scheduled++;
                if (record.ConfirmedWorking) totals.Working++;
                if (record.ConfirmedGoing) totals.Going++;
            }
            return totals;
        }

        internal static int WorkdayScheduleDay(int simulationDay, int calendarHour)
            => simulationDay - (calendarHour < 3 ? 1 : 0);

        internal static bool IsRefreshConfirmed(int scheduleDay, int simulationDay, int calendarHour,
            bool knownClock, int refreshRevision, int currentRevision)
            => knownClock && refreshRevision >= 0 && refreshRevision == currentRevision &&
                scheduleDay == WorkdayScheduleDay(simulationDay, calendarHour);
        internal Totals Summarize(int sector = -1)
        {
            var totals = new Totals();
            foreach (var record in m_Records.Values)
            {
                if (sector >= 0 && sector != record.Sector) continue;
                totals.WorkersSeen++;
                if (!record.Scheduled) continue;
                totals.Scheduled++;
                if (record.Working) totals.Working++;
                if (record.Going) totals.Going++;
            }
            return totals;
        }
    }
}
