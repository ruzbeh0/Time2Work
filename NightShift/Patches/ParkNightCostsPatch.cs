using System;
using Game.Areas;
using Game.Simulation;
using HarmonyLib;
using Time2Work.Utils;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace Time2Work.Patches
{
    [HarmonyPatch(typeof(LeisureDistrictEconomySystem), "CalculateExpenses")]
    internal static class ParkNightBuildingForecastPatch
    {
        internal static void Postfix(LeisureDistrictEconomySystem __instance, Entity building, Entity prefab,
            ref int maintenanceExpense, ref int staffExpense)
        {
            ParkNightCostPolicy.TryGetReductions(__instance.World, out int general, out int park);
            float scale = ParkNightCostPolicy.DistrictFactor;
            if (scale == 1f && park <= general) return;
            var manager = __instance.EntityManager;
            if (!ParkNightCostPolicy.IsEligible(building, prefab, manager)) return;
            float factor = ParkNightCostPolicy.RelativeParkFactor(general, park);
            if (ParkNightCostPolicy.InDistrict(building, manager)) factor *= scale;
            maintenanceExpense = (int)math.round(maintenanceExpense * factor);
            staffExpense = (int)math.round(staffExpense * factor);
        }
    }

    [HarmonyPatch(typeof(LeisureDistrictEconomySystem), "CalculateLandValueUpkeep")]
    internal static class ParkNightLandForecastPatch
    {
        internal static void Postfix(LeisureDistrictEconomySystem __instance, ref int __result)
        {
            float factor = ParkNightCostPolicy.LandFactor(__instance.World);
            if (factor != 1f) __result = (int)math.round(__result * factor);
        }
    }

    // Append to the actual native writer, rather than multiplying the same
    // stored cost repeatedly or changing shared prefab data/budget settings.
    [HarmonyPatch(typeof(DistrictUpkeepSystem), "OnUpdate")]
    internal static class ParkNightLandCollectionPatch
    {
        private static readonly AccessTools.FieldRef<DistrictUpkeepSystem, EntityQuery> Query =
            AccessTools.FieldRefAccess<DistrictUpkeepSystem, EntityQuery>("m_LeisureDistrictQuery");
        private static readonly Func<SystemBase, JobHandle> GetDependency =
            AccessTools.MethodDelegate<Func<SystemBase, JobHandle>>(AccessTools.PropertyGetter(typeof(SystemBase), "Dependency"));
        private static readonly Action<SystemBase, JobHandle> SetDependency =
            AccessTools.MethodDelegate<Action<SystemBase, JobHandle>>(AccessTools.PropertySetter(typeof(SystemBase), "Dependency"));

        internal static void Postfix(DistrictUpkeepSystem __instance)
        {
            float factor = ParkNightCostPolicy.LandFactor(__instance.World);
            if (factor == 1f) return;
            var query = Query(__instance);
            if (query.IsEmptyIgnoreFilter) return;
            var job = new ReduceLandCostJob
            {
                EconomyType = __instance.GetComponentTypeHandle<LeisureDistrictEconomy>(),
                Factor = factor
            };
            SetDependency(__instance, job.ScheduleParallel(query, GetDependency(__instance)));
        }

        [BurstCompile]
        private struct ReduceLandCostJob : IJobChunk
        {
            public ComponentTypeHandle<LeisureDistrictEconomy> EconomyType;
            public float Factor;

            public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
            {
                var values = chunk.GetNativeArray(ref EconomyType);
                for (int i = 0; i < values.Length; i++)
                {
                    var value = values[i];
                    value.m_LandValueUpkeep = (int)math.round(value.m_LandValueUpkeep * Factor);
                    values[i] = value;
                }
            }
        }
    }
}
