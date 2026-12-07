using System;

namespace Time2Work.Utils
{
    // Bounded managed observations only. The caller resolves ECS identities and
    // logs/releases finished entries; no jobs, logging, save state or ECS writes.
    internal sealed class StaleLeisureRecoveryFollowup
    {
        internal const int Capacity = 32;
        internal const long MaximumWindowTicks = 26 * TimeSpan.TicksPerHour;
        internal const long MaximumSampleGapTicks = 10 * TimeSpan.TicksPerMinute;

        internal struct Observation
        {
            internal bool CitizenAvailable, HasActor;
            internal long EmployerKey, ActorKey, BuildingKey, ActorTargetKey, QueuedWorkTargetKey;
            internal bool QueuedWorkMatchesEmployer, WorkBound, WorkingAtResolvedEmployer, ActorTargetMatchesEmployer;
        }

        internal sealed class Entry
        {
            // Keys include both entity index and version, supplied by the caller.
            internal long Citizen, Actor, Building, Employer, InitialWorkplace;
            internal long RecoveredTicks, LatestRecoveredTicks, EndTicks, ExpiresTicks;
            internal float RawDepartureClock, RawEndClock, DepartureClock, EndClock;
            internal int RecoveryCount, Samples, ActorChanges, TargetChanges;
            internal bool HasObservation, HasActor, SampleGap;
            internal long LastObservedTicks, LastActor, LastBuilding, LastActorTarget, LastQueuedWorkTarget;
            internal bool QueuedWorkObserved, WorkBoundObserved, WorkingObserved, ActorTargetingEmployerObserved;
            internal long FirstQueuedWorkTicks, FirstWorkBoundTicks, FirstWorkingTicks, FirstActorTargetingEmployerTicks;
            internal bool Finished, Expired;
            internal string CensorReason = string.Empty;

            internal string Outcome => WorkingObserved ? "observed-working-at-recorded-employer" :
                WorkBoundObserved ? "work-bound-without-observed-working" :
                QueuedWorkObserved ? "queued-without-observed-work-bound-or-working" :
                ActorTargetingEmployerObserved ? "actor-targeting-employer-without-observed-working" :
                "no-work-progress-observed";
        }

        internal readonly Entry[] Entries = new Entry[Capacity];
        private bool m_HasClock;
        private long m_LastTicks;

        // Recovery can recur; retain its original identity, deadline and outcomes.
        // Finished entries are never silently displaced. The caller must report
        // their result and Release them before the slot can accept another citizen.
        internal bool Record(long citizenKey, long actorKey, long buildingKey, long employerKey,
            long nowTicks, float departureClock, float endClock, long initialWorkplaceKey = 0)
        {
            if (citizenKey == 0 || employerKey == 0 || !ValidTicks(nowTicks) ||
                !Finite(departureClock) || !Finite(endClock)) return false;
            AdvanceClock(nowTicks);
            int empty = -1;
            foreach (var entry in Entries)
            {
                if (entry == null) continue;
                if (entry.Citizen != citizenKey) continue;
                if (entry.Finished || entry.Employer != employerKey) return false;
                entry.LatestRecoveredTicks = nowTicks;
                entry.RecoveryCount++;
                return true;
            }
            for (int i = 0; i < Entries.Length; i++)
                if (Entries[i] == null) { empty = i; break; }
            if (empty < 0) return false;

            float departure = Normalize(departureClock), end = Normalize(endClock);
            double time = (double)(nowTicks % TimeSpan.TicksPerDay) / TimeSpan.TicksPerDay;
            double untilEnd = end - time;
            if (untilEnd < 0) untilEnd++;
            long endTicks = AddBounded(nowTicks, (long)Math.Round(untilEnd * TimeSpan.TicksPerDay));
            long expires = AddBounded(endTicks, TimeSpan.TicksPerHour);
            long maximum = AddBounded(nowTicks, MaximumWindowTicks);
            if (expires > maximum) expires = maximum;
            Entries[empty] = new Entry {
                Citizen = citizenKey, Actor = actorKey, Building = buildingKey, Employer = employerKey, InitialWorkplace = initialWorkplaceKey,
                RecoveredTicks = nowTicks, LatestRecoveredTicks = nowTicks, RecoveryCount = 1,
                RawDepartureClock = departureClock, RawEndClock = endClock,
                DepartureClock = departure, EndClock = end, EndTicks = endTicks, ExpiresTicks = expires
            };
            return true;
        }

