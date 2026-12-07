#if RT_WORK_PROBES
using System;
using System.Linq;
using Colossal.Core;
using Colossal.Logging;
using Game;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Companies;
using Game.Creatures;
using Game.Pathfind;
using Game.Prefabs;
using Game.Tools;
using Game.Vehicles;
using Time2Work.Components;
using Time2Work.Utils;
using Unity.Entities;
using Unity.Mathematics;
using Purpose = Game.Citizens.Purpose;
using PersonalCar = Game.Vehicles.PersonalCar;

namespace Time2Work.Systems
{
    // Managed observation only, anchored immediately before the actual consumer.
    // No native/Burst jobs, ECS writes, save data or simulation RNG.
    [DisableAutoCreation]
    public partial class WorkJourneyProbeSystem : GameSystemBase
    {
        private static readonly ILog Log=LogManager.GetLogger("Time2Work.WorkJourneyProbe").SetShowsErrorsInUI(false);
        private readonly WorkJourneyProbeLedger m_Ledger=new WorkJourneyProbeLedger();
        private Time2WorkTimeSystem m_Time;
        private Game.Simulation.SimulationSystem m_Simulation;
        private EntityQuery m_Consumer, m_Priorities, m_Clock;
        private long m_LastSample=-1,m_LastHour=-1;
        private int m_Passes;
        private double m_TotalMs,m_MaxMs;
        internal WorkJourneyProbeLedger Ledger=>m_Ledger;
        internal static float WorkBudgetMultiplier=1f;

        internal static void Register(UpdateSystem updates)
        {
            // All mods finish OnLoad before this one-shot dispatcher callback.
            // Never create a missing foreign system as a diagnostic side effect.
            MainThreadDispatcher.RegisterUpdater((Action)(()=>{
                if(Mod.m_Setting==null || !updates.World.IsCreated)return;
                try
                {
                    if(Mod.realisticPathFindingPresent)
                    {
                        var type=AppDomain.CurrentDomain.GetAssemblies()
                            .Select(a=>a.GetType("RealisticPathFinding.Systems.RPFTripNeededSystem",false)).FirstOrDefault(t=>t!=null);
                        if(type==null || updates.World.GetExistingSystemManaged(type)==null)
                        {Log.Warn("Work journey probe NOT registered: active RPF trip consumer unavailable. Do not infer path coverage.");return;}
                        var before=typeof(UpdateSystem).GetMethods().Single(m=>m.Name=="UpdateBefore"&&m.IsGenericMethodDefinition&&m.GetGenericArguments().Length==2);
                        before.MakeGenericMethod(typeof(WorkJourneyProbeSystem),type).Invoke(updates,new object[]{SystemUpdatePhase.GameSimulation});
                        var policy=type.Assembly.GetType("RealisticPathFinding.Utils.WorkRouteBudgetPolicy");
                        WorkBudgetMultiplier=policy?.GetField("BuildEnabled")?.GetRawConstantValue() is bool enabled&&enabled?2f:1f;
                        Log.Info("Work journey probe registered before RPFTripNeededSystem; interval16 inherits the consumer offset. Result capture enabled; live coverage still requires observed results.");
                    }
                    else
                    {
                        updates.UpdateBefore<WorkJourneyProbeSystem,Game.Simulation.TripNeededSystem>(SystemUpdatePhase.GameSimulation);
                        Log.Info("Work journey probe registered before native TripNeededSystem; interval16 inherits the consumer offset.");
                    }
#if RT_PERSISTENT_WORK_RECOVERY
                    updates.UpdateAfter<PersistentWorkRecoverySystem,WorkJourneyProbeSystem>(SystemUpdatePhase.GameSimulation);
                    Log.Info("Guarded persistent-work recovery registered after the observer: three complete unusable workdays, tracked cohort only; normal unemployment event and two-day failed-employer exclusion.");
#endif
                }
                catch(Exception ex){Log.Warn("Work journey probe registration failed; simulation unchanged: "+ex.Message);}
            }));
        }

