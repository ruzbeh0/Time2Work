
using Game;
using Game.Buildings;
using Game.Citizens;
using Game.City;
using Game.Common;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Entities.Internal;
using Unity.Jobs;
using Unity.Mathematics;

#nullable disable
namespace Time2Work.Systems
{
    public partial class Time2WorkTouristSpawnSystem : GameSystemBase
    {
        private EntityQuery m_HouseholdPrefabQuery;
        private EntityQuery m_OutsideConnectionQuery;
        private EntityQuery m_AttractivenessParameterQuery;
        private EntityQuery m_DemandParameterQuery;
        private EndFrameBarrier m_EndFrameBarrier;
        private SimulationSystem m_SimulationSystem;
        private ClimateSystem m_ClimateSystem;
        private CityStatisticsSystem m_CityStatisticsSystem;
        private CitySystem m_CitySystem;
        private Time2WorkTouristSpawnSystem.TypeHandle __TypeHandle;
        private Setting.DTSimulationEnum m_daytype;

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;

        // The vanilla system's offset. An automatic offset would also move other vanilla interval-16 systems.
        public override int GetUpdateOffset(SystemUpdatePhase phase) => 3;

        [UnityEngine.Scripting.Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            this.m_EndFrameBarrier = this.World.GetOrCreateSystemManaged<EndFrameBarrier>();
            this.m_SimulationSystem = this.World.GetOrCreateSystemManaged<SimulationSystem>();
            this.m_ClimateSystem = this.World.GetOrCreateSystemManaged<ClimateSystem>();
            this.m_CitySystem = this.World.GetOrCreateSystemManaged<CitySystem>();
            this.m_HouseholdPrefabQuery = this.GetEntityQuery(ComponentType.ReadOnly<Game.Prefabs.ArchetypeData>(), ComponentType.ReadOnly<HouseholdData>());
            this.m_OutsideConnectionQuery = this.GetEntityQuery(ComponentType.ReadOnly<Game.Objects.OutsideConnection>(), ComponentType.Exclude<Game.Objects.ElectricityOutsideConnection>(), ComponentType.Exclude<Game.Objects.WaterPipeOutsideConnection>(), ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
            this.m_DemandParameterQuery = this.GetEntityQuery(ComponentType.ReadOnly<DemandParameterData>());
            this.m_AttractivenessParameterQuery = this.GetEntityQuery(ComponentType.ReadOnly<AttractivenessParameterData>());
            this.m_CityStatisticsSystem = this.World.GetOrCreateSystemManaged<CityStatisticsSystem>(); 
            this.RequireForUpdate(this.m_HouseholdPrefabQuery);
            this.RequireForUpdate(this.m_OutsideConnectionQuery);
            this.RequireForUpdate(this.m_DemandParameterQuery);
            this.RequireForUpdate(this.m_AttractivenessParameterQuery);
            if (Mod.m_Setting.tourism_trips)
            {
                this.m_daytype = WeekSystem.currentDayOfTheWeek;
            }
            else
            {
                this.m_daytype = Setting.DTSimulationEnum.AverageDay;
            }
        }

        protected override void OnUpdate()
        {
            // If settings or city stats system aren’t ready yet, don’t run
            if (Mod.m_Setting == null || m_CityStatisticsSystem == null)
                return;

            if (Mod.m_Setting.tourism_trips)
            {
                this.m_daytype = WeekSystem.currentDayOfTheWeek;
            }
            else
            {
                this.m_daytype = Setting.DTSimulationEnum.AverageDay;
            }

            JobHandle outJobHandle1;
            JobHandle outJobHandle2;
            JobHandle outJobHandle3;
            JobHandle outJobHandle4;

            // Explicit TempJob allocations so disposal can be tied to the consumer job.
            NativeList<Entity> prefabEntities =
    this.m_HouseholdPrefabQuery.ToEntityListAsync(Allocator.Persistent, out outJobHandle1);

            NativeList<Game.Prefabs.ArchetypeData> archetypes =
                this.m_HouseholdPrefabQuery.ToComponentDataListAsync<Game.Prefabs.ArchetypeData>(
                    Allocator.Persistent, out outJobHandle2);

            NativeList<HouseholdData> householdPrefabs =
                this.m_HouseholdPrefabQuery.ToComponentDataListAsync<HouseholdData>(
                    Allocator.Persistent, out outJobHandle3);

            NativeList<Entity> outsideConnectionEntities =
                this.m_OutsideConnectionQuery.ToEntityListAsync(Allocator.Persistent, out outJobHandle4);

            JobHandle gatherDeps = JobHandle.CombineDependencies(outJobHandle1, outJobHandle2);
            gatherDeps = JobHandle.CombineDependencies(gatherDeps, outJobHandle3);
            gatherDeps = JobHandle.CombineDependencies(gatherDeps, outJobHandle4);
            gatherDeps = JobHandle.CombineDependencies(gatherDeps, this.Dependency);

            Time2WorkTouristSpawnSystem.SpawnTouristHouseholdJob jobData =
                new Time2WorkTouristSpawnSystem.SpawnTouristHouseholdJob()
                {
                    m_PrefabEntities = prefabEntities,
                    m_Archetypes = archetypes,
                    m_HouseholdPrefabs = householdPrefabs,
                    m_OutsideConnectionEntities = outsideConnectionEntities,

                    m_Tourisms = InternalCompilerInterface.GetComponentLookup<Tourism>(
                        ref this.__TypeHandle.__Game_City_Tourism_RO_ComponentLookup,
                        ref this.CheckedStateRef),

                    m_OutsideConnectionDatas = InternalCompilerInterface.GetComponentLookup<OutsideConnectionData>(
                        ref this.__TypeHandle.__Game_Prefabs_OutsideConnectionData_RO_ComponentLookup,
                        ref this.CheckedStateRef),

                    m_PrefabRefs = InternalCompilerInterface.GetComponentLookup<PrefabRef>(
                        ref this.__TypeHandle.__Game_Prefabs_PrefabRef_RO_ComponentLookup,
                        ref this.CheckedStateRef),

                    m_AttractivenessParameter = this.m_AttractivenessParameterQuery.GetSingleton<AttractivenessParameterData>(),
                    m_DemandParameterData = this.m_DemandParameterQuery.GetSingleton<DemandParameterData>(),

                    m_WeatherClassification = this.m_ClimateSystem.classification,
                    m_Temperature = (float)this.m_ClimateSystem.temperature,
                    m_Precipitation = (float)this.m_ClimateSystem.precipitation,
                    m_IsRaining = this.m_ClimateSystem.isRaining,
                    m_IsSnowing = this.m_ClimateSystem.isSnowing,

                    m_StatisticsLookup = this.m_CityStatisticsSystem.GetLookup(),

                    m_CityStatistics = InternalCompilerInterface.GetBufferLookup<CityStatistic>(
                        ref this.__TypeHandle.__Game_City_CityStatistic_RO_BufferLookup,
                        ref this.CheckedStateRef),

                    m_City = this.m_CitySystem.City,
                    m_Frame = this.m_SimulationSystem.frameIndex,
                    m_RandomSeed = RandomSeed.Next(),
                    m_CommandBuffer = this.m_EndFrameBarrier.CreateCommandBuffer(),
                    m_daytype = this.m_daytype
                };

            JobHandle spawnJob = jobData.Schedule<Time2WorkTouristSpawnSystem.SpawnTouristHouseholdJob>(gatherDeps);

            this.m_EndFrameBarrier.AddJobHandleForProducer(spawnJob);

            // Dispose after the job that reads the lists is finished.
            JobHandle disposePrefabEntities = prefabEntities.Dispose(spawnJob);
            JobHandle disposeArchetypes = archetypes.Dispose(spawnJob);
            JobHandle disposeHouseholdPrefabs = householdPrefabs.Dispose(spawnJob);
            JobHandle disposeOutsideConnections = outsideConnectionEntities.Dispose(spawnJob);

            JobHandle disposeDeps = JobHandle.CombineDependencies(disposePrefabEntities, disposeArchetypes);
            disposeDeps = JobHandle.CombineDependencies(disposeDeps, disposeHouseholdPrefabs);
            disposeDeps = JobHandle.CombineDependencies(disposeDeps, disposeOutsideConnections);

            // Keep the system dependency alive until disposal is complete.
            this.Dependency = disposeDeps;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void __AssignQueries(ref SystemState state)
        {
            new EntityQueryBuilder((AllocatorManager.AllocatorHandle)Allocator.Temp).Dispose();
        }

        protected override void OnCreateForCompiler()
        {
            base.OnCreateForCompiler();
            this.__AssignQueries(ref this.CheckedStateRef);
            this.__TypeHandle.__AssignHandles(ref this.CheckedStateRef);
        }

        [UnityEngine.Scripting.Preserve]
        public Time2WorkTouristSpawnSystem()
        {
        }

        [BurstCompile]
        private struct SpawnTouristHouseholdJob : IJob
        {
            [ReadOnly]
            public NativeList<Entity> m_PrefabEntities;
            [ReadOnly]
            public NativeList<Game.Prefabs.ArchetypeData> m_Archetypes;
            [ReadOnly]
            public NativeList<HouseholdData> m_HouseholdPrefabs;
            [ReadOnly]
            public NativeList<Entity> m_OutsideConnectionEntities;
            [ReadOnly]
            public ComponentLookup<Tourism> m_Tourisms;
            [ReadOnly]
            public ComponentLookup<OutsideConnectionData> m_OutsideConnectionDatas;
            [ReadOnly]
            public ComponentLookup<PrefabRef> m_PrefabRefs;
            [ReadOnly]
            public AttractivenessParameterData m_AttractivenessParameter;
            [ReadOnly]
            public DemandParameterData m_DemandParameterData;
            [ReadOnly]
            public NativeParallelHashMap<CityStatisticsSystem.StatisticsKey, Entity> m_StatisticsLookup;
            [ReadOnly]
            public BufferLookup<CityStatistic> m_CityStatistics;
            public RandomSeed m_RandomSeed;
            public Entity m_City;
            public uint m_Frame;
            public EntityCommandBuffer m_CommandBuffer;
            public ClimateSystem.WeatherClassification m_WeatherClassification;
            public float m_Temperature;
            public float m_Precipitation;
            public bool m_IsRaining;
            public bool m_IsSnowing;
            public Setting.DTSimulationEnum m_daytype;

            public void Execute()
            {
                if (!this.m_Tourisms.HasComponent(this.m_City))
                    return;
                Random random = this.m_RandomSeed.GetRandom((int)this.m_Frame);

                float touristProbability = Time2WorkTourismSystem.GetTouristProbability(this.m_AttractivenessParameter, this.m_Tourisms[this.m_City].m_Attractiveness, CityStatisticsSystem.GetStatisticValue(this.m_StatisticsLookup, this.m_CityStatistics, StatisticType.TouristCount), this.m_WeatherClassification, this.m_Temperature, this.m_Precipitation, this.m_IsRaining, this.m_IsSnowing, this.m_daytype);
                if ((double)random.NextFloat() >= (double)touristProbability)
                    return;
                if (this.m_HouseholdPrefabs.Length <= 0 || this.m_PrefabEntities.Length <= 0 || this.m_Archetypes.Length <= 0)
                    return;
                int index = random.NextInt(this.m_HouseholdPrefabs.Length);
                Entity prefabEntity = this.m_PrefabEntities[index];
                Entity entity = this.m_CommandBuffer.CreateEntity(this.m_Archetypes[index].m_Archetype);
                this.m_CommandBuffer.SetComponent<PrefabRef>(entity, new PrefabRef()
                {
                    m_Prefab = prefabEntity
                });
                Household component1 = new Household()
                {
                    m_Flags = HouseholdFlags.Tourist
                };

                this.m_CommandBuffer.SetComponent<Household>(entity, component1);
                this.m_CommandBuffer.AddComponent<TouristHousehold>(entity, new TouristHousehold()
                {
                    m_Hotel = Entity.Null,
                    m_LeavingTime = 0U
                });
                Entity result;

                if (this.m_OutsideConnectionEntities.Length <= 0 || !BuildingUtils.GetRandomOutsideConnectionByParameters(ref this.m_OutsideConnectionEntities, ref this.m_OutsideConnectionDatas, ref this.m_PrefabRefs, random, this.m_DemandParameterData.m_TouristOCSpawnParameters, out result))
                    return;
                CurrentBuilding component2 = new CurrentBuilding()
                {
                    m_CurrentBuilding = result
                };
                this.m_CommandBuffer.AddComponent<CurrentBuilding>(entity, component2);
            }
        }

        private struct TypeHandle
        {
            [ReadOnly]
            public ComponentLookup<Tourism> __Game_City_Tourism_RO_ComponentLookup;
            [ReadOnly]
            public ComponentLookup<OutsideConnectionData> __Game_Prefabs_OutsideConnectionData_RO_ComponentLookup;
            [ReadOnly]
            public ComponentLookup<PrefabRef> __Game_Prefabs_PrefabRef_RO_ComponentLookup;
            [ReadOnly]
            public BufferLookup<CityStatistic> __Game_City_CityStatistic_RO_BufferLookup;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void __AssignHandles(ref SystemState state)
            {
                this.__Game_City_Tourism_RO_ComponentLookup = state.GetComponentLookup<Tourism>(true);
                this.__Game_Prefabs_OutsideConnectionData_RO_ComponentLookup = state.GetComponentLookup<OutsideConnectionData>(true);
                this.__Game_Prefabs_PrefabRef_RO_ComponentLookup = state.GetComponentLookup<PrefabRef>(true);
                this.__Game_City_CityStatistic_RO_BufferLookup = state.GetBufferLookup<CityStatistic>(true);
            }
        }
    }
}
