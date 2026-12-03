// Engine contracts for executing the production schedule helper without Unity.
using Unity.Entities;
using Unity.Mathematics;
using Game.Citizens;
using Game.Buildings;
using Game.Prefabs;

namespace Unity.Entities { public struct Entity { } public struct ComponentLookup<T> { } }
namespace Unity.Collections { public struct NativeArray<T> { } }
namespace Game.Common { public struct TimeData { } }
namespace Game.Citizens { public struct Citizen { public int m_PseudoRandom; } public struct Worker { public int m_Level; } public struct Student { } }
namespace Game.Buildings { public struct PropertyRenter { } public struct CommercialProperty { } public struct IndustrialProperty { } public struct OfficeProperty { } }
namespace Game.Prefabs { public struct PrefabRef { } public struct EconomyParameterData { } }
namespace Game.City { public struct Population { } }
namespace Time2Work.Components
{
    public struct CitizenSchedule
    {
        public bool dayoff, work_from_home;
        public float start_lunch, end_lunch, start_work, end_work, go_to_work;
        public int work_type, day;
    }
}
namespace Time2Work
{
    public class Setting { public enum DTSimulationEnum { Weekday } }
    public static class Time2WorkTimeSystem { public static int GetDay(uint f, Game.Common.TimeData t, int ticks) => 27; }
    public static class Time2WorkWorkerSystem
    {
        public enum WorkType { Commercial, Office, Industrial, CityService }
        public static WorkType Sector = WorkType.Office;
        public static bool DayOff;
        public static int LastRemoteProbability;
        public static WorkType GetWorkerOffDayAndPartTimeProb(ComponentLookup<PrefabRef> a, ComponentLookup<PropertyRenter> b,
            ComponentLookup<CommercialProperty> c, ComponentLookup<IndustrialProperty> d, ComponentLookup<OfficeProperty> e,
            Worker w, out float off, int partTime, out int part, float4 f, float4 g, float4 h, float4 i,
            Setting.DTSimulationEnum j, out int remote)
        { off = 18; part = partTime; remote = 0; return Sector; }
        public static bool IsTodayOffDay(Citizen c, ref EconomyParameterData e, Game.Common.TimeData t, int pop, float off, int day) => DayOff;
        public static bool IsLunchTime(Citizen c, Worker w, ref EconomyParameterData e, float n, int pct, uint f,
            Game.Common.TimeData t, int ticks, out float2 lunch) { lunch = new float2(-1); return false; }
        public static float2 GetTimeToWork(Citizen c, Worker w, ref EconomyParameterData e, bool a, int lunch, float start,
            float end, float delay, int ticks, int part, float commute, float overtime, float reduction, out float starts)
        { starts = .35f; return new float2(.3f, .7f); }
        public static bool IsTodayWorkFromHome(Citizen c, uint f, Game.Common.TimeData t, int ticks, int probability)
        { LastRemoteProbability = probability; return Utils.RemoteWorkPolicy.IsRemote(c.m_PseudoRandom, 27, probability); }
    }
    public static class Time2WorkStudentSystem
    {
        public static float2 GetTimeToStudy(Citizen c, Student s, ref EconomyParameterData e, int3 start, int3 end, int ticks, out float begins)
        { begins = .3f; return new float2(.3f, .6f); }
        public static bool IsStudyDayOff(Citizen c, Student s, ref EconomyParameterData e, int day, int pop, float3 off, int3 start, int3 end, int ticks) => false;
    }
}