        protected override void OnCreate()
        {
            base.OnCreate();Log.effectivenessLevel=Level.Info;
            m_Time=World.GetOrCreateSystemManaged<Time2WorkTimeSystem>();
            m_Simulation=World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>();
            m_Consumer=GetEntityQuery(new EntityQueryDesc {
                All=new[]{ComponentType.ReadOnly<Citizen>(),ComponentType.ReadOnly<HouseholdMember>(),ComponentType.ReadOnly<TripNeeded>(),ComponentType.ReadOnly<CurrentBuilding>()},
                None=new[]{ComponentType.Exclude<TravelPurpose>(),ComponentType.Exclude<EngagedInActivity>(),ComponentType.Exclude<ResourceBuyer>(),ComponentType.Exclude<Deleted>(),ComponentType.Exclude<Temp>()}
            });
            m_Priorities=GetEntityQuery(ComponentType.ReadOnly<TripPriorityParametersData>());
            m_Clock=GetEntityQuery(ComponentType.ReadOnly<TimeData>());
            Log.Info("Work journey diagnostics enabled: <=96 admitted workers plus <=32 four-day watches, five-minute progress and interval16 pre-consumer capture. Shopping and initial departure cutoff retained. Experimental route/employment features report their own startup lines. Sources are targeted cohorts, not citywide attendance.");
        }
        public override int GetUpdateInterval(SystemUpdatePhase phase)=>16;
        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose,GameMode mode)
        {base.OnGamePreload(purpose,mode);Reset("city-load");}
        protected override void OnDestroy(){Reset("session-end");base.OnDestroy();}
        private void Reset(string reason)
        {
            foreach(var e in m_Ledger.Entries)if(e!=null)Report(e,reason);
            m_Ledger.Reset();m_LastSample=m_LastHour=-1;m_Passes=0;m_TotalMs=m_MaxMs=0;
            ResetWorkplaceEvidence();
#if RT_PERSISTENT_WORK_RECOVERY
            PersistentWorkRecoverySystem.Cooldowns.Reset();
#endif
        }

        // Admission copies managed values only; safe after recovery's structural
        // boundary. No World/EntityManager/lookup access is allowed in this method.
        internal void Track(Entity citizen,Entity employer,CitizenSchedule schedule,DateTime now,int source)
        {
            if(!WorkScheduleTimePolicy.IsClock(schedule.start_work))return;
            if(!WorkDepartureProbePolicy.TryRepairedWindow(now,(float)now.TimeOfDay.TotalDays,schedule.go_to_work,schedule.end_work,out var departure,out var end))return;
            long start=departure.AddDays(ShoppingDwellPolicy.ElapsedDays(schedule.go_to_work,schedule.start_work)).Ticks;
            var old=m_Ledger.Find(Key(citizen));
            if(old!=null&&old.Employer!=Key(employer)){Report(old,"admission-employer-change");m_Ledger.Release(old);}
            var e=m_Ledger.Admit(Key(citizen),Key(employer),now.Ticks,departure.Ticks,start,end.Ticks,schedule.day,source);
            if(e==null){Log.Info($"Work journey admission rejected {now:yyyy-MM-dd HH:mm}: citizen={citizen}, source={source}, capacity-or-invalid-clock=True.");return;}
            if(old!=e){e.DepartureClock=schedule.go_to_work;e.StartClock=schedule.start_work;e.EndClock=schedule.end_work;}
            if(old!=e)Log.Info($"Work journey admitted {now:yyyy-MM-dd HH:mm}: citizen={citizen}, employer={employer}, source={source}, schedule-day={e.Day}, departure={new DateTime(e.DepartureTicks):yyyy-MM-dd HH:mm}, planned-start={new DateTime(e.StartTicks):yyyy-MM-dd HH:mm}, planned-end={new DateTime(e.EndTicks):yyyy-MM-dd HH:mm}, until={new DateTime(e.ActiveUntil):yyyy-MM-dd HH:mm}.");
        }

