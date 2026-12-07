#if RT_WORK_PROBES && RT_PERSISTENT_WORK_RECOVERY
using Game.Common;
using Game.Buildings;
using Game.Pathfind;
using Game.Simulation;
using HarmonyLib;
using Time2Work.Systems;
using Unity.Collections;

namespace Time2Work.Patches
{
    // Managed setup boundary, after its native target producers complete.
    // Only the pilot citizen's recently failed employer/property is excluded.
    [HarmonyPatch(typeof(PathfindSetupSystem),"CompleteSetup")]
    internal static class FailedEmployerCooldownPatch
    {
        private static readonly AccessTools.FieldRef<PathfindSetupSystem,NativeList<PathfindSetupSystem.SetupListItem>> List=
            AccessTools.FieldRefAccess<PathfindSetupSystem,NativeList<PathfindSetupSystem.SetupListItem>>("m_SetupList");
        private static readonly AccessTools.FieldRef<PathfindSetupSystem,Unity.Jobs.JobHandle> Producers=
            AccessTools.FieldRefAccess<PathfindSetupSystem,Unity.Jobs.JobHandle>("m_SetupDependencies");
        // Filter before candidate-ranking prefixes, so their TopK can still
        // contain alternative employers instead of spending slots on this one.
        [HarmonyPriority(Priority.First)]
        private static void Prefix(PathfindSetupSystem __instance)
        {
            if(Mod.m_Setting==null||!WeekSystem.initialized)return;
            bool any=false;foreach(var r in PersistentWorkRecoverySystem.Cooldowns.Entries)if(r!=null){any=true;break;}if(!any)return;
            var time=__instance.World.GetExistingSystemManaged<Time2WorkTimeSystem>();if(time==null)return;
            long now=time.GetCurrentDateTime().Ticks;
            if(!PersistentWorkRecoverySystem.Cooldowns.Prune(now))return;
            var owners=__instance.GetComponentLookup<Owner>(true);var renters=__instance.GetComponentLookup<PropertyRenter>(true);
            Producers(__instance).Complete();
            __instance.EntityManager.CompleteDependencyBeforeRO<Owner>();__instance.EntityManager.CompleteDependencyBeforeRO<PropertyRenter>();
            ref var items=ref List(__instance);int removed=0;
            for(int i=0;i<items.Length;i++)
            {
                ref var item=ref items.ElementAt(i);
                if(item.m_ActionStart||item.m_Target.m_Type!=SetupTargetType.JobSeekerTo||!owners.TryGetComponent(item.m_Owner,out var owner))continue;
                var blocked=PersistentWorkRecoverySystem.Cooldowns.Find(PersistentWorkRecoverySystem.Key(owner.m_Owner),now);
                if(blocked==null)continue;
                int write=0;
                for(int j=0;j<item.m_Buffer.Length;j++)
                {
                    var candidate=item.m_Buffer[j];var employer=candidate.m_Entity;
                    var workplace=renters.TryGetComponent(employer,out var property)?property.m_Property:employer;
                    if(blocked.Employer==PersistentWorkRecoverySystem.Key(employer)&&blocked.Workplace==PersistentWorkRecoverySystem.Key(workplace)){removed++;continue;}
                    if(write!=j)item.m_Buffer.ElementAt(write)=candidate;write++;
                }
                item.m_Buffer.Length=write;
            }
            if(removed!=0)PersistentWorkRecoverySystem.Log.Info($"Failed-employer candidates excluded: target-entries={removed}. Other applicants, employers, path purposes and candidate ranking retained.");
        }
    }
}
#endif
