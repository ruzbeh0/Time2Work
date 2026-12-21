using Game;
using Game.Common;
using Game.Notifications;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace Time2Work.Systems
{
    // Notification presentation only. Company economics, visitor counters,
    // park operation and both native visitor-warning states remain untouched.
    public partial class CompanyDisableNightNotificationSystem : GameSystemBase
    {
        private struct NightHiddenNotification : IComponentData { }
        private EntityQuery m_Icons;
        private EntityQuery m_Owned;
        private EntityQuery m_CompanyConfiguration;
        private EntityQuery m_BuildingConfiguration;
        private EntityQuery m_VisitorConfiguration;
        private EntityQuery m_TimeData;
        private int m_HideWindow;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Icons = GetEntityQuery(ComponentType.ReadOnly<Icon>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Hidden>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Owned = GetEntityQuery(ComponentType.ReadOnly<NightHiddenNotification>());
            m_CompanyConfiguration = GetEntityQuery(ComponentType.ReadOnly<CompanyNotificationParameterData>());
            m_BuildingConfiguration = GetEntityQuery(ComponentType.ReadOnly<BuildingConfigurationData>());
            m_VisitorConfiguration = GetEntityQuery(ComponentType.ReadOnly<VisitorNotificationParameterData>());
            m_TimeData = GetEntityQuery(ComponentType.ReadOnly<TimeData>());
        }

        protected override void OnUpdate()
        {
            var time = World.GetExistingSystemManaged<Time2WorkTimeSystem>();
            int hour = time == null ? -1 : time.GetCurrentDateTime().Hour;
            int hideWindow = Mod.m_Setting == null || time == null || m_TimeData.IsEmptyIgnoreFilter ? 0 :
                (NightNotificationPolicy.ShouldHide(hour) ? 1 : 0) |
                (NightNotificationPolicy.ShouldHideVisitors(hour) ? 2 : 0);
            // Also handles time jumps between 00-06 and 23-24: commercial
            // warnings must restore while visitor warnings remain hidden.
            if (hideWindow != m_HideWindow || hideWindow == 0)
                RestoreOwnedHidden();
            m_HideWindow = hideWindow;
            if (hideWindow == 0 || m_Icons.IsEmptyIgnoreFilter)
            {
                return;
            }

            Entity noCustomers = (hideWindow & 1) == 0 || m_CompanyConfiguration.IsEmptyIgnoreFilter ? Entity.Null :
                m_CompanyConfiguration.GetSingleton<CompanyNotificationParameterData>().m_NoCustomersNotificationPrefab;
            Entity highRent = (hideWindow & 1) == 0 || m_BuildingConfiguration.IsEmptyIgnoreFilter ? Entity.Null :
                m_BuildingConfiguration.GetSingleton<BuildingConfigurationData>().m_HighRentNotification;
            Entity noVisitors = (hideWindow & 2) == 0 || m_VisitorConfiguration.IsEmptyIgnoreFilter ? Entity.Null :
                m_VisitorConfiguration.GetSingleton<VisitorNotificationParameterData>().m_NoVisitorsNotificationPrefab;
            using (var icons = m_Icons.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity icon in icons)
                {
                    Entity prefab = EntityManager.GetComponentData<PrefabRef>(icon).m_Prefab;
                    if (prefab == Entity.Null || (prefab != noCustomers && prefab != highRent && prefab != noVisitors)) continue;
                    if (!EntityManager.HasComponent<Hidden>(icon))
                    {
                        EntityManager.AddComponent<Hidden>(icon);
                        if (!EntityManager.HasComponent<NightHiddenNotification>(icon))
                            EntityManager.AddComponent<NightHiddenNotification>(icon);
                    }
                }
            }
        }

        public void RestoreOwnedHidden()
        {
            m_HideWindow = 0;
            if (m_Owned.IsEmptyIgnoreFilter) return;
            using (var icons = m_Owned.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity icon in icons)
                {
                    EntityManager.RemoveComponent<Hidden>(icon);
                    EntityManager.RemoveComponent<NightHiddenNotification>(icon);
                }
            }
        }

        // Shared with the selected-building UI filter. Reuse the singleton
        // query instead of creating a query on every selected-info update.
        internal Entity GetSuppressedVisitorNotificationPrefab()
        {
            var time = World.GetExistingSystemManaged<Time2WorkTimeSystem>();
            if (Mod.m_Setting == null || time == null || m_TimeData.IsEmptyIgnoreFilter ||
                !NightNotificationPolicy.ShouldHideVisitors(time.GetCurrentDateTime().Hour) ||
                m_VisitorConfiguration.IsEmptyIgnoreFilter)
                return Entity.Null;
            return m_VisitorConfiguration.GetSingleton<VisitorNotificationParameterData>().m_NoVisitorsNotificationPrefab;
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            RestoreOwnedHidden();
            base.OnGamePreload(purpose, mode);
        }

        protected override void OnDestroy()
        {
            RestoreOwnedHidden();
            base.OnDestroy();
        }
    }

    internal static class NightNotificationPolicy
    {
        // Preserve the old system's effective window: midnight through 05:59.
        internal static bool ShouldHide(int hour) => hour >= 0 && hour < 6;

        // Visitor warnings persist after vanilla's active hours have ended.
        internal static bool ShouldHideVisitors(int hour) => (hour >= 0 && hour < 6) || hour == 23;
    }
}
