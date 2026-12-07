#if RT_WORK_PROBES && RT_PERSISTENT_WORK_RECOVERY
using Colossal.Logging;
using Game;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Companies;
using Game.Pathfind;
using Game.Tools;
using Game.Triggers;
using Time2Work.Components;
using Time2Work.Utils;
using Unity.Entities;
using Purpose=Game.Citizens.Purpose;

namespace Time2Work.Systems
{
    [DisableAutoCreation]
    public partial class PersistentWorkRecoverySystem:GameSystemBase
    {
        internal static readonly FailedEmployerCooldown Cooldowns=new FailedEmployerCooldown();
        internal static readonly ILog Log=LogManager.GetLogger("Time2Work.PersistentWorkRecovery").SetShowsErrorsInUI(false);
        private WorkJourneyProbeSystem m_Probe;
        private Time2WorkTimeSystem m_Time;
        private EndFrameBarrier m_Barrier;
        private TriggerSystem m_Triggers;
        private long m_LastSlot=-1;
        protected override void OnCreate()
        {
            base.OnCreate();Log.effectivenessLevel=Level.Info;Cooldowns.Reset();
            m_Probe=World.GetOrCreateSystemManaged<WorkJourneyProbeSystem>();m_Time=World.GetOrCreateSystemManaged<Time2WorkTimeSystem>();
            m_Barrier=World.GetOrCreateSystemManaged<EndFrameBarrier>();m_Triggers=World.GetOrCreateSystemManaged<TriggerSystem>();
            Log.Info("Persistent job recovery pilot enabled for tracked workers only. Three fully observed unusable shifts; positive/uncertain work, incomplete coverage or protected activities reset history. No active journey is interrupted. Failed employer/property excluded for48game hours; all history is session-only.");
        }
        public override int GetUpdateInterval(SystemUpdatePhase phase)=>16;
        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose,GameMode mode)
        {base.OnGamePreload(purpose,mode);Cooldowns.Reset();m_LastSlot=-1;}
        protected override void OnDestroy(){Cooldowns.Reset();base.OnDestroy();}
        protected override void OnUpdate()
        {
            if(!WeekSystem.initialized||Mod.m_Setting==null||!m_Triggers.Enabled)return;
            var now=m_Time.GetCurrentDateTime();long slot=now.Ticks/System.TimeSpan.FromMinutes(5).Ticks;
            if(slot==m_LastSlot)return;m_LastSlot=slot;
            bool candidates=false;foreach(var e in m_Probe.Ledger.Entries)if(e!=null&&e.Employment.Ready(now.Ticks)){candidates=true;break;}
            if(!Cooldowns.Prune(now.Ticks)&&!candidates)return;
            var workers=GetComponentLookup<Worker>(true);var citizens=GetComponentLookup<Citizen>(true);
            var sites=GetComponentLookup<PropertyRenter>(true);var providers=GetComponentLookup<WorkProvider>(true);
            var buildings=GetComponentLookup<CurrentBuilding>(true);var purposes=GetComponentLookup<TravelPurpose>(true);
            var transports=GetComponentLookup<CurrentTransport>(true);var paths=GetComponentLookup<PathInformation>(true);
            var trips=GetBufferLookup<TripNeeded>(true);var schedules=GetComponentLookup<CitizenSchedule>(true);
            var health=GetComponentLookup<HealthProblem>(true);var meetings=GetComponentLookup<AttendingMeeting>(true);
            var engaged=GetComponentLookup<EngagedInActivity>(true);var hospital=GetComponentLookup<HospitalStay>(true);
            var deleted=GetComponentLookup<Deleted>(true);var temp=GetComponentLookup<Temp>(true);
            Dependency.Complete();
            // A fresh native trigger queue is owned/disposed by TriggerSystem.
            // The deferred Worker removal follows vanilla unemployment handling;
            // WorkProviderSystem removes obsolete Employee entries normally.
            EntityCommandBuffer commands=default;Unity.Collections.NativeQueue<TriggerAction> events=default;int quits=0;
            foreach(var e in m_Probe.Ledger.Entries)
            {
                if(e==null||!e.Employment.Ready(now.Ticks)||quits>=4)continue;
                var citizen=EntityOf(e.Citizen);var employer=EntityOf(e.Employer);
                if(!citizens.HasComponent(citizen)||deleted.HasComponent(citizen)||temp.HasComponent(citizen)||!workers.TryGetComponent(citizen,out var worker)||worker.m_Workplace!=employer||!providers.HasComponent(employer))continue;
                Entity workplace=sites.TryGetComponent(employer,out var property)?property.m_Property:employer;
                if(Key(workplace)!=e.Workplace||worker.m_Level!=e.RoleLevel||(int)worker.m_Shift!=e.RoleShift)continue;
                if(!schedules.TryGetComponent(citizen,out var schedule)||schedule.dayoff||(schedule.work_from_home&&worker.m_Level>=3))continue;
                if(health.HasComponent(citizen)||meetings.HasComponent(citizen)||engaged.HasComponent(citizen)||hospital.HasComponent(citizen)||transports.HasComponent(citizen))continue;
                if(!buildings.TryGetComponent(citizen,out var location)||location.m_CurrentBuilding==Entity.Null)continue;
                if(purposes.TryGetComponent(citizen,out var p)&&p.m_Purpose!=Purpose.None&&p.m_Purpose!=Purpose.Sleeping)continue;
                if(paths.HasComponent(citizen))continue;
                bool pendingWork=false;if(trips.TryGetBuffer(citizen,out var queued))foreach(var trip in queued)if(trip.m_Purpose==Purpose.GoingToWork){pendingWork=true;break;}
                if(pendingWork||!Cooldowns.Add(e.Citizen,e.Employer,e.Workplace,now.Ticks))continue;
                if(quits==0){commands=m_Barrier.CreateCommandBuffer();events=m_Triggers.CreateActionBuffer();}
                commands.RemoveComponent<Worker>(citizen);
                events.Enqueue(new TriggerAction(TriggerType.CitizenBecameUnemployed,Entity.Null,citizen,employer));
                e.Employment.Scheduled=true;quits++;
                Log.Info($"Persistent job quit scheduled {now:yyyy-MM-dd HH:mm}: citizen={citizen}, employer={employer}, workplace={workplace}, qualified-failed-days={e.Employment.QualifiedDays}, last-qualified-day={e.Employment.LastQualifiedDay}, source-flags={e.Sources}, native-unemployment-event=True, rehire-exclusion-hours=48. Worker removal is deferred; citizen intent, schedule, actor, visitors and trip buffers are untouched.");
            }
            if(quits!=0){m_Triggers.AddActionBufferWriter(default);m_Barrier.AddJobHandleForProducer(default);}
            foreach(var item in Cooldowns.Entries)
            {
                if(item==null||now.Ticks>=item.Expires)continue;Entity citizen=EntityOf(item.Citizen);
                if(!workers.TryGetComponent(citizen,out var worker))
                {if(!item.UnemploymentObserved){item.UnemploymentObserved=true;Log.Info($"Persistent job unemployment observed {now:yyyy-MM-dd HH:mm}: citizen={citizen}, former-employer={EntityOf(item.Employer)}.");}continue;}
                Entity workplace=sites.TryGetComponent(worker.m_Workplace,out var property)?property.m_Property:worker.m_Workplace;
                if(Key(worker.m_Workplace)==item.Employer&&Key(workplace)==item.Workplace)
                {
                    if(item.UnemploymentObserved&&!item.MissLogged){item.MissLogged=true;Log.Warn($"Failed-employer rehire protection missed a candidate: citizen={citizen}, employer={worker.m_Workplace}. No repeated forced quit is issued.");}
                    continue;
                }
                if(!item.ReemploymentObserved||item.NewEmployer!=Key(worker.m_Workplace))
                {item.ReemploymentObserved=true;item.NewEmployer=Key(worker.m_Workplace);Log.Info($"Persistent job replacement observed {now:yyyy-MM-dd HH:mm}: citizen={citizen}, former-employer={EntityOf(item.Employer)}, new-employer={worker.m_Workplace}, new-workplace={workplace}.");}
                if(!item.ArrivalObserved&&purposes.TryGetComponent(citizen,out var purpose)&&purpose.m_Purpose==Purpose.Working&&buildings.TryGetComponent(citizen,out var at)&&at.m_CurrentBuilding==workplace)
                {item.ArrivalObserved=true;Log.Info($"Persistent job replacement arrival {now:yyyy-MM-dd HH:mm}: citizen={citizen}, employer={worker.m_Workplace}, workplace={workplace}, exact-working=True.");}
            }
        }
        internal static long Key(Entity e)=>((long)e.Version<<32)|(uint)e.Index;
        private static Entity EntityOf(long key)=>new Entity{Index=(int)key,Version=(int)(key>>32)};
    }
}
#endif