        private Readers AcquireReaders()=>new Readers {
            Citizens=GetComponentLookup<Citizen>(true),Workers=GetComponentLookup<Worker>(true),Schedules=GetComponentLookup<CitizenSchedule>(true),
            Purposes=GetComponentLookup<TravelPurpose>(true),Buildings=GetComponentLookup<CurrentBuilding>(true),Renters=GetComponentLookup<PropertyRenter>(true),
            Transports=GetComponentLookup<CurrentTransport>(true),Diverts=GetComponentLookup<Divert>(true),Shoppers=GetComponentLookup<Shopper>(true),
            Paths=GetComponentLookup<PathInformation>(true),Elements=GetBufferLookup<PathElement>(true),Trips=GetBufferLookup<TripNeeded>(true),
            Households=GetComponentLookup<HouseholdMember>(true),Cars=GetComponentLookup<CarKeeper>(true),Parked=GetComponentLookup<ParkedCar>(true),
            Owned=GetBufferLookup<OwnedVehicle>(true),PersonalCars=GetComponentLookup<PersonalCar>(true),Bicycles=GetComponentLookup<BicycleOwner>(true),
            Deleted=GetComponentLookup<Deleted>(true),Temp=GetComponentLookup<Temp>(true),
            Health=GetComponentLookup<HealthProblem>(true),Meetings=GetComponentLookup<AttendingMeeting>(true),
            Activities=GetComponentLookup<EngagedInActivity>(true),Hospitals=GetComponentLookup<HospitalStay>(true)
        };
        protected override void OnUpdate()
        {
            if(!WeekSystem.initialized||Mod.m_Setting==null)return;
            bool any=false;foreach(var e in m_Ledger.Entries)if(e!=null){any=true;break;}if(!any)return;
            DateTime now=m_Time.GetCurrentDateTime();long slot=now.Ticks/TimeSpan.FromMinutes(5).Ticks;
            if(slot<m_LastSample){Reset("clock-rewind");return;}
            bool sample=slot!=m_LastSample;
            // No population scan. Between progress samples, skip entirely when
            // none of the <=128 followed citizens has path result components.
            bool hasPath=false;
            if(!sample)foreach(var e in m_Ledger.Entries)
            {
                if(e==null)continue;
                if(EntityManager.HasComponent<PathInformation>(EntityOf(e.Citizen))){hasPath=true;break;}
                e.PathSeen=e.ResultLogged=false;
            }
            if(!sample&&!hasPath&&m_Ledger.CountWatches()==0)return;
            long started=System.Diagnostics.Stopwatch.GetTimestamp();
            var r=AcquireReaders();
            var workplaceReaders=sample?AcquireWorkplaceReaders():default;
            Dependency.Complete();m_Consumer.CompleteDependency();m_Priorities.CompleteDependency();m_Clock.CompleteDependency();
            bool knownClock=m_Clock.CalculateEntityCount()==1;
            int workday=knownClock?WorkAttendanceTracker.WorkdayScheduleDay(Time2WorkTimeSystem.GetDay(m_Simulation.frameIndex,m_Clock.GetSingleton<TimeData>(),Time2WorkTimeSystem.kTicksPerDay),now.Hour):int.MinValue;
            bool knownPriority=m_Priorities.CalculateEntityCount()==1;
            var priority=knownPriority?m_Priorities.GetSingleton<TripPriorityParametersData>():default;
            foreach(var e in m_Ledger.Entries)
            {
                if(e==null)continue;Entity citizen=EntityOf(e.Citizen);
                if(!r.Citizens.HasComponent(citizen)||r.Deleted.HasComponent(citizen)||r.Temp.HasComponent(citizen)||!r.Workers.TryGetComponent(citizen,out var worker))
                {Report(e,"citizen-or-worker-unavailable");m_Ledger.Release(e);continue;}
                if(Key(worker.m_Workplace)!=e.Employer){Report(e,"employer-changed");m_Ledger.Release(e);continue;}
                if(!r.Schedules.TryGetComponent(citizen,out var schedule))continue;
                bool onsite=knownClock&&schedule.day==workday&&!schedule.dayoff&&!(schedule.work_from_home&&worker.m_Level>=3);
                if(schedule.day==e.Day&&(schedule.dayoff||(schedule.work_from_home&&worker.m_Level>=3)))e.Employment.Invalidate();
                Entity currentWorkplace=r.Renters.TryGetComponent(worker.m_Workplace,out var site)?site.m_Property:worker.m_Workplace;
                if(e.Workplace!=0&&e.Workplace!=Key(currentWorkplace))e.Employment.Invalidate();
                e.Workplace=Key(currentWorkplace);
                if(e.RoleKnown&&(e.RoleLevel!=worker.m_Level||e.RoleShift!=(int)worker.m_Shift))e.Employment.Invalidate();
                e.RoleKnown=true;e.RoleLevel=worker.m_Level;e.RoleShift=(int)worker.m_Shift;
                ObserveEmployment(e,citizen,now,ref r);
                if(e.Watch&&now.Ticks>=e.WatchUntil){Report(e,"watch-expired");m_Ledger.Release(e);continue;}
                bool changedClock=schedule.day==e.Day&&(schedule.go_to_work!=e.DepartureClock||schedule.start_work!=e.StartClock||schedule.end_work!=e.EndClock);
                if(!e.Watch&&(schedule.day!=e.Day||changedClock)){Report(e,"schedule-changed");m_Ledger.Release(e);continue;}
                if(changedClock)e.Employment.Invalidate();
                // Finish an overnight window before installing the next cached
                // workday. The03:00refresh must not discard the06:00shift end.
                if(e.Watch&&onsite&&(schedule.day!=e.Day||changedClock)&&(now.Ticks>=e.ActiveUntil||now.Ticks<e.DepartureTicks)&&WorkJourneyWindowPolicy.TryProject(now,schedule.go_to_work,schedule.start_work,schedule.end_work,out var departure,out var start,out var end))
                {
                    Report(e,changedClock?"watch-schedule-revised":"watch-next-workday");
                    { WorkJourneyProbeLedger.BeginShift(e,departure.Ticks,start.Ticks,end.Ticks,schedule.day);
                      e.DepartureClock=schedule.go_to_work;e.StartClock=schedule.start_work;e.EndClock=schedule.end_work; }
                }
                if(!e.Watch&&now.Ticks>e.ActiveUntil){Report(e,"followup-expired");m_Ledger.Release(e);continue;}
                CapturePath(e,citizen,now,schedule,onsite,knownPriority,priority,ref r);
                if(sample&&now.Ticks>=e.DepartureTicks-TimeSpan.TicksPerHour&&now.Ticks<=e.ActiveUntil)
                    ObserveProgress(e,citizen,now,schedule,onsite,ref r,ref workplaceReaders);
            }
            double elapsedMs=(System.Diagnostics.Stopwatch.GetTimestamp()-started)*1000d/System.Diagnostics.Stopwatch.Frequency;
            m_Passes++;m_TotalMs+=elapsedMs;if(elapsedMs>m_MaxMs)m_MaxMs=elapsedMs;
            if(sample)
            {
                m_LastSample=slot;long hour=slot/12;
                if(hour!=m_LastHour){m_LastHour=hour;int active=0;foreach(var e in m_Ledger.Entries)if(e!=null)active++;
                    Log.Info($"Work journey heartbeat {now:yyyy-MM-dd HH:mm}: followed={active}, watches={m_Ledger.CountWatches()}, rejected={m_Ledger.Rejected}, clock-known={knownClock}, priority-known={knownPriority}, measured-passes={m_Passes}, mean-pass-ms={m_TotalMs/m_Passes:F3}, max-pass-ms={m_MaxMs:F3}. Includes dependency waits and snapshot formatting, excludes skipped passes; missing transitions are unknown.");
                    m_Passes=0;m_TotalMs=m_MaxMs=0;}
            }
        }

