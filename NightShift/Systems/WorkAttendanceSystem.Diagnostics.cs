using System;
using System.Text;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Companies;
using Game.Pathfind;
using Time2Work.Components;
using Time2Work.Utils;
using Unity.Entities;
using Unity.Mathematics;

namespace Time2Work.Systems
{
    public partial class WorkAttendanceSystem
    {
        private readonly WorkDiagnosticWatchlist m_DiagnosticWatches = new WorkDiagnosticWatchlist();
        private Game.Simulation.SimulationSystem m_DiagnosticSimulation;
        private EntityQuery m_DiagnosticClockQuery;

        // These optional reads are registered BEFORE completing the observer's
        // dependencies. No simulation job, component or command buffer is changed.
        private WorkDiagnosticSample PrepareWorkDiagnostics() => new WorkDiagnosticSample
        {
            Time = m_Time.normalizedTime,
            Hour = m_Time.GetCurrentDateTime().Ticks / TimeSpan.TicksPerHour,
            CalendarDay = m_Time.GetCurrentDateTime().Day,
            CalendarHour = m_Time.GetCurrentDateTime().Hour,
            Frame = m_DiagnosticSimulation.frameIndex,
            Watches = m_DiagnosticWatches,
            Buildings = GetComponentLookup<Building>(true),
            OutsideConnections = GetComponentLookup<Game.Objects.OutsideConnection>(true),
            Deleted = GetComponentLookup<Deleted>(true),
            Households = GetComponentLookup<HouseholdMember>(true),
            Meetings = GetComponentLookup<AttendingMeeting>(true),
            Health = GetComponentLookup<HealthProblem>(true),
            Buyers = GetComponentLookup<ResourceBuyer>(true),
            Social = GetComponentLookup<SocialTripData>(true),
            Paths = GetComponentLookup<PathOwner>(true),
            Providers = GetComponentLookup<WorkProvider>(true),
            Trips = GetBufferLookup<TripNeeded>(true),
            Workers = GetComponentLookup<Worker>(true),
            Schedules = GetComponentLookup<CitizenSchedule>(true),
            Shoppers = GetComponentLookup<Shopper>(true),
            Transports = GetComponentLookup<CurrentTransport>(true),
            Vehicles = GetComponentLookup<Game.Creatures.CurrentVehicle>(true),
            Controllers = GetComponentLookup<Game.Vehicles.Controller>(true),
            Residents = GetComponentLookup<Game.Creatures.Resident>(true),
            PathInformation = GetComponentLookup<PathInformation>(true),
            Targets = GetComponentLookup<Target>(true),
            Leisures = GetComponentLookup<Leisure>(true),
            AreaVisitors = GetComponentLookup<AreaVisitor>(true),
            LeisureStates = GetComponentLookup<LeisureState>(true),
            Visits = GetComponentLookup<CurrentVisit>(true),
            Transforms = GetComponentLookup<Game.Objects.Transform>(true),
            ClockData = GetComponentLookup<TimeData>(true),
            Arrivals = GetComponentLookup<Arrived>(true),
            Diverts = GetComponentLookup<Game.Creatures.Divert>(true),
            HumanLanes = GetComponentLookup<Game.Creatures.HumanCurrentLane>(true),
            HumanNavigation = GetComponentLookup<Game.Creatures.HumanNavigation>(true),
            PathElements = GetBufferLookup<PathElement>(true)
        };

        private sealed class WorkDiagnosticSample
        {
            internal float Time;
            internal long Hour;
            internal int CalendarDay;
            internal int CalendarHour;
            internal int SimulationDay;
            internal bool HasSimulationDay;
            internal uint Frame;
            internal WorkDiagnosticWatchlist Watches;
            internal ComponentLookup<Building> Buildings;
            internal ComponentLookup<Game.Objects.OutsideConnection> OutsideConnections;
            internal ComponentLookup<Deleted> Deleted;
            internal ComponentLookup<HouseholdMember> Households;
            internal ComponentLookup<AttendingMeeting> Meetings;
            internal ComponentLookup<HealthProblem> Health;
            internal ComponentLookup<ResourceBuyer> Buyers;
            internal ComponentLookup<SocialTripData> Social;
            internal ComponentLookup<PathOwner> Paths;
            internal ComponentLookup<WorkProvider> Providers;
            internal BufferLookup<TripNeeded> Trips;
            internal ComponentLookup<Worker> Workers;
            internal ComponentLookup<CitizenSchedule> Schedules;
            internal ComponentLookup<Shopper> Shoppers;
            internal ComponentLookup<CurrentTransport> Transports;
            internal ComponentLookup<Game.Creatures.CurrentVehicle> Vehicles;
            internal ComponentLookup<Game.Vehicles.Controller> Controllers;
            internal ComponentLookup<Game.Creatures.Resident> Residents;
            internal ComponentLookup<PathInformation> PathInformation;
            internal ComponentLookup<Target> Targets;
            internal ComponentLookup<Leisure> Leisures;
            internal ComponentLookup<AreaVisitor> AreaVisitors;
            internal ComponentLookup<LeisureState> LeisureStates;
            internal ComponentLookup<CurrentVisit> Visits;
            internal ComponentLookup<Game.Objects.Transform> Transforms;
            internal ComponentLookup<TimeData> ClockData;
            internal ComponentLookup<Arrived> Arrivals;
            internal ComponentLookup<Game.Creatures.Divert> Diverts;
            internal ComponentLookup<Game.Creatures.HumanCurrentLane> HumanLanes;
            internal ComponentLookup<Game.Creatures.HumanNavigation> HumanNavigation;
            internal BufferLookup<PathElement> PathElements;
            private int Assigned, OutsideWindow, Lunch, InvalidSchedule, Due, AtWork, Working, Going, Queued;
            private int InvalidWorkplace, NoProvider, NoLocation, MissingTripBuffer, AtHome, GateClosedAtHome;
            private int Meeting, HealthContext, BuyerContext, SocialContext, PathPending, PathFailed, PathStuck, NotWorking;
            private int IdleCandidates, IdleHomeGateClosed, QueuedOtherWorkplace;
            private readonly int[] Purposes = new int[(int)Game.Citizens.Purpose.Count];
            private int NoPurpose;
            private readonly string[] Examples = new string[3];
            private int ExampleCount;
            private int OutOfRangeBounds, EqualWorkBounds, ScheduleDayDiffers;
            private int WorkingPurpose, WorkingElsewhere, AtWorkOtherPurpose, CitizenPathPresent;
            private int ShoppingBuildingTimer, ShoppingTransport, ShoppingNoBuildingOrTransport, ShoppingOther;
            private int ShoppingTimer, TransportPresent, TransportValid, ProtectedRounds;
            private int ShoppingLongPlanned, ShoppingNonfiniteTimer, ShoppingExpiredAtBuilding;
            private readonly int[] Decisions = new int[11];
            private readonly int[] IdleHomeLateness = new int[4];
            private readonly ScheduleDiagnosticSummary ScheduleFreshness = new ScheduleDiagnosticSummary();
            // One working and one non-working stale example per hourly scan.
            private readonly string[] StaleScheduleExamples = new string[2];

