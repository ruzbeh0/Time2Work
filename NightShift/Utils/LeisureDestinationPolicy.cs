namespace Time2Work.Utils
{
    internal static class LeisureDestinationPolicy
    {
        // Reject ordinary mismatches before the overlay, capacity and service lookups.
        internal static bool AllowsType(bool onRound, bool districtRequest, bool sameType)
            => onRound || districtRequest || sameType;

        // Only a deliberate district outing can start a round. Existing visitors
        // retain vanilla's same-district and amenity rules, even during closure.
        internal static bool AllowsLocation(bool onRound, bool districtRequest, bool inDistrict, bool closed)
            => onRound || (districtRequest == inDistrict && !closed);

        internal static bool BiasEvent(bool sameType, bool demandWindow)
            => sameType && demandWindow;
    }
}
