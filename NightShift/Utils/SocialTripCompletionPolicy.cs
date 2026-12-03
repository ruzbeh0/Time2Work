using Unity.Mathematics;

namespace Time2Work.Utils
{
    internal static class SocialTripCompletionPolicy
    {
        internal enum Outcome { Continue, Arrive, Complete, Cancel }

        // Additive API intents preserve the established 1..19 consumer contract.
        internal const int ElectionVictoryParty = 20;
        internal const int ElectionBribeMeeting = 21;
        internal static bool IsSupportedTripType(int type) => type >= 1 && type <= ElectionBribeMeeting;

        internal static float NormalizeDuration(float minutes)
            => math.isfinite(minutes) ? math.clamp(minutes, 10f, 480f) / 1440f : float.NaN;

        internal static bool UsesVenueCapacity(int type, bool hostResidence, bool civicAdministrativeVenue = false)
        {
            if (type == ElectionVictoryParty) return !civicAdministrativeVenue;
            if (type == 1 || type == 2 || type == 15 || type == 16 || type == 17 || type == 18 || type == 19) return false;
            bool privateParty = type == 3 || type == 4 || type == 6 || type == 7 || type == 8 ||
                type == 11 || type == 12 || type == 13;
            return !privateParty || !hostResidence;
        }

        internal static bool RequiresPartnerPresence(int type) => (type >= 1 && type <= 14) || type == ElectionBribeMeeting;

        internal static bool IsFreeScheduledTime(float time, float start, float end, float lunchStart,
            float lunchEnd, bool dayOff, bool allowLunch)
        {
            if (!math.isfinite(time) || !math.isfinite(start) || !math.isfinite(end)) return false;
            if (dayOff || start < 0f || end < 0f) return true;
            bool lunch = allowLunch && math.isfinite(lunchStart) && math.isfinite(lunchEnd) &&
                lunchStart >= 0f && lunchEnd >= 0f && lunchStart != lunchEnd && InRange(time, lunchStart, lunchEnd);
            return lunch || !InRange(time, start, end);
        }

        private static bool InRange(float time, float start, float end)
        {
            time = math.frac(time); start = math.frac(start); end = math.frac(end);
            return start >= end ? time >= start || time <= end : time >= start && time <= end;
        }

        internal static Outcome Evaluate(bool arrived, bool atTarget, float elapsed, float duration, bool interrupted,
            bool partnerReady = true)
        {
            if (interrupted || !math.isfinite(elapsed) || !math.isfinite(duration) || duration <= 0f)
                return Outcome.Cancel;
            if (!arrived) return atTarget && partnerReady ? Outcome.Arrive : Outcome.Continue;
            if (!atTarget || !partnerReady) return Outcome.Cancel;
            return elapsed >= duration ? Outcome.Complete : Outcome.Continue;
        }
    }
}