            internal void ObserveSchedule(Entity citizen, Worker worker, CitizenSchedule schedule,
                bool onsite, bool working, bool going, Game.Citizens.Purpose purpose, bool hasPurpose, Entity workplace)
            {
                bool initialized = schedule.day != -1000;
                var freshness = ScheduleFreshness.Observe(schedule.day, SimulationDay, CalendarHour,
                    HasSimulationDay, initialized && onsite, working, going);
                if (freshness != ScheduleDiagnosticSummary.Freshness.PreviousDay &&
                    freshness != ScheduleDiagnosticSummary.Freshness.OlderDay &&
                    freshness != ScheduleDiagnosticSummary.Freshness.FutureDay) return;
                int slot = working ? 0 : 1;
                if (StaleScheduleExamples[slot] != null) return;
                StaleScheduleExamples[slot] = $"citizen={citizen} schedule-day={schedule.day} freshness={freshness} " +
                    $"working-at-current-employer={working} going-to-work-purpose={going} purpose={(hasPurpose ? purpose.ToString() : "absent")} " +
                    $"workplace={worker.m_Workplace} resolved={workplace} shift={worker.m_Shift} sector={schedule.work_type} " +
                    $"day-off={schedule.dayoff} remote={schedule.work_from_home && worker.m_Level >= 3} " +
                    $"depart={schedule.go_to_work:F5} start={schedule.start_work:F5} end={schedule.end_work:F5}";
            }

            private enum StartDecision { WorkingPurpose, GoingPurpose, OtherPurpose, Health, Buyer,
                MissingQueryData, Meeting, ProtectedRound, NoWorkplace, AtWorkplace, GateClosedOrReady }

