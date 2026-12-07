namespace Time2Work.Utils
{
    // Managed evidence only. Absence of a visible actor by itself is insufficient.
    internal static class AbandonedWorkTripPolicy
    {
        internal const int BatchCapacity = 4;
        internal struct Evidence
        {
            internal bool ActorOrVehicle, CitizenPath, ArrivalPending, ProtectedActivity, ActiveVisit;
            internal int QueuedTrips;
        }
        internal static bool HasNoJourney(in Evidence evidence) =>
            !evidence.ActorOrVehicle && !evidence.CitizenPath && !evidence.ArrivalPending &&
            !evidence.ProtectedActivity && !evidence.ActiveVisit && evidence.QueuedTrips == 0;
    }
}
