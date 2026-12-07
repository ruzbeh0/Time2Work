using Unity.Mathematics;

namespace Time2Work.Utils
{
    internal static class WorkScheduleTimePolicy
    {
        // Apply after every shortening/commute adjustment. Keep nonfinite values
        // visible as invalid rather than inventing a valid midnight shift.
        internal static float NormalizeEnd(float end)
        {
            if (!math.isfinite(end)) return end;
            float wrapped = math.frac(end);
            // Subtracting floor(-epsilon) can round to 1 in single precision.
            return wrapped >= 1 ? 0 : wrapped;
        }

        internal static bool TryNormalizeSavedEnd(int day, float departure, float start, float end, out float normalized)
        {
            normalized = end;
            if (day == -1000 || !IsClock(departure) || !IsClock(start) || !math.isfinite(end) || IsClock(end)) return false;
            normalized = NormalizeEnd(end);
            return true;
        }

        internal static bool IsClock(float value) => math.isfinite(value) && value >= 0 && value < 1;
    }
}
