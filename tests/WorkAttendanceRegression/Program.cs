using Time2Work.Utils;
using Unity.Mathematics;

int checks = 0;
void Check(bool ok, string message) { if (!ok) throw new Exception(message); checks++; }
Check(RemoteWorkPolicy.ProbabilityFor(true, 3, 14) == 14, "An eligible worker retains the configured remote probability.");
Check(RemoteWorkPolicy.ProbabilityFor(false, 4, 100) == 0, "Commercial and industrial work stays onsite.");
Check(RemoteWorkPolicy.ProbabilityFor(true, 2, 100) == 0, "Existing job-level eligibility is retained.");
Check(RemoteWorkPolicy.ProbabilityFor(true, 4, -1) == 0 && RemoteWorkPolicy.ProbabilityFor(true, 4, 150) == 100, "Configuration is bounded to valid percentages.");
int remote = 0, remoteAmongWorking = 0, working = 0;
bool zeroNever = true, fullAlways = true;
for (int i = 0; i < 50000; i++)
{
    zeroNever &= !RemoteWorkPolicy.IsRemote(i, 27, 0);
    fullAlways &= RemoteWorkPolicy.IsRemote(i, 27, 100);
    bool isRemote = RemoteWorkPolicy.IsRemote(i, 27, 14);
    if (isRemote) remote++;
    bool dayOff = Unity.Mathematics.Random.CreateFromIndex((uint)(i + 27)).NextInt(100) <= 18;
    if (!dayOff) { working++; if (isRemote) remoteAmongWorking++; }
}
Check(zeroNever && fullAlways, "Zero and full remote probabilities respect endpoints for all 50,000 workers.");
Check(remote > 6500 && remote < 7500, "Configured 14 percent is respected across workers.");
double fraction = (double)remoteAmongWorking / working;
Check(fraction > .13 && fraction < .15, "Remote selection is independent of the day-off draw.");
Check(RemoteWorkPolicy.IsRemote(187, 27, 14) == RemoteWorkPolicy.IsRemote(187, 27, 14), "A citizen's daily assignment is deterministic.");
Time2Work.Components.CitizenSchedule Schedule(int probability, int level = 3)
{
    var s = new Time2Work.Components.CitizenSchedule();
    return CitizenScheduleHelper.CalculateScheduleForCitizen(default, default, true,
        new Game.Citizens.Worker { m_Level = level }, default, default, default, default, default, default, default,
        default, 80000, .3f, 0, default, 262144, 0, default, default, default, default, default, default,
        8, 17, false, 0, false, default, 0, 0, default, 0, 1, probability, ref s);
}
Time2Work.Time2WorkWorkerSystem.Sector = Time2Work.Time2WorkWorkerSystem.WorkType.Office;
Schedule(14);
Check(Time2Work.Time2WorkWorkerSystem.LastRemoteProbability == 14, "The production schedule helper preserves 14 percent despite the legacy sector API returning zero.");
Check(Schedule(100).work_from_home, "An eligible office worker receives the configured remote schedule.");
Time2Work.Time2WorkWorkerSystem.Sector = Time2Work.Time2WorkWorkerSystem.WorkType.Commercial;
Check(!Schedule(100).work_from_home, "Commercial schedules remain onsite through the full production helper.");
Time2Work.Time2WorkWorkerSystem.Sector = Time2Work.Time2WorkWorkerSystem.WorkType.CityService;
Check(Schedule(100).work_from_home && !Schedule(100, 2).work_from_home, "City-service schedules retain the existing level restriction.");
Time2Work.Time2WorkWorkerSystem.DayOff = true;
Check(!Schedule(100).work_from_home, "A day off cannot be simultaneously assigned remote work.");
var tracker = new WorkAttendanceTracker();
tracker.Observe(1, 1, true, false, true);
tracker.Observe(1, 1, true, true, false);
tracker.Observe(1, 1, true, true, false);
tracker.Observe(2, 0, true, false, false);
tracker.Observe(3, 1, false, false, false);
tracker.Observe(4, 1, false, true, false);
var totals = tracker.Summarize();
Check(totals.WorkersSeen == 4 && totals.Scheduled == 2 && totals.Working == 1 && totals.Going == 1 && totals.NotObserved == 1,
    "Repeated observations are deduplicated; offsite/day-off workers cannot inflate scheduled attendance.");
Check(tracker.Summarize(1).Scheduled == 1 && tracker.Summarize(0).NotObserved == 1, "Sector denominators remain distinct.");
tracker.Observe((1L << 32) | 1, 1, true, false, false);
Check(tracker.Summarize().Scheduled == 3, "Reused entity indices with different versions remain separate citizens.");
tracker.Reset();
Check(tracker.Summarize().WorkersSeen == 0, "Workday/city resets discard prior attendance.");
Check(!WorkAttendanceTracker.IsRefreshConfirmed(20, 21, 3, true, 2, 2), "Yesterday's assignments at 03:00 do not enter the refreshed cohort");
Check(WorkAttendanceTracker.IsRefreshConfirmed(21, 21, 4, true, 2, 2), "Today's completed schedule refresh is accepted");
Check(WorkAttendanceTracker.IsRefreshConfirmed(21, 22, 2, true, 2, 2), "Overnight observations keep the schedule day of the workday that began at 03:00");
Check(!WorkAttendanceTracker.IsRefreshConfirmed(21, 22, 3, true, 2, 2), "The next 03:00 boundary starts a new schedule-day cohort");
Check(!WorkAttendanceTracker.IsRefreshConfirmed(21, 21, 4, true, 1, 2), "An unprocessed day-type revision cannot confirm old schedules");
Check(!WorkAttendanceTracker.IsRefreshConfirmed(21, 21, 4, false, 2, 2) &&
    !WorkAttendanceTracker.IsRefreshConfirmed(21, 21, 4, true, -1, 2), "Unknown clock or uninitialized refresh is excluded");
