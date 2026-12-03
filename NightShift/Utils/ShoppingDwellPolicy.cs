using Unity.Mathematics;

namespace Time2Work.Utils
{
    internal static class ShoppingDwellPolicy
    {
        internal static float ElapsedDays(float start, float end)
        {
            start = math.frac(start);
            end = math.frac(end);
            return end >= start ? end - start : 1f - start + end;
        }

        internal static float CompletionDuration(float start, float end,
            bool shoppingPurpose, bool atBuilding, bool hasTransport)
        {
            float planned = ElapsedDays(start, end);
            // Saved endpoints just before start can leave less than one update
            // to expire each day. Reuse RT's existing one-minute expiry margin.
            // Do not change timers on other activities or travelling citizens.
            return shoppingPurpose && atBuilding && !hasTransport
                ? LeisureDemandPolicy.StayDuration(planned) : planned;
        }
    }
}
