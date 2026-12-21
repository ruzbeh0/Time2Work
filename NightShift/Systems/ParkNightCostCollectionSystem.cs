using Game;
using Game.Areas;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Companies;
using Game.Economy;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Time2Work.Utils;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Time2Work.Systems
{
    // Runs once after the native budget collector. Adjust per-city collected
    // operating costs, leaving upkeep quantities and physical maintenance intact.
    [DisableAutoCreation]
    public partial class ParkNightCostCollectionSystem : GameSystemBase
    {
        private EntityQuery m_Buildings;
        private EntityQuery m_DistrictBuildings;
        private EntityQuery m_EconomyParameters;
        private EntityQuery m_ServiceBudgets;
        private EntityQuery m_ParkParameters;
        private CitySystem m_CitySystem;
        private ResourceSystem m_ResourceSystem;
        private CityServiceBudgetSystem m_BudgetSystem;

        internal Entity ParkServicePrefab => m_ParkParameters.IsEmptyIgnoreFilter ? Entity.Null :
            m_ParkParameters.GetSingleton<ParkParameterData>().m_ParkServicePrefab;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Buildings = GetEntityQuery(ComponentType.ReadOnly<CityServiceUpkeep>(),
                ComponentType.ReadOnly<PrefabRef>(), ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>(), ComponentType.Exclude<Game.Buildings.ServiceUpgrade>());
            m_DistrictBuildings = GetEntityQuery(ComponentType.ReadOnly<CityServiceUpkeep>(),
                ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<CurrentOverlayDistrict>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>(),
                ComponentType.Exclude<Game.Buildings.ServiceUpgrade>());
            m_EconomyParameters = GetEntityQuery(ComponentType.ReadOnly<EconomyParameterData>());
            m_ServiceBudgets = GetEntityQuery(ComponentType.ReadOnly<ServiceBudgetData>());
            m_ParkParameters = GetEntityQuery(ComponentType.ReadOnly<ParkParameterData>());
            m_CitySystem = World.GetOrCreateSystemManaged<CitySystem>();
            m_ResourceSystem = World.GetOrCreateSystemManaged<ResourceSystem>();
            m_BudgetSystem = World.GetOrCreateSystemManaged<CityServiceBudgetSystem>();
            RequireForUpdate(m_Buildings);
            RequireForUpdate(m_EconomyParameters);
            RequireForUpdate(m_ServiceBudgets);
        }

        protected override void OnUpdate()
        {
            var settings = Mod.m_Setting;
            var time = World.GetExistingSystemManaged<Time2WorkTimeSystem>();
            if (settings == null || time == null || !m_BudgetSystem.Enabled) return;
            int hour = time.GetCurrentDateTime().Hour;
            int park = ParkNightCostPolicy.ShouldWaive(hour) ? settings.park_expenses_night_reduction : 0;
            int general = ParkNightCostPolicy.GlobalReduction(hour, settings.service_expenses_night_reduction);
            float retained = ParkNightCostPolicy.RelativeParkFactor(general, park);
            float scale = ParkNightCostPolicy.DistrictFactor;
            if (retained == 1f && scale == 1f) return;
            var query = retained == 1f ? m_DistrictBuildings : m_Buildings;
            if (query.IsEmptyIgnoreFilter) return;

            Entity parkService = ParkServicePrefab;
            var job = new RemoveParkOperatingCostsJob
            {
                Entities = GetEntityTypeHandle(),
                PrefabsType = GetComponentTypeHandle<PrefabRef>(true),
                BuildingsType = GetComponentTypeHandle<Building>(true),
                Prefabs = GetComponentLookup<PrefabRef>(true),
                ParkDatas = GetComponentLookup<ParkData>(true),
                Services = GetComponentLookup<ServiceObjectData>(true),
                ServiceUpkeeps = GetBufferLookup<ServiceUpkeepData>(true),
                ServiceUsages = GetComponentLookup<ServiceUsage>(true),
                Upgrades = GetBufferLookup<InstalledUpgrade>(true),
                Employees = GetBufferLookup<Employee>(true),
                Budgets = GetComponentLookup<CollectedCityServiceBudgetData>(true),
                CollectedUpkeeps = GetBufferLookup<CollectedCityServiceUpkeepData>(),
                ServiceBudgets = m_ServiceBudgets.GetSingletonBuffer<ServiceBudgetData>(true),
                ResourceDatas = GetComponentLookup<ResourceData>(true),
                ResourcePrefabs = m_ResourceSystem.GetPrefabs(),
                Economy = m_EconomyParameters.GetSingleton<EconomyParameterData>(),
                CityModifiers = EntityManager.GetBuffer<CityModifier>(m_CitySystem.City, true),
                DistrictContext = OverlayDistrictContext.Create(this),
                ParkService = parkService,
                Removal = 1f - retained,
                DistrictRemoval = 1f - retained * scale
            };
            Dependency = job.Schedule(query, Dependency);
            m_ResourceSystem.AddPrefabsReader(Dependency);
            // The next managed budget update completes this before reading and
            // replacing collected totals; cash consumers also await this handle.
            m_BudgetSystem.AddArrayReader(Dependency);
        }

        [BurstCompile]
        private struct RemoveParkOperatingCostsJob : IJobChunk
        {
            [ReadOnly] public EntityTypeHandle Entities;
            [ReadOnly] public ComponentTypeHandle<PrefabRef> PrefabsType;
            [ReadOnly] public ComponentTypeHandle<Building> BuildingsType;
            [ReadOnly] public ComponentLookup<PrefabRef> Prefabs;
            [ReadOnly] public ComponentLookup<ParkData> ParkDatas;
            [ReadOnly] public ComponentLookup<ServiceObjectData> Services;
            [ReadOnly] public BufferLookup<ServiceUpkeepData> ServiceUpkeeps;
            [ReadOnly] public ComponentLookup<ServiceUsage> ServiceUsages;
            [ReadOnly] public BufferLookup<InstalledUpgrade> Upgrades;
            [ReadOnly] public BufferLookup<Employee> Employees;
            [ReadOnly] public ComponentLookup<CollectedCityServiceBudgetData> Budgets;
            public BufferLookup<CollectedCityServiceUpkeepData> CollectedUpkeeps;
            [ReadOnly] public DynamicBuffer<ServiceBudgetData> ServiceBudgets;
            [ReadOnly] public ComponentLookup<ResourceData> ResourceDatas;
            [ReadOnly] public ResourcePrefabs ResourcePrefabs;
            public EconomyParameterData Economy;
            [ReadOnly] public DynamicBuffer<CityModifier> CityModifiers;
            public OverlayDistrictContext DistrictContext;
            public Entity ParkService;
            public float Removal;
            public float DistrictRemoval;

            public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
            {
                var entities = chunk.GetNativeArray(Entities);
                var prefabs = chunk.GetNativeArray(ref PrefabsType);
                var buildings = chunk.GetNativeArray(ref BuildingsType);
                NativeList<ServiceUpkeepData> upkeeps = default;
                for (int i = 0; i < chunk.Count; i++)
                {
                    Entity building = entities[i];
                    Entity prefab = prefabs[i].m_Prefab;
                    if (!Services.TryGetComponent(prefab, out var service) ||
                        !Budgets.HasComponent(service.m_Service) || !CollectedUpkeeps.HasBuffer(service.m_Service) ||
                        !ServiceUpkeeps.HasBuffer(prefab)) continue;

                    bool inside = DistrictContext.m_CurrentOverlayDistricts.TryGetComponent(building, out var district) &&
                        DistrictContext.m_LeisureDistricts.HasComponent(district.m_District);
                    float removal = inside ? DistrictRemoval : Removal;
                    if (removal <= 0f || (!ParkDatas.HasComponent(prefab) &&
                        !(inside && ParkService != Entity.Null && service.m_Service == ParkService))) continue;

                    if (!upkeeps.IsCreated) upkeeps = new NativeList<ServiceUpkeepData>(4, Allocator.Temp);
                    else upkeeps.Clear();
                    bool inactive = buildings.Length != 0 && BuildingUtils.CheckOption(buildings[i], BuildingOption.Inactive);
                    CityServiceUpkeepSystem.GetUpkeepWithUsageScale(upkeeps, ServiceUpkeeps, Upgrades,
                        Prefabs, ServiceUsages, building, prefab, inactive);
                    int wage = CityServiceUpkeepSystem.GetUpkeepOfEmployeeWage(Employees, building, Economy, inactive);
                    int budget = GetServiceBudget(service.m_Service);
                    var collected = CollectedUpkeeps[service.m_Service];
                    for (int j = 0; j < upkeeps.Length; j++)
                    {
                        var upkeep = upkeeps[j];
                        if (upkeep.m_Upkeep.m_Amount <= 0) continue;
                        Resource resource = upkeep.m_Upkeep.m_Resource;
                        float value = upkeep.m_Upkeep.m_Amount * EconomyUtils.GetMarketPrice(resource, ResourcePrefabs, ref ResourceDatas);
                        float budgetedValue = value;
                        if (resource == Resource.Money)
                        {
                            CityUtils.ApplyModifier(ref value, CityModifiers, CityModifierType.CityServiceBuildingBaseUpkeepCost);
                            OverlayDistrictUtils.ApplyBudget(ref value, building, DistrictOption.MaintenanceBudget,
                                DistrictModifierType.MaintenanceBudget, in DistrictContext);
                            OverlayDistrictUtils.ApplyModifier(ref value, building, DistrictModifierType.BuildingUpkeep, in DistrictContext);
                            float staff = wage;
                            OverlayDistrictUtils.ApplyBudget(ref staff, building, DistrictOption.StaffBudget,
                                DistrictModifierType.StaffBudget, in DistrictContext);
                            OverlayDistrictUtils.ApplyModifier(ref staff, building, DistrictModifierType.StaffCost, in DistrictContext);
                            value += staff;
                            if (inactive) value *= 0.1f;
                            budgetedValue = value * (budget / 100f);
                        }
                        // Match native per-entry rounding before applying relief.
                        // Resource quantities remain in m_Amount, so material
                        // consumption, availability and deliveries keep working.
                        int fullCost = Mathf.RoundToInt(value);
                        int cost = Mathf.RoundToInt(budgetedValue);
                        for (int k = 0; k < collected.Length; k++)
                        {
                            var total = collected[k];
                            if (total.m_Resource != resource) continue;
                            total.m_FullCost = math.max(0, total.m_FullCost - (int)math.round(fullCost * removal));
                            total.m_Cost = math.max(0, total.m_Cost - (int)math.round(cost * removal));
                            collected[k] = total;
                            break;
                        }
                    }
                }
                if (upkeeps.IsCreated) upkeeps.Dispose();
            }

            private int GetServiceBudget(Entity service)
            {
                for (int i = 0; i < ServiceBudgets.Length; i++)
                    if (ServiceBudgets[i].m_Service == service) return ServiceBudgets[i].m_Budget;
                return 100;
            }
        }
    }
}