            internal void Observe(EntityManager manager, Entity citizen, Worker worker, CitizenSchedule schedule,
                Entity workplace, Game.Citizens.Purpose purpose, bool hasPurpose,
                ref ComponentLookup<CurrentBuilding> locations, ref ComponentLookup<PropertyRenter> renters)
            {
                Assigned++;
                if (HasSimulationDay && schedule.day != SimulationDay) ScheduleDayDiffers++;
                if (Finite(schedule.go_to_work) && Finite(schedule.end_work))
                {
                    if (schedule.go_to_work < 0 || schedule.go_to_work >= 1 || schedule.end_work < 0 || schedule.end_work >= 1)
                        OutOfRangeBounds++;
                    if (schedule.go_to_work == schedule.end_work) EqualWorkBounds++;
                }
                if (!Finite(schedule.go_to_work) || !Finite(schedule.end_work) ||
                    !Finite(schedule.start_lunch) || !Finite(schedule.end_lunch))
                { InvalidSchedule++; return; }
                // Use the SAME work/lunch windows as GoToWorkJob; this is a
                // snapshot of eligibility, not proof that this worker was skipped.
                if (!Time2WorkWorkerSystem.IsTimeToWork(Time, new float2(schedule.go_to_work, schedule.end_work)))
                { OutsideWindow++; return; }
                if (Time2WorkWorkerSystem.IsLunchTime(Time, new float2(schedule.start_lunch, schedule.end_lunch)))
                { Lunch++; return; }
                Due++;
                if (hasPurpose && (uint)purpose < (uint)Purposes.Length) Purposes[(int)purpose]++;
                else NoPurpose++;

                bool validWorkplace = workplace != Entity.Null && manager.Exists(workplace) &&
                    !Deleted.HasComponent(workplace) && !Deleted.HasComponent(worker.m_Workplace) &&
                    (Buildings.HasComponent(workplace) || OutsideConnections.HasComponent(workplace));
                if (!validWorkplace) InvalidWorkplace++;
                if (!Providers.HasComponent(worker.m_Workplace)) NoProvider++;
                bool hasLocation = locations.TryGetComponent(citizen, out var location);
                bool atWork = validWorkplace && hasLocation && location.m_CurrentBuilding == workplace;
                bool working = atWork && hasPurpose && purpose == Game.Citizens.Purpose.Working;
                bool going = hasPurpose && purpose == Game.Citizens.Purpose.GoingToWork;
                bool queued = false, queuedOther = false, hasTrips = Trips.TryGetBuffer(citizen, out var trips);
                if (hasTrips)
                    for (int i = 0; i < trips.Length; i++)
                        if (trips[i].m_Purpose == Game.Citizens.Purpose.GoingToWork)
                        {
                            queued = true;
                            if (trips[i].m_TargetAgent != worker.m_Workplace && trips[i].m_TargetAgent != workplace)
                                queuedOther = true;
                        }
                if (atWork) AtWork++;
                if (working) Working++;
                else NotWorking++;
                if (going) Going++;
                if (queued) Queued++;
                if (queuedOther) QueuedOtherWorkplace++;
                if (!hasTrips) MissingTripBuffer++;
                if (!hasLocation) NoLocation++;
                if (Meetings.HasComponent(citizen)) Meeting++;
                if (Health.HasComponent(citizen)) HealthContext++;
                if (Buyers.HasComponent(citizen)) BuyerContext++;
                if (Social.HasComponent(citizen)) SocialContext++;
                bool hasPath = Paths.TryGetComponent(citizen, out var pathOwner);
                PathFlags path = hasPath ? pathOwner.m_State : 0;
                if (hasPath) CitizenPathPresent++;
                if ((path & PathFlags.Pending) != 0) PathPending++;
                if ((path & PathFlags.Failed) != 0 || purpose == Game.Citizens.Purpose.PathFailed) PathFailed++;
                if ((path & PathFlags.Stuck) != 0) PathStuck++;
                bool atHome = hasLocation && Households.TryGetComponent(citizen, out var member) &&
                    renters.TryGetComponent(member.m_Household, out var home) && home.m_Property != Entity.Null &&
                    location.m_CurrentBuilding == home.m_Property;
                if (atHome) AtHome++;
                bool hasTransport = Transports.TryGetComponent(citizen, out var transport);
                bool validTransport = hasTransport && Exists(manager, transport.m_CurrentTransport);
                if (hasTransport) TransportPresent++;
                if (validTransport) TransportValid++;
                bool inBuilding = hasLocation && Exists(manager, location.m_CurrentBuilding);
                bool suspiciousShoppingStay = false;
                if (hasPurpose && purpose == Game.Citizens.Purpose.Working)
                { WorkingPurpose++; if (!working) WorkingElsewhere++; }
                if (atWork && !working) AtWorkOtherPurpose++;
                if (hasPurpose && purpose == Game.Citizens.Purpose.Shopping)
                {
                    bool timer = Shoppers.TryGetComponent(citizen, out var shoppingClock);
                    if (timer) ShoppingTimer++;
                    if (timer)
                    {
                        float planned = WorkDiagnosticWatchlist.CircularMinutes(shoppingClock.start_time, shoppingClock.duration);
                        float elapsed = WorkDiagnosticWatchlist.CircularMinutes(shoppingClock.start_time, Time);
                        bool nonfinite = !Finite(planned) || !Finite(elapsed);
                        bool longStay = !nonfinite && planned >= 360f;
                        bool expired = !nonfinite && elapsed >= planned;
                        if (nonfinite) ShoppingNonfiniteTimer++;
                        if (longStay) ShoppingLongPlanned++;
                        if (inBuilding && expired) ShoppingExpiredAtBuilding++;
                        suspiciousShoppingStay = inBuilding && (nonfinite || longStay || expired);
                    }
                    // Exclusive context bins, not assertions of successful arrival.
                    if (inBuilding && timer) ShoppingBuildingTimer++;
                    else if (validTransport) ShoppingTransport++;
                    else if (!inBuilding) ShoppingNoBuildingOrTransport++;
                    else ShoppingOther++;
                }

                // Mirror the existing start/lunch gate exactly, including the
                // special case that prevents a first departure from home at lunch.
                double startDistance = Math.Min(Math.Abs(schedule.go_to_work - Time), Math.Abs(1 - (schedule.go_to_work - Time)));
                double lunchDistance = Math.Min(Math.Abs(schedule.end_lunch - Time), Math.Abs(1 - (schedule.end_lunch - Time)));
                bool canStart = startDistance <= 0.03 || (!atHome && lunchDistance <= 0.04);
                bool protectedRound = LocationVisitLifecycle.MayContinueRoundBeforeObligation(citizen, Frame,
                    ref Leisures, ref AreaVisitors, ref LeisureStates);
                if (protectedRound) ProtectedRounds++;
                Entity dispatchWorkplace = ResolveWorkplace(worker, ref renters);
                bool atDispatchWorkplace = hasLocation && dispatchWorkplace != Entity.Null && location.m_CurrentBuilding == dispatchWorkplace;
                // Mirror worker gates; provider/deleted anomalies and queued trips
                // are context, not vetoes in the current worker implementation.
                StartDecision decision = hasPurpose ? (purpose == Game.Citizens.Purpose.Working ? StartDecision.WorkingPurpose :
                    purpose == Game.Citizens.Purpose.GoingToWork ? StartDecision.GoingPurpose : StartDecision.OtherPurpose) :
                    Health.HasComponent(citizen) ? StartDecision.Health : Buyers.HasComponent(citizen) ? StartDecision.Buyer :
                    !hasLocation || !hasTrips ? StartDecision.MissingQueryData : Meetings.HasComponent(citizen) ? StartDecision.Meeting :
                    protectedRound ? StartDecision.ProtectedRound : dispatchWorkplace == Entity.Null ? StartDecision.NoWorkplace :
                    atDispatchWorkplace ? StartDecision.AtWorkplace : StartDecision.GateClosedOrReady;
                Decisions[(int)decision]++;
                bool queryIdleHome = decision == StartDecision.GateClosedOrReady && atHome;
                if (decision == StartDecision.GateClosedOrReady)
                {
                    if (canStart) ReadyToRequest++; else ClosedDepartureGate++;
                    if (queryIdleHome && WorkDiagnosticWatchlist.HasUsableWorkBounds(schedule.go_to_work, schedule.end_work))
                    {
                        float late = WorkDiagnosticWatchlist.CircularMinutes(schedule.go_to_work, Time);
                        IdleHomeLateness[late <= 30 ? 0 : late <= 60 ? 1 : late <= 120 ? 2 : 3]++;
                    }
                }
                bool idleCandidate = !hasPurpose && !Health.HasComponent(citizen) &&
                    !Buyers.HasComponent(citizen) && hasLocation && hasTrips && !atWork && !queued;
                if (idleCandidate) IdleCandidates++;
                if (idleCandidate && atHome && !canStart) IdleHomeGateClosed++;
                if (atHome && !atWork && !going && !queued && !canStart) GateClosedAtHome++;
                if (!working && !going && !queued && !atWork && ExampleCount < Examples.Length)
                    Examples[ExampleCount++] = $"citizen={citizen} sector={(Time2WorkWorkerSystem.WorkType)schedule.work_type} shift={worker.m_Shift} " +
                        $"purpose={(hasPurpose ? purpose.ToString() : "absent")} home={atHome} location={(hasLocation ? location.m_CurrentBuilding : Entity.Null)} " +
                        $"workplace={worker.m_Workplace} resolved={workplace} valid={validWorkplace} provider={Providers.HasComponent(worker.m_Workplace)} " +
                        $"depart={schedule.go_to_work:F4} start={schedule.start_work:F4} end={schedule.end_work:F4} now={Time:F4} " +
                        $"departure-gate-open={canStart} idle-start-candidate={idleCandidate} meeting={Meetings.HasComponent(citizen)} health={Health.HasComponent(citizen)} buyer={Buyers.HasComponent(citizen)} social={Social.HasComponent(citizen)} path={path} has-path={hasPath}";
                int category = suspiciousShoppingStay ? 3 : hasPurpose && purpose == Game.Citizens.Purpose.Shopping && !inBuilding ? 0 :
                    queryIdleHome && !canStart && !queued ? 1 :
                    hasPurpose && purpose == Game.Citizens.Purpose.Leisure && inBuilding ? 2 : -1;
                if (category >= 0) Watches.TryAdd(Key(citizen), category, Hour);
            }

