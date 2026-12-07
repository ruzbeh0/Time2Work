using System;

namespace Time2Work.Utils
{
    // Observation-only clocks. This never decides whether a citizen may depart.
    internal static class WorkDepartureProbePolicy
    {
        internal const int CapacityPerGroup = 32;
        internal const int OrdinaryGroupCapacity = 16;
        internal static bool TryWindow(DateTime now, float time, float departure, float end,
            out DateTime starts, out DateTime finishes)
        {
            starts = finishes = default;
            if (!Valid(time) || !Valid(departure) || !Finite(end)) return false;
            end = NormalizeEnd(end);
            if (!DistinctBounds(departure, end)) return false;
            double ahead = Forward(time, departure);
            if (ahead > 1d / 24d) return false;
            starts = now.AddDays(ahead);
            finishes = starts.AddDays(Forward(departure, end));
            return true;
        }
        // Corrected cached schedules can already be in their shift when a city
        // loads. Observe them immediately without inventing earlier coverage.
        internal static bool TryRepairedWindow(DateTime now, float time, float departure, float end,
            out DateTime starts, out DateTime finishes)
        {
            if (TryWindow(now, time, departure, end, out starts, out finishes)) return true;
            if (!Valid(time) || !Valid(departure) || !Finite(end)) return false;
            end = NormalizeEnd(end);
            if (!DistinctBounds(departure, end)) return false;
            starts = now.AddDays(-Forward(departure, time));
            finishes = starts.AddDays(Forward(departure, end));
            return true;
        }
        internal static float NormalizeEnd(float end)
        {
            float normalized = (float)((double)end - Math.Floor((double)end));
            return normalized >= 1f ? 0f : normalized;
        }
        internal static DateTime RepairFollowupUntil(DateTime enrolled, DateTime shiftEnd)
        {
            DateTime ordinary = shiftEnd.AddMinutes(15), minimum = enrolled.AddHours(1);
            return ordinary > minimum ? ordinary : minimum;
        }
        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        private static bool Valid(float v) => Finite(v) && v >= 0 && v < 1;
        // A wrapped raw clock can differ by one float ULP from the same clock.
        // Do not turn that ambiguous zero-length interval into a full-day probe.
        private static bool DistinctBounds(float departure, float end)
        { double length = Forward(departure, end); return length > 1e-6 && length < 1 - 1e-6; }
        private static double Forward(float a, float b) { double d = (double)b - a; return d < 0 ? d + 1 : d; }

        internal sealed class Coverage
        {
            internal readonly DateTime Start, Close, End;
            internal DateTime Last;
            internal int Samples, WindowSamples, LeisureWindowSamples;
            internal bool Before, AfterClose, Gap, Working, WorkBound, Queued, Lunch, PartialInitialWindow;
            internal Coverage(DateTime start, DateTime end)
            { Start = start; Close = start.AddDays(.03); if (Close > end) Close = end; End = end; }
            internal void Observe(DateTime now, bool leisure, bool working, bool bound, bool queued, bool lunch)
            {
                if (Samples == 0 && now > Start) PartialInitialWindow = true;
                if (Last != default && (now <= Last || now - Last > TimeSpan.FromMinutes(10))) Gap = true;
                Last = now; Samples++; Before |= now <= Start; AfterClose |= now >= Close;
                Working |= working; WorkBound |= bound; Queued |= queued;
                if (now >= Start && now <= Close)
                { WindowSamples++; if (leisure) LeisureWindowSamples++; Lunch |= lunch; }
            }
            internal bool WindowCovered => Before && AfterClose && !Gap && !PartialInitialWindow && WindowSamples >= 2;
            internal string Outcome => Working ? "observed-working-at-employer" : WorkBound || Queued ?
                "work-bound-or-queued-without-observed-working" : WindowCovered ?
                "no-work-departure-observed" : "insufficient-window-coverage";
        }
    }
}
