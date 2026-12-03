using Colossal.Serialization.Entities;
using Unity.Entities;

namespace Time2Work.Components
{
    // One result per citizen, remapped with the citizen on save/load. This is a
    // receipt for an actually completed/canceled visit, not a new travel request.
    public struct CivicTripOutcome : IComponentData, ISerializable
    {
        public int version;
        public Entity target;
        public int tripType;
        public bool completed;
        public readonly int GetStatus(Entity requestedTarget, int requestedType)
            => version == 1 && target == requestedTarget && tripType == requestedType ? (completed ? 4 : 5) : 0;
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        { writer.Write(version); writer.Write(target); writer.Write(tripType); writer.Write(completed); }
        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        { reader.Read(out version); reader.Read(out target); reader.Read(out tripType); reader.Read(out completed); }
    }
}