            private int ReadyToRequest, ClosedDepartureGate;

            internal void ReadSimulationDay(EntityQuery clockQuery)
            {
                // Called after all optional readers' dependencies are completed.
                if (!clockQuery.IsEmptyIgnoreFilter && ClockData.TryGetComponent(clockQuery.GetSingletonEntity(), out var clock))
                {
                    SimulationDay = Time2WorkTimeSystem.GetDay(Frame, clock);
                    HasSimulationDay = true;
                }
            }

            private bool Exists(EntityManager manager, Entity entity)
                => entity != Entity.Null && manager.Exists(entity) && !Deleted.HasComponent(entity);

            private static long Key(Entity entity) => ((long)entity.Version << 32) | (uint)entity.Index;

            private Entity ResolveWorkplace(Worker worker, ref ComponentLookup<PropertyRenter> renters)
                => renters.TryGetComponent(worker.m_Workplace, out var renter) ? renter.m_Property :
                    Buildings.HasComponent(worker.m_Workplace) || OutsideConnections.HasComponent(worker.m_Workplace) ? worker.m_Workplace : Entity.Null;

            internal void Report(DateTime now)
            {
                var freshness = new StringBuilder();
                for (int i = 0; i < ScheduleFreshness.Buckets.Length; i++)
                {
                    var counts = ScheduleFreshness.Buckets[i];
                    string name = ScheduleDiagnosticSummary.Names[i];
                    freshness.Append($" {name}-workers={counts.Workers} {name}-onsite={counts.Onsite} {name}-working={counts.Working} {name}-going={counts.Going};");
                }
                Mod.log.Info($"Work schedule freshness {now:yyyy-MM-dd HH:mm}: expected-schedule-day={(HasSimulationDay ? WorkAttendanceTracker.WorkdayScheduleDay(SimulationDay, CalendarHour).ToString() : "unknown")};{freshness} " +
                    "Hourly resident-worker counts, including uninitialized schedules. Working requires the current employer building match regardless of cached onsite status; freshness is a date comparison, not a proven refresh timestamp.");
                foreach (string example in StaleScheduleExamples)
                    if (example != null) Mod.log.Info($"Work schedule stale example {now:yyyy-MM-dd HH:mm}: {example}. Bounded snapshot sample; an old date does not prove inability to work.");
                Mod.log.Info($"Work diagnostics {now:yyyy-MM-dd HH:mm}: assigned-onsite={Assigned}, outside-work-window={OutsideWindow}, lunch-window={Lunch}, invalid-schedule={InvalidSchedule}, " +
                    $"in-work-window={Due}, at-workplace={AtWork}, working-at-workplace={Working}, going-to-work={Going}, queued-work-trip={Queued}, not-working-at-workplace={NotWorking}; " +
                    $"invalid-workplace={InvalidWorkplace}, no-work-provider={NoProvider}, missing-location={NoLocation}, missing-trip-buffer={MissingTripBuffer}, at-home={AtHome}, " +
                    $"at-home-without-work-trip-outside-departure-gate={GateClosedAtHome}, meeting-context={Meeting}, health-context={HealthContext}, social-context={SocialContext}, " +
                    $"buyer-context={BuyerContext}, idle-start-candidates={IdleCandidates}, idle-home-candidates-outside-departure-gate={IdleHomeGateClosed}, queued-other-workplace={QueuedOtherWorkplace}, " +
                    $"path-pending={PathPending}, path-failed={PathFailed}, path-stuck={PathStuck}. Context counts overlap, refer only to onsite assignments inside their work window excluding lunch, and do not prove causation or completed trips.");
                var purposes = new StringBuilder();
                for (int i = 0; i < Purposes.Length; i++)
                    if (Purposes[i] != 0) purposes.Append($" {(Game.Citizens.Purpose)i}={Purposes[i]}");
                Mod.log.Info($"Work diagnostic purposes {now:yyyy-MM-dd HH:mm}: absent={NoPurpose};{purposes}");
                for (int i = 0; i < ExampleCount; i++)
                    Mod.log.Info($"Work diagnostic example {now:yyyy-MM-dd HH:mm}: {Examples[i]}. Bounded snapshot example, not a confirmed missed shift.");
                Mod.log.Info($"Work diagnostic contexts {now:yyyy-MM-dd HH:mm}: shopping-building-with-timer={ShoppingBuildingTimer}, shopping-valid-transport={ShoppingTransport}, " +
                    $"shopping-no-building-or-valid-transport={ShoppingNoBuildingOrTransport}, shopping-other-building={ShoppingOther}, shopping-with-timer={ShoppingTimer}; " +
                    $"shopping-planned-mod-day-at-least-6h={ShoppingLongPlanned}, shopping-nonfinite-timer={ShoppingNonfiniteTimer}, shopping-expired-at-building={ShoppingExpiredAtBuilding}; " +
                    $"current-transport-present={TransportPresent}, current-transport-valid={TransportValid}, citizen-path-present={CitizenPathPresent}, " +
                    $"working-purpose={WorkingPurpose}, working-away-from-current-employer={WorkingElsewhere}, at-employer-other-purpose={AtWorkOtherPurpose}, protected-round={ProtectedRounds}; " +
                    $"out-of-range-work-bounds={OutOfRangeBounds}, equal-work-bounds={EqualWorkBounds}, simulation-day-index={(HasSimulationDay ? SimulationDay.ToString() : "unknown")}, schedule-day-differs-from-simulation={ScheduleDayDiffers}. " +
                    "Shopping bins partition Shopping purpose, not confirmed arrival/travel outcomes. Schedule day differences can be normal before the daily refresh.");
                var decisions = new StringBuilder();
                for (int i = 0; i < Decisions.Length; i++)
                    decisions.Append($" {(StartDecision)i}={Decisions[i]}");
                Mod.log.Info($"Work diagnostic decisions {now:yyyy-MM-dd HH:mm}:{decisions}; ready-to-request={ReadyToRequest}, departure-gate-closed={ClosedDepartureGate}; " +
                    $"idle-home-departure-age-0-30={IdleHomeLateness[0]}, age-30-60={IdleHomeLateness[1]}, age-60-120={IdleHomeLateness[2]}, age-over-120={IdleHomeLateness[3]}. " +
                    "Exclusive primary worker-gate states inside work time excluding lunch; logical eligibility only, not frame dispatch. Queued trips remain context, not an existing worker veto. No departure rule changed.");
            }