        private void CapturePath(WorkJourneyProbeLedger.Entry e,Entity citizen,DateTime now,CitizenSchedule schedule,bool onsite,bool priorityKnown,TripPriorityParametersData priority,ref Readers r)
        {
            bool has=r.Paths.TryGetComponent(citizen,out var info);
            if(!has){m_Ledger.ObservePath(e,false,false,false,false,0,now.Ticks);return;}
            if((info.m_State&PathFlags.Pending)!=0){m_Ledger.ObservePath(e,true,true,false,false,0,now.Ticks);return;}
            if(!m_Consumer.Matches(citizen)||!r.Trips.TryGetBuffer(citizen,out var trips)||trips.Length==0||trips[0].m_Purpose!=Purpose.GoingToWork)return;
            var trip=trips[0];Entity employer=EntityOf(e.Employer);
            Entity workplace=r.Renters.TryGetComponent(employer,out var property)?property.m_Property:employer;
            if(trip.m_TargetAgent!=employer&&trip.m_TargetAgent!=workplace)return;
            bool elementsKnown=r.Elements.TryGetBuffer(citizen,out var elements);int count=elementsKnown?elements.Length:-1;
            bool empty=elementsKnown&&count==0;
            bool countDay=onsite&&Time2WorkWorkerSystem.IsTimeToWork(m_Time.normalizedTime,new float2(schedule.go_to_work,schedule.end_work));
            if(!m_Ledger.ObservePath(e,true,false,empty,countDay,schedule.day,now.Ticks))return;
            if(empty&&countDay)e.Employment.Failure(now.Ticks);
            bool carPresent=r.Cars.TryGetComponent(citizen,out var car),carEnabled=carPresent&&r.Cars.IsComponentEnabled(citizen);
            Entity household=r.Households.TryGetComponent(citizen,out var member)?member.m_Household:Entity.Null;
            bool householdCar=CitizenUtils.HouseholdHasCar(household,r.Owned,r.PersonalCars);
            Entity origin=r.Buildings.TryGetComponent(citizen,out var current)?current.m_CurrentBuilding:Entity.Null;
            bool homeKnown=r.Renters.TryGetComponent(household,out var homeProperty);
            Entity home=homeKnown?homeProperty.m_Property:Entity.Null;
            bool parked=carPresent&&r.Parked.TryGetComponent(car.m_Car,out _);
            Log.Info($"Work path result {now:yyyy-MM-dd HH:mm}: citizen={citizen}, employer={employer}, workplace={workplace}, schedule-day={schedule.day}, schedule-current-onsite={onsite}, work-window={countDay}, frame={m_Simulation.frameIndex}, origin-building={origin}, home-known={homeKnown}, home={home}, path-origin={info.m_Origin}, path-destination={info.m_Destination}, state={info.m_State}, availability={info.m_TargetAvailability}, methods-used={info.m_Methods}, elements-known={elementsKnown}, elements={count}, native-empty-path={empty}, cost={info.m_TotalCost:R}, distance={info.m_Distance:R}, duration={info.m_Duration:R}, priority-known={priorityKnown}, request-priority={trip.m_Priority}, configured-work-priority={priority.m_PriorityGoingToWork}, trial-work-budget-multiplier={WorkBudgetMultiplier:R}, effective-work-cap={(priorityKnown?priority.GetMaxCost(trip.m_Priority)*WorkBudgetMultiplier:float.NaN):R}, cap-from-request-priority={(priorityKnown?priority.GetMaxCost(trip.m_Priority):float.NaN):R}, car-keeper-present={carPresent}, car-keeper-enabled={carEnabled}, car={(carPresent?car.m_Car:Entity.Null)}, parked-car={parked}, household-has-car={householdCar}, bicycle-owner-enabled={(r.Bicycles.HasComponent(citizen)&&r.Bicycles.IsComponentEnabled(citizen))}, native-null-destination-job-loss-condition={(homeKnown&&origin==home&&info.m_Destination==Entity.Null&&(carEnabled||!householdCar))}, captured-results={e.PathResults}, empty-results={e.EmptyPaths}, failed-workdays-since-observed-success={e.FailedWorkdays}, failure-watch={e.Watch}. Result methods are used modes, not the full original allowed-mode mask; current mode/cap snapshots may differ from request-time values. The job-loss condition is a subset of native guards, not an observed job-loss event. No cost limit cause is inferred from an empty route.");
        }

