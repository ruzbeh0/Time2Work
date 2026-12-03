using Unity.Mathematics;

namespace Time2Work.Utils
{
    // A bounded near-term forecast for selection costs, never an admission rule.
    internal static class LeisureCrowdForecastPolicy
    {
        internal struct Forecast
        {
            internal int Inbound;
            internal float WeightedInbound;
            internal float ExpectedLeaving;
        }

        internal static bool IsClaimValid(bool expired, bool failedOrStuck, bool replanning, bool otherVenue)
            => !expired && !otherVenue && (!failedOrStuck || replanning);

        internal static uint EstimateArrivalFrame(uint frame, float duration)
        {
            float ticks = math.ceil(duration * 60f);
            if (!math.isfinite(ticks) || ticks <= 0f || ticks >= uint.MaxValue - frame) return 0;
            return frame + (uint)ticks;
        }

        internal static float InboundWeight(uint frame, uint arrivalFrame, float horizon, bool matchingEstimate)
        {
            // A planned arrival is not a real-time prediction. Missing, stale,
            // replanning or overdue estimates retain the whole native claim;
            // even distant supported arrivals retain a quarter claim.
            if (!matchingEstimate || arrivalFrame <= frame || !math.isfinite(horizon) || horizon <= 0f) return 1f;
            float remaining = (arrivalFrame - frame) / 60f;
            return math.clamp(horizon / math.max(horizon, remaining), 0.25f, 1f);
        }

        internal static float DepartureWeight(uint frame, uint deadline, float horizon, bool confirmedVisitor, bool engaged)
        {
            if (!confirmedVisitor || engaged || deadline == 0 || !math.isfinite(horizon) || horizon <= 0f) return 0f;
            float seconds = deadline > frame ? (deadline - frame) / 60f : 0f;
            // The native leisure update can lag its deadline. Discount only
            // half a known departure, fading to zero at the forecast boundary.
            return 0.5f * math.saturate(1f - seconds / horizon);
        }

        internal static float ClaimedVisitors(int present, in Forecast forecast, bool physicalRide)
            => physicalRide ? present + forecast.Inbound :
                math.max(0f, present - math.min(present, forecast.ExpectedLeaving) + forecast.WeightedInbound);
    }
}
