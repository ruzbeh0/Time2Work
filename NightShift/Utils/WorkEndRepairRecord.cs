#if RT_WORK_PROBES
using Unity.Entities;

namespace Time2Work.Utils
{
    // Bounded, session-only diagnostic evidence; never serialized.
    internal sealed class WorkEndRepairRecord
    {
        internal Entity Citizen;
        internal int ScheduleDay;
        internal float RawEnd, NormalizedEnd;
    }
}
#endif
