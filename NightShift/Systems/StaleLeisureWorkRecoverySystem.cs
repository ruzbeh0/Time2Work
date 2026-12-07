#if RT_STALE_LEISURE_RECOVERY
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
    // Opt-in managed recovery. Native jobs, worker gates, arrivals and visitor
    // accounting remain untouched. The only gameplay write removes stale intent.
    [DisableAutoCreation]
    public partial class StaleLeisureWorkRecoverySystem : GameSystemBase
    {
        private EntityQuery m_Candidates, m_Clock;
        private Time2WorkTimeSystem m_Time;
        private Game.Simulation.SimulationSystem m_Simulation;
        private readonly StaleLeisureWorkTracker m_Tracker = new StaleLeisureWorkTracker();
        private long m_LastSlot = -1;
#if RT_WORK_PROBES
        private static readonly ILog Log = LogManager.GetLogger("Time2Work.StaleLeisureRecovery").SetShowsErrorsInUI(false);
        private readonly StaleLeisureRecoveryFollowup m_Followups = new StaleLeisureRecoveryFollowup();
        private WorkJourneyProbeSystem m_Journeys;
#endif
        private struct Candidate
        {
            internal Entity Citizen, Actor, Building, Employer;
            internal CitizenSchedule Schedule;
            internal StaleLeisureWorkTracker.Identity Identity;
        }
        protected override void OnCreate()
        {
            base.OnCreate();
            m_Time = World.GetOrCreateSystemManaged<Time2WorkTimeSystem>();
            m_Simulation = World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>();
            m_Clock = GetEntityQuery(ComponentType.ReadOnly<TimeData>());
            m_Candidates = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Worker>(), ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<CitizenSchedule>(),
                    ComponentType.ReadOnly<CurrentBuilding>(), ComponentType.ReadOnly<TripNeeded>(), ComponentType.ReadOnly<CurrentTransport>(),
                    ComponentType.ReadOnly<HouseholdMember>(), ComponentType.ReadOnly<TravelPurpose>(), ComponentType.ReadOnly<Game.Simulation.UpdateFrame>() },
                None = new[] { ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>() }
            });
#if RT_WORK_PROBES
            m_Journeys=World.GetOrCreateSystemManaged<WorkJourneyProbeSystem>();
            Log.effectivenessLevel = Level.Info;
            Log.Info("Guarded stale-leisure recovery enabled: two consecutive five-minute eligible observations, <=32 removals/pass, <=128 tracked. Only stale Leisure purpose is removed inside the existing initial work gate; native worker/trip/actor/visitor behavior is retained.");
