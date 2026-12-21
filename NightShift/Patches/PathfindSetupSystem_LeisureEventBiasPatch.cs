using Colossal.Entities;
using Game.Agents;
using Game.Areas;
using Game.Buildings;
using Game.Citizens;
using Game.City;
using Game.Common;
using Game.Companies;
using Game.Debug;
using Game.Economy;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Policies;
using Game.Prefabs;
using Game.Tools;
using Game.Vehicles;
using Game.Zones;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

using System;
using Game;
using Game.Simulation;
using System.Reflection;
using HarmonyLib;
using Time2Work.Components;
using Time2Work.Utils;
using LeisureTargetRejection = Game.Simulation.CitizenPathfindSetup.LeisureTargetRejection;
using LeisureDistrictScore = Game.Simulation.CitizenPathfindSetup.LeisureDistrictScore;
namespace Time2Work.Patches
{
    // Rebased on 1.6.5 leisure selector. Adds bounded soft crowd forecasting,
    // activity matching, event bias and instance attendance policy.
    [HarmonyPatch]
    public static class PathfindSetupSystem_LeisureEventBiasPatch
    {
        private static readonly MethodInfo DependencyGetter = AccessTools.PropertyGetter(typeof(SystemBase), "Dependency");
        private static readonly FieldInfo RejectionCounters = AccessTools.Field(typeof(PathfindSetupSystem), "m_LeisureTargetRejections");
        private static readonly FieldInfo NoTargetCounters = AccessTools.Field(typeof(PathfindSetupSystem), "m_LeisureNoTargetReasons");
        private static readonly FieldInfo WatchDependency = AccessTools.Field(typeof(PathfindSetupSystem), "m_LeisureWatchDeps");
        public static void ValidateTargets()
        {
            var method = TargetMethod() as MethodInfo;
            if (method == null || method.ReturnType != typeof(JobHandle) || method.IsStatic)
                throw new MissingMethodException(typeof(PathfindSetupSystem).FullName, "FindTargets(SetupTargetType, in SetupData): JobHandle");
            if (DependencyGetter == null || DependencyGetter.ReturnType != typeof(JobHandle))
                throw new MissingMemberException(typeof(SystemBase).FullName, "Dependency getter");
            if (RejectionCounters == null || RejectionCounters.FieldType != typeof(NativeArray<int>) ||
                NoTargetCounters == null || NoTargetCounters.FieldType != typeof(NativeArray<int>) ||
                WatchDependency == null || WatchDependency.FieldType != typeof(JobHandle))
                throw new MissingMemberException(typeof(PathfindSetupSystem).FullName, "leisure diagnostics/dependency fields");
        }

