using Time2Work.Utils;

int checks = 0;
void Check(bool condition, string reason)
{
    if (!condition) throw new InvalidOperationException(reason);
    checks++;
}
long Key(int index, int version) => ((long)version << 32) | (uint)index;
const long hour = TimeSpan.TicksPerHour;
long start = new DateTime(2028, 1, 3, 23, 30, 0).Ticks;
var tracker = new RecoveryFollowupTracker();
Check(RecoveryFollowupTracker.Capacity == 4 && tracker.Entries.Length == 4,
    "Diagnostic storage has exactly four slots");
Check(RecoveryFollowupTracker.WindowTicks == 24 * hour,
    "The follow-up interval is 24 actual simulation hours");
Check(!tracker.AdvanceClock(start), "First clock reading is not a rewind");
long citizen = Key(42, 3);
Check(tracker.Record(citizen, start), "First recovery can enter the cohort");
var first = tracker.Entries.Single(e => e != null);
Check(first.Citizen == citizen && first.RecoveredTicks == start && first.LatestRecoveredTicks == start && first.RecoveryCount == 1,
    "Initial recovery preserves full identity and both timestamps");
Check(first.LastObservedHour == -1 && first.Samples == 0 && !first.HasObservation && !first.HasPurpose &&
    first.EmployerChanges == 0 && !first.GoingObserved && !first.WorkingObserved,
    "New records start without fabricated observation, attendance or employer changes");

// Observer-owned outcome state must survive repeated recovery and normal clocks.
first.LastObservedHour = start / hour;
first.Samples = 3;
first.HasObservation = true;
first.HasPurpose = true;
first.Purpose = 7;
first.LastEmployer = Key(99, 2);
first.EmployerChanges = 2;
first.GoingObserved = true;
first.WorkingObserved = true;
Check(!tracker.AdvanceClock(start + hour), "Crossing midnight does not clear a 24-hour follow-up");
Check(tracker.Record(citizen, start + hour), "Repeated recovery updates the existing record");
Check(ReferenceEquals(first, tracker.Entries.Single(e => e != null)) && first.RecoveryCount == 2 &&
    first.RecoveredTicks == start && first.LatestRecoveredTicks == start + hour,
    "A repeated recovery retains its original record and never restarts the follow-up window");
Check(first.LastObservedHour == start / hour && first.Samples == 3 && first.HasObservation && first.HasPurpose &&
    first.Purpose == 7 && first.LastEmployer == Key(99, 2) && first.EmployerChanges == 2 &&
    first.GoingObserved && first.WorkingObserved,
    "Repeated recovery preserves every observer-owned outcome field");

Check(tracker.Record(Key(42, 4), start + hour), "A reused entity index with a new version is a separate citizen");
Check(tracker.Record(Key(43, 3), start + hour) && tracker.Record(Key(44, 3), start + hour),
    "The remaining two slots accept distinct citizens");
Check(tracker.Entries.Count(e => e != null) == 4, "The cohort reaches its fixed capacity");
bool rejected = true;
for (int i = 0; i < 10000; i++) rejected &= !tracker.Record(Key(1000 + i, 1), start + hour);
Check(rejected && tracker.Entries.Count(e => e != null) == 4,
    "Ten thousand additional identities cannot grow storage or displace the tracked cohort");
Check(tracker.Record(citizen, start + 23 * hour) && first.RecoveryCount == 3,
    "Existing citizens still deduplicate when the cohort is full");

Check(!tracker.AdvanceClock(start + RecoveryFollowupTracker.WindowTicks - 1), "Forward time keeps records intact before expiry");
Check(start + RecoveryFollowupTracker.WindowTicks - 1 - first.RecoveredTicks < RecoveryFollowupTracker.WindowTicks,
    "A caller must not treat the final tick before 24 hours as expired");
Check(!tracker.AdvanceClock(start + RecoveryFollowupTracker.WindowTicks), "Reaching 24 hours is not a rewind");
Check(start + RecoveryFollowupTracker.WindowTicks - first.RecoveredTicks == RecoveryFollowupTracker.WindowTicks &&
    start + RecoveryFollowupTracker.WindowTicks - first.LatestRecoveredTicks == hour,
    "TTL is measured from the first recovery even after a recovery in the 23rd hour");
