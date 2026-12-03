namespace Time2Work.Utils
{
    // Per-snapshot counts only: no citizen cache, gameplay decision or ECS write.
    internal sealed class ScheduleDiagnosticSummary
    {
        internal enum Freshness { MatchingDay, PreviousDay, OlderDay, FutureDay, Uninitialized, UnknownClock }
        internal struct Counts
        {
            internal int Workers, Onsite, Working, Going;
        }
        internal static readonly string[] Names =
            { "matching-day", "previous-day", "older-day", "future-day", "uninitialized", "unknown-clock" };
        internal readonly Counts[] Buckets = new Counts[6];

        internal static Freshness Classify(int scheduleDay, int simulationDay, int hour, bool knownClock)
        {
            if (scheduleDay == -1000) return Freshness.Uninitialized;
            if (!knownClock) return Freshness.UnknownClock;
            long age = (long)WorkAttendanceTracker.WorkdayScheduleDay(simulationDay, hour) - scheduleDay;
            return age == 0 ? Freshness.MatchingDay : age == 1 ? Freshness.PreviousDay :
                age > 1 ? Freshness.OlderDay : Freshness.FutureDay;
        }

        internal Freshness Observe(int scheduleDay, int simulationDay, int hour, bool knownClock,
            bool onsite, bool working, bool going)
        {
            var freshness = Classify(scheduleDay, simulationDay, hour, knownClock);
            ref var counts = ref Buckets[(int)freshness];
            counts.Workers++;
            if (onsite) counts.Onsite++;
            // Physical evidence is counted even when the cached assignment is old/offsite.
            if (working) counts.Working++;
            if (going) counts.Going++;
            return freshness;
        }
    }
}
