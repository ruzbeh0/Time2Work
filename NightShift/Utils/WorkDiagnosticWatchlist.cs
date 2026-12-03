using System;
using Unity.Mathematics;

namespace Time2Work.Utils
{
    // Diagnostic state only: fixed capacity, entity index AND version in each key.
    // Nothing is serialized or written to the simulation.
    internal sealed class WorkDiagnosticWatchlist
    {
        internal const int Capacity = 8;
        internal sealed class Entry
        {
            internal long Citizen, FirstHour, PreviousHour;
            internal int Category, Shift, Purpose;
            internal long Employer, PositionEntity;
            internal bool Observed, HasPurpose, HasPosition;
            internal float3 Position;
        }

        internal readonly Entry[] Entries = new Entry[Capacity];

        internal bool TryAdd(long citizen, int category, long hour)
        {
            if (category < 0 || category > 3) return false;
            int count = 0, empty = -1;
            for (int i = 0; i < Entries.Length; i++)
            {
                var entry = Entries[i];
                if (entry == null) { if (empty < 0) empty = i; continue; }
                if (entry.Citizen == citizen) return false;
                if (entry.Category == category) count++;
            }
            // Two each: shopping travellers, idle home, leisure, long/expired shopping dwell.
            if (empty < 0 || count >= 2) return false;
            Entries[empty] = new Entry { Citizen = citizen, Category = category, FirstHour = hour };
            return true;
        }

        internal void Reset() => Array.Clear(Entries, 0, Entries.Length);

        internal static float CircularMinutes(float start, float end)
            => math.isfinite(start) && math.isfinite(end) ? math.frac(end - start) * 1440f : float.NaN;

        internal static bool HasUsableWorkBounds(float departure, float end)
            => math.isfinite(departure) && math.isfinite(end) && departure >= 0f && departure < 1f &&
                end >= 0f && end < 1f && departure != end;
    }
}
