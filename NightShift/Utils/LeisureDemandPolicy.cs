using Unity.Mathematics;

namespace Time2Work.Utils
{
    internal static class LeisureDemandPolicy
    {
        // Setting.DTSimulationEnum: AverageDay=0, Weekday=1, Saturday=2, Sunday=3.
        internal static float DailyValue(int dayType, float weekday, float average, float saturday, float sunday)
            => dayType == 1 ? weekday : dayType == 0 ? average : dayType == 2 ? saturday : sunday;

        internal static float StayDuration(float sampledDays)
            => math.isfinite(sampledDays) ? math.clamp(sampledDays, 0f, 1f - 1f / 1440f) : 0f;

        internal static void Normalize(float4 frequencies, float travel, out float4 factors, out float travelFactor)
        {
            frequencies = math.max(float4.zero, math.select(float4.zero, frequencies, math.isfinite(frequencies)));
            travel = math.isfinite(travel) ? math.max(0f, travel) : 0f;
            float sum = math.csum(frequencies) + travel;
            float scale = math.isfinite(sum) && sum > 0f ? 5f / sum : 0f;
            factors = frequencies * scale;
            travelFactor = travel * scale;
        }
    }
}
