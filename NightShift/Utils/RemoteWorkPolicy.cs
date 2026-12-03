using Unity.Mathematics;

namespace Time2Work.Utils
{
    internal static class RemoteWorkPolicy
    {
        internal static int ProbabilityFor(bool sectorAllowsRemote, int educationLevel, int configured)
            => sectorAllowsRemote && educationLevel >= 3 ? math.clamp(configured, 0, 100) : 0;

        internal static bool IsRemote(int citizenSeed, int day, int probability)
        {
            // A separate stream prevents remote workers being selected entirely
            // from the same low random draws already assigned a day off.
            uint seed = unchecked((uint)(citizenSeed + day) + 0xA341316Cu);
            if (seed == uint.MaxValue) seed = 0;
            return Unity.Mathematics.Random.CreateFromIndex(seed).NextInt(100) < math.clamp(probability, 0, 100);
        }
    }
}