            internal void ReportWatches(EntityManager manager, DateTime now, ref ComponentLookup<TravelPurpose> purposes,
                ref ComponentLookup<CurrentBuilding> locations, ref ComponentLookup<PropertyRenter> renters)
            {
                foreach (var watch in Watches.Entries)
                {
                    if (watch == null) continue;
                    Entity citizen = new Entity { Index = (int)watch.Citizen, Version = (int)(watch.Citizen >> 32) };
                    string prefix = $"Work diagnostic watch {now:yyyy-MM-dd HH:mm}: citizen={citizen} category={watch.Category} first-observed-hours-ago={Hour - watch.FirstHour}";
                    if (!Exists(manager, citizen) || !Workers.TryGetComponent(citizen, out var worker) ||
                        !Schedules.TryGetComponent(citizen, out var schedule))
                    {
                        Mod.log.Info(prefix + "; status=missing-deleted-or-no-worker-schedule. Identity includes entity version; no replacement citizen was substituted.");
                        watch.HasPosition = false;
                        continue;
                    }
                    Entity workplace = ResolveWorkplace(worker, ref renters);
                    bool hasPurpose = purposes.TryGetComponent(citizen, out var purpose);
                    bool hasLocation = locations.TryGetComponent(citizen, out var location);
                    bool hasTransport = Transports.TryGetComponent(citizen, out var transport);
                    Entity actor = hasTransport ? transport.m_CurrentTransport : Entity.Null;
                    bool actorExists = Exists(manager, actor);
                    bool hasVehicle = actorExists && Vehicles.TryGetComponent(actor, out _);
                    Entity vehicle = hasVehicle ? Vehicles[actor].m_Vehicle : Entity.Null;
                    bool vehicleExists = Exists(manager, vehicle);
                    Entity controller = vehicleExists && Controllers.TryGetComponent(vehicle, out var control) ? control.m_Controller : Entity.Null;
                    bool controllerExists = Exists(manager, controller);
                    Entity root = controllerExists ? controller : vehicleExists ? vehicle : actorExists ? actor : citizen;
                    bool actorBacklink = actorExists && Residents.TryGetComponent(actor, out var resident) && resident.m_Citizen == citizen;
                    bool hasShopper = Shoppers.TryGetComponent(citizen, out var shopper);
                    bool shoppingPurpose = hasPurpose && (purpose.m_Purpose == Game.Citizens.Purpose.Shopping || purpose.m_Purpose == Game.Citizens.Purpose.CompanyShopping);
                    bool atBuilding = hasLocation && location.m_CurrentBuilding != Entity.Null;
                    bool repairEligible = shoppingPurpose && atBuilding && !hasTransport;
                    string timer = hasShopper ? $"version={shopper.version},start={shopper.start_time:R},end={shopper.duration:R}," +
                        $"planned-min={WorkDiagnosticWatchlist.CircularMinutes(shopper.start_time, shopper.duration):F3},elapsed-mod-day-min={WorkDiagnosticWatchlist.CircularMinutes(shopper.start_time, Time):F3}," +
                        $"repair-eligible={repairEligible},effective-shopping-planned-min={ShoppingDwellPolicy.CompletionDuration(shopper.start_time, shopper.duration, shoppingPurpose, atBuilding, hasTransport) * 1440f:F3}" : "absent";
                    bool hasTarget = Targets.TryGetComponent(citizen, out var target);
                    bool protectedRound = LocationVisitLifecycle.MayContinueRoundBeforeObligation(citizen, Frame,
                        ref Leisures, ref AreaVisitors, ref LeisureStates);
                    bool atHome = hasLocation && Households.TryGetComponent(citizen, out var member) &&
                        renters.TryGetComponent(member.m_Household, out var home) && home.m_Property != Entity.Null && location.m_CurrentBuilding == home.m_Property;
                    bool hasTrips = Trips.TryGetBuffer(citizen, out var trips);
                    int matchingWork = 0, otherWork = 0;
                    if (hasTrips)
                        for (int i = 0; i < trips.Length; i++)
                            if (trips[i].m_Purpose == Game.Citizens.Purpose.GoingToWork)
                            {
                                if (trips[i].m_TargetAgent == worker.m_Workplace || trips[i].m_TargetAgent == workplace) matchingWork++;
                                else otherWork++;
                            }
                    bool inWindow = Finite(schedule.go_to_work) && Finite(schedule.end_work) &&
                        Time2WorkWorkerSystem.IsTimeToWork(Time, new float2(schedule.go_to_work, schedule.end_work));
                    bool usableBounds = inWindow && WorkDiagnosticWatchlist.HasUsableWorkBounds(schedule.go_to_work, schedule.end_work);
                    string departureAge = usableBounds ? WorkDiagnosticWatchlist.CircularMinutes(schedule.go_to_work, Time).ToString("F1") : "unknown-or-outside-window";
                    string remaining = usableBounds ? WorkDiagnosticWatchlist.CircularMinutes(Time, schedule.end_work).ToString("F1") : "unknown-or-outside-window";
                    bool employerChanged = watch.Observed && watch.Employer != Key(worker.m_Workplace);
                    bool shiftChanged = watch.Observed && watch.Shift != (int)worker.m_Shift;
                    bool purposeChanged = watch.Observed && (watch.HasPurpose != hasPurpose || hasPurpose && watch.Purpose != (int)purpose.m_Purpose);
                    Entity positionEntity = root;
                    bool hasPosition = Transforms.TryGetComponent(positionEntity, out var transform);
                    // Some actors/controllers carry no transform: try actor only,
                    // never recurse or search the world for a position.
                    if (!hasPosition && actorExists && actor != root)
                    { positionEntity = actor; hasPosition = Transforms.TryGetComponent(actor, out transform); }
                    hasPosition &= math.all(math.isfinite(transform.m_Position));
                    bool comparablePosition = hasPosition && watch.HasPosition && watch.PositionEntity == Key(positionEntity) && watch.PreviousHour == Hour - 1;
                    string movement = comparablePosition ? math.distance(watch.Position, transform.m_Position).ToString("F1") : "unknown";
                    string position = hasPosition ? $"{transform.m_Position.x:F1},{transform.m_Position.y:F1},{transform.m_Position.z:F1}" : "absent";
                    bool visitPresent = Visits.HasComponent(citizen);
                    string visit = visitPresent ? Visits.IsComponentEnabled(citizen).ToString() : "absent";
                    bool arrivedPresent = Arrivals.HasComponent(citizen);
                    string arrived = arrivedPresent ? Arrivals.IsComponentEnabled(citizen).ToString() : "absent";
                    uint roundDeadline = Leisures.TryGetComponent(citizen, out var leisure) ? leisure.m_LastPossibleFrame : 0;
                    Mod.log.Info(prefix + $"; purpose={(hasPurpose ? purpose.m_Purpose.ToString() : "absent")} target-present={hasTarget} target={(hasTarget ? target.m_Target : Entity.Null)} " +
                        $"location-present={hasLocation} building={(hasLocation ? location.m_CurrentBuilding : Entity.Null)} at-home={atHome} workplace={worker.m_Workplace} resolved={workplace} " +
                        $"employer-changed={employerChanged} shift={worker.m_Shift} shift-changed={shiftChanged} purpose-changed={purposeChanged} schedule-day={schedule.day} simulation-day-index={(HasSimulationDay ? SimulationDay.ToString() : "unknown")} calendar-day={CalendarDay} " +
                        $"day-off={schedule.dayoff} remote={schedule.work_from_home && worker.m_Level >= 3} depart={schedule.go_to_work:F5} start={schedule.start_work:F5} end={schedule.end_work:F5} " +
                        $"lunch-start={schedule.start_lunch:F5} lunch-end={schedule.end_lunch:F5} now={Time:F5} departure-age-min={departureAge} remaining-work-min={remaining} " +
                        $"matching-work-queued={matchingWork} other-work-queued={otherWork} shopper=[{timer}] leisure={Leisures.HasComponent(citizen)} current-visit-enabled={visit} " +
                        $"protected-round={protectedRound} round-deadline-frame={roundDeadline} frame={Frame} buyer={Buyers.HasComponent(citizen)} meeting={Meetings.HasComponent(citizen)} health={Health.HasComponent(citizen)} social={Social.HasComponent(citizen)} " +
                        $"arrived-enabled={arrived} transport-present={hasTransport} actor={actor} actor-exists={actorExists} resident-backlink={actorBacklink} vehicle={vehicle} vehicle-exists={vehicleExists} controller={controller} controller-exists={controllerExists} " +
                        $"actor-activity=[{DescribeActorActivity(actorExists ? actor : Entity.Null)}] " +
                        $"citizen-path=[{DescribePath(citizen)}] actor-path=[{DescribePath(actorExists ? actor : Entity.Null)}] vehicle-path=[{DescribePath(vehicleExists ? vehicle : Entity.Null)}] root={root} root-path=[{DescribePath(root)}] " +
                        $"position-entity={positionEntity} position=[{position}] displacement-since-previous-hour-m={movement}. " +
                        "Bounded hourly observation, not continuous activity history; timer age wraps daily, first-observed is not activity start, displacement is not travelled distance.");
                    watch.Observed = true;
                    watch.Employer = Key(worker.m_Workplace);
                    watch.Shift = (int)worker.m_Shift;
                    watch.HasPurpose = hasPurpose;
                    watch.Purpose = hasPurpose ? (int)purpose.m_Purpose : -1;
                    watch.HasPosition = hasPosition;
                    watch.PositionEntity = Key(positionEntity);
                    watch.Position = transform.m_Position;
                    watch.PreviousHour = Hour;
                }
            }

