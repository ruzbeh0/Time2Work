using Unity.Entities;

namespace Time2Work.Components
{
    // Runtime forecast only: deliberately not serialized. Missing estimates
    // after loading retain the full native inbound claim until a new trip.
    public struct LeisureArrivalEstimate : IComponentData
    {
        public Entity Provider;
        public uint ArrivalFrame;
        public uint LeisureDeadline;
    }
}
