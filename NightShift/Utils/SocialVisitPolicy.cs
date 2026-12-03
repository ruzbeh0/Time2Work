using System;

namespace Time2Work.Utils
{
    internal static class SocialVisitPolicy
    {
        internal static bool IsRetailOutputAllowed(bool occupiedCompany, ulong allowedSold, ulong output)
            => occupiedCompany && allowedSold != 0 && output != 0 && (allowedSold & output) != 0;

        // A caller already present consumes no additional place. Unknown native
        // capacity is left unconstrained, as in the game's leisure selector.
        internal static bool HasCapacity(int present, int incoming, int additional, int capacity, float hardCap)
        {
            if (additional <= 0) return true;
            if (capacity <= 0) return true;
            if (float.IsNaN(hardCap) || float.IsInfinity(hardCap) || hardCap <= 0f) return false;
            long required = (long)Math.Max(0, present) + Math.Max(0, incoming) + additional;
            return required <= (double)capacity * hardCap;
        }
    }
}