            internal void ReportRecoveryFollowups(EntityManager manager, DateTime now, RecoveryFollowupTracker followups,
                ref ComponentLookup<TravelPurpose> purposes, ref ComponentLookup<CurrentBuilding> locations,
                ref ComponentLookup<PropertyRenter> renters)
            {
                if (followups.AdvanceClock(now.Ticks))
                    Mod.log.Info("Recovery follow-up sample reset after simulation clock rewind.");
                foreach (var entry in followups.Entries)
                {
                    if (entry == null) continue;
                    Entity citizen = new Entity { Index = (int)entry.Citizen, Version = (int)(entry.Citizen >> 32) };
                    string prefix = $"Recovery follow-up {now:yyyy-MM-dd HH:mm}: citizen={citizen} first-recovery={new DateTime(entry.RecoveredTicks):yyyy-MM-dd HH:mm} " +
                        $"age-hours={(now.Ticks - entry.RecoveredTicks) / (double)TimeSpan.TicksPerHour:F2} recovery-events={entry.RecoveryCount}";
                    bool exists = Exists(manager, citizen);
                    if (!exists || now.Ticks - entry.RecoveredTicks >= RecoveryFollowupTracker.WindowTicks)
                    {
                        Mod.log.Info(prefix + $"; status=finished reason={(exists ? "24-hour-window" : "missing-or-deleted")} samples={entry.Samples} " +
                            $"going-to-work-purpose-ever={entry.GoingObserved} working-at-current-employer-ever={entry.WorkingObserved} employer-transitions={entry.EmployerChanges}. " +
                            "Bounded sample of recovered workers, not a citywide recovery success rate.");
                        followups.Remove(entry);
                        continue;
                    }
                    if (entry.LastObservedHour == Hour) continue;
                    bool hasWorker = Workers.TryGetComponent(citizen, out var worker);
                    bool hasPurpose = purposes.TryGetComponent(citizen, out var purpose);
                    bool hasLocation = locations.TryGetComponent(citizen, out var location);
                    bool hasSchedule = Schedules.TryGetComponent(citizen, out var schedule);
                    Entity workplace = hasWorker ? ResolveWorkplace(worker, ref renters) : Entity.Null;
                    bool validWorkplace = Exists(manager, workplace);
                    bool atWork = validWorkplace && hasLocation && location.m_CurrentBuilding == workplace;
                    bool working = hasWorker && atWork && hasPurpose && purpose.m_Purpose == Game.Citizens.Purpose.Working;
                    bool going = hasWorker && hasPurpose && purpose.m_Purpose == Game.Citizens.Purpose.GoingToWork;
                    bool targetPresent = Targets.TryGetComponent(citizen, out var target);
                    bool transportPresent = Transports.TryGetComponent(citizen, out var transport);
                    Entity actor = transportPresent ? transport.m_CurrentTransport : Entity.Null;
                    bool actorExists = Exists(manager, actor);
                    bool actorTargetPresent = actorExists && Targets.TryGetComponent(actor, out _);
                    Entity actorTarget = actorTargetPresent ? Targets[actor].m_Target : Entity.Null;
                    bool actorChanged = entry.HasObservation && entry.LastActor != Key(actor);
                    bool actorTargetChanged = entry.HasObservation && entry.LastActorTarget != Key(actorTarget);
                    Entity vehicle = actorExists && Vehicles.TryGetComponent(actor, out var currentVehicle) ? currentVehicle.m_Vehicle : Entity.Null;
                    bool vehicleExists = Exists(manager, vehicle);
                    Entity controller = vehicleExists && Controllers.TryGetComponent(vehicle, out var control) ? control.m_Controller : Entity.Null;
                    bool controllerExists = Exists(manager, controller);
                    Entity root = controllerExists ? controller : vehicleExists ? vehicle : actorExists ? actor : citizen;
                    Entity positionEntity = root;
                    bool hasPosition = Transforms.TryGetComponent(positionEntity, out var transform);
                    if (!hasPosition && actorExists && actor != root)
                    { positionEntity = actor; hasPosition = Transforms.TryGetComponent(actor, out transform); }
                    double displacement = entry.Position.Observe(Hour, Key(positionEntity), hasPosition,
                        transform.m_Position.x, transform.m_Position.y, transform.m_Position.z);
                    bool hasShopper = Shoppers.TryGetComponent(citizen, out var shopper);
                    bool queuePresent = Trips.TryGetBuffer(citizen, out var trips);
                    bool queued = queuePresent && trips.Length != 0;
                    bool purposeChanged = entry.HasObservation && (entry.HasPurpose != hasPurpose || hasPurpose && entry.Purpose != (int)purpose.m_Purpose);
                    entry.PurposeRunSamples = entry.HasObservation && entry.LastObservedHour == Hour - 1 && !purposeChanged ? entry.PurposeRunSamples + 1 : 1;
                    long employer = hasWorker ? Key(worker.m_Workplace) : 0;
                    bool employerChanged = entry.HasObservation && entry.LastEmployer != employer;
                    if (employerChanged) entry.EmployerChanges++;
                    entry.GoingObserved |= going;
                    entry.WorkingObserved |= working;
                    entry.Samples++;
                    Mod.log.Info(prefix + $"; status=observed worker-now={hasWorker} purpose={(hasPurpose ? purpose.m_Purpose.ToString() : "absent")} purpose-changed={purposeChanged} " +
                        $"target-present={targetPresent} target={(targetPresent ? target.m_Target : Entity.Null)} location-present={hasLocation} building={(hasLocation ? location.m_CurrentBuilding : Entity.Null)} " +
                        $"workplace={(hasWorker ? worker.m_Workplace : Entity.Null)} resolved={workplace} employer-changed={employerChanged} at-current-employer={atWork} working-at-current-employer={working} " +
                        $"going-to-work-purpose={going} queue-present={queuePresent} queue-count={(queuePresent ? trips.Length.ToString() : "unknown")} " +
                        $"next-queued-purpose={(queued ? trips[0].m_Purpose.ToString() : "absent")} next-queued-target={(queued ? trips[0].m_TargetAgent : Entity.Null)} " +
                        $"schedule-present={hasSchedule} schedule-day={(hasSchedule ? schedule.day.ToString() : "unknown")} day-off={(hasSchedule ? schedule.dayoff.ToString() : "unknown")} " +
                        $"shift={(hasWorker ? worker.m_Shift.ToString() : "unknown")} remote={(hasWorker && hasSchedule && schedule.work_from_home && worker.m_Level >= 3)} " +
                        $"depart={(hasSchedule ? schedule.go_to_work.ToString("F5") : "unknown")} start={(hasSchedule ? schedule.start_work.ToString("F5") : "unknown")} end={(hasSchedule ? schedule.end_work.ToString("F5") : "unknown")} " +
                        $"transport-present={transportPresent} actor={actor} actor-exists={actorExists} actor-target={actorTarget} " +
                        $"actor-changed={actorChanged} actor-target-changed={actorTargetChanged} purpose-run-samples={entry.PurposeRunSamples} " +
                        $"schedule-freshness={(hasSchedule ? ScheduleDiagnosticSummary.Classify(schedule.day, SimulationDay, CalendarHour, HasSimulationDay).ToString() : "absent")} " +
                        $"shopper-present={hasShopper} shopping-planned-min={(hasShopper ? WorkDiagnosticWatchlist.CircularMinutes(shopper.start_time, shopper.duration).ToString("F2") : "unknown")} " +
                        $"actor-activity=[{DescribeActorActivity(actorExists ? actor : Entity.Null)}] citizen-path=[{DescribePath(citizen)}] " +
                        $"actor-path=[{DescribePath(actorExists ? actor : Entity.Null)}] vehicle={vehicle} controller={controller} root={root} root-path=[{DescribePath(root)}] " +
                        $"position-entity={positionEntity} displacement-since-previous-hour-m={(double.IsNaN(displacement) ? "unknown" : displacement.ToString("F1"))} " +
                        $"going-to-work-purpose-ever={entry.GoingObserved} working-at-current-employer-ever={entry.WorkingObserved} samples={entry.Samples}. " +
                        "Hourly recovered-worker sample: work-bound purpose is not arrival; endpoint displacement is not route distance or proof of continuous immobility. Effects are not proven causal.");
                    entry.HasObservation = true;
                    entry.HasPurpose = hasPurpose;
                    entry.Purpose = hasPurpose ? (int)purpose.m_Purpose : -1;
                    entry.LastEmployer = employer;
                    entry.LastActor = Key(actor);
                    entry.LastActorTarget = Key(actorTarget);
                    entry.LastObservedHour = Hour;
                }
            }

