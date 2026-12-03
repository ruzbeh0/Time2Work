using System;
using Game;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Companies;
using Game.Pathfind;
using Game.Tools;
using Time2Work.Components;
using Time2Work.Utils;
using Unity.Collections;
using Unity.Entities;

namespace Time2Work.Systems
{
    // A managed recovery pass. Existing Burst jobs and read-only diagnostics
    // retain their layouts and responsibilities.
    public partial class OrphanLeisureRecoverySystem : GameSystemBase
    {
        private EntityQuery m_Candidates;
        private Time2WorkTimeSystem m_Time;
        private OrphanLeisureTracker m_Tracker;
        private RecoveryFollowupTracker m_Followups;
        internal RecoveryFollowupTracker Followups => m_Followups;
        private long m_LastHour = -1;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Time = World.GetOrCreateSystemManaged<Time2WorkTimeSystem>();
            m_Tracker = new OrphanLeisureTracker();
#if DEBUG
            m_Followups = new RecoveryFollowupTracker();
#else
            m_Followups = null;
#endif
            m_Candidates = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<TravelPurpose>(),
                    ComponentType.ReadOnly<CurrentBuilding>(), ComponentType.ReadOnly<TripNeeded>(),
                    ComponentType.ReadOnly<HouseholdMember>() },
                None = new[] { ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>(),
                    ComponentType.Exclude<CurrentTransport>(), ComponentType.Exclude<Leisure>(),
                    ComponentType.Exclude<Shopper>(), ComponentType.Exclude<SocialTripData>(),
                    ComponentType.Exclude<SocialLeisureOpportunity>(), ComponentType.Exclude<AttendingMeeting>(),
                    ComponentType.Exclude<EngagedInActivity>(), ComponentType.Exclude<ResourceBuyer>(),
                    ComponentType.Exclude<HealthProblem>(), ComponentType.Exclude<HospitalStay>(),
                    ComponentType.Exclude<Target>(), ComponentType.Exclude<PathOwner>(),
                    ComponentType.Exclude<PathInformation>(), ComponentType.Exclude<PathElement>(),
                    ComponentType.Exclude<PathfindUpdated>() }
            });
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Tracker.Reset();
            m_Followups?.Reset();
            m_LastHour = -1;
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 512;

        protected override void OnUpdate()
        {
            if (!WeekSystem.initialized || Mod.m_Setting == null) return;
            DateTime now = m_Time.GetCurrentDateTime();
            long hour = now.Ticks / TimeSpan.TicksPerHour;
            if (hour == m_LastHour) return;
            m_LastHour = hour;
            m_Tracker.BeginSample(now.Ticks);
#if DEBUG
            if (m_Followups.AdvanceClock(now.Ticks))
                Mod.log.Info("Recovery follow-up sample reset after simulation clock rewind.");
#endif

            // Register every optional reader before completing producer jobs.
            var buildings = GetComponentLookup<Building>(true);
            var deleted = GetComponentLookup<Deleted>(true);
            var temporary = GetComponentLookup<Temp>(true);
            var destroyed = GetComponentLookup<Destroyed>(true);
            var visits = GetComponentLookup<CurrentVisit>(true);
            var areas = GetComponentLookup<AreaVisitor>(true);
            var arrivals = GetComponentLookup<Arrived>(true);
            var events = GetComponentLookup<SpecialEventData>(true);
            var moving = GetComponentLookup<Game.Agents.MovingAway>(true);
            var entityType = GetEntityTypeHandle();
            var citizenType = GetComponentTypeHandle<Citizen>(true);
            var purposeType = GetComponentTypeHandle<TravelPurpose>(true);
            var locationType = GetComponentTypeHandle<CurrentBuilding>(true);
            var householdType = GetComponentTypeHandle<HouseholdMember>(true);
            var tripType = GetBufferTypeHandle<TripNeeded>(true);
            Dependency.Complete();
            m_Candidates.CompleteDependency();

#if DEBUG
            int eligible = 0, protectedState = 0;
            string[] examples = new string[3];
            int exampleCount = 0;
            var recoveredWorkers = new System.Collections.Generic.List<long>(OrphanLeisureTracker.Capacity);
#endif
            var ready = new NativeList<Entity>(OrphanLeisureTracker.Capacity, Allocator.Temp);
            try
            {
                // Dispose all ECS chunk views before the structural batch below.
                using (var chunks = m_Candidates.ToArchetypeChunkArray(Allocator.Temp))
                {
                    foreach (var chunk in chunks)
                    {
#if DEBUG
                        bool hasWorker = chunk.Has<Worker>();
#endif
                        var entities = chunk.GetNativeArray(entityType);
                        var citizens = chunk.GetNativeArray(ref citizenType);
                        var purposes = chunk.GetNativeArray(ref purposeType);
                        var locations = chunk.GetNativeArray(ref locationType);
                        var households = chunk.GetNativeArray(ref householdType);
                        var trips = chunk.GetBufferAccessor(ref tripType);
                        for (int i = 0; i < chunk.Count; i++)
                        {
                            if (purposes[i].m_Purpose != Game.Citizens.Purpose.Leisure ||
                                (citizens[i].m_State & (CitizenFlags.Tourist | CitizenFlags.Commuter | CitizenFlags.MovingAwayReachOC)) != 0)
                                continue;
                            Entity citizen = entities[i], building = locations[i].m_CurrentBuilding;
                            bool valid = building != Entity.Null && EntityManager.Exists(building) && buildings.HasComponent(building) &&
                                !deleted.HasComponent(building) && !temporary.HasComponent(building) && !destroyed.HasComponent(building);
                            bool activeVisit = visits.HasComponent(citizen) && visits.IsComponentEnabled(citizen);
                            bool activeArea = areas.HasComponent(citizen) && areas.IsComponentEnabled(citizen);
                            bool arrived = arrivals.HasComponent(citizen) && arrivals.IsComponentEnabled(citizen);
                            if (!OrphanLeisurePolicy.CanRecover(valid, trips[i].Length, activeVisit, activeArea, arrived,
                                events.HasComponent(building), moving.HasComponent(households[i].m_Household)))
                            {
#if DEBUG
                                protectedState++;
#endif
                                continue;
                            }
#if DEBUG
                            eligible++;
#endif
                            if (!m_Tracker.Observe(Key(citizen), Key(building))) continue;
                            ready.Add(citizen);
#if DEBUG
                            if (hasWorker) recoveredWorkers.Add(Key(citizen));
                            if (exampleCount < examples.Length)
                                examples[exampleCount++] = $"citizen={citizen} building={building}";
#endif
                        }
                    }
                }

                // Synchronous managed structural change, as in HospitalStaySystem.
                // No cached lookup/chunk view is read afterward. Later queued
                // activity commands remain free to create a fresh purpose.
                if (ready.Length != 0) EntityManager.RemoveComponent<TravelPurpose>(ready.AsArray());
#if DEBUG
                int followupAccepted = 0;
                foreach (long citizen in recoveredWorkers)
                    if (m_Followups.Record(citizen, now.Ticks)) followupAccepted++;
                Mod.log.Info($"Orphan leisure recovery {now:yyyy-MM-dd HH:mm}: eligible={eligible}, protected-context={protectedState}, " +
                    $"tracked={m_Tracker.Count}, recovered={ready.Length}, capacity={OrphanLeisureTracker.Capacity}, worker-recoveries={recoveredWorkers.Count}, follow-up-records-accepted={followupAccepted}. " +
                    "Recovery requires consecutive hourly observations at the same building spanning at least one hour; no actor/activity/queued trip is cancelled.");
                for (int i = 0; i < exampleCount; i++)
                    Mod.log.Info($"Orphan leisure recovered {now:yyyy-MM-dd HH:mm}: {examples[i]}; removed stale Leisure purpose only.");
#endif
            }
            finally { ready.Dispose(); }
        }

        private static long Key(Entity entity) => ((long)entity.Version << 32) | (uint)entity.Index;

        protected override void OnDestroy()
        {
            m_Tracker?.Reset();
            m_Followups?.Reset();
            base.OnDestroy();
        }
    }
}
