using System;
using Game;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Tools;
using Time2Work.Components;
using Time2Work.Utils;
using Unity.Collections;
using Unity.Entities;

namespace Time2Work.Systems
{
    // Read-only hourly observations. All logging and managed tracking stays
    // outside Burst jobs; no citizen component or simulation decision is changed.
    [DisableAutoCreation]
    public partial class WorkAttendanceSystem : GameSystemBase
    {
        private EntityQuery m_Workers;
        private Time2WorkTimeSystem m_Time;
        private readonly WorkAttendanceTracker m_Tracker = new WorkAttendanceTracker();
        private long m_LastHour = -1;
        private DateTime m_Workday;
        private bool m_Partial;
        private int m_Samples;
        private CitizenScheduleSystem m_Schedules;
        private OrphanLeisureRecoverySystem m_Recovery;
        private int m_ConfirmedSamples;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Time = World.GetOrCreateSystemManaged<Time2WorkTimeSystem>();
            m_Schedules = World.GetOrCreateSystemManaged<CitizenScheduleSystem>();
            m_Recovery = World.GetOrCreateSystemManaged<OrphanLeisureRecoverySystem>();
            m_DiagnosticSimulation = World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>();
            m_DiagnosticClockQuery = GetEntityQuery(ComponentType.ReadOnly<TimeData>());
            m_Workers = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<Worker>(),
                    ComponentType.ReadOnly<CitizenSchedule>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
            });
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Tracker.Reset();
            m_DiagnosticWatches.Reset();
            m_LastHour = -1;
            m_Workday = default;
            m_Samples = 0;
            m_ConfirmedSamples = 0;
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 512;

        protected override void OnUpdate()
        {
            if (!WeekSystem.initialized || Mod.m_Setting == null) return;
            DateTime now = m_Time.GetCurrentDateTime();
            long hour = now.Ticks / TimeSpan.TicksPerHour;
            if (hour == m_LastHour) return;
            if (hour < m_LastHour) m_DiagnosticWatches.Reset();
            if (m_LastHour >= 0 && hour != m_LastHour + 1) m_Partial = true;
            DateTime day = now.AddHours(-3).Date;
            if (day != m_Workday)
            {
                Report("day-end");
                m_Tracker.Reset();
                m_DiagnosticWatches.Reset();
                m_Workday = day;
                m_Samples = 0;
                m_ConfirmedSamples = 0;
                m_Partial = now.Hour != 3 || now.Minute > 3;
            }
            m_LastHour = hour;
            var elapsed = System.Diagnostics.Stopwatch.StartNew();

            // Register optional component reads before completing their producers.
            var purposes = GetComponentLookup<TravelPurpose>(true);
            var buildings = GetComponentLookup<CurrentBuilding>(true);
            var renters = GetComponentLookup<PropertyRenter>(true);
            var diagnostics = PrepareWorkDiagnostics();
            Dependency.Complete();
            m_Workers.CompleteDependency();
            diagnostics.ReadSimulationDay(m_DiagnosticClockQuery);
            int refreshRevision = m_Schedules.LastRefreshRevision;
            int currentRevision = WeekSystem.dayTypeRevision;
            int confirmedNow = 0, staleDayNow = 0, revisionWaitNow = 0;
            var entityType = GetEntityTypeHandle();
            var citizenType = GetComponentTypeHandle<Citizen>(true);
            var workerType = GetComponentTypeHandle<Worker>(true);
            var scheduleType = GetComponentTypeHandle<CitizenSchedule>(true);
            using var chunks = m_Workers.ToArchetypeChunkArray(Allocator.Temp);
            int workers = 0, off = 0, remote = 0, onsite = 0, workingNow = 0, goingNow = 0;
            foreach (var chunk in chunks)
            {
                var entities = chunk.GetNativeArray(entityType);
                var citizens = chunk.GetNativeArray(ref citizenType);
                var employees = chunk.GetNativeArray(ref workerType);
                var schedules = chunk.GetNativeArray(ref scheduleType);
                for (int i = 0; i < chunk.Count; i++)
                {
                    if ((citizens[i].m_State & (CitizenFlags.Tourist | CitizenFlags.Commuter | CitizenFlags.MovingAwayReachOC)) != 0) continue;
                    var schedule = schedules[i];
                    var entity = entities[i];
                    var worker = employees[i];
                    bool isRemote = !schedule.dayoff && schedule.work_from_home && worker.m_Level >= 3;
                    bool assigned = !schedule.dayoff && !isRemote;
                    Entity workplace = worker.m_Workplace;
                    if (renters.TryGetComponent(workplace, out var renter)) workplace = renter.m_Property;
                    bool hasPurpose = purposes.TryGetComponent(entity, out var purpose);
                    bool working = hasPurpose && purpose.m_Purpose == Game.Citizens.Purpose.Working &&
                        buildings.TryGetComponent(entity, out var current) && current.m_CurrentBuilding == workplace;
                    bool going = hasPurpose && purpose.m_Purpose == Game.Citizens.Purpose.GoingToWork;
                    diagnostics.ObserveSchedule(entity, worker, schedule, assigned, working && workplace != Entity.Null, going,
                        hasPurpose ? purpose.m_Purpose : Game.Citizens.Purpose.None, hasPurpose, workplace);
                    if (schedule.day == -1000) continue;
                    workers++;
                    if (schedule.dayoff) off++;
                    else if (isRemote) remote++;
                    else onsite++;
                    if (working) workingNow++;
                    if (going) goingNow++;
                    long key = ((long)entity.Version << 32) | (uint)entity.Index;
                    bool dayMatches = diagnostics.HasSimulationDay && schedule.day ==
                        WorkAttendanceTracker.WorkdayScheduleDay(diagnostics.SimulationDay, now.Hour);
                    bool refreshConfirmed = WorkAttendanceTracker.IsRefreshConfirmed(schedule.day, diagnostics.SimulationDay,
                        now.Hour, diagnostics.HasSimulationDay, refreshRevision, currentRevision);
                    if (refreshConfirmed) confirmedNow++;
                    else if (!dayMatches) staleDayNow++;
                    else revisionWaitNow++;
                    m_Tracker.Observe(key, schedule.work_type, assigned, working, going, refreshConfirmed);
                    if (assigned)
                        diagnostics.Observe(EntityManager, entity, worker, schedule, workplace,
                            hasPurpose ? purpose.m_Purpose : Game.Citizens.Purpose.None,
                            hasPurpose, ref buildings, ref renters);
                }
            }
            m_Samples++;
            if (confirmedNow != 0) m_ConfirmedSamples++;
            var totals = m_Tracker.Summarize();
            Mod.log.Info($"Work attendance snapshot {now:yyyy-MM-dd HH:mm}: resident-workers={workers}, day-off={off}, remote={remote}, assigned-onsite={onsite}, " +
                $"working-at-workplace-now={workingNow}, going-to-work-now={goingNow}; workday-cumulative scheduled-onsite={totals.Scheduled}, observed-working={totals.Working}, " +
                $"not-yet-observed={totals.NotObserved}, hourly-samples={m_Samples}, partial={m_Partial}, scan-ms={elapsed.Elapsed.TotalMilliseconds:F2}. Hourly observations can miss short visits; not-yet-observed is not confirmed absence.");
            diagnostics.Report(now);
            diagnostics.ReportWatches(EntityManager, now, ref purposes, ref buildings, ref renters);
            var refreshed = m_Tracker.SummarizeConfirmed();
            Mod.log.Info($"Work attendance refreshed snapshot {now:yyyy-MM-dd HH:mm}: workday={m_Workday:yyyy-MM-dd}, " +
                $"expected-schedule-day={(diagnostics.HasSimulationDay ? WorkAttendanceTracker.WorkdayScheduleDay(diagnostics.SimulationDay, now.Hour).ToString() : "unknown")}, " +
                $"refresh-revision={refreshRevision}, current-revision={currentRevision}, confirmed-now={confirmedNow}, stale-day-excluded-now={staleDayNow}, awaiting-revision-now={revisionWaitNow}; " +
                $"cumulative-confirmed-workers-seen={refreshed.WorkersSeen}, scheduled-onsite={refreshed.Scheduled}, observed-working={refreshed.Working}, observed-going={refreshed.Going}, " +
                $"not-yet-observed={refreshed.NotObserved}, onsite-status-transitions={m_Tracker.ConfirmedOnsiteTransitions}, hours-with-confirmed-workers={m_ConfirmedSamples}, hourly-samples={m_Samples}, partial={m_Partial}. " +
                "Date/revision-filtered diagnostic cohort, not whole-city attendance: stale schedules can still produce real work; see schedule freshness counts. Overnight schedules retain the preceding internal day until 03:00.");
            diagnostics.ReportRecoveryFollowups(EntityManager, now, m_Recovery.Followups, ref purposes, ref buildings, ref renters);
        }

        private void Report(string reason)
        {
            if (m_Samples == 0) return;
            for (int sector = 0; sector < 4; sector++)
            {
                var totals = m_Tracker.Summarize(sector);
                Mod.log.Info($"Work attendance {reason} {m_Workday:yyyy-MM-dd} (03:00 boundary): sector={(Time2WorkWorkerSystem.WorkType)sector}, resident-workers-seen={totals.WorkersSeen}, " +
                    $"scheduled-onsite={totals.Scheduled}, observed-working-among-scheduled={totals.Working}, observed-going-among-scheduled={totals.Going}, " +
                    $"not-observed-working={totals.NotObserved}, hourly-samples={m_Samples}, partial={m_Partial || m_Samples != 24}.");
                var refreshed = m_Tracker.SummarizeConfirmed(sector);
                Mod.log.Info($"Work attendance refreshed {reason} {m_Workday:yyyy-MM-dd} (03:00 boundary): sector={(Time2WorkWorkerSystem.WorkType)sector}, " +
                    $"confirmed-workers-seen={refreshed.WorkersSeen}, scheduled-onsite={refreshed.Scheduled}, observed-working-among-scheduled={refreshed.Working}, " +
                    $"observed-going-among-scheduled={refreshed.Going}, not-observed-working={refreshed.NotObserved}, hours-with-confirmed-workers={m_ConfirmedSamples}, " +
                    $"hourly-samples={m_Samples}, partial={m_Partial || m_Samples != 24}. Date/revision-filtered diagnostic cohort, not whole-city attendance; employment/onsite status can change and stale schedules can still produce work.");
            }
        }

        protected override void OnDestroy()
        {
            m_Partial = true;
            Report("session-end");
            m_Tracker.Reset();
            m_DiagnosticWatches.Reset();
            base.OnDestroy();
        }
    }
}
