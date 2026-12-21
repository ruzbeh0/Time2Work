using Time2Work.Components;
using Unity.Mathematics;

namespace Time2Work.Utils
{
    internal static class SpecialEventAttendancePolicy
    {
        // Compare absolute event-day offsets so events spanning midnight retain
        // their own window, without making tomorrow's event active today.
        internal static bool IsActive(in SpecialEventData specialEvent, int day, float time)
            => InWindow(in specialEvent, day, time, 0f);

        internal static bool IsDemandWindow(in SpecialEventData specialEvent, int day, float time)
            => InWindow(in specialEvent, day, time, 1.5f / 24f);

        // RT 2.9.5 gave the venue a route bonus from two hours before start
        // through the midpoint. Admission still covers the full event.
        internal static bool IsDestinationWindow(in SpecialEventData specialEvent, int day, float time)
            => InWindow(in specialEvent, day, time, 2f / 24f, 0.5f);

        internal static bool IsAttendanceWindow(in SpecialEventData specialEvent, int day, float time, float departureDelay)
        {
            if (specialEvent.duration <= 0f || !math.isfinite(time) || !math.isfinite(departureDelay)) return false;
            float relative = day - specialEvent.day + math.frac(time) - specialEvent.start_time;
            return relative >= 0f && relative <= specialEvent.duration + math.max(0f, departureDelay);
        }

        internal static bool IsDepartureDue(in SpecialEventData specialEvent, int day, float time, float departureDelay)
        {
            if (IsActive(in specialEvent, day, time)) return false;
            float elapsed = day - specialEvent.day + math.frac(time) - specialEvent.start_time - specialEvent.duration;
            return elapsed >= math.max(0f, departureDelay) && elapsed <= 90f / 1440f;
        }

        private static bool InWindow(in SpecialEventData specialEvent, int day, float time, float lead, float durationFraction = 1f)
        {
            if (!math.isfinite(time) || !math.isfinite(specialEvent.start_time) ||
                !math.isfinite(specialEvent.duration) || specialEvent.duration <= 0f) return false;
            float eventDayTime = day - specialEvent.day + math.frac(time);
            return eventDayTime >= specialEvent.start_time - lead &&
                   eventDayTime <= specialEvent.start_time + specialEvent.duration * durationFraction;
        }

        internal static bool IgnoreCapacity(bool eventActive, bool physicalRide, bool ignore)
            => eventActive && !physicalRide && ignore;

        internal static float CapacityScale(bool eventActive, bool physicalRide, float multiplier)
            => eventActive && !physicalRide && math.isfinite(multiplier) ? math.max(1f, multiplier) : 1f;

        internal readonly struct CapacityDecision
        {
            internal readonly bool ApplyOccupancyPenalties;
            internal readonly bool Reject;
            internal readonly float Occupancy;
            internal readonly float ClaimedOccupancy;
            internal CapacityDecision(bool apply, bool reject, float occupancy, float claimed)
            { ApplyOccupancyPenalties = apply; Reject = reject; Occupancy = occupancy; ClaimedOccupancy = claimed; }
        }

        internal static CapacityDecision EvaluateCapacity(bool active, bool physicalRide, bool ignore,
            float multiplier, float occupancy, float claimedOccupancy, float nativeHardCap)
        {
            bool ignoreAttendance = IgnoreCapacity(active, physicalRide, ignore);
            bool apply = occupancy >= 0f && !ignoreAttendance;
            float scale = ignoreAttendance ? 1f : CapacityScale(active, physicalRide, multiplier);
            float adjusted = occupancy >= 0f ? occupancy / scale : -1f;
            return new CapacityDecision(apply, apply && adjusted >= nativeHardCap,
                adjusted, claimedOccupancy >= 0f ? claimedOccupancy / scale : -1f);
        }
    }
}
