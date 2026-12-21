using Game.Simulation;
using Game.City;
using Time2Work.Utils;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Time2Work.Patches
{
    internal static class NightServiceBudgetAdjustment
    {
        internal static void Apply(CityServiceBudgetSystem system)
        {
            // TryGetReductions also returns the legacy general percentage at
            // 06:00–06:59, after the park-specific exemption has ended.
            ParkNightCostPolicy.TryGetReductions(system.World, out int general, out _);
            if (general == 0) return;
            var expenses = system.GetExpenseArray(out var dependency);
            var job = new DiscountJob { Expenses = expenses, Factor = 1f - general / 100f };
            // UpdateDataJob produces fresh raw totals on every native update.
            // Chain one adjustment to that writer and publish its dependency to
            // BudgetApply and the next native update. No previous totals change.
            system.AddArrayReader(job.Schedule(dependency));
        }

        [BurstCompile]
        private struct DiscountJob : IJob
        {
            public NativeArray<int> Expenses;
            public float Factor;

            public void Execute()
            {
                int index = (int)ExpenseSource.ServiceUpkeep;
                if (index < Expenses.Length)
                    Expenses[index] = (int)math.round(Expenses[index] * Factor);
            }
        }
    }
}