        [HarmonyPrepare]
        static bool Prepare() { ValidateTargets(); return true; }
        static MethodBase TargetMethod() => AccessTools.Method(typeof(PathfindSetupSystem), "FindTargets",
            new[] { typeof(SetupTargetType), typeof(PathfindSetupSystem.SetupData).MakeByRefType() });
        static bool Prefix(PathfindSetupSystem __instance, SetupTargetType targetType,
            ref PathfindSetupSystem.SetupData setupData, ref JobHandle __result)
        {
            if (targetType != SetupTargetType.Leisure || Mod.m_Setting == null) return true;
            var time = __instance.World.GetExistingSystemManaged<Time2WorkTimeSystem>();
            var simulation = __instance.World.GetExistingSystemManaged<SimulationSystem>();
            if (time == null || simulation == null) return true;
            int day = Time2WorkTimeSystem.GetDay(simulation.frameIndex,
                __instance.GetSetupQuery(ComponentType.ReadOnly<TimeData>()).GetSingleton<TimeData>(), Time2WorkTimeSystem.kTicksPerDay);
            JobHandle dependency = JobHandle.CombineDependencies((JobHandle)DependencyGetter.Invoke(__instance, null), (JobHandle)WatchDependency.GetValue(__instance));
            __result = ScheduleEventTargets(__instance, setupData, dependency, day, time.normalizedTime);
            WatchDependency.SetValue(__instance, __result);
            return false;
        }
        private static JobHandle ScheduleEventTargets(PathfindSetupSystem system,
            PathfindSetupSystem.SetupData setupData, JobHandle inputDeps, int day, float now)
        {
            var providers = system.GetSetupQuery(ComponentType.ReadOnly<Game.Buildings.LeisureProvider>(), ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Destroyed>());
            var travelerQuery = system.GetSetupQuery(ComponentType.ReadOnly<Leisure>(), ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
            var districtQuery = system.GetSetupQuery(ComponentType.ReadOnly<LeisureDistrict>(), ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
            var parameters = system.GetSetupQuery(ComponentType.ReadOnly<LeisurePathfindParametersData>()).GetSingleton<LeisurePathfindParametersData>();
            var config = system.GetSetupQuery(ComponentType.ReadOnly<LeisureConfigData>()).GetSingleton<LeisureConfigData>();
            system.GetSetupQuery(ComponentType.ReadOnly<LeisureDistrictConfigData>()).TryGetSingleton<LeisureDistrictConfigData>(out var districtConfig);
            var economy = system.GetSetupQuery(ComponentType.ReadOnly<EconomyParameterData>()).GetSingleton<EconomyParameterData>();
            var districts = districtQuery.ToEntityArray(Allocator.TempJob);
            var scores = new NativeHashMap<Entity, LeisureDistrictScore>(math.max(1, districts.Length), Allocator.TempJob);
            var inbound = new NativeHashMap<Entity, LeisureCrowdForecastPolicy.Forecast>(
                math.max(1, math.min(travelerQuery.CalculateEntityCount(), providers.CalculateEntityCount())), Allocator.TempJob);
            var chunks = travelerQuery.ToArchetypeChunkListAsync(Allocator.TempJob, out var chunkDeps);
            var rejections = new NativeArray<int>(setupData.Length * 13, Allocator.TempJob);
            var candidateLookup = system.GetBufferLookup<LeisureCandidate>();
            bool trace = !system.GetSetupQuery(ComponentType.ReadOnly<LeisureCandidate>()).IsEmptyIgnoreFilter;
            var candidateQueue = trace ? new NativeQueue<LeisureCandidateRecord>(Allocator.TempJob) : default;
            var resourceSystem = system.World.GetExistingSystemManaged<ResourceSystem>();
            var resourcePrefabs = resourceSystem.GetPrefabs();
            JobHandle districtJob = new BuildLeisureDistrictScoreCacheJob
            {
                m_Districts = districts, m_LeisureDistricts = system.GetComponentLookup<LeisureDistrict>(true),
                m_LeisureDistrictReviews = system.GetBufferLookup<LeisureDistrictReview>(true), m_Policies = system.GetBufferLookup<Policy>(true),
                m_ParkTierDatas = system.GetComponentLookup<ParkTierData>(true), m_LeisureConfig = config,
                m_LeisureDistrictConfig = districtConfig, m_Parameters = parameters, m_Scores = scores
            }.Schedule(inputDeps);
            JobHandle inboundJob = new BuildInboundVisitorCacheJob
            {
                m_Chunks = chunks, m_LeisureType = system.GetComponentTypeHandle<Leisure>(true),
                m_CurrentBuildingType = system.GetComponentTypeHandle<CurrentBuilding>(true), m_CurrentVisitType = system.GetComponentTypeHandle<CurrentVisit>(true),
                m_LocationVisitors = system.GetBufferLookup<LocationVisitor>(true), m_PropertyRenters = system.GetComponentLookup<PropertyRenter>(true),
                m_EntityType = system.GetEntityTypeHandle(),
                m_PathOwners = system.GetComponentLookup<PathOwner>(true),
                m_PathInformation = system.GetComponentLookup<PathInformation>(true),
                m_ArrivalEstimates = system.GetComponentLookup<LeisureArrivalEstimate>(true),
                m_Targets = system.GetComponentLookup<Target>(true),
                m_Deleted = system.GetComponentLookup<Deleted>(true),
                m_Temp = system.GetComponentLookup<Temp>(true),
                m_EngagedInActivity = system.GetComponentLookup<EngagedInActivity>(true),
                m_CurrentTransports = system.GetComponentLookup<CurrentTransport>(true),
                m_Residents = system.GetComponentLookup<Game.Creatures.Resident>(true),
                m_SimulationFrame = system.World.GetExistingSystemManaged<SimulationSystem>().frameIndex,
                m_ForecastHorizon = config.m_PlannedVisitDuration,
                m_InboundVisitors = inbound
            }.Schedule(JobHandle.CombineDependencies(inputDeps, chunkDeps));
            JobHandle handle = new SetupLeisureTargetJob
            {
                m_SpecialEvents = system.GetComponentLookup<SpecialEventData>(true),
                m_EventDay = day,
                m_EventTime = now,
                m_IgnoreEventCapacity = Mod.m_Setting.EventIgnoreVisitorCapacity,
                m_EventCapacityMultiplier = Mod.m_Setting.EventVisitorCapacityMultiplier,
                m_EntityType = system.GetEntityTypeHandle(),
                m_ServiceAvailableType = system.GetComponentTypeHandle<ServiceAvailable>(true),
                m_PrefabType = system.GetComponentTypeHandle<PrefabRef>(true),
                m_IndustrialProcessDatas = system.GetComponentLookup<IndustrialProcessData>(true),
                m_LeisureProviderDatas = system.GetComponentLookup<LeisureProviderData>(true),
                m_ResourceDatas = system.GetComponentLookup<ResourceData>(true),
                m_ServiceDatas = system.GetComponentLookup<ServiceCompanyData>(true),
                m_BuildingDatas = system.GetComponentLookup<Building>(true),
                m_Resources = system.GetBufferLookup<Game.Economy.Resources>(true),
                m_LocationVisitors = system.GetBufferLookup<LocationVisitor>(true),
                m_RideVisitors = system.GetBufferLookup<RideVisitors>(true),
                m_AmusementRideDatas = system.GetComponentLookup<AmusementRideData>(true),
                m_RideBuildings = system.GetComponentLookup<Game.Buildings.AmusementRideBuilding>(true),
                m_VisitLocationDatas = system.GetComponentLookup<VisitLocationData>(true),
                m_VisitLocationPerCellDatas = system.GetComponentLookup<VisitLocationPerCellData>(true),
                m_BuildingPrefabDatas = system.GetComponentLookup<BuildingData>(true),
                m_BuildingPropertyDatas = system.GetComponentLookup<BuildingPropertyData>(true),
                m_PrefabRefs = system.GetComponentLookup<PrefabRef>(true),
                m_InstalledUpgrades = system.GetBufferLookup<InstalledUpgrade>(true),
                m_CitizenDatas = system.GetComponentLookup<Citizen>(true),
                m_PropertyRenters = system.GetComponentLookup<PropertyRenter>(true),
                m_LeisureStates = system.GetComponentLookup<LeisureState>(true),
                m_Leisures = system.GetComponentLookup<Leisure>(true),
                m_AreaVisitors = system.GetComponentLookup<AreaVisitor>(true),
                m_CurrentBuildings = system.GetComponentLookup<CurrentBuilding>(true),
                m_CurrentOverlayDistricts = system.GetComponentLookup<CurrentOverlayDistrict>(true),
                m_LeisureDistricts = system.GetComponentLookup<LeisureDistrict>(true),
                m_DistrictEconomies = system.GetComponentLookup<LeisureDistrictEconomy>(true),
                m_VisitedLeisures = system.GetBufferLookup<VisitedLeisures>(true),
                m_ResourcePrefabs = resourcePrefabs,
                m_LeisurePathfindParameters = parameters,
                m_LeisurePoints = LeisurePointsContext.Create(system, in config),
                m_Efficiencies = system.GetBufferLookup<Efficiency>(true),
                m_Owners = system.GetComponentLookup<Owner>(true),
                m_LeisureConfig = config,
                m_EconomyParameters = economy,
                m_SetupData = setupData,
                m_LeisureSystemUpdateInterval = system.World.GetOrCreateSystemManaged<Time2WorkLeisureSystem>().GetUpdateInterval(SystemUpdatePhase.GameSimulation),
                m_SimulationFrame = system.World.GetExistingSystemManaged<SimulationSystem>().frameIndex,
                m_PerRequestRejections = rejections,
                m_TraceCandidates = trace,
                m_LeisureCandidates = system.GetBufferLookup<LeisureCandidate>(false),
                m_ServiceUseContext = new LeisureServiceUseContext { m_WorkProviders = system.GetComponentLookup<WorkProvider>(true), m_WorkplaceDatas = system.GetComponentLookup<WorkplaceData>(true), m_ProcessDatas = system.GetComponentLookup<IndustrialProcessData>(true), m_SpawnableBuildingDatas = system.GetComponentLookup<SpawnableBuildingData>(true), m_ResourceDatas = system.GetComponentLookup<ResourceData>(true), m_ResourcePrefabs = resourcePrefabs, m_EconomyParameters = economy },
                m_LeisureDistrictScores = scores,
                m_InboundVisitors = inbound,
                m_CandidateQueue = trace ? candidateQueue.AsParallelWriter() : default
            }.ScheduleParallel(providers, JobHandle.CombineDependencies(districtJob, inboundJob));
            if (trace) handle = new CollectLeisureCandidatesJob { m_CandidateQueue = candidateQueue, m_LeisureCandidates = candidateLookup }.Schedule(handle);
            handle = new SummariseLeisureNoTargetJob
            {
                m_RequestCount = setupData.Length, m_PerRequestRejections = rejections,
                m_RejectionCounters = (NativeArray<int>)RejectionCounters.GetValue(system),
                m_NoTargetCounters = (NativeArray<int>)NoTargetCounters.GetValue(system)
            }.Schedule(handle);
            resourceSystem.AddPrefabsReader(handle);
            JobHandle disposal = districts.Dispose(handle);
            disposal = JobHandle.CombineDependencies(disposal, scores.Dispose(handle), inbound.Dispose(handle));
            disposal = JobHandle.CombineDependencies(disposal, chunks.Dispose(handle), rejections.Dispose(handle));
            if (trace) disposal = JobHandle.CombineDependencies(disposal, candidateQueue.Dispose(handle));
            return JobHandle.CombineDependencies(handle, disposal);
        }
[BurstCompile]
private struct SummariseLeisureNoTargetJob : IJob
	{
		public int m_RequestCount;

		public NativeArray<int> m_PerRequestRejections;

		public NativeArray<int> m_RejectionCounters;

		public NativeArray<int> m_NoTargetCounters;

		public void Execute()
		{
			int num = 13;
			for (int i = 0; i < m_RequestCount; i++)
			{
				int num2 = i * num;
				bool flag = m_PerRequestRejections[num2] != 0;
				for (int j = 0; j < num; j++)
				{
					m_RejectionCounters[j] += m_PerRequestRejections[num2 + j];
					if (!flag)
					{
						m_NoTargetCounters[j] += m_PerRequestRejections[num2 + j];
					}
					m_PerRequestRejections[num2 + j] = 0;
				}
				if (!flag)
				{
					ref NativeArray<int> noTargetCounters = ref m_NoTargetCounters;
					int value = noTargetCounters[0] + 1;
					noTargetCounters[0] = value;
				}
			}
		}
	}
[BurstCompile]
private struct SetupLeisureTargetJob : IJobChunk

	{
        [ReadOnly] public ComponentLookup<SpecialEventData> m_SpecialEvents;
        public int m_EventDay;
        public float m_EventTime;
        public bool m_IgnoreEventCapacity;
        public float m_EventCapacityMultiplier;

		[ReadOnly]
		public EntityTypeHandle m_EntityType;

		[ReadOnly]
		public ComponentTypeHandle<ServiceAvailable> m_ServiceAvailableType;

		[ReadOnly]
		public ComponentTypeHandle<PrefabRef> m_PrefabType;

		[ReadOnly]
		public ComponentLookup<IndustrialProcessData> m_IndustrialProcessDatas;

		[ReadOnly]
		public ComponentLookup<LeisureProviderData> m_LeisureProviderDatas;

		[ReadOnly]
		public ComponentLookup<ResourceData> m_ResourceDatas;

		[ReadOnly]
		public ComponentLookup<ServiceCompanyData> m_ServiceDatas;

		[ReadOnly]
		public ComponentLookup<Building> m_BuildingDatas;

		[ReadOnly]
		public BufferLookup<Game.Economy.Resources> m_Resources;

		[ReadOnly]
		public BufferLookup<LocationVisitor> m_LocationVisitors;

		[ReadOnly]
		public BufferLookup<RideVisitors> m_RideVisitors;

		[ReadOnly]
		public ComponentLookup<AmusementRideData> m_AmusementRideDatas;

		[ReadOnly]
		public ComponentLookup<Game.Buildings.AmusementRideBuilding> m_RideBuildings;

		[ReadOnly]
		public ComponentLookup<VisitLocationData> m_VisitLocationDatas;

		[ReadOnly]
		public ComponentLookup<VisitLocationPerCellData> m_VisitLocationPerCellDatas;

		[ReadOnly]
		public ComponentLookup<BuildingData> m_BuildingPrefabDatas;

		[ReadOnly]
		public ComponentLookup<BuildingPropertyData> m_BuildingPropertyDatas;

		[ReadOnly]
		public ComponentLookup<PrefabRef> m_PrefabRefs;

		[ReadOnly]
		public BufferLookup<InstalledUpgrade> m_InstalledUpgrades;

		[ReadOnly]
		public ComponentLookup<Citizen> m_CitizenDatas;

		[ReadOnly]
		public ComponentLookup<PropertyRenter> m_PropertyRenters;

		[ReadOnly]
		public ComponentLookup<LeisureState> m_LeisureStates;

		[ReadOnly]
		public ComponentLookup<Leisure> m_Leisures;

		[ReadOnly]
		public ComponentLookup<AreaVisitor> m_AreaVisitors;

		[ReadOnly]
		public ComponentLookup<CurrentBuilding> m_CurrentBuildings;

		[ReadOnly]
		public ComponentLookup<CurrentOverlayDistrict> m_CurrentOverlayDistricts;

		[ReadOnly]
		public ComponentLookup<LeisureDistrict> m_LeisureDistricts;

		[ReadOnly]
		public ComponentLookup<LeisureDistrictEconomy> m_DistrictEconomies;

		[ReadOnly]
		public BufferLookup<VisitedLeisures> m_VisitedLeisures;

		[ReadOnly]
		public NativeHashMap<Entity, LeisureDistrictScore> m_LeisureDistrictScores;

		[ReadOnly]
		public NativeHashMap<Entity, LeisureCrowdForecastPolicy.Forecast> m_InboundVisitors;

		[ReadOnly]
		public ResourcePrefabs m_ResourcePrefabs;

		[ReadOnly]
		public LeisurePathfindParametersData m_LeisurePathfindParameters;

		public LeisurePointsContext m_LeisurePoints;

		[ReadOnly]
		public BufferLookup<Efficiency> m_Efficiencies;

		[ReadOnly]
		public ComponentLookup<Owner> m_Owners;

		[ReadOnly]
		public LeisureConfigData m_LeisureConfig;

		[ReadOnly]
		public EconomyParameterData m_EconomyParameters;

		public PathfindSetupSystem.SetupData m_SetupData;

		public int m_LeisureSystemUpdateInterval;

		public uint m_SimulationFrame;

		[ReadOnly]
		public NativeArray<int> m_PerRequestRejections;

		public bool m_TraceCandidates;

		[ReadOnly]
		public BufferLookup<LeisureCandidate> m_LeisureCandidates;

		[NativeDisableContainerSafetyRestriction]
		public NativeQueue<LeisureCandidateRecord>.ParallelWriter m_CandidateQueue;

		public LeisureServiceUseContext m_ServiceUseContext;

		private const float kOccupancyNone = -1f;

		public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
		{
			float wrongLeisureTypePenalty = m_LeisurePathfindParameters.m_WrongLeisureTypePenalty;
			float baseRandomMaxPenalty = m_LeisurePathfindParameters.m_BaseRandomMaxPenalty;
			NativeArray<Entity> nativeArray = chunk.GetNativeArray(m_EntityType);
			NativeArray<ServiceAvailable> nativeArray2 = chunk.GetNativeArray(ref m_ServiceAvailableType);
			NativeArray<PrefabRef> nativeArray3 = chunk.GetNativeArray(ref m_PrefabType);
			NativeArray<float> nativeArray4 = new NativeArray<float>(nativeArray.Length, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
			NativeArray<float> nativeArray5 = new NativeArray<float>(nativeArray.Length, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
			NativeArray<float> nativeArray6 = new NativeArray<float>(nativeArray.Length, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
			VisitLocationContext visitLocations = BuildVisitLocationContext();
			for (int i = 0; i < nativeArray.Length; i++)
			{
				nativeArray6[i] = (LeisureUtils.TryGetServiceUsePerDay(nativeArray[i], nativeArray3[i].m_Prefab, in m_LeisureConfig, ref visitLocations, ref m_ServiceUseContext, out var usePerDay) ? (usePerDay / LeisureSystem.GetCitizenUpdatesPerDay()) : 0f);
				if (!LeisureUtils.TryGetProviderVisitors(nativeArray[i], nativeArray3[i].m_Prefab, ref visitLocations, out var visitors, out var capacity))
				{
					nativeArray4[i] = -1f;
					nativeArray5[i] = -1f;
					continue;
				}
				Entity visitLocation = LeisureUtils.GetVisitLocation(nativeArray[i], ref visitLocations.m_PropertyRenters);
				m_InboundVisitors.TryGetValue(visitLocation, out var item);
				nativeArray4[i] = (float)visitors / (float)capacity;
                bool physicalRide = LeisureUtils.TryGetRide(nativeArray[i], ref m_PropertyRenters, ref m_RideBuildings, out var _);
                nativeArray5[i] = LeisureCrowdForecastPolicy.ClaimedVisitors(visitLocations.m_LocationVisitors[visitLocation].Length,
                    in item, physicalRide) / capacity;
			}
			FixedList64Bytes<int> rejections = new FixedList64Bytes<int>
			{
				Length = 13
			};
			for (int j = 0; j < m_SetupData.Length; j++)
			{
				m_SetupData.GetItem(j, out var _, out var targetSeeker);
				LeisureType value = (LeisureType)targetSeeker.m_SetupQueueTarget.m_Value;
				Entity entity2 = targetSeeker.m_SetupQueueTarget.m_Entity;
				Entity entity3 = (m_CurrentBuildings.TryGetComponent(entity2, out var componentData) ? componentData.m_CurrentBuilding : Entity.Null);
				GetPlannableVisits(entity2, out var beforeSleep, out var beforeWork);
				float districtLeisureBonus = m_LeisurePathfindParameters.GetDistrictLeisureBonus(beforeSleep);
				float penaltyUrgencyFactor = m_LeisurePathfindParameters.GetPenaltyUrgencyFactor(beforeSleep);
				float penaltyUrgencyFactor2 = m_LeisurePathfindParameters.GetPenaltyUrgencyFactor(beforeWork);
				bool trace = m_TraceCandidates && m_LeisureCandidates.HasBuffer(entity2);
				bool districtRequest = LeisureUtils.IsLeisureDistrictType(value);
				Entity entity5 = Entity.Null;
				if (m_AreaVisitors.HasComponent(entity2) && m_AreaVisitors.IsComponentEnabled(entity2))
				{
					entity5 = m_AreaVisitors[entity2].m_VisitorEntity;
				}
				LeisureState districtState = default;
				bool onRound = entity5 != Entity.Null && m_LeisureStates.TryGetComponent(entity5, out districtState)
					&& districtState.m_LeisureDistrict != Entity.Null;
				DynamicBuffer<VisitedLeisures> visited = default;
				bool hasVisits = entity5 != Entity.Null && m_VisitedLeisures.TryGetBuffer(entity5, out visited) && visited.Length > 0;
				for (int k = 0; k < nativeArray.Length; k++)
				{
					Entity entity4 = nativeArray[k];
					LeisureCandidate candidate = new LeisureCandidate
					{
						m_Provider = entity4
					};
					if (m_BuildingDatas.HasComponent(entity4) && BuildingUtils.CheckOption(m_BuildingDatas[entity4], BuildingOption.Inactive))
					{
						Tally(ref rejections, LeisureTargetRejection.Inactive, trace, entity2, ref candidate);
						continue;
					}
					if (LeisureUtils.TryGetRide(entity4, ref m_PropertyRenters, ref m_RideBuildings, out var ride) && (ride.m_Flags & AmusementRideFlags.OutOfOrder) != AmusementRideFlags.None)
					{
						Tally(ref rejections, LeisureTargetRejection.RideOutOfOrder, trace, entity2, ref candidate);
						continue;
					}
					if (OverlayDistrictUtils.IsOutsideRequiredDistrict(entity4, ref m_Efficiencies, ref m_Owners, ref m_PropertyRenters))
					{
						Tally(ref rejections, LeisureTargetRejection.OutsideRequiredDistrict, trace, entity2, ref candidate);
						continue;
					}
					Entity prefab = nativeArray3[k].m_Prefab;
					if (!m_LeisureProviderDatas.HasComponent(prefab))
					{
						Tally(ref rejections, LeisureTargetRejection.NotLeisureProvider, trace, entity2, ref candidate);
						continue;
					}
					LeisureProviderData providerData = m_LeisureProviderDatas[prefab];
					candidate.m_LeisureType = providerData.m_LeisureType;
					if (LeisureUtils.IsMeetingLeisureType(providerData.m_LeisureType))
					{
						Tally(ref rejections, LeisureTargetRejection.MeetingLeisureType, trace, entity2, ref candidate);
						continue;
					}
					bool sameType = value == providerData.m_LeisureType;
					if (!LeisureDestinationPolicy.AllowsType(onRound, districtRequest, sameType))
					{
						// There is no wrong-type slot in the game's fixed rejection counters.
						continue;
					}
					float num = 0f;
					float num2 = 0f;
					if (entity5 == Entity.Null && entity3 != Entity.Null && LeisureUtils.GetVisitLocation(entity4, ref m_PropertyRenters) == entity3)
					{
						int value2 = rejections[5] + 1;
						rejections[5] = value2;
						continue;
					}
					if (hasVisits)
					{
						bool flag = false;
						for (int l = 0; l < visited.Length; l++)
						{
							if (visited[l].m_Entity == entity4)
							{
								flag = true;
								break;
							}
						}
						if (flag)
						{
							Tally(ref rejections, LeisureTargetRejection.AlreadyVisited, trace, entity2, ref candidate);
							continue;
						}
					}
					CurrentOverlayDistrict overlayDistrict = AreaUtils.GetOverlayDistrict(entity4, ref m_CurrentOverlayDistricts, ref m_PropertyRenters);
					bool flag2 = (candidate.m_PartOfLeisureDistrict = overlayDistrict.m_District != Entity.Null && m_LeisureDistricts.HasComponent(overlayDistrict.m_District));
					bool closed = !onRound && districtRequest && flag2 &&
						m_DistrictEconomies.TryGetComponent(overlayDistrict.m_District, out var economy) && economy.m_ParkClosed;
					if (!LeisureDestinationPolicy.AllowsLocation(onRound, districtRequest, flag2, closed) ||
						(onRound && overlayDistrict.m_District != districtState.m_LeisureDistrict))
					{
						Tally(ref rejections, closed ? LeisureTargetRejection.Inactive : LeisureTargetRejection.OtherDistrict, trace, entity2, ref candidate);
						continue;
					}
					bool flag3 = onRound && hasVisits;
					bool flag4 = onRound && districtState.m_VisitAmenities;
					if (IsBlockedByAmenityRules(flag3, flag4, value, flag2, providerData))
					{
						Tally(ref rejections, LeisureTargetRejection.AmenityRules, trace, entity2, ref candidate);
						continue;
					}
					if (!sameType)
					{
						num += wrongLeisureTypePenalty;
						candidate.m_WrongTypePenalty = wrongLeisureTypePenalty;
					}
					if (flag2)
					{
						if (!onRound)
						{
							num += districtLeisureBonus;
							candidate.m_DistrictBonus = districtLeisureBonus;
							if (m_LeisureDistrictScores.TryGetValue(overlayDistrict.m_District, out var item2))
							{
								float expectedFairPrice = LeisureReviewUtils.GetExpectedFairPrice(in m_LeisureConfig, in m_LeisurePathfindParameters, item2.m_PointsPerVisit, item2.m_ProviderCount, beforeSleep);
								candidate.m_DistrictScorePenalty = item2.m_ReviewPenalty + m_LeisurePathfindParameters.GetFeePenalty(item2.m_EntryFee, expectedFairPrice);
								num += candidate.m_DistrictScorePenalty;
							}
						}
						int leisurePoints = LeisureUtils.GetLeisurePoints(entity4, ref m_LeisurePoints);
						candidate.m_LeisurePointsBonus = (float)(leisurePoints - m_LeisureConfig.m_DefaultLeisurePoints) * m_LeisurePathfindParameters.m_LeisurePointsBonusPerPoint;
						num += candidate.m_LeisurePointsBonus;
					}
					if (!(flag3 & flag4))
					{
						candidate.m_RandomPenalty = targetSeeker.m_RandomSeed.GetRandom(entity4.Index).NextFloat(baseRandomMaxPenalty) - baseRandomMaxPenalty / 2f;
						num += candidate.m_RandomPenalty;
					}
					if (nativeArray2.Length > 0 && m_ServiceDatas.HasComponent(prefab))
					{
						float serviceAvailability = LeisureUtils.GetServiceAvailability(entity4, prefab, nativeArray2[k].m_ServiceAvailable, ref m_IndustrialProcessDatas, ref m_Resources);
						candidate.m_Stored = (int)serviceAvailability;
						if (serviceAvailability <= 0f || serviceAvailability < nativeArray6[k])
						{
							Tally(ref rejections, LeisureTargetRejection.NotEnoughService, trace, entity2, ref candidate);
							continue;
						}
						float t = math.saturate(serviceAvailability / (float)m_ServiceDatas[prefab].m_MaxService);
						candidate.m_StoreFillPenalty = math.lerp(m_LeisurePathfindParameters.m_StoreFillPenalty.y, m_LeisurePathfindParameters.m_StoreFillPenalty.x, t);
						num2 += candidate.m_StoreFillPenalty;
					}
                    bool hasEvent = TryGetSpecialEvent(entity4, out var specialEvent);
                    bool eventWindow = hasEvent &&
                        SpecialEventAttendancePolicy.IsActive(in specialEvent, m_EventDay, m_EventTime);
                    bool eventDemand = LeisureDestinationPolicy.BiasEvent(sameType, hasEvent &&
                        SpecialEventAttendancePolicy.IsDestinationWindow(in specialEvent, m_EventDay, m_EventTime));
                    bool physicalRide = LeisureUtils.TryGetRide(entity4, ref m_PropertyRenters, ref m_RideBuildings, out var _);
                    var capacity = SpecialEventAttendancePolicy.EvaluateCapacity(eventWindow, physicalRide,
                        m_IgnoreEventCapacity, m_EventCapacityMultiplier, nativeArray4[k], nativeArray5[k],
                        m_LeisurePathfindParameters.m_CapacityHardCapMultiplier);
                    if (eventDemand) num += -500000f;
                    candidate.m_Occupancy = capacity.Occupancy;
                    candidate.m_ClaimedOccupancy = capacity.ClaimedOccupancy;
					if (capacity.ApplyOccupancyPenalties)
					{
						if (capacity.Reject)
						{
							Tally(ref rejections, LeisureTargetRejection.Full, trace, entity2, ref candidate);
							continue;
						}
						candidate.m_CapacityPenalty = m_LeisurePathfindParameters.GetCapacityPenalty(candidate.m_ClaimedOccupancy);
						candidate.m_ReservedPenalty = m_LeisurePathfindParameters.GetReservedPenalty(candidate.m_ClaimedOccupancy);
						num2 += candidate.m_CapacityPenalty + candidate.m_ReservedPenalty;
					}
					candidate.m_UrgencyFactor = (flag2 ? penaltyUrgencyFactor : penaltyUrgencyFactor2);
					LeisureTargetRejection outcome = ((targetSeeker.FindTargets(cost: candidate.m_Penalty = num2 + num * candidate.m_UrgencyFactor, entity: entity4) <= 0) ? LeisureTargetRejection.NoPathTarget : LeisureTargetRejection.Accepted);
					Tally(ref rejections, outcome, trace, entity2, ref candidate);
				}
				FlushRejections(j, ref rejections);
			}
			nativeArray4.Dispose();
			nativeArray5.Dispose();
			nativeArray6.Dispose();
		}

        private bool TryGetSpecialEvent(Entity provider, out SpecialEventData data)
        {
            if (m_SpecialEvents.TryGetComponent(provider, out data)) return true;
            return m_PropertyRenters.TryGetComponent(provider, out var renter) &&
                m_SpecialEvents.TryGetComponent(renter.m_Property, out data);
        }

		private VisitLocationContext BuildVisitLocationContext()
		{
			return new VisitLocationContext
			{
				m_LocationVisitors = m_LocationVisitors,
				m_RideVisitors = m_RideVisitors,
				m_InstalledUpgrades = m_InstalledUpgrades,
				m_PropertyRenters = m_PropertyRenters,
				m_PrefabRefs = m_PrefabRefs,
				m_VisitLocationDatas = m_VisitLocationDatas,
				m_AmusementRideDatas = m_AmusementRideDatas,
				m_VisitLocationPerCellDatas = m_VisitLocationPerCellDatas,
				m_BuildingPrefabDatas = m_BuildingPrefabDatas,
				m_BuildingPropertyDatas = m_BuildingPropertyDatas,
				m_MixedBuildingCompanyRentPercentage = m_EconomyParameters.m_MixedBuildingCompanyRentPercentage
			};
		}

		private void Tally(ref FixedList64Bytes<int> rejections, LeisureTargetRejection outcome, bool trace, Entity citizen, ref LeisureCandidate candidate)
		{
			int value = rejections[(int)outcome] + 1;
			rejections[(int)outcome] = value;
			if (trace)
			{
				candidate.m_Outcome = outcome;
				m_CandidateQueue.Enqueue(new LeisureCandidateRecord
				{
					m_Citizen = citizen,
					m_Candidate = candidate
				});
			}
		}

		private void FlushRejections(int requestIndex, ref FixedList64Bytes<int> rejections)
		{
			for (int i = 0; i < rejections.Length; i++)
			{
				if (rejections[i] != 0)
				{
					DebugWatchCounters.Add(m_PerRequestRejections, requestIndex * 13 + i, rejections[i]);
					rejections[i] = 0;
				}
			}
		}

		private void GetPlannableVisits(Entity citizenEntity, out float beforeSleep, out float beforeWork)
		{
			beforeSleep = 0f;
			beforeWork = 0f;
			if (m_Leisures.TryGetComponent(citizenEntity, out var componentData))
			{
				beforeSleep = GetPlannableVisits(componentData.m_LastPossibleFrameSkippingWork);
				beforeWork = GetPlannableVisits(componentData.m_LastPossibleFrame);
			}
		}

		private float GetPlannableVisits(uint lastPossibleFrame)
		{
			if (lastPossibleFrame <= m_SimulationFrame)
			{
				return 0f;
			}
			float remainingSeconds = (float)(lastPossibleFrame - m_SimulationFrame) / 60f;
			return m_LeisureConfig.GetPlannableVisitCount(remainingSeconds);
		}

		private static bool IsBlockedByAmenityRules(bool citizenInDistrict, bool isAmenityVisit, LeisureType leisureType, bool partOfLeisureDistrict, LeisureProviderData providerData)
		{
			bool flag = LeisureUtils.IsAmenityLeisureType(providerData.m_LeisureType);
			if (citizenInDistrict)
			{
				if (!isAmenityVisit)
				{
					return flag;
				}
				return !flag;
			}
			if (partOfLeisureDistrict)
			{
				return LeisureUtils.IsAmenityLeisureType(leisureType) | flag;
			}
			return false;
		}

		void IJobChunk.Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
		{
			Execute(in chunk, unfilteredChunkIndex, useEnabledMask, in chunkEnabledMask);
		}
	}
private struct LeisureCandidateRecord
	{
		public Entity m_Citizen;

		public LeisureCandidate m_Candidate;
	}
[BurstCompile]
private struct CollectLeisureCandidatesJob : IJob
	{
		public NativeQueue<LeisureCandidateRecord> m_CandidateQueue;

		public BufferLookup<LeisureCandidate> m_LeisureCandidates;

		public void Execute()
		{
			LeisureCandidateRecord item;
			while (m_CandidateQueue.TryDequeue(out item))
			{
				if (m_LeisureCandidates.TryGetBuffer(item.m_Citizen, out var bufferData))
				{
					bufferData.Add(item.m_Candidate);
				}
			}
		}
	}
[BurstCompile]
private struct BuildLeisureDistrictScoreCacheJob : IJob
	{
		[ReadOnly]
		public NativeArray<Entity> m_Districts;

		[ReadOnly]
		public ComponentLookup<LeisureDistrict> m_LeisureDistricts;

		[ReadOnly]
		public BufferLookup<LeisureDistrictReview> m_LeisureDistrictReviews;

		[ReadOnly]
		public BufferLookup<Policy> m_Policies;

		[ReadOnly]
		public ComponentLookup<ParkTierData> m_ParkTierDatas;

		public LeisureConfigData m_LeisureConfig;

		public LeisureDistrictConfigData m_LeisureDistrictConfig;

		public LeisurePathfindParametersData m_Parameters;

		public NativeHashMap<Entity, LeisureDistrictScore> m_Scores;

		public void Execute()
		{
			for (int i = 0; i < m_Districts.Length; i++)
			{
				Entity entity = m_Districts[i];
				if (!m_LeisureDistricts.TryGetComponent(entity, out var componentData))
				{
					continue;
				}
				int num = 0;
				if (m_Policies.TryGetBuffer(entity, out var bufferData))
				{
					num = OverlayDistrictUtils.CalculateEntryFee(bufferData, in m_LeisureConfig, in m_LeisureDistrictConfig, in m_ParkTierDatas);
				}
				float reviewPenalty = 0f;
				if (num > 0 && m_LeisureDistrictReviews.TryGetBuffer(entity, out var bufferData2) && bufferData2.Length > 0)
				{
					float num2 = 0f;
					for (int j = 0; j < bufferData2.Length; j++)
					{
						num2 += bufferData2[j].m_Score;
					}
					float t = math.saturate(num2 / (float)bufferData2.Length / 5f);
					reviewPenalty = math.lerp(m_Parameters.m_DistrictReviewPenalty.y, m_Parameters.m_DistrictReviewPenalty.x, t);
				}
				m_Scores[entity] = new LeisureDistrictScore
				{
					m_ReviewPenalty = reviewPenalty,
					m_EntryFee = num,
					m_PointsPerVisit = componentData.m_PointsPerVisit,
					m_ProviderCount = componentData.m_ProviderCount
				};
			}
		}
	}
[BurstCompile]
private struct BuildInboundVisitorCacheJob : IJob
    {
        [ReadOnly] public NativeList<ArchetypeChunk> m_Chunks;
        [ReadOnly] public EntityTypeHandle m_EntityType;
        [ReadOnly] public ComponentTypeHandle<Leisure> m_LeisureType;
        [ReadOnly] public ComponentTypeHandle<CurrentBuilding> m_CurrentBuildingType;
        [ReadOnly] public ComponentTypeHandle<CurrentVisit> m_CurrentVisitType;
        [ReadOnly] public BufferLookup<LocationVisitor> m_LocationVisitors;
        [ReadOnly] public ComponentLookup<PropertyRenter> m_PropertyRenters;
        [ReadOnly] public ComponentLookup<PathOwner> m_PathOwners;
        [ReadOnly] public ComponentLookup<PathInformation> m_PathInformation;
        [ReadOnly] public ComponentLookup<LeisureArrivalEstimate> m_ArrivalEstimates;
        [ReadOnly] public ComponentLookup<Target> m_Targets;
        [ReadOnly] public ComponentLookup<Deleted> m_Deleted;
        [ReadOnly] public ComponentLookup<Temp> m_Temp;
        [ReadOnly] public ComponentLookup<EngagedInActivity> m_EngagedInActivity;
        [ReadOnly] public ComponentLookup<CurrentTransport> m_CurrentTransports;
        [ReadOnly] public ComponentLookup<Game.Creatures.Resident> m_Residents;
        public uint m_SimulationFrame;
        public float m_ForecastHorizon;
        public NativeHashMap<Entity, LeisureCrowdForecastPolicy.Forecast> m_InboundVisitors;

        public void Execute()
        {
            m_InboundVisitors.Clear();
            for (int i = 0; i < m_Chunks.Length; i++)
            {
                ArchetypeChunk chunk = m_Chunks[i];
                var entities = chunk.GetNativeArray(m_EntityType);
                var leisures = chunk.GetNativeArray(ref m_LeisureType);
                var buildings = chunk.GetNativeArray(ref m_CurrentBuildingType);
                bool hasBuilding = chunk.Has(ref m_CurrentBuildingType);
                bool hasVisit = chunk.Has(ref m_CurrentVisitType);
                for (int j = 0; j < leisures.Length; j++)
                {
                    Leisure leisure = leisures[j];
                    if (leisure.m_TargetAgent == Entity.Null || m_Deleted.HasComponent(leisure.m_TargetAgent) ||
                        m_Temp.HasComponent(leisure.m_TargetAgent)) continue;
                    Entity location = LeisureUtils.GetVisitLocation(leisure.m_TargetAgent, ref m_PropertyRenters);
                    if (!m_LocationVisitors.HasBuffer(location) || m_Deleted.HasComponent(location) || m_Temp.HasComponent(location)) continue;
                    Entity citizen = entities[j];
                    bool visiting = hasVisit && chunk.IsComponentEnabled(ref m_CurrentVisitType, j);
                    bool arrived = hasBuilding && buildings[j].m_CurrentBuilding == location;
                    if (arrived)
                    {
                        // CurrentVisit plus matching building confirms membership.
                        // No visitor-buffer traversal, activity/ride prediction, or
                        // speculative average-stay departure model is needed.
                        float departure = LeisureCrowdForecastPolicy.DepartureWeight(m_SimulationFrame,
                            leisure.m_LastPossibleFrame, m_ForecastHorizon, visiting, m_EngagedInActivity.HasComponent(citizen));
                        if (departure > 0f)
                        {
                            m_InboundVisitors.TryGetValue(location, out var departingForecast);
                            departingForecast.ExpectedLeaving += departure;
                            m_InboundVisitors[location] = departingForecast;
                        }
                        continue;
                    }
                    if (!hasBuilding && visiting) continue; // Native already-arrived visitor rule.
                    // Moving humans own their navigation path. Never borrow a
                    // bus/car driver's path to forecast a passenger's arrival.
                    Entity pathAgent = citizen;
                    if (m_CurrentTransports.TryGetComponent(citizen, out var transport) &&
                        m_Residents.TryGetComponent(transport.m_CurrentTransport, out var resident) && resident.m_Citizen == citizen)
                        pathAgent = transport.m_CurrentTransport;
                    bool hasOwner = m_PathOwners.TryGetComponent(pathAgent, out var owner);
                    bool hasInformation = m_PathInformation.TryGetComponent(pathAgent, out var information);
                    PathFlags state = (hasOwner ? owner.m_State : 0) | (hasInformation ? information.m_State : 0);
                    bool replanning = (state & (PathFlags.Pending | PathFlags.Scheduled | PathFlags.Obsolete)) != 0;
                    bool failed = (state & (PathFlags.Failed | PathFlags.Stuck)) != 0;
                    bool otherVenue = false;
                    if (m_Targets.TryGetComponent(pathAgent, out var target) && target.m_Target != Entity.Null)
                    {
                        Entity actual = LeisureUtils.GetVisitLocation(target.m_Target, ref m_PropertyRenters);
                        // Target may be an intermediate transport node. Only a
                        // different known visit location proves a stale claim.
                        otherVenue = actual != location && m_LocationVisitors.HasBuffer(actual);
                    }
                    if (!LeisureCrowdForecastPolicy.IsClaimValid(leisure.m_LastPossibleFrame != 0 && m_SimulationFrame >= leisure.m_LastPossibleFrame,
                        failed, replanning, otherVenue)) continue;
                    bool hasEstimate = m_ArrivalEstimates.TryGetComponent(citizen, out var estimate);
                    float weight = LeisureCrowdForecastPolicy.InboundWeight(m_SimulationFrame, estimate.ArrivalFrame,
                        m_ForecastHorizon, hasEstimate && estimate.Provider == leisure.m_TargetAgent &&
                        estimate.LeisureDeadline == leisure.m_LastPossibleFrame && !replanning && !failed);
                    m_InboundVisitors.TryGetValue(location, out var forecast);
                    forecast.Inbound++;
                    forecast.WeightedInbound += weight;
                    m_InboundVisitors[location] = forecast;
                }
            }
        }
    }
    }
}
