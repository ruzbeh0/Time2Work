using System;
using Game.UI.InGame;
using HarmonyLib;
using Time2Work.Systems;
using Unity.Collections;
using Unity.Entities;

namespace Time2Work.Patches
{
    // Hidden affects map icons only. Filter the completed managed UI results
    // before OnProcess builds the selected-building notification list.
    [HarmonyPatch(typeof(NotificationsSection), "OnUpdate")]
    internal static class ParkVisitorNotificationsPatch
    {
        private static readonly AccessTools.FieldRef<NotificationsSection, NativeList<Notification>> Results =
            AccessTools.FieldRefAccess<NotificationsSection, NativeList<Notification>>("m_NotificationsResult");
        private static readonly Action<InfoSectionBase, bool> SetVisible =
            AccessTools.MethodDelegate<Action<InfoSectionBase, bool>>(
                AccessTools.PropertySetter(typeof(InfoSectionBase), "visible"));

        internal static void Postfix(NotificationsSection __instance)
        {
            var system = __instance.World.GetExistingSystemManaged<CompanyDisableNightNotificationSystem>();
            Entity suppressedPrefab = system == null ? Entity.Null : system.GetSuppressedVisitorNotificationPrefab();
            if (suppressedPrefab == Entity.Null) return;

            // Vanilla completes both producer jobs before OnUpdate returns.
            var results = Results(__instance);
            if (FilterCompletedResults(results, suppressedPrefab) && results.Length == 0)
                SetVisible(__instance, false);
        }

        internal static bool FilterCompletedResults(NativeList<Notification> results, Entity suppressedPrefab)
        {
            if (suppressedPrefab == Entity.Null || !results.IsCreated) return false;
            int write = 0;
            for (int read = 0; read < results.Length; read++)
            {
                var notification = results[read];
                if (notification.entity == suppressedPrefab) continue;
                if (write != read) results[write] = notification;
                write++;
            }
            if (write == results.Length) return false;
            results.Length = write;
            return true;
        }
    }
}
