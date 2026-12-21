using Unity.Mathematics;

namespace Time2Work.Utils
{
    internal static class LeisureDistrictDemandPolicy
    {
        // The tourist attraction and district intervals share one roll.
        // Cap the base probability before applying the available-time reduction.
        internal static float BaseChance(float percent, float attractionChance)
            => math.isfinite(percent) ? math.clamp(percent / 100f, 0f, 1f - attractionChance) : 0f;

        internal static bool WantsDistrict(float roll, float attraction, float chance, uint now, uint deadline, int ticksPerDay)
            => roll >= attraction && roll < attraction + chance &&
               roll < attraction + chance * TimeFactor(now, deadline, ticksPerDay);

        internal static float TimeFactor(uint now, uint deadline, int ticksPerDay)
        {
            if (ticksPerDay <= 0 || deadline <= now) return 0f;
            float hours = (deadline - now) * 24f / ticksPerDay;
            return hours < 1f ? 0f : hours < 2f ? 0.25f : hours < 3f ? 0.60f : hours < 4f ? 0.85f : 1f;
        }

        // Bits 0..3 correspond to CityPark2 through AmusementPark.
        internal static int ChooseIndex(int available, ref Random random)
        {
            int mask = available & 15;
            if (mask == 0) return -1;
            int skip = random.NextInt(math.countbits(mask));
            while (skip-- > 0) mask &= mask - 1;
            return math.tzcnt(mask);
        }
    }
}
