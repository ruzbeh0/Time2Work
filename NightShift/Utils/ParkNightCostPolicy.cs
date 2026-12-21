using Colossal.Entities;
using Game.Areas;
using Game.City;
using Game.Buildings;
using Game.Prefabs;
using Time2Work.Systems;
using Unity.Entities;
using Unity.Mathematics;

namespace Time2Work.Utils
{
    internal static class ParkNightCostPolicy
    {
        // Native budget periods stay fixed when RT lengthens a calendar day.
        internal static float DistrictFactor => Mod.m_Setting?.scale_park_district_costs == true
            ? DayFactor(Mod.m_Setting.slow_time_factor) : 1f;

        internal static float DayFactor(float speed) =>
            speed > 1f && !float.IsInfinity(speed) ? 1f / speed : 1f;

        internal static float LandFactor(World world)
        {
            TryGetReductions(world, out _, out int park);
            return DistrictFactor * (1f - park / 100f);
        }

        internal static bool InDistrict(Entity building, EntityManager manager) =>
            manager.TryGetComponent<CurrentOverlayDistrict>(building, out var district) &&
            manager.HasComponent<LeisureDistrict>(district.m_District);

        internal static bool ShouldWaive(int hour) => hour == 23 || hour >= 0 && hour < 6;

        // Retain the general service discount's established 23:00–06:59 window.
        internal static int GlobalReduction(int hour, int setting) =>
            hour == 23 || hour >= 0 && hour <= 6 ? math.clamp(setting, 0, 100) : 0;

        // The park setting specifies total relief, with existing general relief
        // as the minimum. It never stacks another discount on top of that one.
        internal static float RelativeParkFactor(int globalPct, int parkPct)
        {
            globalPct = math.clamp(globalPct, 0, 100);
            parkPct = math.max(globalPct, math.clamp(parkPct, 0, 100));
            return globalPct == 100 ? 1f : (100f - parkPct) / (100f - globalPct);
        }

        internal static bool TryGetReductions(World world, out int general, out int park)
        {
            general = park = 0;
            if (Mod.m_Setting == null || world == null || !world.IsCreated) return false;
            var time = world.GetExistingSystemManaged<Time2WorkTimeSystem>();
            if (time == null) return false;
            int hour = time.GetCurrentDateTime().Hour;
            general = GlobalReduction(hour, Mod.m_Setting.service_expenses_night_reduction);
            if (!ShouldWaive(hour)) return false;
            park = math.clamp(Mod.m_Setting.park_expenses_night_reduction, 0, 100);
            return true;
        }

        internal static bool IsEligible(Entity building, Entity prefab, EntityManager manager)
        {
            if (!manager.HasComponent<CityServiceUpkeep>(building)) return false;
            if (manager.HasComponent<ParkData>(prefab)) return true;
            var system = manager.World.GetExistingSystemManaged<ParkNightCostCollectionSystem>();
            Entity parkService = system == null ? Entity.Null : system.ParkServicePrefab;
            return parkService != Entity.Null &&
                manager.TryGetComponent<ServiceObjectData>(prefab, out var service) && service.m_Service == parkService &&
                InDistrict(building, manager);
        }
    }
}
