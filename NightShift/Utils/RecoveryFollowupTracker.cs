using System;

namespace Time2Work.Utils
{
    // Managed diagnostic state only. The caller owns expiry/outcome logging and
    // filters observations to workers; this helper never changes simulation data.
    internal sealed class RecoveryFollowupTracker
    {
        internal const int Capacity = 4;
        internal const long WindowTicks = TimeSpan.TicksPerDay;

        internal sealed class Entry
        {
            internal long Citizen, RecoveredTicks, LatestRecoveredTicks;
            internal int RecoveryCount;
            internal long LastObservedHour = -1;
            internal int Samples;
            internal bool HasObservation, HasPurpose;
            internal int Purpose;
            internal long LastEmployer;
            internal int EmployerChanges;
            internal bool GoingObserved, WorkingObserved;
            internal int PurposeRunSamples;
            internal long LastActor, LastActorTarget;
            internal readonly Movement Position = new Movement();
        }

        // Consecutive hourly endpoint displacement, never a claim about route length
        // or continuous immobility. A new actor/version or missing sample breaks it.
        internal sealed class Movement
        {
            private bool m_Present;
            private long m_Entity, m_Hour;
            private float m_X, m_Y, m_Z;
            internal double Observe(long hour, long entity, bool present, float x, float y, float z)
            {
                bool valid = present && Finite(x) && Finite(y) && Finite(z);
                double distance = double.NaN;
                if (valid && m_Present && entity == m_Entity && hour == m_Hour + 1)
                {
                    double dx = (double)x - m_X, dy = (double)y - m_Y, dz = (double)z - m_Z;
                    distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                }
                m_Present = valid;
                m_Entity = entity;
                m_Hour = hour;
                m_X = x; m_Y = y; m_Z = z;
                return distance;
            }
            private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        }

        internal readonly Entry[] Entries = new Entry[Capacity];
        private bool m_HasClock;
        private long m_LastTicks;

        // Call AdvanceClock before recording/observing. Expired entries remain
        // available until the caller logs their outcome and explicitly removes them.
        internal bool Record(long citizen, long ticks)
        {
            int empty = -1;
            for (int i = 0; i < Entries.Length; i++)
            {
                var entry = Entries[i];
                if (entry == null)
                {
                    if (empty < 0) empty = i;
                    continue;
                }
                if (entry.Citizen != citizen) continue;
                entry.LatestRecoveredTicks = ticks;
                entry.RecoveryCount++;
                return true;
            }
            if (empty < 0) return false;
            Entries[empty] = new Entry
            {
                Citizen = citizen,
                RecoveredTicks = ticks,
                LatestRecoveredTicks = ticks,
                RecoveryCount = 1
            };
            return true;
        }

        internal bool AdvanceClock(long ticks)
        {
            bool rewound = m_HasClock && ticks < m_LastTicks;
            if (rewound) Reset();
            m_HasClock = true;
            m_LastTicks = ticks;
            return rewound;
        }

        internal void Reset()
        {
            Array.Clear(Entries, 0, Entries.Length);
            m_HasClock = false;
            m_LastTicks = 0;
        }

        internal void Remove(Entry entry)
        {
            if (entry == null) return;
            for (int i = 0; i < Entries.Length; i++)
                if (ReferenceEquals(Entries[i], entry))
                {
                    Entries[i] = null;
                    return;
                }
        }
    }
}
