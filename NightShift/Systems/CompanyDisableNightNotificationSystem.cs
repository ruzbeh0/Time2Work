using Game;
using Game.Common;
using Game.Notifications;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace Time2Work.Systems
{
    // Notification presentation only. Company service replenishment, rent,
    // taxes and economic decisions remain owned by the current vanilla systems.
    public partial class CompanyDisableNightNotificationSystem : GameSystemBase
    {
        private struct NightHiddenNotification : IComponentData { }
        private EntityQuery m_Icons;
        private EntityQuery m_Owned;
        private EntityQuery m_CompanyConfiguration;
        private EntityQuery m_BuildingConfiguration;
        private EntityQuery m_TimeData;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Icons = GetEntityQuery(ComponentType.ReadOnly<Icon>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Owned = GetEntityQuery(ComponentType.ReadOnly<NightHiddenNotification>());
            m_CompanyConfiguration = GetEntityQuery(ComponentType.ReadOnly<CompanyNotificationParameterData>());
            m_BuildingConfiguration = GetEntityQuery(ComponentType.ReadOnly<BuildingConfigurationData>());
            m_TimeData = GetEntityQuery(ComponentType.ReadOnly<TimeData>());
        }

        protected override void OnUpdate()
        {
            var time = World.GetExistingSystemManaged<Time2WorkTimeSystem>();
            if (Mod.m_Setting == null || time == null || m_TimeData.IsEmptyIgnoreFilter ||
                !NightNotificationPolicy.ShouldHide(time.GetCurrentDateTime().Hour))
            {
                RestoreOwnedHidden();
                return;
            }

            Entity noCustomers = m_CompanyConfiguration.IsEmptyIgnoreFilter ? Entity.Null :
                m_CompanyConfiguration.GetSingleton<CompanyNotificationParameterData>().m_NoCustomersNotificationPrefab;
            Entity highRent = m_BuildingConfiguration.IsEmptyIgnoreFilter ? Entity.Null :
                m_BuildingConfiguration.GetSingleton<BuildingConfigurationData>().m_HighRentNotification;
            using (var icons = m_Icons.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity icon in icons)
                {
                    Entity prefab = EntityManager.GetComponentData<PrefabRef>(icon).m_Prefab;
                    if (prefab != noCustomers && prefab != highRent) continue;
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
            using (var icons = m_Owned.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity icon in icons)
                {
                    EntityManager.RemoveComponent<Hidden>(icon);
                    EntityManager.RemoveComponent<NightHiddenNotification>(icon);
                }
            }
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
    }
}