        private void ObserveEmployment(WorkJourneyProbeLedger.Entry e,Entity citizen,DateTime now,ref Readers r)
        {
            bool has=r.Purposes.TryGetComponent(citizen,out var p);
            Entity building=r.Buildings.TryGetComponent(citizen,out var b)?b.m_CurrentBuilding:Entity.Null;
            bool working=has&&p.m_Purpose==Purpose.Working;
            bool exact=working&&Key(building)==e.Workplace&&building!=Entity.Null;
            bool protect=r.Health.HasComponent(citizen)||r.Meetings.HasComponent(citizen)||r.Activities.HasComponent(citizen)||r.Hospitals.HasComponent(citizen);
            e.Employment.Observe(now.Ticks,exact,working&&!exact,protect);
            bool ongoing=has&&p.m_Purpose==Purpose.GoingToWork;
            if(r.Paths.TryGetComponent(citizen,out var path)&&(path.m_State&PathFlags.Pending)!=0)ongoing=true;
            if(r.Trips.TryGetBuffer(citizen,out var trips))foreach(var trip in trips)if(trip.m_Purpose==Purpose.GoingToWork){ongoing=true;break;}
            if(e.Employment.FinalizeShift(now.Ticks,ongoing))
                Log.Info($"Work recovery day {now:yyyy-MM-dd HH:mm}: citizen={citizen}, employer={EntityOf(e.Employer)}, record-day={e.Day}, outcome={e.Employment.LastOutcome}, qualified-failed-days={e.Employment.QualifiedDays}, first-observation={e.Employment.First}, last-observation={e.Employment.Last}, departure={e.DepartureTicks}, until={e.ActiveUntil}, ongoing-work={ongoing}. Only fully observed completed shifts qualify; no employment write occurs here.");
        }