#endif
        }
        public override int GetUpdateInterval(SystemUpdatePhase phase) => 128;
        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        { base.OnGamePreload(purpose, mode); Reset("city-load"); }
        private void Reset(string reason)
        {
            m_LastSlot = -1; m_Tracker.Reset();
#if RT_WORK_PROBES
            foreach(var entry in m_Followups.Entries) if(entry != null) Report(entry, reason);
            m_Followups.Reset();
#endif
        }
        protected override void OnDestroy() { Reset("session-end"); base.OnDestroy(); }
        private Readers AcquireReaders() => new Readers {
            Citizens=GetComponentLookup<Citizen>(true), Workers=GetComponentLookup<Worker>(true), Schedules=GetComponentLookup<CitizenSchedule>(true),
            Purposes=GetComponentLookup<TravelPurpose>(true), Locations=GetComponentLookup<CurrentBuilding>(true), Transports=GetComponentLookup<CurrentTransport>(true),
            Households=GetComponentLookup<HouseholdMember>(true), Renters=GetComponentLookup<PropertyRenter>(true), Buildings=GetComponentLookup<Building>(true),
            Providers=GetComponentLookup<WorkProvider>(true), Residents=GetComponentLookup<Resident>(true), Lanes=GetComponentLookup<HumanCurrentLane>(true),
            Targets=GetComponentLookup<Target>(true), Paths=GetComponentLookup<PathOwner>(true), Diverts=GetComponentLookup<Divert>(true),
            Arrivals=GetComponentLookup<Arrived>(true), Areas=GetComponentLookup<AreaVisitor>(true), Visits=GetComponentLookup<CurrentVisit>(true),
            Groups=GetComponentLookup<GroupMember>(true), Vehicles=GetComponentLookup<CurrentVehicle>(true),
            Deleted=GetComponentLookup<Deleted>(true), Temp=GetComponentLookup<Temp>(true), Destroyed=GetComponentLookup<Destroyed>(true),
            Moving=GetComponentLookup<Game.Agents.MovingAway>(true), Events=GetComponentLookup<SpecialEventData>(true),
            Trips=GetBufferLookup<TripNeeded>(true), GroupCreatures=GetBufferLookup<GroupCreature>(true),
            Leisures=GetComponentLookup<Leisure>(true),Shoppers=GetComponentLookup<Shopper>(true),Hospitals=GetComponentLookup<HospitalStay>(true),
            Health=GetComponentLookup<HealthProblem>(true),Buyers=GetComponentLookup<ResourceBuyer>(true),Social=GetComponentLookup<SocialTripData>(true),
            Opportunities=GetComponentLookup<SocialLeisureOpportunity>(true),Meetings=GetComponentLookup<AttendingMeeting>(true),
            Activities=GetComponentLookup<EngagedInActivity>(true),PathUpdates=GetComponentLookup<PathfindUpdated>(true),Cars=GetComponentLookup<CarKeeper>(true)
        };
        protected override void OnUpdate()
        {
            if (!WeekSystem.initialized || Mod.m_Setting == null) return;
            DateTime now=m_Time.GetCurrentDateTime(); long slot=now.Ticks/TimeSpan.FromMinutes(5).Ticks;
            if(slot==m_LastSlot)return;
            if(slot<m_LastSlot)Reset("clock-rewind");
            m_LastSlot=slot; m_Tracker.Begin(now.Ticks);
            var r=AcquireReaders();
#if RT_WORK_PROBES
            var diagnosticReaders=AcquireDiagnosticReaders();
#endif
            Dependency.Complete(); m_Candidates.CompleteDependency(); m_Clock.CompleteDependency();
#if RT_WORK_PROBES
            ObserveFollowups(now,ref r,ref diagnosticReaders);
#endif
            if(m_Clock.CalculateEntityCount()!=1)return;
            int day=WorkAttendanceTracker.WorkdayScheduleDay(Time2WorkTimeSystem.GetDay(m_Simulation.frameIndex,m_Clock.GetSingleton<TimeData>(),Time2WorkTimeSystem.kTicksPerDay),now.Hour);
            var ready=new List<Candidate>(StaleLeisureWorkPolicy.BatchCapacity);
            var reasons=new int[20]; int examined=0;
            using(var entities=m_Candidates.ToEntityArray(Allocator.Temp))
            {
                foreach(var citizen in entities)
                {
                    if(r.Purposes[citizen].m_Purpose!=Purpose.Leisure)continue;
                    examined++;
                    if(!TryCandidate(citizen,day,m_Time.normalizedTime,ref r,out var candidate,out int reason))
                    { reasons[reason]++; continue; }
                    if(ready.Count>=StaleLeisureWorkPolicy.BatchCapacity) { reasons[19]++;continue; }
                    if(!m_Tracker.Observe(in candidate.Identity)){reasons[18]++;continue;}
                    ready.Add(candidate);
                }
            }
            // Revalidate before the structural boundary, while all lookups are
            // valid. Snapshots/buffers are disposed before RemoveComponent.
            using(var batch=new NativeList<Entity>(ready.Count,Allocator.Temp))
            {
                for(int i=ready.Count-1;i>=0;i--)
                {
                    var old=ready[i];
                    if(!TryCandidate(old.Citizen,day,m_Time.normalizedTime,ref r,out var current,out _) || !old.Identity.Equals(current.Identity))
                    { ready.RemoveAt(i);continue; }
                }
                foreach(var candidate in ready)batch.Add(candidate.Citizen);
                if(batch.Length!=0)EntityManager.RemoveComponent<TravelPurpose>(batch.AsArray());
            }
            // Managed records/logs only after structural change: no cached ECS
            // lookup, query snapshot or component/buffer view is touched below.
            foreach(var candidate in ready)
            {
                m_Tracker.Commit(in candidate.Identity);
#if RT_WORK_PROBES
                bool followed=m_Followups.Record(Key(candidate.Citizen),Key(candidate.Actor),Key(candidate.Building),Key(candidate.Employer),now.Ticks,candidate.Schedule.go_to_work,candidate.Schedule.end_work,candidate.Identity.Workplace);
                m_Journeys.Track(candidate.Citizen,candidate.Employer,candidate.Schedule,now,8);
                Log.Info($"Stale leisure recovered {now:yyyy-MM-dd HH:mm}: citizen={candidate.Citizen}, actor={candidate.Actor}, building={candidate.Building}, employer={candidate.Employer}, departure={candidate.Schedule.go_to_work:R}, end={candidate.Schedule.end_work:R}, followup-accepted={followed}. Removed only TravelPurpose.Leisure; no trip, arrival, actor, transport or visitor state was written.");
#endif
            }
#if RT_WORK_PROBES
            Log.Info($"Stale leisure recovery pass {now:yyyy-MM-dd HH:mm}: candidates={examined}, recovered={ready.Count}, tracked={m_Tracker.Count}, schedule-or-gate={reasons[1]}, invalid-location-employer={reasons[2]}, queued-trip={reasons[3]}, arrival-actor={reasons[4]}, protected-actor={reasons[5]}, active-visitor={reasons[6]}, path-or-lane={reasons[7]}, event-or-moving={reasons[8]}, leisure={reasons[9]}, shopper={reasons[10]}, hospital={reasons[11]}, health={reasons[12]}, buyer={reasons[13]}, social={reasons[14]}, meeting={reasons[15]}, engaged={reasons[16]}, citizen-path={reasons[17]}, waiting-stability-or-capacity={reasons[18]}, batch-full={reasons[19]}. Skip reasons are exclusive first matches, not totals of every overlapping context.");
#endif
        }
        private bool TryCandidate(Entity citizen,int expectedDay,float time,ref Readers r,out Candidate result,out int reason)
        {
            result=default;reason=1;
            if(r.Purposes[citizen].m_Purpose!=Purpose.Leisure)return false;
            reason=9;if(r.Leisures.HasComponent(citizen))return false;
            reason=10;if(r.Shoppers.HasComponent(citizen))return false;
            reason=11;if(r.Hospitals.HasComponent(citizen))return false;
            reason=12;if(r.Health.HasComponent(citizen))return false;
            reason=13;if(r.Buyers.HasComponent(citizen))return false;
            reason=14;if(r.Social.HasComponent(citizen)||r.Opportunities.HasComponent(citizen))return false;
            reason=15;if(r.Meetings.HasComponent(citizen))return false;
            reason=16;if(r.Activities.HasComponent(citizen))return false;
            reason=17;if(r.Targets.HasComponent(citizen)||r.Paths.HasComponent(citizen)||r.PathUpdates.HasComponent(citizen))return false;
            reason=1;
            var person=r.Citizens[citizen];var worker=r.Workers[citizen];var schedule=r.Schedules[citizen];
            if((person.m_State&(CitizenFlags.Tourist|CitizenFlags.Commuter|CitizenFlags.MovingAwayReachOC))!=0 || schedule.day!=expectedDay || schedule.dayoff ||
                (schedule.work_from_home&&worker.m_Level>=3) || !WorkScheduleTimePolicy.IsClock(schedule.start_work) ||
                !StaleLeisureWorkPolicy.InitialWindow(time,schedule.go_to_work,schedule.end_work,Time2WorkTimeSystem.kTicksPerDay) ||
                Time2WorkWorkerSystem.IsLunchTime(time,new float2(schedule.start_lunch,schedule.end_lunch)))return false;
            Entity building=r.Locations[citizen].m_CurrentBuilding;
            Entity employer=worker.m_Workplace;
            Entity workplace=r.Renters.TryGetComponent(employer,out var rented)?rented.m_Property:employer;
            reason=2;
            if(!r.Valid(building)||!r.Valid(employer)||!r.Valid(workplace)||!r.Buildings.HasComponent(building)||!r.Buildings.HasComponent(workplace)||
                !r.Providers.HasComponent(employer)||workplace==building)return false;
            reason=3;if(r.Trips[citizen].Length!=0)return false;
            Entity actor=r.Transports[citizen].m_CurrentTransport;
            reason=4;
            if(!r.Cars.HasComponent(citizen)||!r.Valid(actor)||!r.Residents.TryGetComponent(actor,out var resident)||resident.m_Citizen!=citizen||
                (resident.m_Flags&(ResidentFlags.Arrived|ResidentFlags.Hangaround))!=(ResidentFlags.Arrived|ResidentFlags.Hangaround)||
                !r.Arrivals.HasComponent(citizen)||r.Arrivals.IsComponentEnabled(citizen)||!r.Targets.TryGetComponent(actor,out var target))return false;
            Entity resolvedTarget=r.Renters.TryGetComponent(target.m_Target,out var targetRenter)?targetRenter.m_Property:target.m_Target;
            if(!r.Valid(target.m_Target)||resolvedTarget!=building||target.m_Target==employer||target.m_Target==workplace)return false;
            reason=5;
            if((resident.m_Flags&(ResidentFlags.CannotIgnore|ResidentFlags.InVehicle|ResidentFlags.Disembarking|ResidentFlags.WaitingTransport|ResidentFlags.DummyTraffic))!=0||r.Diverts.HasComponent(actor)||r.Groups.HasComponent(actor)||r.Vehicles.HasComponent(actor)||
                r.GroupCreatures.HasBuffer(actor))return false;
            reason=6;
            if((r.Visits.HasComponent(citizen)&&r.Visits.IsComponentEnabled(citizen))||
                (r.Areas.TryGetComponent(citizen,out var area)&&(r.Areas.IsComponentEnabled(citizen)||area.m_VisitorEntity!=Entity.Null)))return false;
            reason=7;
            if(!r.Paths.TryGetComponent(actor,out var path)||path.m_State!=0||path.m_ElementIndex<0||!r.Lanes.TryGetComponent(actor,out var lane)||!r.Valid(lane.m_Lane)||lane.m_QueueEntity!=Entity.Null||
                (lane.m_Flags&(CreatureLaneFlags.Obsolete|CreatureLaneFlags.Stuck|CreatureLaneFlags.Transport|CreatureLaneFlags.Connection|CreatureLaneFlags.Taxi|CreatureLaneFlags.WaitSignal|CreatureLaneFlags.WaitPosition|CreatureLaneFlags.FindLane|CreatureLaneFlags.Action|CreatureLaneFlags.Swimming|CreatureLaneFlags.Flying))!=0||
                (lane.m_Flags&(CreatureLaneFlags.EndOfPath|CreatureLaneFlags.EndReached|CreatureLaneFlags.ActivityDone))!=(CreatureLaneFlags.EndOfPath|CreatureLaneFlags.EndReached|CreatureLaneFlags.ActivityDone))return false;
            reason=8;
            if(r.Events.HasComponent(building)||r.Events.HasComponent(target.m_Target)||r.Moving.HasComponent(r.Households[citizen].m_Household))return false;
            result=new Candidate {Citizen=citizen,Actor=actor,Building=building,Employer=employer,Schedule=schedule,
                Identity=new StaleLeisureWorkTracker.Identity(Key(citizen),Key(actor),Key(building),Key(target.m_Target),Key(lane.m_Lane),Key(employer),schedule.day,worker.m_Level,(int)worker.m_Shift,schedule.go_to_work,schedule.start_work,schedule.end_work,Key(workplace),schedule.version,schedule.work_type,schedule.start_lunch,schedule.end_lunch,schedule.work_from_home)};
            reason=0;return true;
        }
        private struct Readers
        {
            internal ComponentLookup<Citizen> Citizens;internal ComponentLookup<Worker> Workers;internal ComponentLookup<CitizenSchedule> Schedules;
            internal ComponentLookup<TravelPurpose> Purposes;internal ComponentLookup<CurrentBuilding> Locations;internal ComponentLookup<CurrentTransport> Transports;
            internal ComponentLookup<HouseholdMember> Households;internal ComponentLookup<PropertyRenter> Renters;internal ComponentLookup<Building> Buildings;
            internal ComponentLookup<WorkProvider> Providers;internal ComponentLookup<Resident> Residents;internal ComponentLookup<HumanCurrentLane> Lanes;
            internal ComponentLookup<Target> Targets;internal ComponentLookup<PathOwner> Paths;internal ComponentLookup<Divert> Diverts;
            internal ComponentLookup<Arrived> Arrivals;internal ComponentLookup<AreaVisitor> Areas;internal ComponentLookup<CurrentVisit> Visits;
            internal ComponentLookup<GroupMember> Groups;internal ComponentLookup<CurrentVehicle> Vehicles;internal ComponentLookup<Deleted> Deleted;
            internal ComponentLookup<Temp> Temp;internal ComponentLookup<Destroyed> Destroyed;internal ComponentLookup<Game.Agents.MovingAway> Moving;
            internal ComponentLookup<SpecialEventData> Events;internal BufferLookup<TripNeeded> Trips;internal BufferLookup<GroupCreature> GroupCreatures;
            internal ComponentLookup<Leisure> Leisures;internal ComponentLookup<Shopper> Shoppers;internal ComponentLookup<HospitalStay> Hospitals;
            internal ComponentLookup<HealthProblem> Health;internal ComponentLookup<ResourceBuyer> Buyers;internal ComponentLookup<SocialTripData> Social;
            internal ComponentLookup<SocialLeisureOpportunity> Opportunities;internal ComponentLookup<AttendingMeeting> Meetings;
            internal ComponentLookup<EngagedInActivity> Activities;internal ComponentLookup<PathfindUpdated> PathUpdates;
            internal ComponentLookup<CarKeeper> Cars;
            internal bool Valid(Entity entity)=>entity!=Entity.Null&&Citizens.EntityExists(entity)&&!Deleted.HasComponent(entity)&&!Temp.HasComponent(entity)&&!Destroyed.HasComponent(entity);
        }
        private static long Key(Entity entity)=>((long)entity.Version<<32)|(uint)entity.Index;
        private static Entity EntityOf(long key)=>new Entity{Index=(int)key,Version=(int)(key>>32)};