        // Duplicate timestamps do not inflate five-minute observation counts.
        // A missing queued-trip snapshot is unknown: the trip may already have
        // been consumed. Positive queue, work-bound and actual working evidence
        // are kept independently, never fabricated from actor disappearance.
        internal void Observe(Entry entry, long nowTicks, in Observation snapshot)
        {
            if (entry == null || !Owns(entry) || !ValidTicks(nowTicks)) return;
            AdvanceClock(nowTicks);
            if (entry.Finished || nowTicks < entry.RecoveredTicks ||
                (entry.HasObservation && nowTicks == entry.LastObservedTicks)) return;
            if (!snapshot.CitizenAvailable) { Censor(entry, "citizen-or-worker-missing"); return; }
            if (snapshot.EmployerKey != entry.Employer) { Censor(entry, "employer-changed"); return; }

            if (entry.HasObservation)
            {
                if (nowTicks - entry.LastObservedTicks > MaximumSampleGapTicks) entry.SampleGap = true;
                if (entry.HasActor && snapshot.HasActor && snapshot.ActorKey != 0)
                {
                    if (entry.LastActor != snapshot.ActorKey) entry.ActorChanges++;
                    else if (entry.LastActorTarget != snapshot.ActorTargetKey) entry.TargetChanges++;
                }
            }
            else
            {
                if (nowTicks - entry.RecoveredTicks > MaximumSampleGapTicks) entry.SampleGap = true;
                if (entry.Actor != 0 && snapshot.HasActor && snapshot.ActorKey != 0 && entry.Actor != snapshot.ActorKey)
                    entry.ActorChanges++;
            }
            entry.LastObservedTicks = nowTicks;
            entry.HasObservation = true;
            entry.Samples++;
            entry.HasActor = snapshot.HasActor && snapshot.ActorKey != 0;
            entry.LastActor = entry.HasActor ? snapshot.ActorKey : 0;
            entry.LastActorTarget = entry.HasActor ? snapshot.ActorTargetKey : 0;
            entry.LastBuilding = snapshot.BuildingKey;
            if (snapshot.QueuedWorkMatchesEmployer && snapshot.QueuedWorkTargetKey != 0)
            {
                if (!entry.QueuedWorkObserved) entry.FirstQueuedWorkTicks = nowTicks;
                entry.QueuedWorkObserved = true;
                entry.LastQueuedWorkTarget = snapshot.QueuedWorkTargetKey;
            }
            if (snapshot.WorkBound)
            {
                if (!entry.WorkBoundObserved) entry.FirstWorkBoundTicks = nowTicks;
                entry.WorkBoundObserved = true;
            }
            if (entry.HasActor && snapshot.ActorTargetMatchesEmployer)
            {
                if (!entry.ActorTargetingEmployerObserved) entry.FirstActorTargetingEmployerTicks = nowTicks;
                entry.ActorTargetingEmployerObserved = true;
            }
            if (snapshot.WorkingAtResolvedEmployer)
            {
                entry.FirstWorkingTicks = nowTicks;
                entry.WorkingObserved = true;
                entry.Finished = true;
            }
        }

        // Rewound-clock entries remain available for explicit censored-result
        // logging. A city load should instead call Reset to release all state.
        internal bool AdvanceClock(long nowTicks)
        {
            if (!ValidTicks(nowTicks)) return false;
            bool rewound = m_HasClock && nowTicks < m_LastTicks;
            foreach (var entry in Entries)
            {
                if (entry == null || entry.Finished) continue;
                if (rewound) Censor(entry, "clock-rewind");
                else if (nowTicks >= entry.ExpiresTicks) { entry.Expired = true; entry.Finished = true; }
            }
            m_HasClock = true;
            m_LastTicks = nowTicks;
            return rewound;
        }

        internal void Release(Entry entry)
        {
            if (entry == null) return;
            for (int i = 0; i < Entries.Length; i++)
                if (ReferenceEquals(Entries[i], entry)) { Entries[i] = null; return; }
        }
        internal void Reset()
        {
            Array.Clear(Entries, 0, Entries.Length);
            m_HasClock = false; m_LastTicks = 0;
        }
        private bool Owns(Entry entry)
        {
            foreach (var candidate in Entries) if (ReferenceEquals(candidate, entry)) return true;
            return false;
        }
        private static void Censor(Entry entry, string reason) { entry.CensorReason = reason; entry.Finished = true; }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool ValidTicks(long ticks) => ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks;
        private static float Normalize(float value)
        {
            float normalized = (float)((double)value - Math.Floor((double)value));
            return normalized < 1 ? normalized : 0;
        }
        private static long AddBounded(long ticks, long delta) => delta > DateTime.MaxValue.Ticks - ticks ? DateTime.MaxValue.Ticks : ticks + delta;
    }
}
