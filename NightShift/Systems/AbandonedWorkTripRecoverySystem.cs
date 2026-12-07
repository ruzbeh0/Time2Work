#if RT_ABANDONED_WORK_RECOVERY
using System;
using System.Collections.Generic;
using Colossal.Logging;
using Game;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Companies;
using Game.Creatures;
using Game.Pathfind;
using Game.Tools;
using Time2Work.Components;
using Time2Work.Utils;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Purpose = Game.Citizens.Purpose;

namespace Time2Work.Systems
{
    [DisableAutoCreation]
    public partial class AbandonedWorkTripRecoverySystem : GameSystemBase
    {
#if RT_WORK_PROBES
        private static readonly ILog Log = LogManager.GetLogger("Time2Work.AbandonedWorkRecovery").SetShowsErrorsInUI(false);
        private WorkJourneyProbeSystem m_Journeys;
        private long m_LastReport = -1;
        private int m_MeasuredPasses;
        private double m_TotalMilliseconds, m_MaxMilliseconds;
#endif
        private EntityQuery m_Candidates, m_Clock;
        private Time2WorkTimeSystem m_Time;
        private Game.Simulation.SimulationSystem m_Simulation;
        private readonly StaleLeisureWorkTracker m_Tracker = new StaleLeisureWorkTracker();
        // Retain the tested follow-up capacity gate in quiet builds too.
        // These bounded records affect admission; logging must not widen it.
        private readonly StaleLeisureRecoveryFollowup m_Followups = new StaleLeisureRecoveryFollowup();
        private long m_LastSlot = -1;

        private struct Candidate
        {
            internal Entity Citizen, Building, Employer, Workplace;
            internal CitizenSchedule Schedule;
            internal StaleLeisureWorkTracker.Identity Identity;
        }
        protected override void OnCreate()
        {
            base.OnCreate();
            m_Time = World.GetOrCreateSystemManaged<Time2WorkTimeSystem>();
            m_Simulation = World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>();
#if RT_WORK_PROBES
            Log.effectivenessLevel = Level.Info;
            m_Journeys = World.GetOrCreateSystemManaged<WorkJourneyProbeSystem>();
#endif
            m_Clock = GetEntityQuery(ComponentType.ReadOnly<TimeData>());
            m_Candidates = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<Worker>(), ComponentType.ReadOnly<CitizenSchedule>(),
                    ComponentType.ReadOnly<CurrentBuilding>(), ComponentType.ReadOnly<TravelPurpose>(), ComponentType.ReadOnly<TripNeeded>(),
                    ComponentType.ReadOnly<HouseholdMember>(), ComponentType.ReadOnly<Game.Simulation.UpdateFrame>() },
                None = new[] { ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>() }
            });
#if RT_WORK_PROBES
            Log.Info("Abandoned GoingToWork recovery enabled: two stable five-minute observations; at most4removals/pass,32followups. Existing initial departure gate and lunch veto retained. No actor/path/queue/arrival/active visit/protected activity may be present. Only stale TravelPurpose is removed; all decisions/logs are managed, outside Burst. Journey source16 identifies recovered cases.");
