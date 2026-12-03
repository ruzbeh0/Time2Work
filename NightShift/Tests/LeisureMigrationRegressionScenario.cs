#if DEBUG
using System;
using Colossal.TestFramework;
using Game.Buildings;
using Game.Citizens;
using Game.Simulation;
using Time2Work.Components;
using Time2Work.Utils;
using Unity.Entities;

namespace Time2Work.Tests
{
    // This scenario creates its own World. It never accesses the player's World,
    // a city, a saved game, production event snapshots or mod settings.
    [TestDescriptor(ScenarioName, (Category)(1 << 24))]
    public sealed class LeisureMigrationRegressionScenario : TestScenario
    {
        private const string ScenarioName = "Realistic Trips leisure migration regression";

        public static void Register()
        {
            TestScenarioSystem system = TestScenarioSystem.instance;
            if (system == null)
            {
                Mod.log.Warn("Leisure migration regression scenario could not register: test framework is not initialized.");
                return;
            }
            system.scenarios[ScenarioName] = new TestScenarioSystem.Scenario
            {
                category = (Category)(1 << 24),
                testPhase = TestPhase.Default,
                test = typeof(LeisureMigrationRegressionScenario),
                disabled = false
            };
        }

        [Test]
        private void ActualVisitorArrivalAndNativeDepartureAreIdempotent()
        {
            var world = new World("RT leisure migration isolated regression");
            try
            {
                // Construct both systems before borrowing any component lookups.
                var lookups = world.GetOrCreateSystemManaged<LeisureMigrationLookupSystem>();
                var consumer = world.GetOrCreateSystemManaged<LocationVisitorSystem>();
                EntityManager entities = world.EntityManager;
                Entity building = entities.CreateEntity(typeof(ParkVisitorCounter));
                entities.AddBuffer<LocationVisitor>(building);
                entities.AddBuffer<LocationVisitorHistory>(building);
                Entity citizen = entities.CreateEntity(typeof(CurrentVisit), typeof(CurrentBuilding));
                entities.SetComponentData(citizen, new CurrentBuilding { m_CurrentBuilding = building });
                entities.SetComponentEnabled<CurrentVisit>(citizen, false);

                lookups.RegisterArrival(citizen, building, 123u);
                lookups.RegisterArrival(citizen, building, 456u);
                Check(entities.GetBuffer<LocationVisitor>(building, true).Length == 1,
                    "Duplicate production arrivals consumed a second visitor slot.");
                Check(entities.GetBuffer<LocationVisitor>(building, true)[0].m_Visitor == citizen,
                    "Production arrival registered a different citizen.");
                var counter = entities.GetComponentData<ParkVisitorCounter>(building);
                Check(counter.m_CurrentMonthVisitors == 1 && counter.m_CurrentYearVisitors == 1,
                    "Duplicate production arrivals inflated native park visit counters.");
                Check(counter.m_FirstVisitFrame == 123u,
                    "Duplicate arrival replaced the first visit frame.");
                Check(entities.IsComponentEnabled<CurrentVisit>(citizen),
                    "Production arrival did not enable the actual CurrentVisit component.");

                var queue = consumer.GetEventWriter(out var previousConsumer);
                previousConsumer.Complete();
                lookups.NotifyLeaving(citizen, queue);
                // The production helper must notify, not independently remove a
                // visitor before the native consumer can record its history.
                Check(entities.GetBuffer<LocationVisitor>(building, true).Length == 1,
                    "Departure helper mutated native visitor storage before consumption.");
                consumer.Update();
                consumer.GetEventWriter(out var departure);
                departure.Complete();
                Check(entities.GetBuffer<LocationVisitor>(building, true).Length == 0,
                    "Actual native LocationVisitorSystem did not release visitor capacity.");
                Check(!entities.IsComponentEnabled<CurrentVisit>(citizen),
                    "Actual native LocationVisitorSystem did not disable CurrentVisit.");
                var history = entities.GetBuffer<LocationVisitorHistory>(building, true);
                Check(history.Length == 1 && history[0].m_Visitor == citizen,
                    "Actual native visitor departure was not recorded exactly once.");

                // Replay a duplicate raw notification through the real native
                // queue. This must not add a second completed visit to history.
                queue = consumer.GetEventWriter(out previousConsumer);
                previousConsumer.Complete();
                queue.Enqueue(new VisitorLeftEvent { m_Citizen = citizen, m_Building = building });
                consumer.Update();
                consumer.GetEventWriter(out departure);
                departure.Complete();
                Check(entities.GetBuffer<LocationVisitorHistory>(building, true).Length == 1,
                    "Duplicate native departure inflated completed-visit history.");
            }
            finally
            {
                // LocationVisitorSystem owns its NativeQueue. Completing and
                // disposing this isolated World releases that queue and all jobs.
                try { world.EntityManager.CompleteAllTrackedJobs(); }
                finally { world.Dispose(); }
            }
        }