Check(tracker.Entries.Contains(first), "Expiry does not silently discard the outcome before it can be logged");
Check(!tracker.Record(Key(500, 1), start + RecoveryFollowupTracker.WindowTicks),
    "Record does not silently evict expired entries when full");
tracker.Remove(first);
Check(!tracker.Entries.Contains(first) && tracker.Entries.Count(e => e != null) == 3,
    "Caller can explicitly remove an entry after reporting its outcome");
Check(tracker.Record(Key(500, 1), start + RecoveryFollowupTracker.WindowTicks), "Explicit removal releases one slot");
var replacement = tracker.Entries.Single(e => e != null && e.Citizen == Key(500, 1));
tracker.Remove(first);
tracker.Remove(new RecoveryFollowupTracker.Entry { Citizen = replacement.Citizen });
tracker.Remove(null);
Check(tracker.Entries.Contains(replacement) && tracker.Entries.Count(e => e != null) == 4,
    "Stale, detached or null entry references cannot remove a replacement");

Check(!tracker.AdvanceClock(start + RecoveryFollowupTracker.WindowTicks), "An equal timestamp preserves the cohort");
Check(tracker.AdvanceClock(start + RecoveryFollowupTracker.WindowTicks - 1) && tracker.Entries.All(e => e == null),
    "Even a one-tick rewind clears observations from the future");
Check(!tracker.AdvanceClock(start + RecoveryFollowupTracker.WindowTicks - 1), "The new rewind baseline is retained");
Check(tracker.Record(citizen, start), "Tracking can start again after a rewind");
tracker.Reset();
Check(tracker.Entries.All(e => e == null), "Load/session reset releases every cohort entry");
Check(!tracker.AdvanceClock(0), "Explicit reset also releases the previous clock baseline");
Check(tracker.Record(citizen, 0), "Tick zero is a valid new timestamp");
Check(!tracker.AdvanceClock(0) && tracker.Entries.Count(e => e != null) == 1,
    "Repeated tick zero cannot be mistaken for an uninitialized clock");
Check(tracker.AdvanceClock(-1) && tracker.Entries.All(e => e == null),
    "Clock initialization is independent of any sentinel timestamp");

var movement = new RecoveryFollowupTracker.Movement();
Check(double.IsNaN(movement.Observe(0, Key(7, 1), true, 0, 0, 0)), "The first position has no invented displacement");
Check(movement.Observe(1, Key(7, 1), true, 3, 4, 0) == 5, "Consecutive same-entity samples measure endpoint displacement");
Check(double.IsNaN(movement.Observe(2, Key(7, 2), true, 3, 4, 0)), "A recycled actor index cannot inherit another version's position");
Check(movement.Observe(3, Key(7, 2), true, 3, 4, 0) == 0, "Equal endpoints can be recorded without claiming continuous immobility");
Check(double.IsNaN(movement.Observe(5, Key(7, 2), true, 6, 8, 0)), "An observation gap makes hourly displacement unknown");
Check(double.IsNaN(movement.Observe(6, Key(7, 2), false, 0, 0, 0)) &&
    double.IsNaN(movement.Observe(7, Key(7, 2), true, 6, 8, 0)), "Missing positions break continuity");
foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
{
    Check(double.IsNaN(movement.Observe(8, Key(7, 2), true, invalid, 0, 0)) &&
        double.IsNaN(movement.Observe(9, Key(7, 2), true, 0, 0, 0)), "Invalid coordinates cannot poison or inherit a movement comparison");
}
Check(double.IsNaN(movement.Observe(8, Key(7, 2), true, 1, 1, 1)), "Rewinding the hour cannot compare positions from the future");
Check(double.IsNaN(new RecoveryFollowupTracker.Entry().Position.Observe(9, Key(7, 2), true, 1, 1, 1)),
    "A replacement follow-up has independent movement state");
Console.WriteLine($"PASS {checks} bounded recovery follow-up identity, timestamp, persistence, TTL ownership and reset contracts. Linked production helper; no game/world/jobs executed.");