#endif
        }
        public override int GetUpdateInterval(SystemUpdatePhase phase) => 128;
        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        { base.OnGamePreload(purpose, mode); Reset("city-load"); }
        protected override void OnDestroy() { Reset("session-end"); base.OnDestroy(); }
        private void Reset(string reason)
        {
#if RT_WORK_PROBES
            foreach (var entry in m_Followups.Entries) if (entry != null) Report(entry, reason);
            m_LastReport = -1;
            m_MeasuredPasses=0; m_TotalMilliseconds=m_MaxMilliseconds=0;
#endif
            m_Followups.Reset(); m_Tracker.Reset(); m_LastSlot = -1;
        }
        private Readers AcquireReaders() => new Readers {
            Citizens=GetComponentLookup<Citizen>(true), Workers=GetComponentLookup<Worker>(true), Schedules=GetComponentLookup<CitizenSchedule>(true),
            Buildings=GetComponentLookup<Building>(true), Locations=GetComponentLookup<CurrentBuilding>(true), Purposes=GetComponentLookup<TravelPurpose>(true),
            Renters=GetComponentLookup<PropertyRenter>(true), Providers=GetComponentLookup<WorkProvider>(true), Households=GetComponentLookup<HouseholdMember>(true),
            Transports=GetComponentLookup<CurrentTransport>(true), Cars=GetComponentLookup<CarKeeper>(true), Targets=GetComponentLookup<Target>(true),
            Paths=GetComponentLookup<PathOwner>(true), Information=GetComponentLookup<PathInformation>(true), PathUpdates=GetComponentLookup<PathfindUpdated>(true),
            Arrivals=GetComponentLookup<Arrived>(true), Visits=GetComponentLookup<CurrentVisit>(true), Areas=GetComponentLookup<AreaVisitor>(true),
            Leisures=GetComponentLookup<Leisure>(true), Shoppers=GetComponentLookup<Shopper>(true), Hospitals=GetComponentLookup<HospitalStay>(true),
            Health=GetComponentLookup<HealthProblem>(true), Buyers=GetComponentLookup<ResourceBuyer>(true), Meetings=GetComponentLookup<AttendingMeeting>(true),
            Activities=GetComponentLookup<EngagedInActivity>(true), Social=GetComponentLookup<SocialTripData>(true), Opportunities=GetComponentLookup<SocialLeisureOpportunity>(true),
            Groups=GetComponentLookup<GroupMember>(true), Vehicles=GetComponentLookup<CurrentVehicle>(true), Diverts=GetComponentLookup<Divert>(true),
            Events=GetComponentLookup<SpecialEventData>(true), Moving=GetComponentLookup<Game.Agents.MovingAway>(true),
            Deleted=GetComponentLookup<Deleted>(true), Temp=GetComponentLookup<Temp>(true), Destroyed=GetComponentLookup<Destroyed>(true),
            Trips=GetBufferLookup<TripNeeded>(true), Elements=GetBufferLookup<PathElement>(true), Creatures=GetBufferLookup<GroupCreature>(true)
        };
        protected override void OnUpdate()
        {
            if (!WeekSystem.initialized || Mod.m_Setting == null) return;
            DateTime now = m_Time.GetCurrentDateTime(); long slot = now.Ticks / TimeSpan.FromMinutes(5).Ticks;
            if (slot == m_LastSlot) return;
            if (slot < m_LastSlot) Reset("clock-rewind");
            m_LastSlot = slot; m_Tracker.Begin(now.Ticks);
#if RT_WORK_PROBES
            long started=System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            var readers = AcquireReaders();
            Dependency.Complete(); m_Candidates.CompleteDependency(); m_Clock.CompleteDependency();
            ObserveFollowups(now, ref readers);
            if (m_Clock.CalculateEntityCount() != 1) return;
            int day = WorkAttendanceTracker.WorkdayScheduleDay(Time2WorkTimeSystem.GetDay(m_Simulation.frameIndex,
                m_Clock.GetSingleton<TimeData>(), Time2WorkTimeSystem.kTicksPerDay), now.Hour);
            var ready = new List<Candidate>(AbandonedWorkTripPolicy.BatchCapacity);
            int examined = 0, eligible = 0, free = 0;
            foreach (var entry in m_Followups.Entries) if (entry == null) free++;
            using (var citizens = m_Candidates.ToEntityArray(Allocator.Temp))
            {
                foreach (var citizen in citizens)
                {
                    if (readers.Purposes[citizen].m_Purpose != Purpose.GoingToWork) continue;
                    examined++;
                    if (!TryCandidate(citizen, day, m_Time.normalizedTime, ref readers, out var candidate)) continue;
                    eligible++;
                    if (ready.Count >= AbandonedWorkTripPolicy.BatchCapacity || ready.Count >= free) continue;
                    if (m_Tracker.Observe(in candidate.Identity)) ready.Add(candidate);
                }
            }
            // Same immediate batch-removal precedent as the tested leisure
            // recovery. Revalidate/dispose views before the structural boundary.
            using (var batch = new NativeList<Entity>(ready.Count, Allocator.Temp))
            {
                for (int i = ready.Count - 1; i >= 0; i--)
                {
                    var prior = ready[i];
                    if (!TryCandidate(prior.Citizen, day, m_Time.normalizedTime, ref readers, out var current) || !prior.Identity.Equals(current.Identity))
                        ready.RemoveAt(i);
                }
                foreach (var candidate in ready) batch.Add(candidate.Citizen);
                if (batch.Length != 0) EntityManager.RemoveComponent<TravelPurpose>(batch.AsArray());
            }
            // No ECS views/lookups are read after structural mutation.
            foreach (var candidate in ready)
            {
                m_Tracker.Commit(in candidate.Identity);
                bool followed = m_Followups.Record(Key(candidate.Citizen), 0, Key(candidate.Building), Key(candidate.Employer), now.Ticks,
                    candidate.Schedule.go_to_work, candidate.Schedule.end_work, Key(candidate.Workplace));
#if RT_WORK_PROBES
                m_Journeys.Track(candidate.Citizen, candidate.Employer, candidate.Schedule, now, 16);
                Log.Info($"Abandoned work recovered {now:yyyy-MM-dd HH:mm}: citizen={candidate.Citizen}, employer={candidate.Employer}, workplace={candidate.Workplace}, building={candidate.Building}, schedule-day={candidate.Schedule.day}, departure={candidate.Schedule.go_to_work:R}, end={candidate.Schedule.end_work:R}, followup-accepted={followed}. Only abandoned GoingToWork intent removed inside the existing initial gate; normal worker processing owns the replacement journey.");
#endif
            }
#if RT_WORK_PROBES
            double milliseconds=(System.Diagnostics.Stopwatch.GetTimestamp()-started)*1000d/System.Diagnostics.Stopwatch.Frequency;
            m_MeasuredPasses++; m_TotalMilliseconds+=milliseconds; m_MaxMilliseconds=Math.Max(m_MaxMilliseconds,milliseconds);
            if (slot / 12 != m_LastReport || ready.Count != 0)
            {
                m_LastReport = slot / 12;
                Log.Info($"Abandoned work recovery pass {now:yyyy-MM-dd HH:mm}: going-to-work-in-buildings={examined}, eligible={eligible}, recovered={ready.Count}, evidence-tracked={m_Tracker.Count}, free-followups-before-pass={free}, measured-passes={m_MeasuredPasses}, mean-pass-ms={m_TotalMilliseconds/m_MeasuredPasses:F3}, max-pass-ms={m_MaxMilliseconds:F3}. Includes dependency waits; not a whole-game performance profile. Eligibility includes the original departure cutoff; incomplete evidence never authorizes a recovery.");
                m_MeasuredPasses=0; m_TotalMilliseconds=m_MaxMilliseconds=0;
            }
#endif
        }
        private bool TryCandidate(Entity citizen, int day, float time, ref Readers r, out Candidate candidate)
        {
            candidate = default;
            if (!r.Valid(citizen) || !r.Purposes.TryGetComponent(citizen, out var purpose) || purpose.m_Purpose != Purpose.GoingToWork ||
                !r.Citizens.TryGetComponent(citizen, out var person) || !r.Workers.TryGetComponent(citizen, out var worker) ||
                !r.Schedules.TryGetComponent(citizen, out var schedule)) return false;
            if ((person.m_State & (CitizenFlags.Tourist | CitizenFlags.Commuter | CitizenFlags.MovingAwayReachOC)) != 0 || schedule.day != day || schedule.dayoff ||
                (schedule.work_from_home && worker.m_Level >= 3) || !WorkScheduleTimePolicy.IsClock(schedule.start_work) ||
                !StaleLeisureWorkPolicy.InitialWindow(time, schedule.go_to_work, schedule.end_work, Time2WorkTimeSystem.kTicksPerDay) ||
                Time2WorkWorkerSystem.IsLunchTime(time, new float2(schedule.start_lunch, schedule.end_lunch))) return false;
            if (!r.Locations.TryGetComponent(citizen, out var location) || !r.Households.TryGetComponent(citizen, out var household) ||
                !r.Cars.HasComponent(citizen) || !r.Trips.TryGetBuffer(citizen, out var trips)) return false;
            Entity building = location.m_CurrentBuilding, employer = worker.m_Workplace;
            Entity workplace = r.Renters.TryGetComponent(employer, out var rented) ? rented.m_Property : employer;
            if (!r.Valid(building) || !r.Valid(employer) || !r.Valid(workplace) || !r.Valid(household.m_Household) ||
                !r.Buildings.HasComponent(building) || !r.Buildings.HasComponent(workplace) || !r.Providers.HasComponent(employer) || building == workplace ||
                r.Moving.HasComponent(household.m_Household) || r.Events.HasComponent(building) || r.Events.HasComponent(employer) || r.Events.HasComponent(workplace)) return false;
            var evidence = new AbandonedWorkTripPolicy.Evidence {
                ActorOrVehicle = (r.Transports.TryGetComponent(citizen, out var transport) && transport.m_CurrentTransport != Entity.Null) ||
                    r.Vehicles.HasComponent(citizen) || r.Groups.HasComponent(citizen) || r.Creatures.HasBuffer(citizen),
                CitizenPath = r.Targets.HasComponent(citizen) || r.Paths.HasComponent(citizen) || r.Information.HasComponent(citizen) ||
                    r.PathUpdates.HasComponent(citizen) || (r.Elements.TryGetBuffer(citizen, out var elements) && elements.Length != 0),
                QueuedTrips = trips.Length,
                ArrivalPending = !r.Arrivals.HasComponent(citizen) || r.Arrivals.IsComponentEnabled(citizen),
                ProtectedActivity = r.Leisures.HasComponent(citizen) || r.Shoppers.HasComponent(citizen) || r.Hospitals.HasComponent(citizen) ||
                    r.Health.HasComponent(citizen) || r.Buyers.HasComponent(citizen) || r.Meetings.HasComponent(citizen) || r.Activities.HasComponent(citizen) ||
                    r.Social.HasComponent(citizen) || r.Opportunities.HasComponent(citizen) || r.Diverts.HasComponent(citizen),
                ActiveVisit = (r.Visits.HasComponent(citizen) && r.Visits.IsComponentEnabled(citizen)) ||
                    (r.Areas.TryGetComponent(citizen, out var area) && (r.Areas.IsComponentEnabled(citizen) || area.m_VisitorEntity != Entity.Null))
            };
            if (!AbandonedWorkTripPolicy.HasNoJourney(in evidence)) return false;
            candidate = new Candidate { Citizen=citizen, Building=building, Employer=employer, Workplace=workplace, Schedule=schedule,
                Identity=new StaleLeisureWorkTracker.Identity(Key(citizen), 0, Key(building), 0, 0, Key(employer), schedule.day, worker.m_Level, (int)worker.m_Shift,
                    schedule.go_to_work, schedule.start_work, schedule.end_work, Key(workplace), schedule.version, schedule.work_type,
                    schedule.start_lunch, schedule.end_lunch, schedule.work_from_home) };
            return true;
        }
        private void ObserveFollowups(DateTime now, ref Readers r)
        {
            m_Followups.AdvanceClock(now.Ticks);
            foreach (var entry in m_Followups.Entries)
            {
                if (entry == null) continue;
                Entity citizen = EntityOf(entry.Citizen), employer = Entity.Null, workplace = Entity.Null, actor = Entity.Null, building = Entity.Null;
                bool available = r.Valid(citizen) && r.Workers.TryGetComponent(citizen, out _);
                var observation = new StaleLeisureRecoveryFollowup.Observation { CitizenAvailable=available };
                if (available)
                {
                    employer=r.Workers[citizen].m_Workplace;
                    workplace=r.Renters.TryGetComponent(employer, out var property)?property.m_Property:employer;
                    actor=r.Transports.TryGetComponent(citizen, out var transport)?transport.m_CurrentTransport:Entity.Null;
                    building=r.Locations.TryGetComponent(citizen, out var location)?location.m_CurrentBuilding:Entity.Null;
                    bool hasPurpose=r.Purposes.TryGetComponent(citizen, out var purpose);
                    Entity target=r.Targets.TryGetComponent(actor, out var goal)?goal.m_Target:Entity.Null;
                    observation.EmployerKey=Key(employer); observation.HasActor=r.Valid(actor); observation.ActorKey=Key(actor);
                    observation.BuildingKey=Key(building); observation.ActorTargetKey=Key(target);
                    observation.ActorTargetMatchesEmployer=target==employer||target==workplace;
                    observation.WorkBound=hasPurpose&&purpose.m_Purpose==Purpose.GoingToWork;
                    observation.WorkingAtResolvedEmployer=hasPurpose&&purpose.m_Purpose==Purpose.Working&&r.Valid(workplace)&&building==workplace;
                    if(r.Trips.TryGetBuffer(citizen, out var queued)) foreach(var trip in queued)
                        if(trip.m_Purpose==Purpose.GoingToWork&&(trip.m_TargetAgent==employer||trip.m_TargetAgent==workplace))
                        {observation.QueuedWorkMatchesEmployer=true;observation.QueuedWorkTargetKey=Key(trip.m_TargetAgent);break;}
                }
#if RT_WORK_PROBES
                long oldActor=entry.LastActor; bool bound=entry.WorkBoundObserved, queuedWork=entry.QueuedWorkObserved;
#endif
                m_Followups.Observe(entry, now.Ticks, in observation);
#if RT_WORK_PROBES
                if(entry.Samples==1||oldActor!=entry.LastActor||bound!=entry.WorkBoundObserved||queuedWork!=entry.QueuedWorkObserved||entry.Finished)
                    Log.Info($"Abandoned work followup {now:yyyy-MM-dd HH:mm}: citizen={citizen}, employer={employer}, workplace={workplace}, actor={actor}, building={building}, samples={entry.Samples}, queued-work-now={observation.QueuedWorkMatchesEmployer}, work-bound-now={observation.WorkBound}, working-exact-now={observation.WorkingAtResolvedEmployer}, sample-gap={entry.SampleGap}. Queue/actor transitions are evidence of a replacement journey, not proof of attendance.");
#endif
                if(entry.Finished){
#if RT_WORK_PROBES
                    Report(entry,"finished");
#endif
                    m_Followups.Release(entry);
                }
            }
        }