        private void ObserveProgress(WorkJourneyProbeLedger.Entry e,Entity citizen,DateTime now,CitizenSchedule schedule,bool onsite,ref Readers r,ref WorkplaceReaders workplaceReaders)
        {
            if(e.FirstSampleTicks==0)e.FirstSampleTicks=now.Ticks;
            if(e.LastSampleTicks!=0&&now.Ticks-e.LastSampleTicks>TimeSpan.FromMinutes(10).Ticks)e.Gap=true;
            e.LastSampleTicks=now.Ticks;
            bool purposePresent=r.Purposes.TryGetComponent(citizen,out var purpose);
            Entity employer=EntityOf(e.Employer),workplace=r.Renters.TryGetComponent(employer,out var property)?property.m_Property:employer;
            Entity building=r.Buildings.TryGetComponent(citizen,out var current)?current.m_CurrentBuilding:Entity.Null;
            Entity actor=r.Transports.TryGetComponent(citizen,out var transport)?transport.m_CurrentTransport:Entity.Null;
            bool queuedWork=false;if(r.Trips.TryGetBuffer(citizen,out var trips))foreach(var trip in trips)
                if(trip.m_Purpose==Purpose.GoingToWork&&(trip.m_TargetAgent==employer||trip.m_TargetAgent==workplace)){queuedWork=true;break;}
            bool bound=purposePresent&&purpose.m_Purpose==Purpose.GoingToWork;
            bool working=purposePresent&&purpose.m_Purpose==Purpose.Working&&workplace!=Entity.Null&&building==workplace;
            if(onsite&&purposePresent&&purpose.m_Purpose==Purpose.Working&&!working)
                LogWorkplaceEvidence(e,citizen,employer,workplace,building,now,ref r,ref workplaceReaders);
            if(bound)e.Bound=true;
            if(working&&onsite)WorkJourneyProbeLedger.Success(e,schedule.day,now.Ticks);
            bool diverting=bound&&!e.Working&&r.Diverts.TryGetComponent(actor,out var divert)&&divert.m_Purpose==Purpose.Shopping;
            Entity divertTarget=diverting?r.Diverts[actor].m_Target:Entity.Null;
            if(diverting&&(!e.Diverting||Key(divertTarget)!=e.DivertTarget))e.Diversions++;
            e.Diverting=diverting;e.DivertTarget=Key(divertTarget);
            bool hasShopper=r.Shoppers.TryGetComponent(citizen,out var shopper);
            bool shopping=purposePresent&&purpose.m_Purpose==Purpose.Shopping&&hasShopper&&queuedWork&&!e.Working&&building!=Entity.Null;
            bool newStop=shopping&&(!e.Shopping||shopper.start_time!=e.ShopStart||Key(building)!=e.ShopBuilding);
            if(e.Shopping&&(!shopping||newStop))
                Log.Info($"Work shopping disappearance {now:yyyy-MM-dd HH:mm}: citizen={citizen}, stop={e.Stops}, last-observed-elapsed-min={e.ShopLastElapsed:R}, elapsed-at-first-changed-snapshot-min={(ShoppingDwellPolicy.ElapsedDays(e.ShopStart,m_Time.normalizedTime)*1440):R}, completion-confirmed=False. Five-minute transition bracket; disappearance may be completion or changed/censored activity.");
            if(newStop){e.Stops++;e.ShopFirstTicks=now.Ticks;e.ShopBuilding=Key(building);e.ShopStart=shopper.start_time;e.ShopEnd=shopper.duration;}
            e.Shopping=shopping;
            float elapsed=hasShopper?ShoppingDwellPolicy.ElapsedDays(shopper.start_time,m_Time.normalizedTime)*1440:float.NaN;
            if(shopping)e.ShopLastElapsed=elapsed;
            bool hasTransport=r.Transports.HasComponent(citizen);
            float planned=hasShopper?ShoppingDwellPolicy.CompletionDuration(shopper.start_time,shopper.duration,purposePresent&&(purpose.m_Purpose==Purpose.Shopping||purpose.m_Purpose==Purpose.CompanyShopping),building!=Entity.Null,hasTransport)*1440:float.NaN;
            Log.Info($"Work journey sample {now:yyyy-MM-dd HH:mm}: citizen={citizen}, employer={employer}, schedule-day={schedule.day}, record-day={e.Day}, sources={e.Sources}, purpose={(purposePresent?purpose.m_Purpose.ToString():"absent")}, resource={(purposePresent?purpose.m_Resource.ToString():"unknown")}, amount={(purposePresent?purpose.m_Data:0)}, building={building}, workplace={workplace}, work-bound-now={bound}, queued-work={queuedWork}, working-exact-now={working}, onsite-schedule-current={onsite}, shopper={hasShopper}, shopper-start={(hasShopper?shopper.start_time:float.NaN):R}, shopper-end={(hasShopper?shopper.duration:float.NaN):R}, shopper-elapsed-min={elapsed:R}, shopper-effective-planned-min={planned:R}, prework-diversion-intents-observed={e.Diversions}, prework-stops-observed={e.Stops}, new-stop={newStop}, first-working={(e.FirstWorkingTicks==0?"unobserved":new DateTime(e.FirstWorkingTicks).ToString("yyyy-MM-dd HH:mm"))}, first-working-lateness-min={(e.FirstWorkingTicks==0?double.NaN:(e.FirstWorkingTicks-e.StartTicks)/(double)TimeSpan.TicksPerMinute):F2}, planned-start={new DateTime(e.StartTicks):yyyy-MM-dd HH:mm}, planned-end={new DateTime(e.EndTicks):yyyy-MM-dd HH:mm}, failed-workdays-since-observed-success={e.FailedWorkdays}, gap={e.Gap}. Stop counts are sampled lower bounds, arrival timing is sampled, shared owners do not count as onsite.");
        }
        private static void Report(WorkJourneyProbeLedger.Entry e,string reason)=>Log.Info($"Work journey result: citizen={EntityOf(e.Citizen)}, employer={EntityOf(e.Employer)}, day={e.Day}, sources={e.Sources}, reason={reason}, bound-observed={e.Bound}, exact-working-observed={e.Working}, diversion-intents={e.Diversions}, sampled-stops={e.Stops}, departure-ticks={e.DepartureTicks}, planned-start-ticks={e.StartTicks}, planned-end-ticks={e.EndTicks}, first-sample-ticks={e.FirstSampleTicks}, last-sample-ticks={e.LastSampleTicks}, first-working-ticks={e.FirstWorkingTicks}, cumulative-result-count={e.PathResults}, cumulative-empty-result-count={e.EmptyPaths}, distinct-failed-workdays-since-observed-success={e.FailedWorkdays}, last-failed-day={e.LastFailedDay}, last-success-day={e.LastSuccessDay}, gap={e.Gap}, watch={e.Watch}. Censoring/expiry is not confirmed nonattendance; unseen earlier samples are unknown; the failure count is observed days, not proof of consecutive fully observed workdays.");
        private static long Key(Entity e)=>((long)e.Version<<32)|(uint)e.Index;
        private static Entity EntityOf(long key)=>new Entity{Index=(int)key,Version=(int)(key>>32)};
        private struct Readers
        {
            internal ComponentLookup<Citizen> Citizens;internal ComponentLookup<Worker> Workers;internal ComponentLookup<CitizenSchedule> Schedules;
            internal ComponentLookup<TravelPurpose> Purposes;internal ComponentLookup<CurrentBuilding> Buildings;internal ComponentLookup<PropertyRenter> Renters;
            internal ComponentLookup<CurrentTransport> Transports;internal ComponentLookup<Divert> Diverts;internal ComponentLookup<Shopper> Shoppers;
            internal ComponentLookup<PathInformation> Paths;internal BufferLookup<PathElement> Elements;internal BufferLookup<TripNeeded> Trips;
            internal ComponentLookup<HouseholdMember> Households;internal ComponentLookup<CarKeeper> Cars;internal ComponentLookup<ParkedCar> Parked;
            internal BufferLookup<OwnedVehicle> Owned;internal ComponentLookup<PersonalCar> PersonalCars;internal ComponentLookup<BicycleOwner> Bicycles;
            internal ComponentLookup<Deleted> Deleted;internal ComponentLookup<Temp> Temp;
            internal ComponentLookup<HealthProblem> Health;internal ComponentLookup<AttendingMeeting> Meetings;
            internal ComponentLookup<EngagedInActivity> Activities;internal ComponentLookup<HospitalStay> Hospitals;
        }
    }
}
#endif