#if RT_WORK_PROBES
        private void ObserveFollowups(DateTime now,ref Readers r,ref DiagnosticReaders diagnosticReaders)
        {
            m_Followups.AdvanceClock(now.Ticks);
            foreach(var entry in m_Followups.Entries)
            {
                if(entry==null)continue;
                Entity citizen=EntityOf(entry.Citizen);
                bool available=r.Valid(citizen)&&r.Workers.TryGetComponent(citizen,out _);
                var observation=new StaleLeisureRecoveryFollowup.Observation {CitizenAvailable=available};
                Entity employer=Entity.Null,workplace=Entity.Null,actor=Entity.Null,target=Entity.Null,building=Entity.Null;
                if(available)
                {
                    var worker=r.Workers[citizen];employer=worker.m_Workplace;
                    workplace=r.Renters.TryGetComponent(employer,out var property)?property.m_Property:employer;
                    actor=r.Transports.TryGetComponent(citizen,out var transport)?transport.m_CurrentTransport:Entity.Null;
                    target=r.Targets.TryGetComponent(actor,out var actorTarget)?actorTarget.m_Target:Entity.Null;
                    building=r.Locations.TryGetComponent(citizen,out var location)?location.m_CurrentBuilding:Entity.Null;
                    bool hasPurpose=r.Purposes.TryGetComponent(citizen,out var purpose);
                    observation.EmployerKey=Key(employer);observation.HasActor=r.Valid(actor);observation.ActorKey=Key(actor);
                    observation.BuildingKey=Key(building);observation.ActorTargetKey=Key(target);
                    observation.ActorTargetMatchesEmployer=observation.HasActor&&(target==employer||target==workplace);
                    observation.WorkBound=hasPurpose&&purpose.m_Purpose==Purpose.GoingToWork;
                    observation.WorkingAtResolvedEmployer=r.Valid(workplace)&&hasPurpose&&purpose.m_Purpose==Purpose.Working&&building==workplace;
                    if(r.Trips.TryGetBuffer(citizen,out var trips))foreach(var trip in trips)
                        if(trip.m_Purpose==Purpose.GoingToWork&&(trip.m_TargetAgent==employer||trip.m_TargetAgent==workplace))
                        {observation.QueuedWorkMatchesEmployer=true;observation.QueuedWorkTargetKey=Key(trip.m_TargetAgent);break;}
                }
                m_Followups.Observe(entry,now.Ticks,in observation);
                Log.Info($"Stale leisure followup {now:yyyy-MM-dd HH:mm}: citizen={citizen}, samples={entry.Samples}, actor={EntityOf(entry.LastActor)}, target={EntityOf(entry.LastActorTarget)}, building={EntityOf(entry.LastBuilding)}, queued-work={entry.QueuedWorkObserved}, actor-targets-employer={entry.ActorTargetingEmployerObserved}, work-bound={entry.WorkBoundObserved}, working-at-employer={entry.WorkingObserved}, sample-gap={entry.SampleGap}, censored={entry.CensorReason}.");
                Log.Info($"Stale leisure journey {now:yyyy-MM-dd HH:mm}: citizen={citizen}, initial-workplace={EntityOf(entry.InitialWorkplace)}, current-workplace={workplace}, workplace-comparison-known={available}, workplace-changed={(available&&Key(workplace)!=entry.InitialWorkplace)}, current-work-bound={observation.WorkBound}, current-working-at-employer={observation.WorkingAtResolvedEmployer}; {DescribeFollowup(citizen,employer,workplace,actor,target,building,ref r,ref diagnosticReaders)}. Followup progress flags above are cumulative; this journey record is the current snapshot; relationships do not establish attendance.");
                if(entry.Finished){Report(entry,"finished");m_Followups.Release(entry);}
            }
        }
        private static void Report(StaleLeisureRecoveryFollowup.Entry e,string reason)=>Log.Info($"Stale leisure recovery result: citizen={EntityOf(e.Citizen)}, recovered={new DateTime(e.RecoveredTicks):yyyy-MM-dd HH:mm}, reason={reason}, outcome={e.Outcome}, samples={e.Samples}, queued-work={e.QueuedWorkObserved}, actor-targets-employer={e.ActorTargetingEmployerObserved}, work-bound={e.WorkBoundObserved}, working={e.WorkingObserved}, expired={e.Expired}, censored={e.CensorReason}, gap={e.SampleGap}. Missing queue/arrival snapshots are unknown, not confirmed failure; actor change alone is not success.");
#endif
    }
}
#endif