#if RT_WORK_PROBES
        private static void Report(StaleLeisureRecoveryFollowup.Entry entry, string reason) => Log.Info(
            $"Abandoned work recovery result: citizen={EntityOf(entry.Citizen)}, recovered={new DateTime(entry.RecoveredTicks):yyyy-MM-dd HH:mm}, reason={reason}, outcome={entry.Outcome}, samples={entry.Samples}, queued-work={entry.QueuedWorkObserved}, work-bound={entry.WorkBoundObserved}, working={entry.WorkingObserved}, expired={entry.Expired}, censored={entry.CensorReason}, gap={entry.SampleGap}.");
#endif
        private static long Key(Entity e) => ((long)e.Version<<32)|(uint)e.Index;
        private static Entity EntityOf(long key) => new Entity { Index=(int)key, Version=(int)(key>>32) };
        private struct Readers
        {
            internal ComponentLookup<Citizen> Citizens; internal ComponentLookup<Worker> Workers; internal ComponentLookup<CitizenSchedule> Schedules;
            internal ComponentLookup<Building> Buildings; internal ComponentLookup<CurrentBuilding> Locations; internal ComponentLookup<TravelPurpose> Purposes;
            internal ComponentLookup<PropertyRenter> Renters; internal ComponentLookup<WorkProvider> Providers; internal ComponentLookup<HouseholdMember> Households;
            internal ComponentLookup<CurrentTransport> Transports; internal ComponentLookup<CarKeeper> Cars; internal ComponentLookup<Target> Targets;
            internal ComponentLookup<PathOwner> Paths; internal ComponentLookup<PathInformation> Information; internal ComponentLookup<PathfindUpdated> PathUpdates;
            internal ComponentLookup<Arrived> Arrivals; internal ComponentLookup<CurrentVisit> Visits; internal ComponentLookup<AreaVisitor> Areas;
            internal ComponentLookup<Leisure> Leisures; internal ComponentLookup<Shopper> Shoppers; internal ComponentLookup<HospitalStay> Hospitals;
            internal ComponentLookup<HealthProblem> Health; internal ComponentLookup<ResourceBuyer> Buyers; internal ComponentLookup<AttendingMeeting> Meetings;
            internal ComponentLookup<EngagedInActivity> Activities; internal ComponentLookup<SocialTripData> Social; internal ComponentLookup<SocialLeisureOpportunity> Opportunities;
            internal ComponentLookup<GroupMember> Groups; internal ComponentLookup<CurrentVehicle> Vehicles; internal ComponentLookup<Divert> Diverts;
            internal ComponentLookup<SpecialEventData> Events; internal ComponentLookup<Game.Agents.MovingAway> Moving;
            internal ComponentLookup<Deleted> Deleted; internal ComponentLookup<Temp> Temp; internal ComponentLookup<Destroyed> Destroyed;
            internal BufferLookup<TripNeeded> Trips; internal BufferLookup<PathElement> Elements; internal BufferLookup<GroupCreature> Creatures;
            internal bool Valid(Entity e) => e!=Entity.Null&&Citizens.EntityExists(e)&&!Deleted.HasComponent(e)&&!Temp.HasComponent(e)&&!Destroyed.HasComponent(e);
        }
    }
}
#endif