        [Test]
        private void ActualPackedLeisureAndCompletedSocialRewardsPreserveBothDimensions()
        {
            Citizen citizen = default;
            citizen.SetLeisureQuality(8);
            citizen.SetLeisureCounter(10);
            Check(citizen.GetLeisureWellbeing() == 80,
                "Installed Citizen leisure packing does not match the migrated contract.");
            int gain = LeisureCompatibility.RewardSocial(ref citizen, 24);
            Check(gain == 1 && citizen.GetLeisureCounter() == 11,
                "Completed social visit did not convert its old-scale reward to one counter unit.");
            Check(citizen.GetLeisureQuality() >= 8 && citizen.GetLeisureQuality() <= 12,
                "Social reward destroyed packed quality instead of blending companionship quality.");
            citizen.SetLeisureCounter(15);
            int quality = citizen.GetLeisureQuality();
            Check(LeisureCompatibility.RewardSocial(ref citizen, 48) == 0 &&
                citizen.GetLeisureCounter() == 15 && citizen.GetLeisureQuality() == quality,
                "Saturated social reward changed the packed counter or quality.");
            citizen.SetLeisureCounter(1000);
            Check(citizen.GetLeisureCounter() == 15 && citizen.GetLeisureQuality() == quality,
                "Installed counter clamp damaged packed leisure quality.");
            citizen.SetLeisureQuality(1000);
            Check(citizen.GetLeisureCounter() == 15 && citizen.GetLeisureQuality() == 15 &&
                citizen.GetLeisureWellbeing() == 225,
                "Installed quality clamp damaged packed counter or wellbeing.");
        }

        [Test]
        private void RoundDeadlineStopsDeferringActualWorkAndSchoolAtTheBoundary()
        {
            var world = new World("RT obligation deadline isolated regression");
            try
            {
                var lookups = world.GetOrCreateSystemManaged<LeisureMigrationLookupSystem>();
                EntityManager entities = world.EntityManager;
                Entity visitorState = entities.CreateEntity(typeof(LeisureState));
                Entity citizen = entities.CreateEntity(typeof(Leisure), typeof(AreaVisitor));
                var budget = LeisureCompatibility.BeforeNextObligation(1000u, 0.25f, 262144);
                entities.SetComponentData(citizen, budget);
                entities.SetComponentData(citizen, new AreaVisitor { m_VisitorEntity = visitorState });
                entities.SetComponentEnabled<AreaVisitor>(citizen, true);
                Check(budget.m_LastPossibleFrame == 66536u &&
                    budget.m_LastPossibleFrameSkippingWork == budget.m_LastPossibleFrame,
                    "RT round budget granted a later work-skipping deadline.");
                Check(lookups.MayContinueRound(citizen, 66535u),
                    "Actual native round predicate rejected a valid round before its obligation.");
                Check(!lookups.MayContinueRound(citizen, 66536u) && !lookups.MayContinueRound(citizen, 66537u),
                    "Expired actual district round still suppresses work/school dispatch.");
                entities.SetComponentEnabled<AreaVisitor>(citizen, false);
                Check(!lookups.MayContinueRound(citizen, 66535u),
                    "Disabled actual visitor state falsely suppressed a scheduled obligation.");
            }
            finally
            {
                try { world.EntityManager.CompleteAllTrackedJobs(); }
                finally { world.Dispose(); }
            }
        }

        [Test]
        private void EventCapacityReliefIsWindowedAndNeverChangesPhysicalRideLimits()
        {
            var specialEvent = new SpecialEventData
            { day = 10, start_time = 23f / 24f, duration = 2f / 24f };
            Check(SpecialEventAttendancePolicy.IsActive(in specialEvent, 11, 0.5f / 24f),
                "Overnight event lost its attendance window after midnight.");
            Check(!SpecialEventAttendancePolicy.IsActive(in specialEvent, 12, 0.5f / 24f),
                "Old event incorrectly remained active another day.");
            var scaled = SpecialEventAttendancePolicy.EvaluateCapacity(true, false, false, 4f, 2f, 3f, 1f);
            Check(!scaled.Reject && scaled.ApplyOccupancyPenalties && scaled.Occupancy == 0.5f,
                "Event-only capacity scaling did not retain adjusted occupancy behavior.");
            var outsideEvent = SpecialEventAttendancePolicy.EvaluateCapacity(false, false, true, 4f, 2f, 3f, 1f);
            Check(outsideEvent.Reject && outsideEvent.Occupancy == 2f,
                "Event capacity relief leaked into ordinary venue operation.");
            var ride = SpecialEventAttendancePolicy.EvaluateCapacity(true, true, true, 4f, 2f, 3f, 1f);
            Check(ride.Reject && ride.Occupancy == 2f && ride.ApplyOccupancyPenalties,
                "Event capacity relief bypassed a physical amusement ride's native limit.");
            var ignored = SpecialEventAttendancePolicy.EvaluateCapacity(true, false, true, 4f, 2f, 3f, 1f);
            Check(!ignored.Reject && !ignored.ApplyOccupancyPenalties,
                "Explicit active-event nonride capacity relief did not apply.");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    [DisableAutoCreation]
    internal sealed partial class LeisureMigrationLookupSystem : SystemBase
    {
        protected override void OnUpdate() { }

        internal void RegisterArrival(Entity citizen, Entity building, uint frame)
        {
            var visitors = GetBufferLookup<LocationVisitor>();
            var counters = GetComponentLookup<ParkVisitorCounter>();
            var visits = GetComponentLookup<CurrentVisit>();
            LocationVisitLifecycle.RegisterArrival(citizen, building, frame, ref visitors, ref counters, ref visits);
        }

        internal void NotifyLeaving(Entity citizen, Unity.Collections.NativeQueue<VisitorLeftEvent>.ParallelWriter queue)
        {
            var visits = GetComponentLookup<CurrentVisit>(true);
            var buildings = GetComponentLookup<CurrentBuilding>(true);
            LocationVisitLifecycle.NotifyLeaving(citizen, ref visits, ref buildings, queue);
        }

        internal bool MayContinueRound(Entity citizen, uint frame)
        {
            var leisure = GetComponentLookup<Leisure>(true);
            var visitors = GetComponentLookup<AreaVisitor>(true);
            var states = GetComponentLookup<LeisureState>(true);
            return LocationVisitLifecycle.MayContinueRoundBeforeObligation(citizen, frame,
                ref leisure, ref visitors, ref states);
        }
    }
}
#endif