tracker.Observe(10, 0, true, true, true, false); // Yesterday's stale Saturday assignment.
tracker.Observe(10, 0, false, false, false, true); // Refreshed Sunday day off.
Check(tracker.Summarize().Scheduled == 1 && tracker.SummarizeConfirmed().Scheduled == 0,
    "Legacy comparison is preserved while yesterday's onsite assignment is excluded from the new denominator");
tracker.Observe(11, 1, true, false, true, true);
tracker.Observe(11, 1, true, true, false, true);
Check(tracker.SummarizeConfirmed().Scheduled == 1 && tracker.SummarizeConfirmed().Working == 1 && tracker.SummarizeConfirmed().Going == 1,
    "Repeated fresh observations deduplicate and retain actual work/going evidence");
tracker.Observe(12, 1, false, true, true, true);
tracker.Observe(12, 1, true, false, false, true);
Check(tracker.SummarizeConfirmed().Scheduled == 2 && tracker.SummarizeConfirmed().Working == 1 && tracker.SummarizeConfirmed().Going == 1,
    "Earlier off-day/WFH work evidence cannot inflate a later confirmed onsite assignment");
Check(tracker.ConfirmedOnsiteTransitions == 1, "Real confirmed onsite-status transitions are reported separately");
tracker.Observe(12, 1, false, false, false, false);
Check(tracker.ConfirmedOnsiteTransitions == 1, "Stale observations cannot alter confirmed transition counts");
tracker.Observe((1L << 32) | 12, 0, true, false, false, true);
Check(tracker.SummarizeConfirmed().Scheduled == 3 && tracker.SummarizeConfirmed(0).Scheduled == 1,
    "Confirmed cohort preserves citizen versions and sector separation");
tracker.Reset();
Check(tracker.SummarizeConfirmed().WorkersSeen == 0 && tracker.ConfirmedOnsiteTransitions == 0,
    "New workday resets both cohorts and transition counts");
Check(ScheduleDiagnosticSummary.Classify(21, 22, 2, true) == ScheduleDiagnosticSummary.Freshness.MatchingDay,
    "Midnight overnight schedules are current, not stale");
Check(ScheduleDiagnosticSummary.Classify(21, 22, 3, true) == ScheduleDiagnosticSummary.Freshness.PreviousDay,
    "The same schedule becomes previous-day only at the 03:00 boundary");
Check(ScheduleDiagnosticSummary.Classify(18, 22, 12, true) == ScheduleDiagnosticSummary.Freshness.OlderDay,
    "A worker physically working on an old schedule retains its old-date classification");
Check(ScheduleDiagnosticSummary.Classify(23, 22, 12, true) == ScheduleDiagnosticSummary.Freshness.FutureDay,
    "Future dates are distinguished from old dates");
Check(ScheduleDiagnosticSummary.Classify(-1000, 22, 12, false) == ScheduleDiagnosticSummary.Freshness.Uninitialized &&
    ScheduleDiagnosticSummary.Classify(22, 22, 12, false) == ScheduleDiagnosticSummary.Freshness.UnknownClock,
    "Uninitialized schedules and unknown clocks cannot be mislabelled current");
Check(ScheduleDiagnosticSummary.Classify(int.MinValue, int.MaxValue, 12, true) == ScheduleDiagnosticSummary.Freshness.OlderDay,
    "Date comparison does not overflow on extreme saved values");
var freshness = new ScheduleDiagnosticSummary();
freshness.Observe(18, 22, 12, true, true, true, false);
freshness.Observe(18, 22, 12, true, false, true, true);
freshness.Observe(22, 22, 12, true, true, false, true);
freshness.Observe(-1000, 22, 12, true, false, true, false);
freshness.Observe(22, 22, 12, false, true, false, false);
var old = freshness.Buckets[(int)ScheduleDiagnosticSummary.Freshness.OlderDay];
Check(old.Workers == 2 && old.Onsite == 1 && old.Working == 2 && old.Going == 1,
    "Physical work on stale/offsite assignments is visible without contaminating the refreshed cohort");
Check(freshness.Buckets.Sum(b => b.Workers) == 5 && freshness.Buckets.Sum(b => b.Working) == 3 &&
    freshness.Buckets.Sum(b => b.Going) == 2, "Freshness buckets partition every supplied snapshot observation");
Check(freshness.Buckets.Length == 6 && ScheduleDiagnosticSummary.Names.Length == 6 &&
    new ScheduleDiagnosticSummary().Buckets.All(b => b.Workers == 0), "Fixed counters have no cross-hour or population cache");
Console.WriteLine($"PASS {checks} production remote-work/attendance checks (real Unity random; no Unity world), selected={remote}/50000, among-working={fraction:P2}.");
