#if RT_WORK_PROBES
using System;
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
    // Managed, opt-in, read-only observer. No jobs, ECBs, simulation RNG or save data.
    [DisableAutoCreation]
    public partial class WorkDepartureProbeSystem : GameSystemBase
    {
        private static readonly ILog ProbeLog = LogManager.GetLogger("Time2Work.WorkDepartureProbe").SetShowsErrorsInUI(false);
        private sealed class Entry
        {
            internal Entity Citizen, Employer, Actor;
            internal CitizenSchedule Schedule;
            internal int Group;
            internal int WorkerLevel, WorkerShift;
            internal float RawEnd;
            internal DateTime FollowupUntil;
            internal WorkDepartureProbePolicy.Coverage Coverage;
            internal long LastLogSlot = -1;
            internal string LastState;
        }
        private readonly Entry[] m_Entries = new Entry[2 * WorkDepartureProbePolicy.CapacityPerGroup];
        private Time2WorkTimeSystem m_Time;
        private CitizenScheduleSystem m_Schedules;
        private WorkJourneyProbeSystem m_Journeys;
        private Game.Simulation.SimulationSystem m_Simulation;
        private EntityQuery m_Workers;
        private EntityQuery m_WorkMembership, m_WorkWithoutPurposeMembership, m_LeisureMembership, m_ArrivalMembership;
        private long m_LastSlot = -1, m_LastHour = -1;
        private int m_Finished;
        private bool m_RepairExamplesAdmitted;

        protected override void OnCreate()
        {
            base.OnCreate();
            ProbeLog.effectivenessLevel = Level.Info;
            m_Time = World.GetOrCreateSystemManaged<Time2WorkTimeSystem>();
            m_Schedules = World.GetOrCreateSystemManaged<CitizenScheduleSystem>();
            m_Journeys = World.GetOrCreateSystemManaged<WorkJourneyProbeSystem>();
            m_Simulation = World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>();
            m_Workers = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<Worker>(), ComponentType.ReadOnly<CitizenSchedule>() },
                None = new[] { ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>() }
            });
            // Match the production queries' component/enableable membership,
            // using read-only access. Matching an entity does not run a job.
            var workAll = new[] { ComponentType.ReadOnly<Worker>(), ComponentType.ReadOnly<Citizen>(),
                ComponentType.ReadOnly<CurrentBuilding>(), ComponentType.ReadOnly<CitizenSchedule>(), ComponentType.ReadOnly<TripNeeded>() };
            m_WorkMembership = GetEntityQuery(new EntityQueryDesc { All = workAll,
                None = new[] { ComponentType.Exclude<TravelPurpose>(), ComponentType.Exclude<HealthProblem>(), ComponentType.Exclude<ResourceBuyer>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>() } });
            m_WorkWithoutPurposeMembership = GetEntityQuery(new EntityQueryDesc { All = workAll,
                None = new[] { ComponentType.Exclude<HealthProblem>(), ComponentType.Exclude<ResourceBuyer>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>() } });
            m_LeisureMembership = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<Leisure>(), ComponentType.ReadOnly<TripNeeded>(), ComponentType.ReadOnly<CurrentBuilding>() },
                None = new[] { ComponentType.Exclude<HealthProblem>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>() } });
            m_ArrivalMembership = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<TravelPurpose>(), ComponentType.ReadOnly<TripNeeded>(), ComponentType.ReadOnly<CurrentBuilding>() },
                None = new[] { ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>() } });
            ProbeLog.Info("Focused work probes enabled: <=64 concurrent workers (16 arrived-leisure, 16 other-onsite, 32 corrected-end), five-minute samples, hourly candidate scan. Observation only; not representative citywide attendance. Initial departure rule unchanged.");
            ProbeLog.Info("Arrival-handshake diagnostics v2 enabled: native query membership, citizen arrival/building, enabled visitor link and actor groups. Lane ActivityDone is not visit completion; all reads remain observational.");
        }
        public override int GetUpdateInterval(SystemUpdatePhase phase) => 128;
        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        { base.OnGamePreload(purpose, mode); Reset("city-load"); }
        private void Reset(string reason)
        {
            foreach (var e in m_Entries) if (e != null) Finish(e, reason);
            Array.Clear(m_Entries, 0, m_Entries.Length); m_LastSlot = m_LastHour = -1;
            m_RepairExamplesAdmitted = false;
        }
        protected override void OnDestroy() { Reset("session-end"); base.OnDestroy(); }

        // Obtain every optional reader before completing producers, including the
        // actor/vehicle graph. Never cache a lookup across a structural update.
        private Readers ReadDependencies() => new Readers {
            Citizens = GetComponentLookup<Citizen>(true), Workers = GetComponentLookup<Worker>(true),
            Schedules = GetComponentLookup<CitizenSchedule>(true), Purposes = GetComponentLookup<TravelPurpose>(true),
            Buildings = GetComponentLookup<CurrentBuilding>(true), Renters = GetComponentLookup<PropertyRenter>(true),
            Transports = GetComponentLookup<CurrentTransport>(true), Residents = GetComponentLookup<Resident>(true),
            Lanes = GetComponentLookup<HumanCurrentLane>(true), Navigation = GetComponentLookup<HumanNavigation>(true),
            Diverts = GetComponentLookup<Divert>(true), Targets = GetComponentLookup<Target>(true),
            Paths = GetComponentLookup<PathOwner>(true), PathInfo = GetComponentLookup<PathInformation>(true),
            Positions = GetComponentLookup<Game.Objects.Transform>(true), Trips = GetBufferLookup<TripNeeded>(true),
            Meetings = GetComponentLookup<AttendingMeeting>(true), Health = GetComponentLookup<HealthProblem>(true),
            Social = GetComponentLookup<SocialTripData>(true), Providers = GetComponentLookup<WorkProvider>(true),
            Vehicles = GetComponentLookup<CurrentVehicle>(true), Controllers = GetComponentLookup<Game.Vehicles.Controller>(true),
            Deleted = GetComponentLookup<Deleted>(true), Temporary = GetComponentLookup<Temp>(true),
            Leisures = GetComponentLookup<Leisure>(true), Visitors = GetComponentLookup<AreaVisitor>(true),
            LeisureStates = GetComponentLookup<LeisureState>(true), Visits = GetComponentLookup<CurrentVisit>(true),
            Arrivals = GetComponentLookup<Arrived>(true), Households = GetComponentLookup<HouseholdMember>(true),
            Buyers = GetComponentLookup<ResourceBuyer>(true), Groups = GetComponentLookup<GroupMember>(true),
            Activities = GetComponentLookup<EngagedInActivity>(true), VisitorTags = GetComponentLookup<Game.Agents.Visitor>(true),
            GroupCreatures = GetBufferLookup<GroupCreature>(true), Visited = GetBufferLookup<VisitedLeisures>(true),
            Events = GetComponentLookup<SpecialEventData>(true), Cars = GetComponentLookup<CarKeeper>(true)
        };
        protected override void OnUpdate()
        {
            if (!WeekSystem.initialized || Mod.m_Setting == null) return;
            DateTime now = m_Time.GetCurrentDateTime();
            long slot = now.Ticks / TimeSpan.FromMinutes(5).Ticks;
            if (slot == m_LastSlot) return;
            if (slot < m_LastSlot) Reset("clock-rewind");
            m_LastSlot = slot;
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var r = ReadDependencies();
            Dependency.Complete();
            m_Workers.CompleteDependency();
            float time = m_Time.normalizedTime;
            for (int i = 0; i < m_Entries.Length; i++)
            {
                var e = m_Entries[i]; if (e == null) continue;
                if (!r.Workers.TryGetComponent(e.Citizen, out var worker) || !r.Schedules.TryGetComponent(e.Citizen, out var schedule) ||
                    r.Deleted.HasComponent(e.Citizen) || r.Temporary.HasComponent(e.Citizen))
                { Finish(e, "censored-worker-missing"); m_Entries[i] = null; continue; }
                if (worker.m_Workplace != e.Employer || worker.m_Level != e.WorkerLevel || (int)worker.m_Shift != e.WorkerShift ||
                    schedule.day != e.Schedule.day || schedule.dayoff != e.Schedule.dayoff || schedule.version != e.Schedule.version ||
                    schedule.work_from_home != e.Schedule.work_from_home || schedule.go_to_work != e.Schedule.go_to_work || schedule.end_work != e.Schedule.end_work ||
                    schedule.start_work != e.Schedule.start_work || schedule.start_lunch != e.Schedule.start_lunch || schedule.end_lunch != e.Schedule.end_lunch || schedule.work_type != e.Schedule.work_type)
                { Finish(e, "censored-employer-or-schedule-change"); m_Entries[i] = null; continue; }
                Observe(e, now, time, slot, ref r);
                DateTime followupUntil = e.Group == 2 ? e.FollowupUntil : e.Coverage.End.AddMinutes(15);
                if (now >= followupUntil) { Finish(e, "shift-followup-ended"); m_Entries[i] = null; }
            }
            if (!m_RepairExamplesAdmitted && m_Schedules.EndRepairsCompleted)
                EnrollRepaired(now, time, ref r);
            long hour = now.Ticks / TimeSpan.TicksPerHour;
            if (hour != m_LastHour)
            {
                m_LastHour = hour;
                Enroll(now, time, ref r);
                int active = 0; foreach (var e in m_Entries) if (e != null) active++;
                ProbeLog.Info($"Probe heartbeat {now:yyyy-MM-dd HH:mm}: active={active}, finished-records={m_Finished}, update-ms={elapsed.Elapsed.TotalMilliseconds:F2}; missing samples are not confirmed absence.");
            }
        }
        private void Enroll(DateTime now, float time, ref Readers r)
        {
            // Reservoir sample within each deliberately targeted cohort. No game RNG.
            var random = new System.Random(unchecked((int)(now.Ticks / TimeSpan.TicksPerHour)));
            var selected = new Entry[2, WorkDepartureProbePolicy.CapacityPerGroup];
            var counts = new int[2]; var available = new int[2];
            for (int g = 0; g < 2; g++)
                for (int i = g * WorkDepartureProbePolicy.OrdinaryGroupCapacity; i < (g + 1) * WorkDepartureProbePolicy.OrdinaryGroupCapacity; i++) if (m_Entries[i] == null) available[g]++;
            using var entities = m_Workers.ToEntityArray(Allocator.Temp);
            foreach (var citizen in entities)
            {
                var person = r.Citizens[citizen]; var worker = r.Workers[citizen]; var schedule = r.Schedules[citizen];
                if ((person.m_State & (CitizenFlags.Tourist | CitizenFlags.Commuter | CitizenFlags.MovingAwayReachOC)) != 0 ||
                    schedule.day == -1000 || schedule.dayoff || (schedule.work_from_home && worker.m_Level >= 3) || worker.m_Workplace == Entity.Null ||
                    !WorkDepartureProbePolicy.TryWindow(now, time, schedule.go_to_work, schedule.end_work, out var starts, out var ends)) continue;
                bool duplicate = false; foreach (var e in m_Entries) if (e != null && e.Citizen == citizen) { duplicate = true; break; }
                if (duplicate) continue;
                Entity actor = r.Actor(citizen);
                int group = r.ArrivedLeisure(citizen, actor) ? 0 : 1;
                if (available[group] == 0) continue;
                int n = ++counts[group]; int pick = n <= available[group] ? n - 1 : random.Next(n);
                if (pick >= available[group]) continue;
                selected[group, pick] = new Entry { Citizen = citizen, Employer = worker.m_Workplace, Actor = actor, WorkerLevel = worker.m_Level, WorkerShift = (int)worker.m_Shift,
                    Schedule = schedule, RawEnd = schedule.end_work, Group = group, Coverage = new WorkDepartureProbePolicy.Coverage(starts, ends) };
            }
            for (int g = 0; g < 2; g++)
            {
                int pick = 0;
                for (int i = g * WorkDepartureProbePolicy.OrdinaryGroupCapacity; i < (g + 1) * WorkDepartureProbePolicy.OrdinaryGroupCapacity && pick < Math.Min(counts[g], available[g]); i++)
                {
                    if (m_Entries[i] != null) continue;
                    var e = m_Entries[i] = selected[g, pick++];
                    m_Journeys.Track(e.Citizen,e.Employer,e.Schedule,now,1<<e.Group);
                    ProbeLog.Info($"Probe enrolled {now:yyyy-MM-dd HH:mm}: citizen={e.Citizen}, cohort={(g == 0 ? "arrived-leisure" : "other-onsite")}, employer={e.Employer}, schedule-day={e.Schedule.day}, raw-end={e.RawEnd:R}, normalized-end={WorkDepartureProbePolicy.NormalizeEnd(e.RawEnd):R}, departure={e.Coverage.Start:yyyy-MM-dd HH:mm}, initial-window-close={e.Coverage.Close:yyyy-MM-dd HH:mm}, shift-end={e.Coverage.End:yyyy-MM-dd HH:mm}, partial-initial-window=False. Prospective next-hour cohort; schedule changes censor the record.");
                    Observe(e, now, time, m_LastSlot, ref r);
                }
            }
        }
        private void EnrollRepaired(DateTime now, float time, ref Readers r)
        {
            m_RepairExamplesAdmitted = true;
            int slot = 2 * WorkDepartureProbePolicy.OrdinaryGroupCapacity;
            int admitted = 0, skipped = 0;
            foreach (var repair in m_Schedules.EndRepairExamples)
            {
                if (repair == null || slot >= m_Entries.Length) continue;
                Entity citizen = repair.Citizen;
                if (!r.Workers.TryGetComponent(citizen, out var worker) || !r.Schedules.TryGetComponent(citizen, out var schedule) ||
                    r.Deleted.HasComponent(citizen) || r.Temporary.HasComponent(citizen) ||
                    schedule.day != repair.ScheduleDay || schedule.end_work != repair.NormalizedEnd || schedule.dayoff ||
                    (schedule.work_from_home && worker.m_Level >= 3) || worker.m_Workplace == Entity.Null ||
                    !WorkDepartureProbePolicy.TryRepairedWindow(now, time, schedule.go_to_work, schedule.end_work, out var starts, out var ends))
                { skipped++; continue; }
                bool duplicate = false;
                foreach (var tracked in m_Entries) if (tracked != null && tracked.Citizen == citizen) { duplicate = true; break; }
                if (duplicate) { skipped++; continue; }
                var e = m_Entries[slot++] = new Entry { Citizen = citizen, Employer = worker.m_Workplace,
                    Actor = r.Actor(citizen), WorkerLevel = worker.m_Level, WorkerShift = (int)worker.m_Shift,
                    Schedule = schedule, RawEnd = repair.RawEnd, Group = 2,
                    FollowupUntil = WorkDepartureProbePolicy.RepairFollowupUntil(now, ends),
                    Coverage = new WorkDepartureProbePolicy.Coverage(starts, ends) };
                admitted++;
                m_Journeys.Track(e.Citizen,e.Employer,e.Schedule,now,1<<e.Group);
                ProbeLog.Info($"Probe enrolled {now:yyyy-MM-dd HH:mm}: citizen={citizen}, cohort=corrected-end, employer={e.Employer}, schedule-day={schedule.day}, raw-end={repair.RawEnd:R}, normalized-end={repair.NormalizedEnd:R}, departure={starts:yyyy-MM-dd HH:mm}, initial-window-close={e.Coverage.Close:yyyy-MM-dd HH:mm}, shift-end={ends:yyyy-MM-dd HH:mm}, followup-until={e.FollowupUntil:yyyy-MM-dd HH:mm}, partial-initial-window={now > starts}, already-past-shift={now > ends}. Load-time correction cohort; elapsed periods are not observed history.");
                Observe(e, now, time, m_LastSlot, ref r);
            }
            ProbeLog.Info($"Probe corrected-end cohort {now:yyyy-MM-dd HH:mm}: total-end-repairs={m_Schedules.EndRepairCount}, admitted={admitted}, skipped={skipped}, capacity=32; raw and normalized clocks retained without another simulation edit.");
        }
        private void Observe(Entry e, DateTime now, float time, long slot, ref Readers r)
        {
            Entity workplace = r.Renters.TryGetComponent(e.Employer, out var renter) ? renter.m_Property : e.Employer;
            bool hasPurpose = r.Purposes.TryGetComponent(e.Citizen, out var purpose);
            bool atWork = workplace != Entity.Null && r.Buildings.TryGetComponent(e.Citizen, out var building) && building.m_CurrentBuilding == workplace;
            bool working = atWork && hasPurpose && purpose.m_Purpose == Purpose.Working;
            bool bound = hasPurpose && purpose.m_Purpose == Purpose.GoingToWork;
            int queuedWork = 0, queuedOther = 0;
            if (r.Trips.TryGetBuffer(e.Citizen, out var trips)) foreach (var trip in trips)
            { if (trip.m_Purpose == Purpose.GoingToWork && (trip.m_TargetAgent == e.Employer || trip.m_TargetAgent == workplace)) queuedWork++; else queuedOther++; }
            var actor = r.Actor(e.Citizen);
            bool lingering = r.ArrivedLeisure(e.Citizen, actor);
            bool lunch = Time2WorkWorkerSystem.IsLunchTime(time, new float2(e.Schedule.start_lunch, e.Schedule.end_lunch));
            bool workTime = Time2WorkWorkerSystem.IsTimeToWork(time, new float2(e.Schedule.go_to_work, e.Schedule.end_work));
            double distance = Math.Abs(e.Schedule.go_to_work - time);
            bool initialGate = workTime && !lunch && Math.Min(distance, Math.Abs(1 - distance)) <= .03;
            e.Coverage.Observe(now, lingering, working, bound, queuedWork > 0, lunch);
            string state = $"purpose={(hasPurpose ? purpose.m_Purpose.ToString() : "absent")}, resolved-employer={workplace}, at-employer={atWork}, working={working}, initial-gate={initialGate}, in-work-window={workTime}, lunch={lunch}, queued-work={queuedWork}, queued-other={queuedOther}, actor={actor}, actor-changed={actor != e.Actor}, arrived-leisure={lingering}";
            if (e.LastState != state || slot / 3 != e.LastLogSlot / 3)
            {
                ProbeLog.Info($"Probe sample {now:yyyy-MM-dd HH:mm}: citizen={e.Citizen}, cohort={e.Group}, {state}; meeting={r.Meetings.HasComponent(e.Citizen)}, health={r.Health.HasComponent(e.Citizen)}, social={r.Social.HasComponent(e.Citizen)}, work-provider={r.Providers.HasComponent(e.Employer)}, leisure-component={r.Leisures.HasComponent(e.Citizen)}, area-visitor={r.Visitors.HasComponent(e.Citizen)}, active-current-visit={(r.Visits.HasComponent(e.Citizen) && r.Visits.IsComponentEnabled(e.Citizen))}; citizen-path={r.Path(e.Citizen)}; actor-state={r.Activity(actor)}; actor-path={r.Path(actor)}; position={r.Position(actor)}");
                bool hasBuilding = r.Buildings.TryGetComponent(e.Citizen, out var current);
                bool hasArrival = r.Arrivals.HasComponent(e.Citizen);
                Entity actorTarget = r.Targets.TryGetComponent(actor, out var target) ? target.m_Target : Entity.Null;
                ProbeLog.Info($"Probe arrival handshake {now:yyyy-MM-dd HH:mm}: citizen={e.Citizen}, actor={actor}, work-query={m_WorkMembership.Matches(e.Citizen)}, work-query-without-purpose-veto={m_WorkWithoutPurposeMembership.Matches(e.Citizen)}, leisure-query={m_LeisureMembership.Matches(e.Citizen)}, arrival-query={m_ArrivalMembership.Matches(e.Citizen)}, current-building-present={hasBuilding}, current-building={(hasBuilding ? current.m_CurrentBuilding : Entity.Null)}, current-building-exists={(hasBuilding && current.m_CurrentBuilding != Entity.Null && EntityManager.Exists(current.m_CurrentBuilding))}, citizen-arrived-present={hasArrival}, citizen-arrived-enabled={(hasArrival && r.Arrivals.IsComponentEnabled(e.Citizen))}, trip-buffer={r.Trips.HasBuffer(e.Citizen)}, household-member={r.Households.HasComponent(e.Citizen)}, buyer={r.Buyers.HasComponent(e.Citizen)}, car-keeper-present={r.Cars.HasComponent(e.Citizen)}, car-keeper-enabled={(r.Cars.HasComponent(e.Citizen) && r.Cars.IsComponentEnabled(e.Citizen))}, engaged-activity={r.Activities.HasComponent(e.Citizen)}; {r.GroupState(e.Citizen, actor)}; visitor=[{r.VisitState(e.Citizen, m_Simulation.frameIndex, EntityManager)}]; target-event=[{r.EventState(actorTarget)}]; building-event=[{r.EventState(hasBuilding ? current.m_CurrentBuilding : Entity.Null)}]. Query membership is not full job eligibility; the without-purpose query is hypothetical and does not remove anything.");
                e.LastState = state; e.LastLogSlot = slot;
            }
        }
        private void Finish(Entry e, string reason)
        {
            m_Finished++;
            var c = e.Coverage;
            ProbeLog.Info($"Probe result: citizen={e.Citizen}, cohort={e.Group}, departure={c.Start:yyyy-MM-dd HH:mm}, raw-end={e.RawEnd:R}, normalized-end={e.Schedule.end_work:R}, followup-until={(e.Group == 2 ? e.FollowupUntil : c.End.AddMinutes(15)):yyyy-MM-dd HH:mm}, reason={reason}, outcome={c.Outcome}, samples={c.Samples}, initial-window-samples={c.WindowSamples}, arrived-leisure-window-samples={c.LeisureWindowSamples}, window-covered={c.WindowCovered}, partial-initial-window={c.PartialInitialWindow}, gap={c.Gap}, lunch-overlap={c.Lunch}, working-observed={c.Working}, work-bound-observed={c.WorkBound}, queued-work-observed={c.Queued}. Outcomes are observations, not confirmed absence or proof of causation; censored/partial records must be excluded from complete-shift comparisons.");
        }
        private struct Readers
        {
            internal ComponentLookup<Citizen> Citizens; internal ComponentLookup<Worker> Workers;
            internal ComponentLookup<CitizenSchedule> Schedules; internal ComponentLookup<TravelPurpose> Purposes;
            internal ComponentLookup<CurrentBuilding> Buildings; internal ComponentLookup<PropertyRenter> Renters;
            internal ComponentLookup<CurrentTransport> Transports; internal ComponentLookup<Resident> Residents;
            internal ComponentLookup<HumanCurrentLane> Lanes; internal ComponentLookup<HumanNavigation> Navigation;
            internal ComponentLookup<Divert> Diverts; internal ComponentLookup<Target> Targets;
            internal ComponentLookup<PathOwner> Paths; internal ComponentLookup<PathInformation> PathInfo;
            internal ComponentLookup<Game.Objects.Transform> Positions; internal BufferLookup<TripNeeded> Trips;
            internal ComponentLookup<AttendingMeeting> Meetings; internal ComponentLookup<HealthProblem> Health;
            internal ComponentLookup<SocialTripData> Social; internal ComponentLookup<WorkProvider> Providers;
            internal ComponentLookup<CurrentVehicle> Vehicles; internal ComponentLookup<Game.Vehicles.Controller> Controllers;
            internal ComponentLookup<Deleted> Deleted; internal ComponentLookup<Temp> Temporary;
            internal ComponentLookup<Leisure> Leisures; internal ComponentLookup<AreaVisitor> Visitors;
            internal ComponentLookup<LeisureState> LeisureStates; internal ComponentLookup<CurrentVisit> Visits;
            internal ComponentLookup<Arrived> Arrivals; internal ComponentLookup<HouseholdMember> Households;
            internal ComponentLookup<ResourceBuyer> Buyers; internal ComponentLookup<GroupMember> Groups;
            internal ComponentLookup<EngagedInActivity> Activities; internal ComponentLookup<Game.Agents.Visitor> VisitorTags;
            internal BufferLookup<GroupCreature> GroupCreatures; internal BufferLookup<VisitedLeisures> Visited;
            internal ComponentLookup<SpecialEventData> Events; internal ComponentLookup<CarKeeper> Cars;
            internal string GroupState(Entity citizen, Entity actor)
            {
                bool member = Groups.TryGetComponent(actor, out var group);
                bool leader = GroupCreatures.TryGetBuffer(actor, out var members);
                return $"actor-group-member={member}, actor-group-leader={(member ? group.m_Leader : Entity.Null)}, actor-group-buffer={leader}, actor-group-count={(leader ? members.Length : 0)}, citizen-engaged-activity={Activities.HasComponent(citizen)}";
            }
            internal string VisitState(Entity citizen, uint frame, EntityManager manager)
            {
                bool present = Visitors.TryGetComponent(citizen, out var visitor);
                bool enabled = present && Visitors.IsComponentEnabled(citizen);
                Entity linked = present ? visitor.m_VisitorEntity : Entity.Null;
                bool hasState = LeisureStates.TryGetComponent(linked, out var state);
                bool hasLeisure = Leisures.TryGetComponent(citizen, out var leisure);
                bool visited = Visited.TryGetBuffer(linked, out var stops);
                return $"area-present={present},area-enabled={enabled},visitor-entity={linked},visitor-exists={(linked != Entity.Null && manager.Exists(linked))},visitor-tag={VisitorTags.HasComponent(linked)},visitor-deleted={Deleted.HasComponent(linked)},linked-leisure-state={hasState},district={(hasState ? state.m_LeisureDistrict : Entity.Null)},first-update={(hasState && state.m_FirstUpdateAtTarget)},change-frame={(hasState ? state.m_LeisureChangeFrame : 0)},target-visits={(hasState ? state.m_TargetVisitCount : 0)},visit-amenities={(hasState && state.m_VisitAmenities)},visited-buffer={visited},visited-count={(visited ? stops.Length : 0)},leisure-present={hasLeisure},leisure-target={(hasLeisure ? leisure.m_TargetAgent : Entity.Null)},leisure-deadline={(hasLeisure ? leisure.m_LastPossibleFrame : 0)},leisure-deadline-present={hasLeisure},frame={frame},round-before-obligation={(hasLeisure && LocationVisitLifecycle.MayContinueRoundBeforeObligation(citizen, frame, ref Leisures, ref Visitors, ref LeisureStates))}";
            }
            internal string EventState(Entity provider)
            {
                if (!Events.TryGetComponent(provider, out var entry)) return "absent";
                return $"provider={provider},day={entry.day},start={entry.start_time:R},duration={entry.duration:R},early-offset={entry.early_start_offset:R},window-evaluated=False";
            }
            internal Entity Actor(Entity citizen) => Transports.TryGetComponent(citizen, out var t) ? t.m_CurrentTransport : Entity.Null;
            internal bool ArrivedLeisure(Entity citizen, Entity actor) => Purposes.TryGetComponent(citizen, out var p) && p.m_Purpose == Purpose.Leisure &&
                Residents.TryGetComponent(actor, out var resident) && resident.m_Citizen == citizen &&
                (resident.m_Flags & (ResidentFlags.Arrived | ResidentFlags.Hangaround)) != 0;
            internal string Path(Entity entity)
            {
                string owner = Paths.TryGetComponent(entity, out var p) ? $"{p.m_State}/index={p.m_ElementIndex}" : "absent";
                return PathInfo.TryGetComponent(entity, out var info) ? $"{owner}/destination={info.m_Destination}/duration={info.m_Duration:F1}/distance={info.m_Distance:F1}" : owner;
            }
            internal string Position(Entity entity) => Positions.TryGetComponent(entity, out var p) ? $"{p.m_Position.x:F1}/{p.m_Position.y:F1}/{p.m_Position.z:F1}" : "unknown";
            internal string Activity(Entity actor)
            {
                bool resident = Residents.TryGetComponent(actor, out var r), lane = Lanes.TryGetComponent(actor, out var l),
                    divert = Diverts.TryGetComponent(actor, out var d), target = Targets.TryGetComponent(actor, out var t), nav = Navigation.TryGetComponent(actor, out var n);
                Entity vehicle = Vehicles.TryGetComponent(actor, out var v) ? v.m_Vehicle : Entity.Null;
                Entity root = Controllers.TryGetComponent(vehicle, out var c) ? c.m_Controller : vehicle;
                return $"flags={(resident ? r.m_Flags.ToString() : "absent")},timer={(resident ? r.m_Timer.ToString() : "absent")},lane={(lane ? l.m_Lane : Entity.Null)},lane-flags={(lane ? l.m_Flags.ToString() : "absent")},activity={(nav ? n.m_LastActivity.ToString() : "absent")},target-activity={(nav ? n.m_TargetActivity.ToString() : "absent")},target={(target ? t.m_Target : Entity.Null)},divert={(divert ? d.m_Purpose.ToString() : "absent")},divert-data={(divert ? d.m_Data.ToString() : "absent")},vehicle={vehicle},root={root},root-path={Path(root)}";
            }
        }
    }
}
#endif