            private string DescribePath(Entity entity)
            {
                if (entity == Entity.Null) return "entity-absent";
                bool present = Paths.TryGetComponent(entity, out var owner);
                bool infoPresent = PathInformation.TryGetComponent(entity, out var info);
                bool elementsPresent = PathElements.TryGetBuffer(entity, out var elements);
                return $"owner-present={present},flags={(present ? owner.m_State.ToString() : "absent")},info-present={infoPresent}" +
                    $",element-index={(present ? owner.m_ElementIndex.ToString() : "absent")},elements-present={elementsPresent},elements-total={(elementsPresent ? elements.Length.ToString() : "absent")}," +
                    $"elements-remaining={(present && elementsPresent && owner.m_ElementIndex >= 0 && owner.m_ElementIndex <= elements.Length ? (elements.Length - owner.m_ElementIndex).ToString() : "unknown")}" +
                    (infoPresent ? $",destination={info.m_Destination},duration-raw={info.m_Duration:F1},distance-raw={info.m_Distance:F1},info-flags={info.m_State}" : "");
            }

            private string DescribeActorActivity(Entity actor)
            {
                if (actor == Entity.Null) return "entity-absent";
                bool hasResident = Residents.TryGetComponent(actor, out var resident);
                bool hasTarget = Targets.TryGetComponent(actor, out var target);
                bool hasDivert = Diverts.TryGetComponent(actor, out var divert);
                bool hasLane = HumanLanes.TryGetComponent(actor, out var lane);
                bool hasNavigation = HumanNavigation.TryGetComponent(actor, out var navigation);
                return $"resident-present={hasResident},flags={(hasResident ? resident.m_Flags.ToString() : "absent")},timer-raw={(hasResident ? resident.m_Timer.ToString() : "absent")}," +
                    $"target-present={hasTarget},target={(hasTarget ? target.m_Target : Entity.Null)},divert-present={hasDivert},divert-purpose={(hasDivert ? divert.m_Purpose.ToString() : "absent")},divert-target={(hasDivert ? divert.m_Target : Entity.Null)},divert-data={(hasDivert ? divert.m_Data.ToString() : "absent")}," +
                    $"lane-present={hasLane},lane={(hasLane ? lane.m_Lane : Entity.Null)},lane-flags={(hasLane ? lane.m_Flags.ToString() : "absent")},queue-entity={(hasLane ? lane.m_QueueEntity : Entity.Null)}," +
                    $"navigation-present={hasNavigation},last-activity={(hasNavigation ? navigation.m_LastActivity.ToString() : "absent")},target-activity={(hasNavigation ? navigation.m_TargetActivity.ToString() : "absent")}," +
                    (hasNavigation ? $"navigation-target={navigation.m_TargetPosition.x:F1}/{navigation.m_TargetPosition.y:F1}/{navigation.m_TargetPosition.z:F1},max-speed={navigation.m_MaxSpeed:F2}," : "") +
                    $"transform-state={(hasNavigation ? navigation.m_TransformState.ToString() : "absent")}";
            }

            private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
