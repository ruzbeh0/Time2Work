using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Game;
using Game.Simulation;
using Time2Work.Components;
using Time2Work.Systems;
using Time2Work.Utils;
using Time2Work.Bridge;
using LeisureSearchOutcome = Game.Simulation.LeisureSystem.LeisureSearchOutcome;
using System;
using System.Runtime.CompilerServices;
using Colossal.Entities;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game.Agents;
using Game.Areas;
using Game.Buildings;
using Game.Citizens;
using Game.City;
using Game.Common;
using Game.Companies;
using Game.Debug;
using Game.Economy;
using Game.Events;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Policies;
using Game.Prefabs;
using Game.Reflection;
using Game.Routes;
using Game.Serialization;
using Game.Tools;
using Game.Vehicles;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Entities.Internal;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Scripting;

namespace Time2Work
{

public partial class Time2WorkLeisureSystem : GameSystemBase, IPreDeserialize
{
    // Serial reduction over districts only. Vanilla maintains the counts when providers change.
    [BurstCompile]
    private struct DistrictAvailabilityJob : IJobChunk
    {
        [ReadOnly] public ComponentTypeHandle<LeisureDistrict> Districts;
        [ReadOnly] public ComponentTypeHandle<LeisureDistrictEconomy> Economies;
        public NativeArray<int> Mask;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var districts = chunk.GetNativeArray(ref Districts);
            var economies = chunk.GetNativeArray(ref Economies);
            int mask = Mask[0];
            for (int i = 0; i < districts.Length && mask != 15; i++)
            {
                var district = districts[i];
                if (district.m_ProviderCount <= 0 || (economies.Length != 0 && economies[i].m_ParkClosed))
                    continue;
                int types = (district.m_CityParkBuildingCount > 0 ? 1 : 0)
                          | (district.m_ZooBuildingCount > 0 ? 2 : 0)
                          | (district.m_NatureBuildingCount > 0 ? 4 : 0)
                          | (district.m_AmusementBuildingCount > 0 ? 8 : 0);
                // A district with only ordinary providers can still accept a district outing.
                mask |= types == 0 ? 15 : types;
            }
            Mask[0] = mask;
        }
    }

    private EntityQuery m_DistrictAvailabilityQuery;


	[BurstCompile]
	private struct SpendLeisureJob : IJob
	{
        [ReadOnly] public ComponentLookup<LeisureProviderData> m_LeisureProviderDatas;
        public NativeQueue<LeisureLogEvent>.ParallelWriter m_LeisureLogQueue;
        public bool m_LogLeisure;

		public NativeQueue<LeisureEvent> m_LeisureQueue;

		public ComponentLookup<ServiceAvailable> m_ServiceAvailables;

		public BufferLookup<Game.Economy.Resources> m_Resources;

		[ReadOnly]
		public ComponentLookup<PrefabRef> m_Prefabs;

		[ReadOnly]
		public ComponentLookup<IndustrialProcessData> m_IndustrialProcesses;

		[ReadOnly]
		public ComponentLookup<HouseholdMember> m_HouseholdMembers;

		[ReadOnly]
		public ComponentLookup<ResourceData> m_ResourceDatas;

		[ReadOnly]
		public ComponentLookup<ServiceCompanyData> m_ServiceCompanyDatas;

		[ReadOnly]
		public ResourcePrefabs m_ResourcePrefabs;

		public NativeArray<int> m_CitizensConsumptionAccumulator;

		public void Execute()
		{
			LeisureEvent item;
			while (m_LeisureQueue.TryDequeue(out item))
			{
				if (!m_HouseholdMembers.HasComponent(item.m_Citizen) || !m_Prefabs.HasComponent(item.m_Provider))
				{
					continue;
				}
				Entity household = m_HouseholdMembers[item.m_Citizen].m_Household;
				Entity prefab = m_Prefabs[item.m_Provider].m_Prefab;
				if (!m_IndustrialProcesses.HasComponent(prefab))
				{
					continue;
				}
				Resource resource = m_IndustrialProcesses[prefab].m_Output.m_Resource;
				if (resource == Resource.NoResource || !m_Resources.HasBuffer(item.m_Provider) || !m_Resources.HasBuffer(household))
				{
					continue;
				}
				bool flag = false;
				float marketPrice = EconomyUtils.GetMarketPrice(resource, m_ResourcePrefabs, ref m_ResourceDatas);
				int num = 0;
				float num2 = 1f;
				if (m_ServiceAvailables.HasComponent(item.m_Provider) && m_ServiceCompanyDatas.HasComponent(prefab))
				{
					ServiceAvailable value = m_ServiceAvailables[item.m_Provider];
					ServiceCompanyData serviceCompanyData = m_ServiceCompanyDatas[prefab];
					if (value.m_ServiceAvailable > 0)
					{
						num = item.m_ServiceUse;
						value.m_ServiceAvailable -= num;
						value.m_MeanPriority = math.lerp(value.m_MeanPriority, (float)value.m_ServiceAvailable / (float)serviceCompanyData.m_MaxService, 0.1f);
						m_ServiceAvailables[item.m_Provider] = value;
						num2 = EconomyUtils.GetServicePriceMultiplier(value.m_ServiceAvailable, serviceCompanyData.m_MaxService);
					}
					else
					{
						flag = true;
					}
				}
				if (!flag)
				{
					DynamicBuffer<Game.Economy.Resources> resources = m_Resources[item.m_Provider];
					num = math.min(EconomyUtils.GetResources(resource, resources), num);
					int num3 = (int)((float)num * marketPrice * num2);
					DynamicBuffer<Game.Economy.Resources> resources2 = m_Resources[household];
					EconomyUtils.AddResources(resource, -num, resources);
					EconomyUtils.AddResources(Resource.Money, Mathf.RoundToInt(num3), resources);
					EconomyUtils.AddResources(Resource.Money, -Mathf.RoundToInt(num3), resources2);
					m_CitizensConsumptionAccumulator[EconomyUtils.GetResourceIndex(resource)] += num;
                    if (m_LogLeisure && m_LeisureProviderDatas.TryGetComponent(prefab, out var provider))
                        m_LeisureLogQueue.Enqueue(new LeisureLogEvent { leisureType = provider.m_LeisureType,
                            resource = resource, resourceAmount = num, cost = num3, resourceEvents = 1 });
				}
			}
		}
	}

	[BurstCompile]
	private struct LeisureJob : IJobChunk
	{
        [ReadOnly] public ComponentLookup<HouseholdMember> m_HouseholdMembersForMeal;
        [ReadOnly] public ComponentLookup<CitizenSchedule> CitizenScheduleLookup;
        [ReadOnly] public ComponentLookup<SpecialEventData> m_SpecialEventDatas;
        [ReadOnly] public ComponentLookup<Shopper> m_Shopping;
        [ReadOnly] public ComponentLookup<ResourceBuyer> m_ResourceBuyers;
        [ReadOnly] public ComponentLookup<Game.Objects.Transform> m_Transforms;
        [ReadOnly] public ComponentLookup<SocialLeisureOpportunity> m_SocialLeisureOpportunities;
        public NativeQueue<LeisureLogEvent>.ParallelWriter m_LeisureLogQueue;
        public bool m_LogLeisure;
        public bool m_SocialTripsMacroAvailable;
        public int m_SocialTripsConversionChancePercent;
        public int day;
        public int ticksPerDay;
        public int3 school_start_time, school_end_time;
        public float3 school_offdayprob;
        public float4 rtTypeFactors;
        public float rtTravelFactor;
        [ReadOnly] public NativeArray<int> availableDistrictMask;
        public float residentDistrictChance, touristDistrictChance, touristAttractionChance;
        public int avg_time_beverages, avg_time_chemicals, avg_time_convenienceFood, avg_time_electronics;
        public int avg_time_food, avg_time_media, avg_time_paper, avg_time_plastics;
        public int avg_time_meals, avg_time_entertainment;

		public ComponentTypeHandle<Leisure> m_LeisureType;

		[ReadOnly]
		public EntityTypeHandle m_EntityType;

		[ReadOnly]
		public ComponentTypeHandle<HouseholdMember> m_HouseholdMemberType;

		[ReadOnly]
		public SharedComponentTypeHandle<UpdateFrame> m_UpdateFrameType;

		public BufferTypeHandle<TripNeeded> m_TripType;

		[ReadOnly]
		public ComponentTypeHandle<CreatureData> m_CreatureDataType;

		[ReadOnly]
		public ComponentTypeHandle<ResidentData> m_ResidentDataType;

		public ComponentTypeHandle<AreaVisitor> m_AreaVisitorType;

		[ReadOnly]
		public ComponentTypeHandle<EngagedInActivity> m_EngagedInActivityType;

		[ReadOnly]
		public ComponentLookup<PathInformation> m_PathInfos;

		[ReadOnly]
		public ComponentLookup<PropertyRenter> m_PropertyRenters;

		[ReadOnly]
		public ComponentLookup<Target> m_Targets;

		[ReadOnly]
		public ComponentLookup<CarKeeper> m_CarKeepers;

		[ReadOnly]
		public ComponentLookup<BicycleOwner> m_BicycleOwners;

		[ReadOnly]
		public ComponentLookup<ParkedCar> m_ParkedCarData;

		[ReadOnly]
		public ComponentLookup<Game.Vehicles.PersonalCar> m_PersonalCarData;

		[ReadOnly]
		public ComponentLookup<CurrentBuilding> m_CurrentBuildings;

		[ReadOnly]
		public ComponentLookup<Building> m_BuildingData;

		[ReadOnly]
		public ComponentLookup<PrefabRef> m_PrefabRefs;

		[ReadOnly]
		public ComponentLookup<LeisureProviderData> m_LeisureProviderDatas;

		public LeisurePointsContext m_LeisurePoints;

		[ReadOnly]
		public BufferLookup<Efficiency> m_Efficiencies;

		[ReadOnly]
		public ComponentLookup<Owner> m_Owners;

		[ReadOnly]
		public ComponentLookup<Worker> m_Workers;

		[ReadOnly]
		public ComponentLookup<Game.Citizens.Student> m_Students;

		[ReadOnly]
		public BufferLookup<Game.Economy.Resources> m_Resources;

		[ReadOnly]
		public ComponentLookup<Household> m_Households;

		[ReadOnly]
		public ComponentLookup<PropertyRenter> m_Renters;

		[NativeDisableParallelForRestriction]
		public ComponentLookup<Citizen> m_CitizenDatas;

		[ReadOnly]
		public BufferLookup<HouseholdCitizen> m_HouseholdCitizens;

		[ReadOnly]
		public ComponentLookup<CarData> m_PrefabCarData;

		[ReadOnly]
		public ComponentLookup<ObjectGeometryData> m_ObjectGeometryData;

		[ReadOnly]
		public ComponentLookup<HumanData> m_PrefabHumanData;

		[ReadOnly]
		public ComponentLookup<TravelPurpose> m_Purposes;

        [ReadOnly] public ComponentLookup<LeisureArrivalEstimate> m_ArrivalEstimates;

		[ReadOnly]
		public ComponentLookup<OutsideConnectionData> m_OutsideConnectionDatas;

		[ReadOnly]
		public ComponentLookup<TouristHousehold> m_TouristHouseholds;

		[ReadOnly]
		public ComponentLookup<IndustrialProcessData> m_IndustrialProcesses;

		[ReadOnly]
		public ComponentLookup<ServiceAvailable> m_ServiceAvailables;

		[ReadOnly]
		public ComponentLookup<Population> m_PopulationData;

		[ReadOnly]
		public ComponentLookup<CurrentDistrict> m_CurrentDistrictData;

		[ReadOnly]
		public BufferLookup<DistrictModifier> m_DistrictModifiers;

		public EconomyParameterData m_EconomyParameters;

		public LeisureServiceUseContext m_ServiceUseContext;

		[ReadOnly]
		public ComponentLookup<LeisureState> m_LeisureStates;

		[ReadOnly]
		public ComponentLookup<Deleted> m_Deleteds;

		[ReadOnly]
		public BufferLookup<LocationVisitor> m_LocationVisitors;

		[ReadOnly]
		public ComponentLookup<VisitLocationData> m_VisitLocationDatas;

		[ReadOnly]
		public ComponentLookup<VisitLocationPerCellData> m_VisitLocationPerCellDatas;

		[ReadOnly]
		public ComponentLookup<BuildingData> m_BuildingPrefabDatas;

		[ReadOnly]
		public ComponentLookup<BuildingPropertyData> m_BuildingPropertyDatas;

		[ReadOnly]
		public BufferLookup<InstalledUpgrade> m_InstalledUpgrades;

		[ReadOnly]
		public BufferLookup<RideVisitors> m_RideVisitors;

		[ReadOnly]
		public ComponentLookup<AmusementRideData> m_AmusementRideDatas;

		[ReadOnly]
		public ComponentLookup<Game.Buildings.AmusementRideBuilding> m_RideBuildings;

		[NativeDisableParallelForRestriction]
		public BufferLookup<VisitedLeisures> m_VisitedLeisures;

		[NativeDisableParallelForRestriction]
		public ComponentLookup<LeisureSearchInfo> m_LeisureSearchInfos;

		[NativeDisableParallelForRestriction]
		public ComponentLookup<LeisureSearchResult> m_LeisureSearchResults;

		[NativeDisableParallelForRestriction]
		public BufferLookup<LeisureCandidate> m_LeisureCandidates;

		[NativeDisableParallelForRestriction]
		public BufferLookup<LeisureStayRoll> m_LeisureStayRolls;

		[ReadOnly]
		public ComponentLookup<CurrentOverlayDistrict> m_CurrentOverlayDistricts;

		[ReadOnly]
		public ComponentLookup<LeisureDistrict> m_LeisureDistricts;

		[ReadOnly]
		public BufferLookup<LeisureDistrictProvider> m_DistrictProviders;

		[ReadOnly]
		public BufferLookup<Policy> m_Policies;

		[ReadOnly]
		public ComponentLookup<ParkTierData> m_ParkTierDatas;

		[ReadOnly]
		public EntityArchetype m_LeisureAreaVisitorArchetype;

		[ReadOnly]
		public RandomSeed m_RandomSeed;

		[ReadOnly]
		public ComponentTypeSet m_PathfindTypes;

		[ReadOnly]
		public NativeList<ArchetypeChunk> m_HumanChunks;

		[ReadOnly]
		public PersonalCarSelectData m_PersonalCarSelectData;

		public TripPriorityParametersData m_TripPriorityParameters;

		public LeisureConfigData m_LeisureConfig;

		public LeisureDistrictConfigData m_LeisureDistrictConfig;

		public float m_CapacityHardCapMultiplier;

		public EntityCommandBuffer.ParallelWriter m_CommandBuffer;

		public NativeQueue<SetupQueueItem>.ParallelWriter m_PathfindQueue;

		public NativeQueue<LeisureEvent>.ParallelWriter m_LeisureQueue;

		public NativeQueue<AreaVisitorEvent>.ParallelWriter m_AreaVisitorEventQueue;

		public NativeQueue<LeisureInflow>.ParallelWriter m_LeisureInflowQueue;

		public NativeQueue<AddMeetingSystem.AddMeeting>.ParallelWriter m_MeetingQueue;

		[ReadOnly]
		public NativeArray<int> m_RequestedLeisureTypes;

		[ReadOnly]
		public NativeArray<int> m_ResultLeisureTypes;

		[ReadOnly]
		public NativeArray<int> m_SearchOutcomes;

		[ReadOnly]
		public NativeArray<int> m_SearchTargetAvailability;

		[ReadOnly]
		public NativeArray<int> m_OutsideSearchTargetAvailability;

		public uint m_SimulationFrame;

		public uint m_UpdateFrameIndex;

		public float m_TimeOfDay;

		public float m_Weather;

		public float m_Temperature;

		public Entity m_PopulationEntity;

		public TimeData m_TimeData;

		public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
		{
			if (chunk.GetSharedComponent(m_UpdateFrameType).m_Index != m_UpdateFrameIndex)
			{
				return;
			}
			NativeArray<Entity> nativeArray = chunk.GetNativeArray(m_EntityType);
			NativeArray<Leisure> nativeArray2 = chunk.GetNativeArray(ref m_LeisureType);
			NativeArray<HouseholdMember> nativeArray3 = chunk.GetNativeArray(ref m_HouseholdMemberType);
			BufferAccessor<TripNeeded> bufferAccessor = chunk.GetBufferAccessor(ref m_TripType);
			NativeArray<AreaVisitor> nativeArray4 = chunk.GetNativeArray(ref m_AreaVisitorType);
			int population = m_PopulationData[m_PopulationEntity].m_Population;
			bool flag = chunk.Has(ref m_EngagedInActivityType);
			Unity.Mathematics.Random random = m_RandomSeed.GetRandom(unfilteredChunkIndex);
			for (int i = 0; i < nativeArray.Length; i++)
			{
				Entity entity = nativeArray[i];
				Leisure leisure = nativeArray2[i];
				DynamicBuffer<TripNeeded> dynamicBuffer = bufferAccessor[i];
				AreaVisitor areaVisitor = nativeArray4[i];
				Citizen citizen = m_CitizenDatas[entity];
				bool flag2 = m_Purposes.HasComponent(entity) && m_Purposes[entity].m_Purpose == Game.Citizens.Purpose.Traveling;
				bool flag3 = chunk.IsComponentEnabled(ref m_AreaVisitorType, i) && !TryResolveLeisureDistrictOf(unfilteredChunkIndex, entity, areaVisitor.m_VisitorEntity);
				bool flag4 = chunk.IsComponentEnabled(ref m_AreaVisitorType, i) && m_LeisureStates.HasComponent(areaVisitor.m_VisitorEntity);
				Entity entity2 = leisure.m_TargetAgent;
				Entity entity3 = Entity.Null;
				LeisureProviderData componentData = default(LeisureProviderData);
				if (leisure.m_TargetAgent != Entity.Null && m_CurrentBuildings.HasComponent(entity))
				{
					Entity currentBuilding = m_CurrentBuildings[entity].m_CurrentBuilding;
					if (m_PropertyRenters.HasComponent(leisure.m_TargetAgent) && m_PropertyRenters[leisure.m_TargetAgent].m_Property == currentBuilding && m_PrefabRefs.HasComponent(leisure.m_TargetAgent))
					{
						Entity prefab = m_PrefabRefs[leisure.m_TargetAgent].m_Prefab;
						if (m_LeisureProviderDatas.HasComponent(prefab))
						{
							entity3 = prefab;
							componentData = m_LeisureProviderDatas[entity3];
						}
					}
					else if (m_PrefabRefs.HasComponent(currentBuilding))
					{
						Entity prefab2 = m_PrefabRefs[currentBuilding].m_Prefab;
						entity2 = currentBuilding;
						if (m_LeisureProviderDatas.HasComponent(prefab2))
						{
							entity3 = prefab2;
							componentData = m_LeisureProviderDatas[entity3];
						}
						else if (flag2 && m_OutsideConnectionDatas.HasComponent(prefab2))
						{
							entity3 = prefab2;
							componentData = new LeisureProviderData
							{
								m_Efficiency = 20,
								m_LeisureType = LeisureType.Travel,
								m_Resources = Resource.NoResource
							};
						}
					}
				}
				if (entity3 != Entity.Null)
				{
					bool isOrdinaryStay = !flag4 && !flag && componentData.m_LeisureType != LeisureType.Travel;
					if (SpendLeisure(unfilteredChunkIndex, entity, areaVisitor.m_VisitorEntity, ref citizen, ref leisure, entity2, flag, isOrdinaryStay, ref random) && m_LeisureStates.TryGetComponent(areaVisitor.m_VisitorEntity, out var componentData2))
					{
						if (flag3)
						{
							LeaveLeisureDistrict(unfilteredChunkIndex, entity, areaVisitor.m_VisitorEntity, entity2, AreaVisitorEventReason.InvalidDestination, isAreaVisitorEnabled: true, leisure.m_LastPossibleFrame);
							m_CommandBuffer.RemoveComponent<Leisure>(unfilteredChunkIndex, entity);
						}
						else if (componentData2.m_FirstUpdateAtTarget)
						{
							bool visitAmenities = componentData2.m_VisitAmenities;
							EnterLeisureDistrict(unfilteredChunkIndex, entity, leisure.m_TargetAgent, areaVisitor.m_VisitorEntity, leisure.m_LastPossibleFrame, visitAmenities, ref componentData2);
						}
						else if (!flag && !IsAttendingEvent(entity2, citizen) && componentData2.m_LeisureDistrict != Entity.Null && componentData2.m_LeisureChangeFrame <= m_SimulationFrame)
						{
							uint num = ((leisure.m_LastPossibleFrame > m_SimulationFrame) ? (leisure.m_LastPossibleFrame - m_SimulationFrame) : 0u);
							if (HasFinishedPlannedVisits(areaVisitor.m_VisitorEntity, in componentData2))
							{
								LeaveLeisureDistrict(unfilteredChunkIndex, entity, areaVisitor.m_VisitorEntity, entity2, AreaVisitorEventReason.VisitComplete, isAreaVisitorEnabled: true, leisure.m_LastPossibleFrame);
								m_CommandBuffer.RemoveComponent<Leisure>(unfilteredChunkIndex, entity);
							}
							else if (num >= (uint)m_LeisureConfig.m_MinVisitDuration)
							{
								RetargetLeisureDistrict(unfilteredChunkIndex, entity, areaVisitor.m_VisitorEntity, ref leisure);
							}
							else
							{
								componentData2.m_LeisureChangeFrame = uint.MaxValue;
								m_CommandBuffer.SetComponent(unfilteredChunkIndex, areaVisitor.m_VisitorEntity, componentData2);
							}
						}
					}
					nativeArray2[i] = leisure;
					m_CitizenDatas[entity] = citizen;
				}
				else if (!flag2 && m_PathInfos.HasComponent(entity))
				{
					PathInformation pathInformation = m_PathInfos[entity];
					if ((pathInformation.m_State & PathFlags.Pending) != 0)
					{
						continue;
					}
					Entity destination = pathInformation.m_Destination;
					if ((m_PropertyRenters.HasComponent(destination) || m_PrefabRefs.HasComponent(destination)) && !m_Targets.HasComponent(entity))
					{
                        bool num2 = !m_Workers.HasComponent(entity) || IsFreeFromWork(entity);
                        bool flag5 = !m_Students.HasComponent(entity) || IsFreeFromSchool(entity, citizen, population);
						CurrentOverlayDistrict overlayDistrict = AreaUtils.GetOverlayDistrict(destination, ref m_CurrentOverlayDistricts, ref m_PropertyRenters);
						bool flag6 = overlayDistrict.m_District != Entity.Null && m_LeisureDistricts.TryGetComponent(overlayDistrict.m_District, out var _);
						bool flag7 = num2 && flag5;
						bool flag8 = chunk.IsComponentEnabled(ref m_AreaVisitorType, i) && m_LeisureStates.TryGetComponent(areaVisitor.m_VisitorEntity, out var componentData4) && componentData4.m_LeisureDistrict != Entity.Null;
						uint num3 = (flag6 ? leisure.m_LastPossibleFrameSkippingWork : leisure.m_LastPossibleFrame);
						float num4 = ((num3 > m_SimulationFrame) ? ((float)(num3 - m_SimulationFrame) / 60f) : 0f);
						float num5 = (flag6 ? m_LeisureConfig.m_VisitDuration : GetRequiredStaySeconds(destination, citizen.GetLeisureCounter()));
						float num6 = num4 * m_LeisureConfig.m_RoundTripTimeTolerance;
						float num7 = 2f * pathInformation.m_Duration;
						bool flag9 = flag8 || num6 >= num7 + num5;
						bool flag10 = !flag9 && num6 >= num7 + m_LeisureConfig.m_VisitDuration;
						if (m_LeisureSearchResults.HasComponent(entity))
						{
							m_LeisureSearchResults[entity] = new LeisureSearchResult
							{
								m_ResultFrame = m_SimulationFrame,
								m_Outcome = ((!flag9) ? (flag10 ? LeisureSearchOutcome.StayTooLong : LeisureSearchOutcome.RoundTripTooLong) : LeisureSearchOutcome.Committed),
								m_TargetAvailability = pathInformation.m_TargetAvailability,
								m_Destination = destination,
								m_Methods = pathInformation.m_Methods,
								m_FreeForLeisure = flag7,
								m_PartOfLeisureDistrict = flag6,
								m_InsideLeisureDistrict = flag8,
								m_TravelSeconds = pathInformation.m_Duration,
								m_Distance = pathInformation.m_Distance,
								m_TotalCost = pathInformation.m_TotalCost,
								m_LeisureSecondsLeft = num4,
								m_ToleratedSeconds = num6,
								m_RequiredStaySeconds = num5
							};
						}
						if ((flag7 & flag9) && m_LeisureProviderDatas.TryGetComponent(m_PrefabRefs[destination].m_Prefab, out componentData))
						{
							if ((uint)componentData.m_LeisureType < 15u)
							{
								DebugWatchCounters.Increment(m_ResultLeisureTypes, (int)componentData.m_LeisureType);
							}
							leisure.m_TargetAgent = destination;
							if (flag6)
							{
								leisure.m_LastPossibleFrame = leisure.m_LastPossibleFrameSkippingWork;
								if (flag4)
								{
									ResetVisitorTargetState(unfilteredChunkIndex, areaVisitor.m_VisitorEntity, pathInformation.m_Distance);
								}
								else
								{
									InitLeisureDistrictVisitor(unfilteredChunkIndex, entity, destination, overlayDistrict, LeisureUtils.GetTravelMethod(pathInformation.m_Methods), ref areaVisitor);
								}
							}
							nativeArray2[i] = leisure;
                            var arrivalEstimate = new LeisureArrivalEstimate
                            {
                                Provider = destination,
                                ArrivalFrame = LeisureCrowdForecastPolicy.EstimateArrivalFrame(m_SimulationFrame, pathInformation.m_Duration),
                                LeisureDeadline = leisure.m_LastPossibleFrame
                            };
                            if (m_ArrivalEstimates.HasComponent(entity))
                                m_CommandBuffer.SetComponent(unfilteredChunkIndex, entity, arrivalEstimate);
                            else
                                m_CommandBuffer.AddComponent(unfilteredChunkIndex, entity, arrivalEstimate);
                            if (!flag6 && ShouldCreateSocialLeisureOpportunity(entity, citizen, destination))
                            {
                                if (!m_SocialLeisureOpportunities.HasComponent(entity))
                                    m_CommandBuffer.AddComponent(unfilteredChunkIndex, entity, new SocialLeisureOpportunity
                                    { version = 1, originalTarget = destination, originalLeisureType = (int)componentData.m_LeisureType, requestedFrame = m_SimulationFrame });
                            }
                            else StartNormalLeisureTrip(unfilteredChunkIndex, entity, dynamicBuffer, citizen, componentData, destination);
							DebugWatchCounters.Increment(m_SearchOutcomes, 0);
						}
						else
						{
							if (m_Purposes.HasComponent(entity) && (m_Purposes[entity].m_Purpose == Game.Citizens.Purpose.Leisure || m_Purposes[entity].m_Purpose == Game.Citizens.Purpose.Traveling))
							{
								m_CommandBuffer.RemoveComponent<TravelPurpose>(unfilteredChunkIndex, entity);
							}
							LeaveLeisureDistrict(unfilteredChunkIndex, entity, areaVisitor.m_VisitorEntity, leisure.m_TargetAgent, AreaVisitorEventReason.VisitRevert, chunk.IsComponentEnabled(ref m_AreaVisitorType, i), leisure.m_LastPossibleFrame);
							m_CommandBuffer.RemoveComponent<Leisure>(unfilteredChunkIndex, entity);
							m_CommandBuffer.RemoveComponent(unfilteredChunkIndex, entity, in m_PathfindTypes);
							if (flag7 && !flag9)
							{
								LeisureCooldownLifecycle.Write(m_CommandBuffer, unfilteredChunkIndex, entity, new LeisureSeekerCooldown
								{
									m_EndFrame = m_SimulationFrame + CitizenBehaviorSystem.kLeisureSeekerCooldownFrames
								});
								ReportRoundTripTooLong(entity, destination);
								DebugWatchCounters.Increment(m_SearchOutcomes, flag10 ? 5 : 4);
							}
						}
					}
					else if (!m_Targets.HasComponent(entity))
					{
						if (m_Purposes.HasComponent(entity) && (m_Purposes[entity].m_Purpose == Game.Citizens.Purpose.Leisure || m_Purposes[entity].m_Purpose == Game.Citizens.Purpose.Traveling))
						{
							m_CommandBuffer.RemoveComponent<TravelPurpose>(unfilteredChunkIndex, entity);
						}
						bool visitAmenities2 = areaVisitor.m_VisitorEntity != Entity.Null && m_LeisureStates.TryGetComponent(areaVisitor.m_VisitorEntity, out var componentData5) && componentData5.m_VisitAmenities;
						bool flag11 = areaVisitor.m_VisitorEntity != Entity.Null && m_LeisureStates.TryGetComponent(areaVisitor.m_VisitorEntity, out var componentData6) && componentData6.m_LeisureDistrict != Entity.Null;
						LeisureSearchOutcome leisureSearchOutcome = ((!(destination == Entity.Null)) ? LeisureSearchOutcome.InvalidDestination : (flag11 ? LeisureSearchOutcome.NoDestinationInDistrict : LeisureSearchOutcome.NoDestinationOutside));
						DebugWatchCounters.Increment(m_SearchOutcomes, (int)leisureSearchOutcome);
						if (m_LeisureSearchResults.HasComponent(entity))
						{
							m_LeisureSearchResults[entity] = new LeisureSearchResult
							{
								m_ResultFrame = m_SimulationFrame,
								m_Outcome = leisureSearchOutcome,
								m_TargetAvailability = pathInformation.m_TargetAvailability,
								m_Destination = destination,
								m_FreeForLeisure = true,
								m_InsideLeisureDistrict = flag11
							};
						}
						if (destination == Entity.Null)
						{
							DebugWatchCounters.Increment(flag11 ? m_SearchTargetAvailability : m_OutsideSearchTargetAvailability, (int)pathInformation.m_TargetAvailability);
						}
						bool flag12 = pathInformation.m_TargetAvailability == PathTargetAvailability.NoEndTargets;
						if (((destination == Entity.Null) & flag11) && pathInformation.m_TargetAvailability == PathTargetAvailability.NoStartTargets && m_SimulationFrame < leisure.m_LastPossibleFrame)
						{
							m_CommandBuffer.RemoveComponent(unfilteredChunkIndex, entity, in m_PathfindTypes);
							continue;
						}
						AreaVisitorEventReason reason = (((destination == Entity.Null) & flag12) ? GetNothingOfferedReason(areaVisitor.m_VisitorEntity, visitAmenities2) : AreaVisitorEventReason.InvalidDestination);
						LeaveLeisureDistrict(unfilteredChunkIndex, entity, areaVisitor.m_VisitorEntity, leisure.m_TargetAgent, reason, chunk.IsComponentEnabled(ref m_AreaVisitorType, i), leisure.m_LastPossibleFrame);
						m_CommandBuffer.RemoveComponent<Leisure>(unfilteredChunkIndex, entity);
						m_CommandBuffer.RemoveComponent(unfilteredChunkIndex, entity, in m_PathfindTypes);
						LeisureCooldownLifecycle.Write(m_CommandBuffer, unfilteredChunkIndex, entity, new LeisureSeekerCooldown
						{
							m_EndFrame = m_SimulationFrame + CitizenBehaviorSystem.kLeisureSeekerCooldownFrames
						});
					}
				}
				else if (flag3)
				{
					LeaveLeisureDistrict(unfilteredChunkIndex, entity, areaVisitor.m_VisitorEntity, entity2, AreaVisitorEventReason.InvalidDestination, isAreaVisitorEnabled: true, leisure.m_LastPossibleFrame);
					m_CommandBuffer.RemoveComponent<Leisure>(unfilteredChunkIndex, entity);
				}
				else if (!m_Purposes.HasComponent(entity))
				{
					Entity household = nativeArray3[i].m_Household;
					Entity areaVisitorEntity = (chunk.IsComponentEnabled(ref m_AreaVisitorType, i) ? areaVisitor.m_VisitorEntity : Entity.Null);
					FindLeisure(unfilteredChunkIndex, entity, household, citizen, areaVisitorEntity, in leisure, ref random, m_TouristHouseholds.HasComponent(household));
					nativeArray2[i] = leisure;
				}
			}
		}

private static float GetElapsed(float start, float end)
            {
                start = math.frac(start);
                end = math.frac(end);
                return end >= start ? end - start : 1f - start + end;
            }
private static bool IsInWindow(float start, float end, float time)
            {
                start = math.frac(start);
                end = math.frac(end);
                time = math.frac(time);
                return start <= end ? time >= start && time <= end : time >= start || time <= end;
            }
private bool ShouldCreateSocialLeisureOpportunity(Entity citizen, Citizen citizenData, Entity destination)
            {
                if (TryGetSpecialEvent(destination, out var specialEvent, out _) &&
                    SpecialEventAttendancePolicy.IsDemandWindow(in specialEvent, day, m_TimeOfDay)) return false;
                int chancePercent = math.clamp(this.m_SocialTripsConversionChancePercent, 0, 100);
                if (!this.m_SocialTripsMacroAvailable || chancePercent <= 0)
                    return false;
                if (chancePercent >= 100)
                    return true;

                uint seed = (uint)math.max(
                    1,
                    math.abs(citizenData.m_PseudoRandom) +
                    citizen.Index * 397 +
                    destination.Index * 1009 +
                    (int)(this.m_SimulationFrame % 65521u) +
                    17);
                Unity.Mathematics.Random random = Unity.Mathematics.Random.CreateFromIndex(seed);
                return random.NextInt(100) < chancePercent;
            }
private void StartNormalLeisureTrip(
                int unfilteredChunkIndex,
                Entity citizen,
                DynamicBuffer<TripNeeded> trips,
                Citizen citizenData,
                LeisureProviderData provider,
                Entity destination)
            {
                trips.Add(new TripNeeded()
                {
                    m_TargetAgent = destination,
                    m_Purpose = Game.Citizens.Purpose.Leisure,
                    m_Priority = 128
                });

                if (this.m_LogLeisure)
                {
                    this.m_LeisureLogQueue.Enqueue(new LeisureLogEvent()
                    {
                        leisureType = provider.m_LeisureType,
                        startedTrips = 1
                    });
                }

                this.m_CommandBuffer.AddComponent<Game.Common.Target>(unfilteredChunkIndex, citizen, new Game.Common.Target()
                {
                    m_Target = destination
                });
                LeisureCooldownLifecycle.Write(m_CommandBuffer, unfilteredChunkIndex, citizen, default);

                if (destination != Entity.Null && this.m_CurrentBuildings.HasComponent(citizen) &&
                    !LeisureUtils.IsLeisureDistrictType(provider.m_LeisureType) &&
                    !LeisureUtils.TryGetRide(destination, ref m_PropertyRenters, ref m_RideBuildings, out var _))
                {
                    shoppingTime(unfilteredChunkIndex, citizen, citizenData, provider.m_LeisureType);
                }
            }
private float GetPostEventDepartureDelay(Citizen citizen, Entity eventEntity, int day)
            {
                uint seed = (uint)(citizen.m_PseudoRandom + eventEntity.Index * 397 + day * 1009 + 17);
                Unity.Mathematics.Random random = Unity.Mathematics.Random.CreateFromIndex(seed);
                float minutes = math.max(0f, (float)GaussianRandom.NextGaussianDouble(random) * 10f);
                return math.min(minutes, 45f) / 1440f;
            }
private bool IsEventAttendanceWindow(in SpecialEventData specialEventData, Citizen citizen, Entity eventEntity, int day)
            => SpecialEventAttendancePolicy.IsAttendanceWindow(in specialEventData, day, m_TimeOfDay,
                GetPostEventDepartureDelay(citizen, eventEntity, specialEventData.day));
private bool IsPostEventDepartureDue(in SpecialEventData specialEventData, Citizen citizen, Entity eventEntity, int day)
            => SpecialEventAttendancePolicy.IsDepartureDue(in specialEventData, day, m_TimeOfDay,
                GetPostEventDepartureDelay(citizen, eventEntity, specialEventData.day));
private bool TryStartPostEventMeal(
                int index,
                Entity entity,
                Entity household,
                Entity currentBuilding,
                Entity providerEntity,
                Citizen citizen,
                LeisureProviderData provider,
                in SpecialEventData specialEventData,
                int day)
            {
                if (!IsPostEventDepartureDue(in specialEventData, citizen, providerEntity, day) ||
                    this.m_ResourceBuyers.HasComponent(entity) ||
                    !this.m_Households.HasComponent(household))
                {
                    return false;
                }

                float hour = m_TimeOfDay * 24f;
                int chance = 15;
                if (hour >= 17f && hour <= 23.5f)
                    chance += 15;
                else if (hour < 1.5f)
                    chance += 5;
                else
                    chance -= 10;

                if (this.m_TouristHouseholds.HasComponent(household))
                    chance += 10;

                CitizenAge age = citizen.GetAge();
                if (age == CitizenAge.Child)
                    chance = math.min(chance, 5);
                else if (age == CitizenAge.Teen)
                    chance = math.max(5, chance - 5);
                else if (age == CitizenAge.Elderly)
                    chance = math.max(5, chance - 5);

                if (provider.m_LeisureType == LeisureType.Meals)
                    chance = math.min(chance, 8);

                chance = math.clamp(chance, 0, 60);
                uint seed = (uint)(citizen.m_PseudoRandom + providerEntity.Index * 521 + day * 1543 + 83);
                Unity.Mathematics.Random random = Unity.Mathematics.Random.CreateFromIndex(seed);
                if (random.NextInt(100) >= chance)
                    return false;

                Entity positionEntity = this.m_Transforms.HasComponent(currentBuilding) ? currentBuilding : providerEntity;
                if (!this.m_Transforms.HasComponent(positionEntity))
                    return false;

                this.m_CommandBuffer.AddComponent<ResourceBuyer>(index, entity, new ResourceBuyer()
                {
                    m_Payer = household,
                    m_Flags = SetupTargetFlags.Commercial,
                    m_Location = this.m_Transforms[positionEntity].m_Position,
                    m_ResourceNeeded = Resource.Meals,
                    m_AmountNeeded = random.NextInt(1, 3)
                });

                if (this.m_Purposes.HasComponent(entity))
                    this.m_CommandBuffer.RemoveComponent<TravelPurpose>(index, entity);
                if (this.m_Targets.HasComponent(entity))
                    this.m_CommandBuffer.RemoveComponent<Game.Common.Target>(index, entity);
                if (this.m_Shopping.HasComponent(entity))
                    this.m_CommandBuffer.RemoveComponent<Shopper>(index, entity);

                return true;
            }
private void shoppingTime(int unfilteredChunkIndex, Entity entity, Citizen citizen, LeisureType leisureType)
            {
                Shopper shopper;
                if (!this.m_Shopping.TryGetComponent(entity, out shopper))
                {
                    float shopping_time = 0f;
                    switch (leisureType)
                    {
                        case LeisureType.Meals:
                            shopping_time = avg_time_meals / 1440f;
                            break;
                        case LeisureType.Entertainment:
                            shopping_time = avg_time_entertainment / 1440f;
                            break;
                        default:
                            shopping_time = (avg_time_beverages+avg_time_chemicals+avg_time_convenienceFood+avg_time_electronics+avg_time_food+avg_time_media+avg_time_paper+avg_time_plastics) / (8*1440f);
                            break;
                    }

                    uint seed = (uint)(citizen.m_PseudoRandom + 1000 * m_TimeOfDay);
                    Unity.Mathematics.Random random2 = Unity.Mathematics.Random.CreateFromIndex(seed);
                    // Add + or - variation on shopping time by 30% of the time defined above
                    float random_factor = 0.8f;
                    if (shopping_time <= 10f / 1440f)
                    {
                        random_factor = 0.5f;
                    }

                    shopping_time += (float)(GaussianRandom.NextGaussianDouble(random2) * random_factor * shopping_time);
                    shopping_time = LeisureDemandPolicy.StayDuration(shopping_time);
                    float duration = this.m_TimeOfDay + shopping_time;
                    if (duration > 1)
                    {
                        duration -= 1f;
                    }

                    //Mod.log.Info($"Add shopping: index:{entity.Index}, hour:{(int)Math.Round(this.m_TimeOfDay*24)}, type:{leisureType}, timeOfDay: {this.m_TimeOfDay}");
                    this.m_CommandBuffer.AddComponent<Shopper>(unfilteredChunkIndex, entity, new Shopper(duration, this.m_TimeOfDay));
                }
            }

        private bool IsFreeFromWork(Entity citizen)
        {
            if (!CitizenScheduleLookup.TryGetComponent(citizen, out var schedule)) return false;
            return schedule.dayoff || !Time2WorkWorkerSystem.IsTimeToWork(m_TimeOfDay, new float2(schedule.go_to_work, schedule.end_work)) ||
                Time2WorkWorkerSystem.IsLunchTime(m_TimeOfDay, new float2(schedule.start_lunch, schedule.end_lunch));
        }
        private bool IsFreeFromSchool(Entity entity, Citizen citizen, int population)
        {
            var student = m_Students[entity];
            return Time2WorkStudentSystem.IsStudyDayOff(citizen, student, ref m_EconomyParameters, day, population,
                school_offdayprob, school_start_time, school_end_time, ticksPerDay) ||
                !Time2WorkStudentSystem.IsTimeToStudy(Time2WorkStudentSystem.GetTimeToStudy(citizen, student,
                    ref m_EconomyParameters, school_start_time, school_end_time, ticksPerDay, out var _), m_TimeOfDay);
        }

        private bool TryGetSpecialEvent(Entity provider, out SpecialEventData data, out Entity venue)
        {
            venue = provider;
            if (m_SpecialEventDatas.TryGetComponent(provider, out data)) return true;
            if (m_PropertyRenters.TryGetComponent(provider, out var renter))
            {
                venue = renter.m_Property;
                return m_SpecialEventDatas.TryGetComponent(venue, out data);
            }
            return false;
        }

        private bool IsAttendingEvent(Entity provider, Citizen citizen)
            => TryGetSpecialEvent(provider, out var data, out var venue) && IsEventAttendanceWindow(in data, citizen, venue, day);

		private bool SpendLeisure(int index, Entity entity, Entity areaVisitorEntity, ref Citizen citizen, ref Leisure leisure, Entity providerEntity, bool isEngagedInActivity, bool isOrdinaryStay, ref Unity.Mathematics.Random random)
		{
			bool flag = m_BuildingData.HasComponent(providerEntity) && BuildingUtils.CheckOption(m_BuildingData[providerEntity], BuildingOption.Inactive);
			if (!flag && LeisureUtils.TryGetRide(providerEntity, ref m_PropertyRenters, ref m_RideBuildings, out var ride))
			{
				flag = (ride.m_Flags & AmusementRideFlags.OutOfOrder) != 0;
			}
			if (!flag)
			{
				flag = OverlayDistrictUtils.IsOutsideRequiredDistrict(providerEntity, ref m_Efficiencies, ref m_Owners, ref m_PropertyRenters);
			}
			Entity prefab = m_PrefabRefs[providerEntity].m_Prefab;
			if (m_ServiceAvailables.TryGetComponent(providerEntity, out var componentData) && LeisureUtils.GetServiceAvailability(providerEntity, prefab, componentData.m_ServiceAvailable, ref m_IndustrialProcesses, ref m_Resources) <= 0f)
			{
				flag = true;
			}
			if (!flag)
			{
				LeisureEvent value = new LeisureEvent
				{
					m_Citizen = entity,
					m_Provider = providerEntity
				};
				if (m_ServiceAvailables.HasComponent(providerEntity))
				{
					VisitLocationContext visitLocations = BuildVisitLocationContext();
					if (LeisureUtils.TryGetServiceUsePerDay(providerEntity, prefab, in m_LeisureConfig, ref visitLocations, ref m_ServiceUseContext, out var usePerDay))
					{
						value.m_ServiceUse = MathUtils.RoundToIntRandom(ref random, usePerDay / GetCitizenUpdatesPerDay());
					}
				}
				m_LeisureQueue.Enqueue(value);
			}
            bool eventStay = TryGetSpecialEvent(providerEntity, out var specialEvent, out var eventVenue) &&
                IsEventAttendanceWindow(in specialEvent, citizen, eventVenue, day);
            bool configuredStay = false;
            if (isOrdinaryStay && m_Shopping.TryGetComponent(entity, out var shopper))
            {
                float elapsed = GetElapsed(shopper.start_time, m_TimeOfDay);
                float required = GetElapsed(shopper.start_time, shopper.duration);
                configuredStay = elapsed < required;
            }
			AreaVisitorEventReason areaVisitorEventReason;
			if (((m_SimulationFrame >= leisure.m_LastPossibleFrame) | flag) && !isEngagedInActivity)
			{
				areaVisitorEventReason = (flag ? AreaVisitorEventReason.ProviderFailed : AreaVisitorEventReason.LeisureTimeUp);
				if (!flag && leisure.m_LastPossibleFrame == 0 && LeisureUtils.TryGetRide(providerEntity, ref m_PropertyRenters, ref m_RideBuildings, out var _))
				{
					GainLeisure(ref citizen, providerEntity, LeisureUtils.GetRideLeisureGain(in m_LeisureConfig), ref random);
				}
			}
			else
			{
				if (!isOrdinaryStay)
				{
					return true;
				}
				float value2 = LeisureUtils.GetLeisureGainPerRound(in m_LeisureConfig) * GetRoundsPerCitizenUpdate(in m_LeisureConfig);
				int gain = MathUtils.RoundToIntRandom(ref random, value2);
				GainLeisure(ref citizen, providerEntity, gain, ref random);
				float num = -1f;
				if (!eventStay && !configuredStay && citizen.GetLeisureCounter() >= 15)
				{
					areaVisitorEventReason = AreaVisitorEventReason.VisitComplete;
				}
				else
				{
					num = random.NextFloat();
					areaVisitorEventReason = ((!eventStay && !configuredStay && num < GetLeaveChancePerCitizenUpdate(providerEntity, in citizen)) ? AreaVisitorEventReason.LostInterest : AreaVisitorEventReason.Default);
				}
				TraceStayRoll(entity, providerEntity, in citizen, gain, num, areaVisitorEventReason);
				if (areaVisitorEventReason == AreaVisitorEventReason.Default)
				{
					return true;
				}
			}
            if (TryGetSpecialEvent(providerEntity, out var completedEvent, out var _) && m_HouseholdMembersForMeal.TryGetComponent(entity, out var member) && m_Households.HasComponent(member.m_Household))
                TryStartPostEventMeal(index, entity, member.m_Household,
                    m_CurrentBuildings.HasComponent(entity) ? m_CurrentBuildings[entity].m_CurrentBuilding : Entity.Null,
                    providerEntity, citizen, m_LeisureProviderDatas[prefab], in completedEvent, day);
            if (m_LogLeisure)
            {
                LeisureType type = m_LeisureProviderDatas.TryGetComponent(prefab, out var logProvider) ? logProvider.m_LeisureType : LeisureType.Travel;
                float durationMinutes = m_Shopping.TryGetComponent(entity, out var logShopper) ? GetElapsed(logShopper.start_time, m_TimeOfDay) * 1440f : 0f;
                m_LeisureLogQueue.Enqueue(new LeisureLogEvent { leisureType = type,
                    completedTrips = flag ? 0 : 1, failedTrips = flag ? 1 : 0,
                    failedInactive = flag && m_BuildingData.HasComponent(providerEntity) && BuildingUtils.CheckOption(m_BuildingData[providerEntity], BuildingOption.Inactive) ? 1 : 0,
                    failedNoService = flag && m_ServiceAvailables.TryGetComponent(providerEntity, out var failedService) && failedService.m_ServiceAvailable <= 0 ? 1 : 0,
                    failedNoResources = flag && m_IndustrialProcesses.TryGetComponent(prefab, out var failedProcess) && failedProcess.m_Output.m_Resource != Resource.NoResource && m_Resources.HasBuffer(providerEntity) && EconomyUtils.GetResources(failedProcess.m_Output.m_Resource, m_Resources[providerEntity]) <= 0 ? 1 : 0,
                    mealVisits = !flag && type == LeisureType.Meals ? 1 : 0, durationMinutes = durationMinutes });
            }
			m_AreaVisitorEventQueue.Enqueue(new AreaVisitorEvent
			{
				m_Citizen = entity,
				m_Provider = providerEntity,
				m_Action = AreaVisitorActionType.Leave,
				m_Reason = areaVisitorEventReason,
				m_Source = AreaVisitorEventSource.Leisure,
				m_LastPossibleFrameAtLeave = leisure.m_LastPossibleFrame
			});
			m_CommandBuffer.RemoveComponent<Leisure>(index, entity);
			return false;
		}

		private void GainLeisure(ref Citizen citizen, Entity providerEntity, int gain, ref Unity.Mathematics.Random random)
		{
			int leisureCounter = citizen.GetLeisureCounter();
			gain = math.min(gain, 15 - leisureCounter);
			if (gain > 0)
			{
				float visitGrade = LeisureUtils.GetVisitGrade(in m_LeisureConfig, GetVenueValue(providerEntity));
				float blendedLeisureQuality = LeisureUtils.GetBlendedLeisureQuality(citizen.GetLeisureQuality(), leisureCounter, gain, visitGrade);
				citizen.SetLeisureQuality(MathUtils.RoundToIntRandom(ref random, blendedLeisureQuality));
				citizen.SetLeisureCounter(leisureCounter + gain);
				if ((citizen.m_State & (CitizenFlags.Tourist | CitizenFlags.Commuter)) == 0)
				{
					m_LeisureInflowQueue.Enqueue(new LeisureInflow
					{
						m_Venue = providerEntity,
						m_Gain = gain,
						m_Grade = visitGrade
					});
				}
			}
		}

		private float GetVenueValue(Entity providerEntity)
		{
			float occupancyValue = LeisureUtils.GetOccupancyValue(in m_LeisureConfig, GetProviderOccupancy(providerEntity));
			return LeisureUtils.GetOccupancyAdjustedLeisurePoints(providerEntity, occupancyValue, ref m_LeisurePoints);
		}

		private float GetLeaveChancePerCitizenUpdate(Entity providerEntity, in Citizen citizen)
		{
			return LeisureSystem.GetLeaveChancePerCitizenUpdate(LeisureUtils.GetLeaveChancePerRound(in m_LeisureConfig, GetVenueValue(providerEntity), citizen.GetLeisureCounter(), citizen.GetLeisureQuality()), in m_LeisureConfig);
		}

		private void TraceStayRoll(Entity entity, Entity providerEntity, in Citizen citizen, int gain, float roll, AreaVisitorEventReason outcome)
		{
			if (m_LeisureStayRolls.TryGetBuffer(entity, out var bufferData))
			{
				if (bufferData.Length > 0 && bufferData[bufferData.Length - 1].m_Provider != providerEntity)
				{
					bufferData.Clear();
				}
				if (bufferData.Length >= 20)
				{
					bufferData.RemoveAt(0);
				}
				float venueValue = GetVenueValue(providerEntity);
				int leisureCounter = citizen.GetLeisureCounter();
				int leisureQuality = citizen.GetLeisureQuality();
				float leaveChancePerRound = LeisureUtils.GetLeaveChancePerRound(in m_LeisureConfig, venueValue, leisureCounter, leisureQuality);
				bufferData.Add(new LeisureStayRoll
				{
					m_Provider = providerEntity,
					m_Gain = gain,
					m_Counter = leisureCounter,
					m_Quality = leisureQuality,
					m_VisitGrade = LeisureUtils.GetVisitGrade(in m_LeisureConfig, venueValue),
					m_VenueValueRatio = LeisureUtils.GetVenueValueRatio(in m_LeisureConfig, venueValue),
					m_BaseChancePerRound = LeisureUtils.GetBaseLeaveChancePerRound(in m_LeisureConfig, venueValue),
					m_Shortfall = LeisureUtils.GetLeaveChanceShortfall(in m_LeisureConfig, venueValue, leisureQuality),
					m_ChancePerRound = leaveChancePerRound,
					m_RoundsPerUpdate = GetRoundsPerCitizenUpdate(in m_LeisureConfig),
					m_ChancePerRoll = LeisureSystem.GetLeaveChancePerCitizenUpdate(leaveChancePerRound, in m_LeisureConfig),
					m_Roll = roll,
					m_Outcome = outcome
				});
			}
		}

		private float GetRequiredStaySeconds(Entity destination, int leisureCounter)
		{
			if (LeisureUtils.TryGetRide(destination, ref m_PropertyRenters, ref m_RideBuildings, out var _) || !m_PrefabRefs.TryGetComponent(destination, out var componentData) || !m_LeisureProviderDatas.HasComponent(componentData.m_Prefab))
			{
				return m_LeisureConfig.m_VisitDuration;
			}
			return LeisureUtils.GetRequiredStayRounds(in m_LeisureConfig, GetVenueValue(destination), leisureCounter) * m_LeisureConfig.m_VisitDuration;
		}


        private float GetWeight(LeisureType type, int disposableIncome, int affluenceIncome, CitizenAge age)
        {
            float factor = type switch
            {
                LeisureType.Meals => rtTypeFactors.x,
                LeisureType.Entertainment => rtTypeFactors.y,
                LeisureType.Commercial => rtTypeFactors.z,
                LeisureType.Travel => rtTravelFactor,
                _ => rtTypeFactors.w
            };
            return GetVanillaWeight(type, disposableIncome, affluenceIncome, age) * factor;
        }
		private float GetVanillaWeight(LeisureType type, int disposableIncome, int affluenceIncome, CitizenAge age)
		{
			float num = 1f;
			float num2;
			float xMin;
			float num3;
			switch (type)
			{
			case LeisureType.Meals:
				num2 = 10f;
				xMin = 0.2f;
				num3 = age switch
				{
					CitizenAge.Child => 10f,
					CitizenAge.Teen => 25f,
					CitizenAge.Elderly => 35f,
					_ => 35f,
				};
				break;
			case LeisureType.Entertainment:
				num2 = 10f;
				xMin = 0.3f;
				num3 = age switch
				{
					CitizenAge.Child => 0f,
					CitizenAge.Teen => 45f,
					CitizenAge.Elderly => 10f,
					_ => 45f,
				};
				break;
			case LeisureType.Commercial:
				num2 = 10f;
				xMin = 0.4f;
				num3 = age switch
				{
					CitizenAge.Child => 20f,
					CitizenAge.Teen => 25f,
					CitizenAge.Elderly => 25f,
					_ => 30f,
				};
				break;
			case LeisureType.CityIndoors:
			case LeisureType.CityPark:
			case LeisureType.CityBeach:
				num2 = 10f;
				xMin = 0f;
				num3 = age switch
				{
					CitizenAge.Child => 30f,
					CitizenAge.Teen => 25f,
					CitizenAge.Elderly => 15f,
					_ => 30f,
				};
				num = type switch
				{
					LeisureType.CityIndoors => 1f,
					LeisureType.CityPark => 2f * (1f - 0.95f * m_Weather),
					_ => 0.05f + 4f * math.saturate(0.35f - m_Weather) * math.saturate((m_Temperature - 20f) / 30f),
				};
				break;
			case LeisureType.Travel:
				num2 = 1f;
				xMin = 0.5f;
				num = 0.5f + math.saturate((30f - m_Temperature) / 50f);
				num3 = age switch
				{
					CitizenAge.Child => 15f,
					CitizenAge.Teen => 15f,
					CitizenAge.Elderly => 30f,
					_ => 40f,
				};
				break;
			case LeisureType.Amenities:
				num2 = 1f;
				xMin = 0f;
				num3 = age switch
				{
					CitizenAge.Child => 25f,
					CitizenAge.Teen => 20f,
					CitizenAge.Elderly => 25f,
					_ => 25f,
				};
				break;
			default:
				num2 = 0f;
				xMin = 0f;
				num3 = 0f;
				num = 0f;
				break;
			}
			return num3 * num * num2 * math.smoothstep(xMin, 1f, math.max(0.01f, (float)disposableIncome / (float)affluenceIncome));
		}

		private LeisureType SelectLeisureType(Entity household, bool tourist, Citizen citizenData, uint deadline, ref Unity.Mathematics.Random random, bool trace, ref LeisureSearchInfo searchInfo)
		{
			float roll = searchInfo.m_ChanceRoll = random.NextFloat();
			float attraction = tourist ? touristAttractionChance : 0f;
			if (roll < attraction)
			{
				searchInfo.m_TypeSource = LeisureTypeSource.TouristAttractionChance;
				return LeisureType.Attractions;
			}
			// RT sets this deadline to the next obligation, including sleep, work or school.
			// An unavailable district or a short window returns demand to the ordinary weights.
			float chance = tourist ? touristDistrictChance : residentDistrictChance;
			if (LeisureDistrictDemandPolicy.WantsDistrict(roll, attraction, chance, m_SimulationFrame, deadline, ticksPerDay))
			{
				int index = LeisureDistrictDemandPolicy.ChooseIndex(availableDistrictMask[0], ref random);
				if (index >= 0)
				{
					searchInfo.m_TypeSource = LeisureTypeSource.DistrictChance;
					return (LeisureType)((int)LeisureType.CityPark2 + index);
				}
			}
			if (TryGetLeisureIncomes(household, tourist, citizenData, out var disposableIncome, out var affluenceIncome))
			{
				CitizenAge age = citizenData.GetAge();
				FixedList128Bytes<float> weights = default(FixedList128Bytes<float>);
				for (int i = 0; i < 15; i++)
				{
					weights.Add(GetWeight((LeisureType)i, disposableIncome, affluenceIncome, age));
				}
				searchInfo.m_IncomeRatio = (float)disposableIncome / (float)affluenceIncome;
				searchInfo.m_TypeSource = LeisureTypeSource.Weighted;
				LeisureType leisureType = RollLeisureType(in weights, ref random, trace, ref searchInfo);
				if (leisureType != LeisureType.Count)
				{
					return leisureType;
				}
			}
			// Zero demand is valid when the user disables all eligible categories.
			searchInfo.m_TypeSource = LeisureTypeSource.Failed;
			return LeisureType.Count;
		}

		private LeisureType SelectAmenityLeisureType(Entity household, bool tourist, Citizen citizenData, ref Unity.Mathematics.Random random, bool trace, ref LeisureSearchInfo searchInfo)
		{
			searchInfo.m_TypeSource = LeisureTypeSource.AmenityInDistrict;
			if (TryGetLeisureIncomes(household, tourist, citizenData, out var disposableIncome, out var affluenceIncome))
			{
				CitizenAge age = citizenData.GetAge();
				FixedList128Bytes<float> weights = default(FixedList128Bytes<float>);
				for (int i = 0; i < 15; i++)
				{
					weights.Add(LeisureUtils.IsAmenityLeisureType((LeisureType)i) ? GetWeight((LeisureType)i, disposableIncome, affluenceIncome, age) : 0f);
				}
				searchInfo.m_IncomeRatio = (float)disposableIncome / (float)affluenceIncome;
				LeisureType leisureType = RollLeisureType(in weights, ref random, trace, ref searchInfo);
				if (leisureType != LeisureType.Count)
				{
					return leisureType;
				}
			}
			return LeisureType.Amenities;
		}

		private LeisureType SelectDistrictLeisureType(Entity household, bool tourist, Citizen citizenData, ref Unity.Mathematics.Random random, bool trace, ref LeisureSearchInfo searchInfo)
		{
			searchInfo.m_TypeSource = LeisureTypeSource.InDistrict;
			if (TryGetLeisureIncomes(household, tourist, citizenData, out var disposableIncome, out var affluenceIncome))
			{
				CitizenAge age = citizenData.GetAge();
				FixedList128Bytes<float> weights = default(FixedList128Bytes<float>);
				float num = 0f;
				int num2 = 0;
				for (int i = 0; i < 15; i++)
				{
					LeisureType leisureType = (LeisureType)i;
					float item = ((LeisureUtils.IsMeetingLeisureType(leisureType) || LeisureUtils.IsAmenityLeisureType(leisureType)) ? 0f : GetWeight(leisureType, disposableIncome, affluenceIncome, age));
					weights.Add(in item);
					if (item > 0f && !LeisureUtils.IsLeisureDistrictType(leisureType))
					{
						num += item;
						num2++;
					}
				}
				float value = ((num2 > 0) ? (num / (float)num2) : 0f);
				for (int j = 0; j < weights.Length; j++)
				{
					LeisureType leisureType2 = (LeisureType)j;
					if (LeisureUtils.IsLeisureDistrictType(leisureType2))
					{
						weights[j] = value;
					}
					weights[j] *= m_LeisureConfig.GetDistrictLeisureTypeMultiplier(leisureType2);
				}
				searchInfo.m_IncomeRatio = (float)disposableIncome / (float)affluenceIncome;
				LeisureType leisureType3 = RollLeisureType(in weights, ref random, trace, ref searchInfo);
				if (leisureType3 != LeisureType.Count)
				{
					return leisureType3;
				}
			}
			return LeisureUtils.GetRandomLeisureDistrictType(ref random);
		}

		private bool TryGetLeisureIncomes(Entity household, bool tourist, Citizen citizenData, out int disposableIncome, out int affluenceIncome)
		{
			if (!m_Households.HasComponent(household) || !m_Resources.HasBuffer(household) || !m_HouseholdCitizens.HasBuffer(household))
			{
				disposableIncome = 0;
				affluenceIncome = 0;
				return false;
			}
			if (tourist)
			{
				disposableIncome = EconomyUtils.GetTouristDisposableIncome(citizenData, m_EconomyParameters, m_EconomyParameters.m_TouristTravelSpendMultiplier);
				affluenceIncome = EconomyUtils.GetAffluenceReferenceIncome(m_EconomyParameters);
			}
			else
			{
				PropertyRenter propertyRenter = (m_Renters.HasComponent(household) ? m_Renters[household] : default(PropertyRenter));
				disposableIncome = EconomyUtils.GetHouseholdDisposableIncome(m_Households[household], propertyRenter);
				affluenceIncome = EconomyUtils.GetAffluenceReferenceIncome(m_EconomyParameters) * m_HouseholdCitizens[household].Length;
			}
			return true;
		}

		private static LeisureType RollLeisureType(in FixedList128Bytes<float> weights, ref Unity.Mathematics.Random random, bool trace, ref LeisureSearchInfo searchInfo)
		{
			float num = 0f;
			for (int i = 0; i < weights.Length; i++)
			{
				num += weights[i];
			}
			float num2 = random.NextFloat();
			float num3 = num * num2;
			searchInfo.m_WeightRoll = num2;
			if (trace)
			{
				searchInfo.m_TypeWeights = weights;
			}
			for (int j = 0; j < weights.Length; j++)
			{
				if (!(weights[j] <= 0f))
				{
					num3 -= weights[j];
					if (num3 <= 0.001f)
					{
						return (LeisureType)j;
					}
				}
			}
			return LeisureType.Count;
		}

		private LeisureType GetLeisureType(int chunkIndex, uint deadline, Entity areaVisitorEntity, Entity household, bool tourist, Citizen citizenData, ref Unity.Mathematics.Random random, bool trace, ref LeisureSearchInfo searchInfo)
		{
			LeisureState componentData = default(LeisureState);
			if (areaVisitorEntity != Entity.Null)
			{
				m_LeisureStates.TryGetComponent(areaVisitorEntity, out componentData);
			}
			bool flag = componentData.m_LeisureDistrict != Entity.Null;
			bool visitAmenities = componentData.m_VisitAmenities;
			if (flag && HasEnteredLeisureDistrict(areaVisitorEntity) && (visitAmenities || (!LastVisitWasAmenity(areaVisitorEntity) && ShouldVisitAmenities(componentData.m_LeisureDistrict, ref random))))
			{
				componentData.m_VisitAmenities = true;
				m_CommandBuffer.SetComponent(chunkIndex, areaVisitorEntity, componentData);
				return SelectAmenityLeisureType(household, tourist, citizenData, ref random, trace, ref searchInfo);
			}
			if (flag)
			{
				return SelectDistrictLeisureType(household, tourist, citizenData, ref random, trace, ref searchInfo);
			}
			return SelectLeisureType(household, tourist, citizenData, deadline, ref random, trace, ref searchInfo);
		}

		private void FindLeisure(int chunkIndex, Entity citizen, Entity household, Citizen citizenData, Entity areaVisitorEntity, in Leisure leisure, ref Unity.Mathematics.Random random, bool tourist)
		{
			bool flag = m_LeisureSearchInfos.HasComponent(citizen);
			LeisureSearchInfo searchInfo = new LeisureSearchInfo
			{
				m_SearchFrame = m_SimulationFrame
			};
			LeisureType leisureType = (searchInfo.m_Type = GetLeisureType(chunkIndex, leisure.m_LastPossibleFrame, areaVisitorEntity, household, tourist, citizenData, ref random, flag, ref searchInfo));
			if (flag && m_LeisureCandidates.TryGetBuffer(citizen, out var bufferData))
			{
				bufferData.Clear();
			}
			if (leisureType == LeisureType.Count)
			{
				if (flag) m_LeisureSearchInfos[citizen] = searchInfo;
				LeaveLeisureDistrict(chunkIndex, citizen, areaVisitorEntity, leisure.m_TargetAgent,
					AreaVisitorEventReason.InvalidDestination, areaVisitorEntity != Entity.Null, leisure.m_LastPossibleFrame);
				m_CommandBuffer.RemoveComponent<Leisure>(chunkIndex, citizen);
				LeisureCooldownLifecycle.Write(m_CommandBuffer, chunkIndex, citizen, new LeisureSeekerCooldown
				{
					m_EndFrame = m_SimulationFrame + CitizenBehaviorSystem.kLeisureSeekerCooldownFrames
				});
				return;
			}
			DebugWatchCounters.Increment(m_RequestedLeisureTypes, (int)leisureType);
			if (LeisureUtils.IsMeetingLeisureType(leisureType))
			{
				if (m_Purposes.HasComponent(citizen))
				{
					m_CommandBuffer.RemoveComponent<TravelPurpose>(chunkIndex, citizen);
				}
				m_MeetingQueue.Enqueue(new AddMeetingSystem.AddMeeting
				{
					m_Household = household,
					m_Type = leisureType
				});
				if (flag)
				{
					m_LeisureSearchInfos[citizen] = searchInfo;
				}
				return;
			}
			m_CommandBuffer.AddComponent(chunkIndex, citizen, in m_PathfindTypes);
			m_CommandBuffer.SetComponent(chunkIndex, citizen, new PathInformation
			{
				m_State = PathFlags.Pending
			});
			Entity entity = ObjectEmergeSystem.SelectResidentPrefab(citizenData, m_HumanChunks, m_EntityType, ref m_CreatureDataType, ref m_ResidentDataType, out var creatureData, out var _);
			HumanData humanData = default(HumanData);
			if (entity != Entity.Null)
			{
				humanData = m_PrefabHumanData[entity];
			}
			Household household2 = m_Households[household];
			DynamicBuffer<HouseholdCitizen> dynamicBuffer = m_HouseholdCitizens[household];
			PathfindWeights pathfindWeights = CitizenUtils.GetPathfindWeights(citizenData, household2, dynamicBuffer.Length);
			float remainingLeisureSeconds = ((leisure.m_LastPossibleFrame > m_SimulationFrame) ? ((float)(leisure.m_LastPossibleFrame - m_SimulationFrame) / 60f) : 0f);
			bool insideLeisureDistrict = areaVisitorEntity != Entity.Null && m_LeisureStates.TryGetComponent(areaVisitorEntity, out var componentData) && componentData.m_LeisureDistrict != Entity.Null;
			float leisureMaxCost = m_TripPriorityParameters.GetLeisureMaxCost(citizenData, pathfindWeights.time, remainingLeisureSeconds, insideLeisureDistrict, out var priorityCost, out var travelCost);
			PathfindParameters parameters = new PathfindParameters
			{
				m_MaxSpeed = 277.77777f,
				m_WalkSpeed = humanData.m_WalkSpeed,
				m_Weights = pathfindWeights,
				m_Methods = (PathMethod.Pedestrian | PathMethod.Taxi | RouteUtils.GetPublicTransportMethods(m_TimeOfDay)),
				m_TaxiIgnoredRules = VehicleUtils.GetIgnoredPathfindRulesTaxiDefaults(),
				m_MaxCost = leisureMaxCost
			};
			SetupQueueTarget origin = new SetupQueueTarget
			{
				m_Type = SetupTargetType.CurrentLocation,
				m_Methods = PathMethod.Pedestrian,
				m_RandomCost = 30f
			};
			SetupQueueTarget destination = new SetupQueueTarget
			{
				m_Type = SetupTargetType.Leisure,
				m_Methods = PathMethod.Pedestrian,
				m_Value = (int)leisureType,
				m_RandomCost = 30f,
				m_ActivityMask = creatureData.m_SupportedActivities,
				m_Entity = citizen
			};
			destination.m_ActivityMask.m_Mask |= new ActivityMask(ActivityType.WaitingAccess).m_Mask;
			destination.m_ActivityMask.m_Mask &= ~new ActivityMask(ActivityType.JoyRideSitting).m_Mask;
			if (m_PropertyRenters.TryGetComponent(household, out var componentData2))
			{
				parameters.m_Authorization1 = componentData2.m_Property;
			}
			if (m_Workers.HasComponent(citizen))
			{
				Worker worker = m_Workers[citizen];
				if (m_PropertyRenters.HasComponent(worker.m_Workplace))
				{
					parameters.m_Authorization2 = m_PropertyRenters[worker.m_Workplace].m_Property;
				}
				else
				{
					parameters.m_Authorization2 = worker.m_Workplace;
				}
			}
			float value = 20f;
			if (m_CurrentDistrictData.TryGetComponent(componentData2.m_Property, out var componentData3))
			{
				CurrentOverlayDistrict currentOverlayDistrict = (m_CurrentOverlayDistricts.HasComponent(componentData2.m_Property) ? m_CurrentOverlayDistricts[componentData2.m_Property] : default(CurrentOverlayDistrict));
				AreaUtils.ApplyModifier(ref value, componentData3, currentOverlayDistrict, m_DistrictModifiers, DistrictModifierType.BikeProbability);
			}
			bool flag2 = random.NextFloat(100f) < value;
			if (m_CarKeepers.IsComponentEnabled(citizen))
			{
				Entity car = m_CarKeepers[citizen].m_Car;
				if (m_ParkedCarData.HasComponent(car))
				{
					PrefabRef prefabRef = m_PrefabRefs[car];
					ParkedCar parkedCar = m_ParkedCarData[car];
					CarData carData = m_PrefabCarData[prefabRef.m_Prefab];
					parameters.m_MaxSpeed.x = carData.m_MaxSpeed;
					parameters.m_ParkingTarget = parkedCar.m_Lane;
					parameters.m_ParkingDelta = parkedCar.m_CurvePosition;
					parameters.m_ParkingSize = VehicleUtils.GetParkingSize(car, ref m_PrefabRefs, ref m_ObjectGeometryData);
					parameters.m_Methods |= VehicleUtils.GetPathMethods(carData) | PathMethod.Parking;
					parameters.m_IgnoredRules = VehicleUtils.GetIgnoredPathfindRules(carData);
					if (m_PersonalCarData.TryGetComponent(car, out var componentData4) && (componentData4.m_State & PersonalCarFlags.HomeTarget) == 0)
					{
						parameters.m_PathfindFlags |= PathfindFlags.ParkingReset;
					}
				}
			}
			else if (m_BicycleOwners.IsComponentEnabled(citizen) & flag2)
			{
				Entity bicycle = m_BicycleOwners[citizen].m_Bicycle;
				if (!m_PrefabRefs.TryGetComponent(bicycle, out var componentData5) && m_CurrentBuildings.TryGetComponent(citizen, out var componentData6) && componentData6.m_CurrentBuilding == componentData2.m_Property)
				{
					Unity.Mathematics.Random random2 = citizenData.GetPseudoRandom(CitizenPseudoRandom.BicycleModel);
					componentData5.m_Prefab = m_PersonalCarSelectData.SelectVehiclePrefab(ref random2, 1, 0, avoidTrailers: true, noSlowVehicles: false, bicycle: true, out var _);
				}
				if (m_PrefabCarData.TryGetComponent(componentData5.m_Prefab, out var componentData7) && m_ObjectGeometryData.TryGetComponent(componentData5.m_Prefab, out var componentData8))
				{
					parameters.m_MaxSpeed.x = componentData7.m_MaxSpeed;
					parameters.m_ParkingSize = VehicleUtils.GetParkingSize(componentData8, out var _);
					parameters.m_Methods |= PathMethod.Bicycle | PathMethod.BicycleParking;
					parameters.m_IgnoredRules = VehicleUtils.GetIgnoredPathfindRulesBicycleDefaults();
					if (m_ParkedCarData.TryGetComponent(bicycle, out var componentData9))
					{
						parameters.m_ParkingTarget = componentData9.m_Lane;
						parameters.m_ParkingDelta = componentData9.m_CurvePosition;
						if (m_PersonalCarData.TryGetComponent(bicycle, out var componentData10) && (componentData10.m_State & PersonalCarFlags.HomeTarget) == 0)
						{
							parameters.m_PathfindFlags |= PathfindFlags.ParkingReset;
						}
					}
					else
					{
						origin.m_Methods |= PathMethod.Bicycle;
						origin.m_RoadTypes |= RoadTypes.Bicycle;
					}
				}
			}
			SetupQueueItem value2 = new SetupQueueItem(citizen, parameters, origin, destination);
			m_PathfindQueue.Enqueue(value2);
			if (flag)
			{
				searchInfo.m_Pathfind = true;
				searchInfo.m_InsideLeisureDistrict = insideLeisureDistrict;
				searchInfo.m_Methods = parameters.m_Methods;
				searchInfo.m_PathfindWeights = pathfindWeights.m_Value;
				searchInfo.m_PriorityMaxCost = priorityCost;
				searchInfo.m_TimeMaxCost = travelCost;
				searchInfo.m_MaxCost = parameters.m_MaxCost;
				m_LeisureSearchInfos[citizen] = searchInfo;
			}
		}

		private void ResetVisitorTargetState(int unfilteredChunkIndex, Entity visitorEntity, float travelDistance = 0f)
		{
			if (m_LeisureStates.TryGetComponent(visitorEntity, out var componentData))
			{
				componentData.m_FirstUpdateAtTarget = true;
				componentData.m_PendingTravelDistance = travelDistance;
				m_CommandBuffer.SetComponent(unfilteredChunkIndex, visitorEntity, componentData);
			}
		}

		private void RetargetLeisureDistrict(int unfilteredChunkIndex, Entity entity, Entity visitorEntity, ref Leisure leisure)
		{
			m_AreaVisitorEventQueue.Enqueue(new AreaVisitorEvent
			{
				m_Citizen = entity,
				m_Provider = leisure.m_TargetAgent,
				m_Action = AreaVisitorActionType.FinishStop,
				m_Source = AreaVisitorEventSource.Leisure
			});
			leisure.m_TargetAgent = Entity.Null;
			m_CommandBuffer.RemoveComponent<Target>(unfilteredChunkIndex, entity);
			ResetVisitorTargetState(unfilteredChunkIndex, visitorEntity);
		}

		private void EnterLeisureDistrict(int unfilteredChunkIndex, Entity entity, Entity provider, Entity visitorEntity, uint lastPossibleFrame, bool isAmenity, ref LeisureState leisureState)
		{
			if (m_VisitedLeisures.TryGetBuffer(visitorEntity, out var bufferData))
			{
				bool num = bufferData.Length == 0;
				bufferData.Add(new VisitedLeisures
				{
					m_Entity = provider,
					m_IsAmenity = isAmenity,
					m_TravelDistance = leisureState.m_PendingTravelDistance,
					m_Occupancy = GetProviderOccupancy(provider)
				});
				if (num)
				{
					leisureState.m_EntryFee = GetEntryFee(leisureState.m_LeisureDistrict);
					m_AreaVisitorEventQueue.Enqueue(new AreaVisitorEvent
					{
						m_Citizen = entity,
						m_Provider = provider,
						m_Action = AreaVisitorActionType.Enter,
						m_Source = AreaVisitorEventSource.Leisure,
						m_EntryFee = leisureState.m_EntryFee
					});
					leisureState.m_TargetVisitCount = (byte)SelectTargetVisitCount(lastPossibleFrame);
				}
				leisureState.m_LeisureChangeFrame = (isAmenity ? (m_SimulationFrame + (uint)m_LeisureConfig.m_MinVisitDuration) : CalculateLeisureChangeFrame(leisureState.m_TargetVisitCount, CountTargetVisits(bufferData), lastPossibleFrame));
			}
			else
			{
				leisureState.m_LeisureChangeFrame = uint.MaxValue;
			}
			leisureState.m_FirstUpdateAtTarget = false;
			leisureState.m_VisitAmenities = false;
			leisureState.m_PendingTravelDistance = 0f;
			m_CommandBuffer.SetComponent(unfilteredChunkIndex, visitorEntity, leisureState);
		}

		private int GetEntryFee(Entity district)
		{
			if (!m_Policies.TryGetBuffer(district, out var bufferData))
			{
				return 0;
			}
			return OverlayDistrictUtils.CalculateEntryFee(bufferData, in m_LeisureConfig, in m_LeisureDistrictConfig, in m_ParkTierDatas);
		}

		private float GetProviderOccupancy(Entity provider)
		{
			VisitLocationContext context = BuildVisitLocationContext();
			if (!m_PrefabRefs.TryGetComponent(provider, out var componentData) || !LeisureUtils.TryGetProviderOccupancy(provider, componentData.m_Prefab, ref context, out var occupancy))
			{
				return 0f;
			}
			return occupancy;
		}

		private AreaVisitorEventReason GetNothingOfferedReason(Entity visitorEntity, bool visitAmenities)
		{
			if (visitAmenities)
			{
				return AreaVisitorEventReason.AmenitiesNotFound;
			}
			if (!m_LeisureStates.TryGetComponent(visitorEntity, out var componentData) || !m_DistrictProviders.TryGetBuffer(componentData.m_LeisureDistrict, out var bufferData) || !m_VisitedLeisures.TryGetBuffer(visitorEntity, out var bufferData2))
			{
				return AreaVisitorEventReason.NothingLeftToVisit;
			}
			VisitLocationContext context = BuildVisitLocationContext();
			for (int i = 0; i < bufferData.Length; i++)
			{
				Entity provider = bufferData[i].m_Provider;
				if (!HasVisited(bufferData2, provider) && m_PrefabRefs.TryGetComponent(provider, out var componentData2) && LeisureUtils.TryGetProviderOccupancy(provider, componentData2.m_Prefab, ref context, out var occupancy) && occupancy >= m_CapacityHardCapMultiplier)
				{
					return AreaVisitorEventReason.BuildingsFull;
				}
			}
			return AreaVisitorEventReason.NothingLeftToVisit;
		}

		private static bool HasVisited(DynamicBuffer<VisitedLeisures> visitedLeisures, Entity provider)
		{
			for (int i = 0; i < visitedLeisures.Length; i++)
			{
				if (visitedLeisures[i].m_Entity == provider)
				{
					return true;
				}
			}
			return false;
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

		private bool TryResolveLeisureDistrictOf(int unfilteredChunkIndex, Entity entity, Entity visitorEntity)
		{
			if (visitorEntity == Entity.Null || !m_LeisureStates.TryGetComponent(visitorEntity, out var leisureState))
			{
				return true;
			}
			return TryResolveLeisureDistrict(unfilteredChunkIndex, entity, visitorEntity, ref leisureState);
		}

		private bool TryResolveLeisureDistrict(int unfilteredChunkIndex, Entity entity, Entity visitorEntity, ref LeisureState leisureState)
		{
			if (leisureState.m_LeisureDistrict == Entity.Null || m_LeisureDistricts.HasComponent(leisureState.m_LeisureDistrict))
			{
				return true;
			}
			CurrentOverlayDistrict overlayDistrict = AreaUtils.GetOverlayDistrict(m_CurrentBuildings.TryGetComponent(entity, out var componentData) ? componentData.m_CurrentBuilding : Entity.Null, ref m_CurrentOverlayDistricts, ref m_PropertyRenters);
			if (overlayDistrict.m_District == Entity.Null || !m_LeisureDistricts.HasComponent(overlayDistrict.m_District))
			{
				return false;
			}
			leisureState.m_LeisureDistrict = overlayDistrict.m_District;
			m_CommandBuffer.SetComponent(unfilteredChunkIndex, visitorEntity, leisureState);
			return true;
		}

		private int SelectTargetVisitCount(uint lastPossibleFrame)
		{
			uint num = ((lastPossibleFrame > m_SimulationFrame) ? (lastPossibleFrame - m_SimulationFrame) : 0u);
			return math.clamp((int)m_LeisureConfig.GetPlannableVisitCount((float)num / 60f), 1, math.max(1, m_LeisureConfig.m_MaxPlannedVisits));
		}

		private int CountTargetVisits(DynamicBuffer<VisitedLeisures> visitedLeisures)
		{
			int num = 0;
			for (int i = 0; i < visitedLeisures.Length; i++)
			{
				if (!visitedLeisures[i].m_IsAmenity)
				{
					num++;
				}
			}
			return num;
		}

		private bool HasFinishedPlannedVisits(Entity visitorEntity, in LeisureState leisureState)
		{
			if (m_VisitedLeisures.TryGetBuffer(visitorEntity, out var bufferData))
			{
				return CountTargetVisits(bufferData) >= leisureState.m_TargetVisitCount;
			}
			return false;
		}

		private bool ShouldVisitAmenities(Entity district, ref Unity.Mathematics.Random random)
		{
			float value = m_LeisureConfig.m_AmenitiesChance;
			if (m_DistrictModifiers.TryGetBuffer(district, out var bufferData))
			{
				AreaUtils.ApplyModifier(ref value, bufferData, DistrictModifierType.AmenityNeed);
			}
			return random.NextFloat() < value;
		}

		private bool LastVisitWasAmenity(Entity visitorEntity)
		{
			if (visitorEntity != Entity.Null && m_VisitedLeisures.TryGetBuffer(visitorEntity, out var bufferData) && bufferData.Length > 0)
			{
				return bufferData[bufferData.Length - 1].m_IsAmenity;
			}
			return false;
		}

		private bool HasEnteredLeisureDistrict(Entity visitorEntity)
		{
			if (visitorEntity != Entity.Null && m_VisitedLeisures.TryGetBuffer(visitorEntity, out var bufferData))
			{
				return bufferData.Length > 0;
			}
			return false;
		}

		private uint CalculateLeisureChangeFrame(int targetVisitCount, int visitedCount, uint lastPossibleFrame)
		{
			int num = math.max(0, targetVisitCount - visitedCount);
			uint num2 = math.min(((lastPossibleFrame > m_SimulationFrame) ? (lastPossibleFrame - m_SimulationFrame) : 0) / (uint)(num + 1), (uint)(m_LeisureConfig.m_VisitDuration * 60f));
			if (num2 < (uint)m_LeisureConfig.m_MinVisitDuration)
			{
				num2 = (uint)m_LeisureConfig.m_MinVisitDuration;
			}
			return m_SimulationFrame + num2;
		}

		private void LeaveLeisureDistrict(int unfilteredChunkIndex, Entity entity, Entity visitorEntity, Entity provider, AreaVisitorEventReason reason, bool isAreaVisitorEnabled, uint lastPossibleFrame)
		{
			if (isAreaVisitorEnabled)
			{
				m_AreaVisitorEventQueue.Enqueue(new AreaVisitorEvent
				{
					m_Citizen = entity,
					m_Provider = provider,
					m_Action = AreaVisitorActionType.Leave,
					m_Reason = reason,
					m_Source = AreaVisitorEventSource.Leisure,
					m_LastPossibleFrameAtLeave = lastPossibleFrame
				});
			}
		}

		private void ReportRoundTripTooLong(Entity entity, Entity destination)
		{
			m_AreaVisitorEventQueue.Enqueue(new AreaVisitorEvent
			{
				m_Citizen = entity,
				m_Provider = destination,
				m_Action = AreaVisitorActionType.Target,
				m_Source = AreaVisitorEventSource.Leisure
			});
			m_AreaVisitorEventQueue.Enqueue(new AreaVisitorEvent
			{
				m_Citizen = entity,
				m_Provider = destination,
				m_Action = AreaVisitorActionType.LeaveBeforeEnter,
				m_Reason = AreaVisitorEventReason.RoundTripTooLong,
				m_Source = AreaVisitorEventSource.Leisure
			});
		}

		private void InitLeisureDistrictVisitor(int unfilteredChunkIndex, Entity entity, Entity destination, CurrentOverlayDistrict overlayDistrict, LeisureTravelMethod travelMethod, ref AreaVisitor areaVisitor)
		{
			if (m_LeisureStates.HasComponent(areaVisitor.m_VisitorEntity) && !m_Deleteds.HasComponent(areaVisitor.m_VisitorEntity))
			{
				m_CommandBuffer.AddComponent<Deleted>(unfilteredChunkIndex, areaVisitor.m_VisitorEntity);
			}
			Entity entity2 = m_CommandBuffer.CreateEntity(unfilteredChunkIndex, m_LeisureAreaVisitorArchetype);
			LeisureState component = new LeisureState
			{
				m_LeisureDistrict = overlayDistrict.m_District,
				m_FirstUpdateAtTarget = true,
				m_TravelMethod = travelMethod
			};
			m_CommandBuffer.SetComponent(unfilteredChunkIndex, entity2, component);
			m_CommandBuffer.AddBuffer<VisitedLeisures>(unfilteredChunkIndex, entity2);
			areaVisitor.m_VisitorEntity = entity2;
			m_CommandBuffer.SetComponent(unfilteredChunkIndex, entity, areaVisitor);
			m_CommandBuffer.SetComponentEnabled<AreaVisitor>(unfilteredChunkIndex, entity, value: true);
			m_AreaVisitorEventQueue.Enqueue(new AreaVisitorEvent
			{
				m_Citizen = entity,
				m_Provider = destination,
				m_Action = AreaVisitorActionType.Target,
				m_Source = AreaVisitorEventSource.Leisure
			});
		}

		void IJobChunk.Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
		{
			Execute(in chunk, unfilteredChunkIndex, useEnabledMask, in chunkEnabledMask);
		}
	}

	private struct TypeHandle
	{
		[ReadOnly]
		public EntityTypeHandle __Unity_Entities_Entity_TypeHandle;

		public ComponentTypeHandle<Leisure> __Game_Citizens_Leisure_RW_ComponentTypeHandle;

		[ReadOnly]
		public ComponentTypeHandle<HouseholdMember> __Game_Citizens_HouseholdMember_RO_ComponentTypeHandle;

		public SharedComponentTypeHandle<UpdateFrame> __Game_Simulation_UpdateFrame_SharedComponentTypeHandle;

		public BufferTypeHandle<TripNeeded> __Game_Citizens_TripNeeded_RW_BufferTypeHandle;

		[ReadOnly]
		public ComponentTypeHandle<CreatureData> __Game_Prefabs_CreatureData_RO_ComponentTypeHandle;

		[ReadOnly]
		public ComponentTypeHandle<ResidentData> __Game_Prefabs_ResidentData_RO_ComponentTypeHandle;

		public ComponentTypeHandle<AreaVisitor> __Game_Citizens_AreaVisitor_RW_ComponentTypeHandle;

		[ReadOnly]
		public ComponentTypeHandle<EngagedInActivity> __Game_Citizens_EngagedInActivity_RO_ComponentTypeHandle;

		[ReadOnly]
		public ComponentLookup<PathInformation> __Game_Pathfind_PathInformation_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<CurrentBuilding> __Game_Citizens_CurrentBuilding_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<Building> __Game_Buildings_Building_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<PropertyRenter> __Game_Buildings_PropertyRenter_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<CarKeeper> __Game_Citizens_CarKeeper_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<BicycleOwner> __Game_Citizens_BicycleOwner_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<ParkedCar> __Game_Vehicles_ParkedCar_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<Game.Vehicles.PersonalCar> __Game_Vehicles_PersonalCar_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<Target> __Game_Common_Target_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<PrefabRef> __Game_Prefabs_PrefabRef_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<LeisureProviderData> __Game_Prefabs_LeisureProviderData_RO_ComponentLookup;

		[ReadOnly]
		public BufferLookup<Efficiency> __Game_Buildings_Efficiency_RO_BufferLookup;

		[ReadOnly]
		public ComponentLookup<Owner> __Game_Common_Owner_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<Game.Citizens.Student> __Game_Citizens_Student_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<Worker> __Game_Citizens_Worker_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<Household> __Game_Citizens_Household_RO_ComponentLookup;

		[ReadOnly]
		public BufferLookup<Game.Economy.Resources> __Game_Economy_Resources_RO_BufferLookup;

		public ComponentLookup<Citizen> __Game_Citizens_Citizen_RW_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<CarData> __Game_Prefabs_CarData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<ObjectGeometryData> __Game_Prefabs_ObjectGeometryData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<HumanData> __Game_Prefabs_HumanData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<TravelPurpose> __Game_Citizens_TravelPurpose_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<OutsideConnectionData> __Game_Prefabs_OutsideConnectionData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<TouristHousehold> __Game_Citizens_TouristHousehold_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<IndustrialProcessData> __Game_Prefabs_IndustrialProcessData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<ServiceAvailable> __Game_Companies_ServiceAvailable_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<Population> __Game_City_Population_RO_ComponentLookup;

		[ReadOnly]
		public BufferLookup<HouseholdCitizen> __Game_Citizens_HouseholdCitizen_RO_BufferLookup;

		[ReadOnly]
		public ComponentLookup<CurrentDistrict> __Game_Areas_CurrentDistrict_RO_ComponentLookup;

		[ReadOnly]
		public BufferLookup<DistrictModifier> __Game_Areas_DistrictModifier_RO_BufferLookup;

		[ReadOnly]
		public ComponentLookup<WorkProvider> __Game_Companies_WorkProvider_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<WorkplaceData> __Game_Prefabs_WorkplaceData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<SpawnableBuildingData> __Game_Prefabs_SpawnableBuildingData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<ResourceData> __Game_Prefabs_ResourceData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<LeisureState> __Game_Citizens_LeisureState_RO_ComponentLookup;

		[ReadOnly]
		public BufferLookup<LocationVisitor> __Game_Buildings_LocationVisitor_RO_BufferLookup;

		[ReadOnly]
		public ComponentLookup<VisitLocationData> __Game_Prefabs_VisitLocationData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<VisitLocationPerCellData> __Game_Prefabs_VisitLocationPerCellData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<BuildingData> __Game_Prefabs_BuildingData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<BuildingPropertyData> __Game_Prefabs_BuildingPropertyData_RO_ComponentLookup;

		[ReadOnly]
		public BufferLookup<InstalledUpgrade> __Game_Buildings_InstalledUpgrade_RO_BufferLookup;

		[ReadOnly]
		public BufferLookup<RideVisitors> __Game_Buildings_RideVisitors_RO_BufferLookup;

		[ReadOnly]
		public ComponentLookup<AmusementRideData> __Game_Prefabs_AmusementRideData_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<Game.Buildings.AmusementRideBuilding> __Game_Buildings_AmusementRideBuilding_RO_ComponentLookup;

		public BufferLookup<VisitedLeisures> __Game_Citizens_VisitedLeisures_RW_BufferLookup;

		public ComponentLookup<LeisureSearchInfo> __Game_Citizens_LeisureSearchInfo_RW_ComponentLookup;

		public ComponentLookup<LeisureSearchResult> __Game_Citizens_LeisureSearchResult_RW_ComponentLookup;

		public BufferLookup<LeisureCandidate> __Game_Citizens_LeisureCandidate_RW_BufferLookup;

		public BufferLookup<LeisureStayRoll> __Game_Citizens_LeisureStayRoll_RW_BufferLookup;

		[ReadOnly]
		public ComponentLookup<CurrentOverlayDistrict> __Game_Areas_CurrentOverlayDistrict_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<LeisureDistrict> __Game_Areas_LeisureDistrict_RO_ComponentLookup;

		[ReadOnly]
		public BufferLookup<LeisureDistrictProvider> __Game_Areas_LeisureDistrictProvider_RO_BufferLookup;

		[ReadOnly]
		public BufferLookup<Policy> __Game_Policies_Policy_RO_BufferLookup;

		[ReadOnly]
		public ComponentLookup<ParkTierData> __Game_Prefabs_ParkTierData_RO_ComponentLookup;

		public ComponentLookup<ServiceAvailable> __Game_Companies_ServiceAvailable_RW_ComponentLookup;

		public BufferLookup<Game.Economy.Resources> __Game_Economy_Resources_RW_BufferLookup;

		[ReadOnly]
		public ComponentLookup<HouseholdMember> __Game_Citizens_HouseholdMember_RO_ComponentLookup;

		[ReadOnly]
		public ComponentLookup<ServiceCompanyData> __Game_Companies_ServiceCompanyData_RO_ComponentLookup;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public void __AssignHandles(ref SystemState state)
		{
			__Unity_Entities_Entity_TypeHandle = state.GetEntityTypeHandle();
			__Game_Citizens_Leisure_RW_ComponentTypeHandle = state.GetComponentTypeHandle<Leisure>();
			__Game_Citizens_HouseholdMember_RO_ComponentTypeHandle = state.GetComponentTypeHandle<HouseholdMember>(isReadOnly: true);
			__Game_Simulation_UpdateFrame_SharedComponentTypeHandle = state.GetSharedComponentTypeHandle<UpdateFrame>();
			__Game_Citizens_TripNeeded_RW_BufferTypeHandle = state.GetBufferTypeHandle<TripNeeded>();
			__Game_Prefabs_CreatureData_RO_ComponentTypeHandle = state.GetComponentTypeHandle<CreatureData>(isReadOnly: true);
			__Game_Prefabs_ResidentData_RO_ComponentTypeHandle = state.GetComponentTypeHandle<ResidentData>(isReadOnly: true);
			__Game_Citizens_AreaVisitor_RW_ComponentTypeHandle = state.GetComponentTypeHandle<AreaVisitor>();
			__Game_Citizens_EngagedInActivity_RO_ComponentTypeHandle = state.GetComponentTypeHandle<EngagedInActivity>(isReadOnly: true);
			__Game_Pathfind_PathInformation_RO_ComponentLookup = state.GetComponentLookup<PathInformation>(isReadOnly: true);
			__Game_Citizens_CurrentBuilding_RO_ComponentLookup = state.GetComponentLookup<CurrentBuilding>(isReadOnly: true);
			__Game_Buildings_Building_RO_ComponentLookup = state.GetComponentLookup<Building>(isReadOnly: true);
			__Game_Buildings_PropertyRenter_RO_ComponentLookup = state.GetComponentLookup<PropertyRenter>(isReadOnly: true);
			__Game_Citizens_CarKeeper_RO_ComponentLookup = state.GetComponentLookup<CarKeeper>(isReadOnly: true);
			__Game_Citizens_BicycleOwner_RO_ComponentLookup = state.GetComponentLookup<BicycleOwner>(isReadOnly: true);
			__Game_Vehicles_ParkedCar_RO_ComponentLookup = state.GetComponentLookup<ParkedCar>(isReadOnly: true);
			__Game_Vehicles_PersonalCar_RO_ComponentLookup = state.GetComponentLookup<Game.Vehicles.PersonalCar>(isReadOnly: true);
			__Game_Common_Target_RO_ComponentLookup = state.GetComponentLookup<Target>(isReadOnly: true);
			__Game_Prefabs_PrefabRef_RO_ComponentLookup = state.GetComponentLookup<PrefabRef>(isReadOnly: true);
			__Game_Prefabs_LeisureProviderData_RO_ComponentLookup = state.GetComponentLookup<LeisureProviderData>(isReadOnly: true);
			__Game_Buildings_Efficiency_RO_BufferLookup = state.GetBufferLookup<Efficiency>(isReadOnly: true);
			__Game_Common_Owner_RO_ComponentLookup = state.GetComponentLookup<Owner>(isReadOnly: true);
			__Game_Citizens_Student_RO_ComponentLookup = state.GetComponentLookup<Game.Citizens.Student>(isReadOnly: true);
			__Game_Citizens_Worker_RO_ComponentLookup = state.GetComponentLookup<Worker>(isReadOnly: true);
			__Game_Citizens_Household_RO_ComponentLookup = state.GetComponentLookup<Household>(isReadOnly: true);
			__Game_Economy_Resources_RO_BufferLookup = state.GetBufferLookup<Game.Economy.Resources>(isReadOnly: true);
			__Game_Citizens_Citizen_RW_ComponentLookup = state.GetComponentLookup<Citizen>();
			__Game_Prefabs_CarData_RO_ComponentLookup = state.GetComponentLookup<CarData>(isReadOnly: true);
			__Game_Prefabs_ObjectGeometryData_RO_ComponentLookup = state.GetComponentLookup<ObjectGeometryData>(isReadOnly: true);
			__Game_Prefabs_HumanData_RO_ComponentLookup = state.GetComponentLookup<HumanData>(isReadOnly: true);
			__Game_Citizens_TravelPurpose_RO_ComponentLookup = state.GetComponentLookup<TravelPurpose>(isReadOnly: true);
			__Game_Prefabs_OutsideConnectionData_RO_ComponentLookup = state.GetComponentLookup<OutsideConnectionData>(isReadOnly: true);
			__Game_Citizens_TouristHousehold_RO_ComponentLookup = state.GetComponentLookup<TouristHousehold>(isReadOnly: true);
			__Game_Prefabs_IndustrialProcessData_RO_ComponentLookup = state.GetComponentLookup<IndustrialProcessData>(isReadOnly: true);
			__Game_Companies_ServiceAvailable_RO_ComponentLookup = state.GetComponentLookup<ServiceAvailable>(isReadOnly: true);
			__Game_City_Population_RO_ComponentLookup = state.GetComponentLookup<Population>(isReadOnly: true);
			__Game_Citizens_HouseholdCitizen_RO_BufferLookup = state.GetBufferLookup<HouseholdCitizen>(isReadOnly: true);
			__Game_Areas_CurrentDistrict_RO_ComponentLookup = state.GetComponentLookup<CurrentDistrict>(isReadOnly: true);
			__Game_Areas_DistrictModifier_RO_BufferLookup = state.GetBufferLookup<DistrictModifier>(isReadOnly: true);
			__Game_Companies_WorkProvider_RO_ComponentLookup = state.GetComponentLookup<WorkProvider>(isReadOnly: true);
			__Game_Prefabs_WorkplaceData_RO_ComponentLookup = state.GetComponentLookup<WorkplaceData>(isReadOnly: true);
			__Game_Prefabs_SpawnableBuildingData_RO_ComponentLookup = state.GetComponentLookup<SpawnableBuildingData>(isReadOnly: true);
			__Game_Prefabs_ResourceData_RO_ComponentLookup = state.GetComponentLookup<ResourceData>(isReadOnly: true);
			__Game_Citizens_LeisureState_RO_ComponentLookup = state.GetComponentLookup<LeisureState>(isReadOnly: true);
			__Game_Buildings_LocationVisitor_RO_BufferLookup = state.GetBufferLookup<LocationVisitor>(isReadOnly: true);
			__Game_Prefabs_VisitLocationData_RO_ComponentLookup = state.GetComponentLookup<VisitLocationData>(isReadOnly: true);
			__Game_Prefabs_VisitLocationPerCellData_RO_ComponentLookup = state.GetComponentLookup<VisitLocationPerCellData>(isReadOnly: true);
			__Game_Prefabs_BuildingData_RO_ComponentLookup = state.GetComponentLookup<BuildingData>(isReadOnly: true);
			__Game_Prefabs_BuildingPropertyData_RO_ComponentLookup = state.GetComponentLookup<BuildingPropertyData>(isReadOnly: true);
			__Game_Buildings_InstalledUpgrade_RO_BufferLookup = state.GetBufferLookup<InstalledUpgrade>(isReadOnly: true);
			__Game_Buildings_RideVisitors_RO_BufferLookup = state.GetBufferLookup<RideVisitors>(isReadOnly: true);
			__Game_Prefabs_AmusementRideData_RO_ComponentLookup = state.GetComponentLookup<AmusementRideData>(isReadOnly: true);
			__Game_Buildings_AmusementRideBuilding_RO_ComponentLookup = state.GetComponentLookup<Game.Buildings.AmusementRideBuilding>(isReadOnly: true);
			__Game_Citizens_VisitedLeisures_RW_BufferLookup = state.GetBufferLookup<VisitedLeisures>();
			__Game_Citizens_LeisureSearchInfo_RW_ComponentLookup = state.GetComponentLookup<LeisureSearchInfo>();
			__Game_Citizens_LeisureSearchResult_RW_ComponentLookup = state.GetComponentLookup<LeisureSearchResult>();
			__Game_Citizens_LeisureCandidate_RW_BufferLookup = state.GetBufferLookup<LeisureCandidate>();
			__Game_Citizens_LeisureStayRoll_RW_BufferLookup = state.GetBufferLookup<LeisureStayRoll>();
			__Game_Areas_CurrentOverlayDistrict_RO_ComponentLookup = state.GetComponentLookup<CurrentOverlayDistrict>(isReadOnly: true);
			__Game_Areas_LeisureDistrict_RO_ComponentLookup = state.GetComponentLookup<LeisureDistrict>(isReadOnly: true);
			__Game_Areas_LeisureDistrictProvider_RO_BufferLookup = state.GetBufferLookup<LeisureDistrictProvider>(isReadOnly: true);
			__Game_Policies_Policy_RO_BufferLookup = state.GetBufferLookup<Policy>(isReadOnly: true);
			__Game_Prefabs_ParkTierData_RO_ComponentLookup = state.GetComponentLookup<ParkTierData>(isReadOnly: true);
			__Game_Companies_ServiceAvailable_RW_ComponentLookup = state.GetComponentLookup<ServiceAvailable>();
			__Game_Economy_Resources_RW_BufferLookup = state.GetBufferLookup<Game.Economy.Resources>();
			__Game_Citizens_HouseholdMember_RO_ComponentLookup = state.GetComponentLookup<HouseholdMember>(isReadOnly: true);
			__Game_Companies_ServiceCompanyData_RO_ComponentLookup = state.GetComponentLookup<ServiceCompanyData>(isReadOnly: true);
		}
	}

	public static readonly int kUpdatePerDay = 4096;

	public static readonly float kCitizenUpdateSeconds = (float)(262144 / kUpdatePerDay * 16) / 60f;


    private NativeQueue<LeisureLogEvent> m_LeisureLogQueue;
    private readonly Dictionary<LeisureType, LeisureHourlyTotals> m_LeisureHourlyTotals = new Dictionary<LeisureType, LeisureHourlyTotals>();
    private DateTime m_LeisureLogHourStart;
    private bool m_LeisureLogHourInitialized, m_LeisureLogSettingInitialized, m_LastLeisureLogEnabled;
	private SimulationSystem m_SimulationSystem;

	private EndFrameBarrier m_EndFrameBarrier;

	private PathfindSetupSystem m_PathFindSetupSystem;

	private Time2WorkTimeSystem m_TimeSystem;

	private ResourceSystem m_ResourceSystem;

	private ClimateSystem m_ClimateSystem;

	private AddMeetingSystem m_AddMeetingSystem;

	private CityProductionStatisticSystem m_CityProductionStatisticSystem;

	private CityConfigurationSystem m_CityConfigurationSystem;

	private AreaVisitorEventSystem m_AreaVisitorEventSystem;

	private LeisureContributionSystem m_LeisureContributionSystem;

	private EntityQuery m_LeisureQuery;

    private EntityQuery m_OrphanArrivalEstimateQuery;

	private EntityQuery m_EconomyParameterQuery;

	private EntityQuery m_LeisureParameterQuery;

	private EntityQuery m_TripPriorityParametersQuery;

	private EntityQuery m_ResidentPrefabQuery;

	private EntityQuery m_TimeDataQuery;

	private EntityQuery m_PopulationQuery;

	private EntityQuery m_CarPrefabQuery;

	private ComponentTypeSet m_PathfindTypes;

	private NativeQueue<LeisureEvent> m_LeisureQueue;

	private PersonalCarSelectData m_PersonalCarSelectData;

	private EntityArchetype m_LeisureAreaVisitorArchetype;

	[EnumArray(typeof(LeisureType))]
	[DebugWatchValue]
	private NativeArray<int> m_RequestedLeisureTypes;

	[EnumArray(typeof(LeisureType))]
	[DebugWatchValue]
	private NativeArray<int> m_ResultLeisureTypes;

	[EnumArray(typeof(LeisureSearchOutcome))]
	[DebugWatchValue]
	private NativeArray<int> m_SearchOutcomes;

	[EnumArray(typeof(PathTargetAvailability))]
	[DebugWatchValue]
	private NativeArray<int> m_SearchTargetAvailability;

	[EnumArray(typeof(PathTargetAvailability))]
	[DebugWatchValue]
	private NativeArray<int> m_OutsideSearchTargetAvailability;

	[DebugWatchDeps]
	private JobHandle m_WriteDeps;

	private TypeHandle __TypeHandle;

	private EntityQuery __query_1191949483_0;

	private EntityQuery __query_1191949483_1;

	private EntityQuery __query_1191949483_2;

	public override int GetUpdateInterval(SystemUpdatePhase phase)
	{
		return 262144 / kUpdatePerDay;
	}

	public static float GetRoundsPerCitizenUpdate(in LeisureConfigData leisureConfig)
	{
		return kCitizenUpdateSeconds / math.max(1f, leisureConfig.m_VisitDuration);
	}

	public static float GetLeaveChancePerCitizenUpdate(float leaveChancePerRound, in LeisureConfigData leisureConfig)
	{
		return 1f - math.pow(1f - leaveChancePerRound, GetRoundsPerCitizenUpdate(in leisureConfig));
	}

	public static float GetCitizenUpdatesPerDay()
	{
		return (float)kUpdatePerDay / 16f;
	}

	[Preserve]
	protected override void OnCreate()
	{
		base.OnCreate();
		m_SimulationSystem = base.World.GetOrCreateSystemManaged<SimulationSystem>();
		m_EndFrameBarrier = base.World.GetOrCreateSystemManaged<EndFrameBarrier>();
		m_PathFindSetupSystem = base.World.GetOrCreateSystemManaged<PathfindSetupSystem>();
		m_TimeSystem = base.World.GetOrCreateSystemManaged<Time2WorkTimeSystem>();
		m_ResourceSystem = base.World.GetOrCreateSystemManaged<ResourceSystem>();
		m_ClimateSystem = base.World.GetOrCreateSystemManaged<ClimateSystem>();
		m_AddMeetingSystem = base.World.GetOrCreateSystemManaged<AddMeetingSystem>();
		m_CityProductionStatisticSystem = base.World.GetOrCreateSystemManaged<CityProductionStatisticSystem>();
		m_CityConfigurationSystem = base.World.GetOrCreateSystemManaged<CityConfigurationSystem>();
		m_AreaVisitorEventSystem = base.World.GetOrCreateSystemManaged<AreaVisitorEventSystem>();
		m_LeisureContributionSystem = base.World.GetOrCreateSystemManaged<LeisureContributionSystem>();
		m_PersonalCarSelectData = new PersonalCarSelectData(this);
		m_EconomyParameterQuery = GetEntityQuery(ComponentType.ReadOnly<EconomyParameterData>());
		m_LeisureParameterQuery = GetEntityQuery(ComponentType.ReadOnly<LeisureParametersData>());
        m_DistrictAvailabilityQuery = GetEntityQuery(ComponentType.ReadOnly<LeisureDistrict>(),
            ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
		m_LeisureQuery = GetEntityQuery(ComponentType.ReadWrite<Citizen>(), ComponentType.ReadWrite<Leisure>(), ComponentType.ReadWrite<TripNeeded>(), ComponentType.ReadWrite<CurrentBuilding>(), ComponentType.Exclude<HealthProblem>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        m_OrphanArrivalEstimateQuery = GetEntityQuery(ComponentType.ReadOnly<LeisureArrivalEstimate>(),
            ComponentType.Exclude<Leisure>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
		m_ResidentPrefabQuery = GetEntityQuery(ComponentType.ReadOnly<ObjectData>(), ComponentType.ReadOnly<HumanData>(), ComponentType.ReadOnly<ResidentData>(), ComponentType.ReadOnly<PrefabData>());
		m_TimeDataQuery = GetEntityQuery(ComponentType.ReadOnly<TimeData>());
		m_PopulationQuery = GetEntityQuery(ComponentType.ReadOnly<Population>());
		m_CarPrefabQuery = GetEntityQuery(PersonalCarSelectData.GetEntityQueryDesc());
		m_PathfindTypes = new ComponentTypeSet(ComponentType.ReadWrite<PathInformation>(), ComponentType.ReadWrite<PathElement>());
		m_LeisureQueue = new NativeQueue<LeisureEvent>(Allocator.Persistent);
        m_LeisureLogQueue = new NativeQueue<LeisureLogEvent>(Allocator.Persistent);
		m_RequestedLeisureTypes = new NativeArray<int>(15, Allocator.Persistent);
		m_ResultLeisureTypes = new NativeArray<int>(15, Allocator.Persistent);
		m_SearchOutcomes = new NativeArray<int>(6, Allocator.Persistent);
		m_SearchTargetAvailability = new NativeArray<int>(Enum.GetValues(typeof(PathTargetAvailability)).Length, Allocator.Persistent);
		m_OutsideSearchTargetAvailability = new NativeArray<int>(Enum.GetValues(typeof(PathTargetAvailability)).Length, Allocator.Persistent);
		m_TripPriorityParametersQuery = GetEntityQuery(ComponentType.ReadOnly<TripPriorityParametersData>());
		m_LeisureAreaVisitorArchetype = base.EntityManager.CreateArchetype(ComponentType.ReadWrite<Visitor>(), ComponentType.ReadWrite<LeisureState>(), ComponentType.ReadWrite<VisitedLeisures>());
		RequireForUpdate(m_LeisureQuery);
		RequireForUpdate(m_EconomyParameterQuery);
		RequireForUpdate(m_LeisureParameterQuery);
		RequireForUpdate(m_TripPriorityParametersQuery);
		RequireForUpdate<LeisurePathfindParametersData>();
	}

	public void PreDeserialize(Context context)
	{
		m_WriteDeps.Complete();
        Dependency.Complete();
        ClearLeisureLogState();
        m_LeisureLogHourInitialized = false;
		DebugWatchCounters.Clear(m_RequestedLeisureTypes);
		DebugWatchCounters.Clear(m_ResultLeisureTypes);
		DebugWatchCounters.Clear(m_SearchOutcomes);
		DebugWatchCounters.Clear(m_SearchTargetAvailability);
		DebugWatchCounters.Clear(m_OutsideSearchTargetAvailability);
	}

	[Preserve]
	protected override void OnDestroy()
	{
        Dependency.Complete();
		m_LeisureQueue.Dispose();
        m_LeisureLogQueue.Dispose();
		m_RequestedLeisureTypes.Dispose();
		m_ResultLeisureTypes.Dispose();
		m_SearchOutcomes.Dispose();
		m_SearchTargetAvailability.Dispose();
		m_OutsideSearchTargetAvailability.Dispose();
		base.OnDestroy();
	}

	protected override void OnGameLoadingComplete(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
	{
		base.OnGameLoadingComplete(purpose, mode);
		if (mode != GameMode.Game) return;
		// Repair saves written while RT removed this permanent native component.
		// This runs once per load; ordinary simulation needs no city-wide repair scan.
		using (var missing = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Citizen>(),
			ComponentType.Exclude<LeisureSeekerCooldown>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>()))
		{
			if (!missing.IsEmptyIgnoreFilter) EntityManager.AddComponent<LeisureSeekerCooldown>(missing);
		}
	}

	[Preserve]
	protected override void OnUpdate()
	{
        if (Mod.m_Setting == null) return;
        // Drop completed trip estimates in the existing leisure pass. Capture
        // at playback so a newly started leisure trip keeps its estimate.
        if (!m_OrphanArrivalEstimateQuery.IsEmptyIgnoreFilter)
            m_EndFrameBarrier.CreateCommandBuffer().RemoveComponent<LeisureArrivalEstimate>(
                m_OrphanArrivalEstimateQuery, EntityQueryCaptureMode.AtPlayback);
        DateTime currentDateTime = m_TimeSystem.GetCurrentDateTime();
        bool logLeisure = Mod.m_Setting.shopping_log_enabled;
        if (!logLeisure && m_LeisureLogSettingInitialized && m_LastLeisureLogEnabled)
        {
            Dependency.Complete();
            ClearLeisureLogState();
        }
        LogLeisureSettingState(logLeisure, currentDateTime);
        int rtDayType = (int)WeekSystem.currentDayOfTheWeek;
        int hour = currentDateTime.Hour;
        int socialTripsConversionChancePercent = SocialTripsBridge.GetLeisureTripConversionChancePercent();
        float Pick(float weekday, float average, float saturday, float sunday) => LeisureDemandPolicy.DailyValue(rtDayType, weekday, average, saturday, sunday);
        float meals = Pick(Mod.m_Setting.meals_weekday, Mod.m_Setting.meals_avgday, Mod.m_Setting.meals_saturday, Mod.m_Setting.meals_sunday) * LeisureProbabilityCalculator.GetMealsProbability((int)Mod.m_Setting.settings_choice, rtDayType, hour);
        float entertainment = Pick(Mod.m_Setting.entertainment_weekday, Mod.m_Setting.entertainment_avgday, Mod.m_Setting.entertainment_saturday, Mod.m_Setting.entertainment_sunday) * LeisureProbabilityCalculator.GetEntertainmentProbability((int)Mod.m_Setting.settings_choice, rtDayType, hour);
        float shopping = Pick(Mod.m_Setting.shopping_weekday, Mod.m_Setting.shopping_avgday, Mod.m_Setting.shopping_saturday, Mod.m_Setting.shopping_sunday) * LeisureProbabilityCalculator.GetShoppingProbability((int)Mod.m_Setting.settings_choice, rtDayType, hour);
        float parks = Pick(Mod.m_Setting.park_weekday, Mod.m_Setting.park_avgday, Mod.m_Setting.park_saturday, Mod.m_Setting.park_sunday) * LeisureProbabilityCalculator.GetParkProbability((int)Mod.m_Setting.settings_choice, rtDayType, hour);
        float travel = Pick(Mod.m_Setting.travel_weekday, Mod.m_Setting.travel_avgday, Mod.m_Setting.travel_saturday, Mod.m_Setting.travel_sunday) * LeisureProbabilityCalculator.GetTravelProbability((int)Mod.m_Setting.settings_choice, rtDayType, hour);
        LeisureDemandPolicy.Normalize(new float4(meals, entertainment, shopping, parks), travel, out var typeFactors, out var travelFactor);
		uint updateFrameWithInterval = SimulationUtils.GetUpdateFrameWithInterval(m_SimulationSystem.frameIndex, (uint)GetUpdateInterval(SystemUpdatePhase.GameSimulation), 16);
		float value = m_ClimateSystem.precipitation.value;
		LeisureConfigData leisureConfig = __query_1191949483_0.GetSingleton<LeisureConfigData>();
        float attraction = math.isfinite(leisureConfig.m_TouristAttractionChance) ? math.saturate(leisureConfig.m_TouristAttractionChance) : 0f;
        var settings = Mod.m_Setting;
        float residentPercent = Pick(settings.district_resident_weekday, settings.district_resident_avgday,
            settings.district_resident_saturday, settings.district_resident_sunday);
        float touristPercent = Pick(settings.district_tourist_weekday, settings.district_tourist_avgday,
            settings.district_tourist_saturday, settings.district_tourist_sunday);
		m_PersonalCarSelectData.PreUpdate(this, m_CityConfigurationSystem, m_CarPrefabQuery, Allocator.TempJob, out var jobHandle);
		__query_1191949483_1.TryGetSingleton<LeisureDistrictConfigData>(out var value2);
        // Same update lifetime as the resident chunk list. The world reclaims both together.
        var districtMask = CollectionHelper.CreateNativeArray<int>(1, World.UpdateAllocator.Handle, NativeArrayOptions.ClearMemory);
        var availability = Dependency;
        if (!m_DistrictAvailabilityQuery.IsEmptyIgnoreFilter)
            availability = JobChunkExtensions.Schedule(new DistrictAvailabilityJob {
                Districts = GetComponentTypeHandle<LeisureDistrict>(true),
                Economies = GetComponentTypeHandle<LeisureDistrictEconomy>(true),
                Mask = districtMask
            }, m_DistrictAvailabilityQuery, availability);
		JobHandle jobHandle2 = JobChunkExtensions.ScheduleParallel(new LeisureJob
		{
            availableDistrictMask = districtMask,
            m_HouseholdMembersForMeal = GetComponentLookup<HouseholdMember>(true),
            CitizenScheduleLookup = GetComponentLookup<CitizenSchedule>(true),
            m_SpecialEventDatas = GetComponentLookup<SpecialEventData>(true),
            m_Shopping = GetComponentLookup<Shopper>(true),
            m_ResourceBuyers = GetComponentLookup<ResourceBuyer>(true),
            m_Transforms = GetComponentLookup<Game.Objects.Transform>(true),
            m_SocialLeisureOpportunities = GetComponentLookup<SocialLeisureOpportunity>(true),
            m_LeisureLogQueue = m_LeisureLogQueue.AsParallelWriter(),
            m_LogLeisure = logLeisure,
            m_SocialTripsMacroAvailable = socialTripsConversionChancePercent > 0,
            m_SocialTripsConversionChancePercent = socialTripsConversionChancePercent,
            rtTypeFactors = typeFactors,
            rtTravelFactor = travelFactor,
            touristAttractionChance = attraction,
            residentDistrictChance = LeisureDistrictDemandPolicy.BaseChance(residentPercent, 0f),
            touristDistrictChance = LeisureDistrictDemandPolicy.BaseChance(touristPercent, attraction),
            ticksPerDay = Time2WorkTimeSystem.kTicksPerDay,
            school_start_time = new int3((int)Mod.m_Setting.school_start_time, (int)Mod.m_Setting.high_school_start_time, (int)Mod.m_Setting.univ_start_time),
            school_end_time = new int3((int)Mod.m_Setting.school_end_time, (int)Mod.m_Setting.high_school_end_time, (int)Mod.m_Setting.univ_end_time),
            school_offdayprob = WeekSystem.getSchoolOffDayProb(),
            day = Time2WorkTimeSystem.GetDay(m_SimulationSystem.frameIndex, m_TimeDataQuery.GetSingleton<TimeData>(), Time2WorkTimeSystem.kTicksPerDay),
            avg_time_beverages = Mod.m_Setting.avg_time_beverages,
            avg_time_chemicals = Mod.m_Setting.avg_time_chemicals,
            avg_time_convenienceFood = Mod.m_Setting.avg_time_convenienceFood,
            avg_time_electronics = Mod.m_Setting.avg_time_electronics,
            avg_time_food = Mod.m_Setting.avg_time_food,
            avg_time_media = Mod.m_Setting.avg_time_media,
            avg_time_paper = Mod.m_Setting.avg_time_paper,
            avg_time_plastics = Mod.m_Setting.avg_time_plastics,
            avg_time_meals = Mod.m_Setting.avg_time_meals,
            avg_time_entertainment = Mod.m_Setting.avg_time_entertainment,
			m_EntityType = InternalCompilerInterface.GetEntityTypeHandle(ref __TypeHandle.__Unity_Entities_Entity_TypeHandle, ref base.CheckedStateRef),
			m_LeisureType = InternalCompilerInterface.GetComponentTypeHandle(ref __TypeHandle.__Game_Citizens_Leisure_RW_ComponentTypeHandle, ref base.CheckedStateRef),
			m_HouseholdMemberType = InternalCompilerInterface.GetComponentTypeHandle(ref __TypeHandle.__Game_Citizens_HouseholdMember_RO_ComponentTypeHandle, ref base.CheckedStateRef),
			m_UpdateFrameType = InternalCompilerInterface.GetSharedComponentTypeHandle(ref __TypeHandle.__Game_Simulation_UpdateFrame_SharedComponentTypeHandle, ref base.CheckedStateRef),
			m_TripType = InternalCompilerInterface.GetBufferTypeHandle(ref __TypeHandle.__Game_Citizens_TripNeeded_RW_BufferTypeHandle, ref base.CheckedStateRef),
			m_CreatureDataType = InternalCompilerInterface.GetComponentTypeHandle(ref __TypeHandle.__Game_Prefabs_CreatureData_RO_ComponentTypeHandle, ref base.CheckedStateRef),
			m_ResidentDataType = InternalCompilerInterface.GetComponentTypeHandle(ref __TypeHandle.__Game_Prefabs_ResidentData_RO_ComponentTypeHandle, ref base.CheckedStateRef),
			m_AreaVisitorType = InternalCompilerInterface.GetComponentTypeHandle(ref __TypeHandle.__Game_Citizens_AreaVisitor_RW_ComponentTypeHandle, ref base.CheckedStateRef),
			m_EngagedInActivityType = InternalCompilerInterface.GetComponentTypeHandle(ref __TypeHandle.__Game_Citizens_EngagedInActivity_RO_ComponentTypeHandle, ref base.CheckedStateRef),
			m_PathInfos = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Pathfind_PathInformation_RO_ComponentLookup, ref base.CheckedStateRef),
			m_CurrentBuildings = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_CurrentBuilding_RO_ComponentLookup, ref base.CheckedStateRef),
			m_BuildingData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Buildings_Building_RO_ComponentLookup, ref base.CheckedStateRef),
			m_PropertyRenters = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Buildings_PropertyRenter_RO_ComponentLookup, ref base.CheckedStateRef),
			m_CarKeepers = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_CarKeeper_RO_ComponentLookup, ref base.CheckedStateRef),
			m_BicycleOwners = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_BicycleOwner_RO_ComponentLookup, ref base.CheckedStateRef),
			m_ParkedCarData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Vehicles_ParkedCar_RO_ComponentLookup, ref base.CheckedStateRef),
			m_PersonalCarData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Vehicles_PersonalCar_RO_ComponentLookup, ref base.CheckedStateRef),
			m_Targets = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Common_Target_RO_ComponentLookup, ref base.CheckedStateRef),
			m_PrefabRefs = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_PrefabRef_RO_ComponentLookup, ref base.CheckedStateRef),
			m_LeisureProviderDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_LeisureProviderData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_LeisurePoints = LeisurePointsContext.Create(this, in leisureConfig),
			m_Efficiencies = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Buildings_Efficiency_RO_BufferLookup, ref base.CheckedStateRef),
			m_Owners = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Common_Owner_RO_ComponentLookup, ref base.CheckedStateRef),
			m_Students = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_Student_RO_ComponentLookup, ref base.CheckedStateRef),
			m_Workers = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_Worker_RO_ComponentLookup, ref base.CheckedStateRef),
			m_Households = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_Household_RO_ComponentLookup, ref base.CheckedStateRef),
			m_Resources = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Economy_Resources_RO_BufferLookup, ref base.CheckedStateRef),
			m_CitizenDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_Citizen_RW_ComponentLookup, ref base.CheckedStateRef),
			m_Renters = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Buildings_PropertyRenter_RO_ComponentLookup, ref base.CheckedStateRef),
			m_PrefabCarData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_CarData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_ObjectGeometryData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_ObjectGeometryData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_PrefabHumanData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_HumanData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_Purposes = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_TravelPurpose_RO_ComponentLookup, ref base.CheckedStateRef),
			m_OutsideConnectionDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_OutsideConnectionData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_TouristHouseholds = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_TouristHousehold_RO_ComponentLookup, ref base.CheckedStateRef),
			m_IndustrialProcesses = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_IndustrialProcessData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_ServiceAvailables = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Companies_ServiceAvailable_RO_ComponentLookup, ref base.CheckedStateRef),
			m_PopulationData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_City_Population_RO_ComponentLookup, ref base.CheckedStateRef),
			m_HouseholdCitizens = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Citizens_HouseholdCitizen_RO_BufferLookup, ref base.CheckedStateRef),
			m_CurrentDistrictData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Areas_CurrentDistrict_RO_ComponentLookup, ref base.CheckedStateRef),
			m_DistrictModifiers = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Areas_DistrictModifier_RO_BufferLookup, ref base.CheckedStateRef),
			m_EconomyParameters = m_EconomyParameterQuery.GetSingleton<EconomyParameterData>(),
			m_ServiceUseContext = new LeisureServiceUseContext
			{
				m_WorkProviders = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Companies_WorkProvider_RO_ComponentLookup, ref base.CheckedStateRef),
				m_WorkplaceDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_WorkplaceData_RO_ComponentLookup, ref base.CheckedStateRef),
				m_ProcessDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_IndustrialProcessData_RO_ComponentLookup, ref base.CheckedStateRef),
				m_SpawnableBuildingDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_SpawnableBuildingData_RO_ComponentLookup, ref base.CheckedStateRef),
				m_ResourceDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_ResourceData_RO_ComponentLookup, ref base.CheckedStateRef),
				m_ResourcePrefabs = m_ResourceSystem.GetPrefabs(),
				m_EconomyParameters = m_EconomyParameterQuery.GetSingleton<EconomyParameterData>()
			},
			m_TripPriorityParameters = m_TripPriorityParametersQuery.GetSingleton<TripPriorityParametersData>(),
			m_LeisureConfig = leisureConfig,
			m_LeisureDistrictConfig = value2,
			m_CapacityHardCapMultiplier = __query_1191949483_2.GetSingleton<LeisurePathfindParametersData>().m_CapacityHardCapMultiplier,
			m_LeisureStates = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_LeisureState_RO_ComponentLookup, ref base.CheckedStateRef),
			m_Deleteds = GetComponentLookup<Deleted>(true),
			m_LocationVisitors = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Buildings_LocationVisitor_RO_BufferLookup, ref base.CheckedStateRef),
			m_VisitLocationDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_VisitLocationData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_VisitLocationPerCellDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_VisitLocationPerCellData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_BuildingPrefabDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_BuildingData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_BuildingPropertyDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_BuildingPropertyData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_InstalledUpgrades = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Buildings_InstalledUpgrade_RO_BufferLookup, ref base.CheckedStateRef),
			m_RideVisitors = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Buildings_RideVisitors_RO_BufferLookup, ref base.CheckedStateRef),
			m_AmusementRideDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_AmusementRideData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_RideBuildings = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Buildings_AmusementRideBuilding_RO_ComponentLookup, ref base.CheckedStateRef),
			m_VisitedLeisures = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Citizens_VisitedLeisures_RW_BufferLookup, ref base.CheckedStateRef),
			m_LeisureSearchInfos = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_LeisureSearchInfo_RW_ComponentLookup, ref base.CheckedStateRef),
			m_LeisureSearchResults = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_LeisureSearchResult_RW_ComponentLookup, ref base.CheckedStateRef),
			m_LeisureCandidates = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Citizens_LeisureCandidate_RW_BufferLookup, ref base.CheckedStateRef),
			m_LeisureStayRolls = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Citizens_LeisureStayRoll_RW_BufferLookup, ref base.CheckedStateRef),
			m_CurrentOverlayDistricts = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Areas_CurrentOverlayDistrict_RO_ComponentLookup, ref base.CheckedStateRef),
			m_LeisureDistricts = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Areas_LeisureDistrict_RO_ComponentLookup, ref base.CheckedStateRef),
			m_DistrictProviders = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Areas_LeisureDistrictProvider_RO_BufferLookup, ref base.CheckedStateRef),
			m_Policies = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Policies_Policy_RO_BufferLookup, ref base.CheckedStateRef),
			m_ParkTierDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_ParkTierData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_LeisureAreaVisitorArchetype = m_LeisureAreaVisitorArchetype,
			m_SimulationFrame = m_SimulationSystem.frameIndex,
            m_ArrivalEstimates = GetComponentLookup<LeisureArrivalEstimate>(true),
			m_TimeOfDay = m_TimeSystem.normalizedTime,
			m_UpdateFrameIndex = updateFrameWithInterval,
			m_Weather = value,
			m_Temperature = m_ClimateSystem.temperature,
			m_RandomSeed = RandomSeed.Next(),
			m_PathfindTypes = m_PathfindTypes,
			m_HumanChunks = m_ResidentPrefabQuery.ToArchetypeChunkListAsync(base.World.UpdateAllocator.ToAllocator, out var outJobHandle),
			m_PersonalCarSelectData = m_PersonalCarSelectData,
			m_PathfindQueue = m_PathFindSetupSystem.GetQueue(this, 64).AsParallelWriter(),
			m_CommandBuffer = m_EndFrameBarrier.CreateCommandBuffer().AsParallelWriter(),
			m_MeetingQueue = m_AddMeetingSystem.GetMeetingQueue(out var deps).AsParallelWriter(),
			m_LeisureQueue = m_LeisureQueue.AsParallelWriter(),
			m_AreaVisitorEventQueue = m_AreaVisitorEventSystem.GetEventWriter(out var deps2),
			m_LeisureInflowQueue = m_LeisureContributionSystem.GetInflowWriter(out var deps3),
			m_RequestedLeisureTypes = m_RequestedLeisureTypes,
			m_ResultLeisureTypes = m_ResultLeisureTypes,
			m_SearchOutcomes = m_SearchOutcomes,
			m_SearchTargetAvailability = m_SearchTargetAvailability,
			m_OutsideSearchTargetAvailability = m_OutsideSearchTargetAvailability,
			m_TimeData = m_TimeDataQuery.GetSingleton<TimeData>(),
			m_PopulationEntity = m_PopulationQuery.GetSingletonEntity()
		}, m_LeisureQuery, JobUtils.CombineDependencies(availability, outJobHandle, deps, jobHandle, deps2, deps3));
		m_EndFrameBarrier.AddJobHandleForProducer(jobHandle2);
		m_ResourceSystem.AddPrefabsReader(jobHandle2);
		m_PathFindSetupSystem.AddQueueWriter(jobHandle2);
		m_PersonalCarSelectData.PostUpdate(jobHandle2);
		m_AreaVisitorEventSystem.AddJobHandleForProducer(jobHandle2);
		m_LeisureContributionSystem.AddInflowWriter(jobHandle2);
		m_WriteDeps = JobHandle.CombineDependencies(jobHandle2, m_WriteDeps);
		JobHandle jobHandle3 = IJobExtensions.Schedule(new SpendLeisureJob
		{
			m_ServiceAvailables = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Companies_ServiceAvailable_RW_ComponentLookup, ref base.CheckedStateRef),
			m_Resources = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Economy_Resources_RW_BufferLookup, ref base.CheckedStateRef),
			m_HouseholdMembers = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Citizens_HouseholdMember_RO_ComponentLookup, ref base.CheckedStateRef),
			m_IndustrialProcesses = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_IndustrialProcessData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_Prefabs = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_PrefabRef_RO_ComponentLookup, ref base.CheckedStateRef),
			m_ResourceDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_ResourceData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_ServiceCompanyDatas = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Companies_ServiceCompanyData_RO_ComponentLookup, ref base.CheckedStateRef),
			m_ResourcePrefabs = m_ResourceSystem.GetPrefabs(),
			m_CitizensConsumptionAccumulator = m_CityProductionStatisticSystem.GetCityResourceUsageAccumulator(CityProductionStatisticSystem.CityResourceUsage.Consumer.Citizens, out var deps4),
            m_LeisureQueue = m_LeisureQueue,
            m_LeisureProviderDatas = GetComponentLookup<LeisureProviderData>(true),
            m_LeisureLogQueue = m_LeisureLogQueue.AsParallelWriter(),
            m_LogLeisure = logLeisure
        }, JobHandle.CombineDependencies(jobHandle2, deps4));
		m_ResourceSystem.AddPrefabsReader(jobHandle3);
		m_CityProductionStatisticSystem.AddCityUsageAccumulatorWriter(CityProductionStatisticSystem.CityResourceUsage.Consumer.Citizens, jobHandle3);
        base.Dependency = jobHandle3;
        if (logLeisure) { Dependency.Complete(); DrainLeisureLogs(currentDateTime); }
	}

	public static void AddToTempList(NativeList<LeisureProviderData> tempProviderList, LeisureProviderData providerToAdd)
	{
		for (int i = 0; i < tempProviderList.Length; i++)
		{
			LeisureProviderData value = tempProviderList[i];
			if (value.m_LeisureType == providerToAdd.m_LeisureType && value.m_Resources == providerToAdd.m_Resources)
			{
				value.m_Efficiency += providerToAdd.m_Efficiency;
				tempProviderList[i] = value;
				return;
			}
		}
		tempProviderList.Add(in providerToAdd);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private void __AssignQueries(ref SystemState state)
	{
		EntityQueryBuilder entityQueryBuilder = new EntityQueryBuilder(Allocator.Temp);
		EntityQueryBuilder entityQueryBuilder2 = entityQueryBuilder.WithAll<LeisureConfigData>();
		entityQueryBuilder2 = entityQueryBuilder2.WithOptions(EntityQueryOptions.IncludeSystems);
		__query_1191949483_0 = entityQueryBuilder2.Build(ref state);
		entityQueryBuilder.Reset();
		entityQueryBuilder2 = entityQueryBuilder.WithAll<LeisureDistrictConfigData>();
		entityQueryBuilder2 = entityQueryBuilder2.WithOptions(EntityQueryOptions.IncludeSystems);
		__query_1191949483_1 = entityQueryBuilder2.Build(ref state);
		entityQueryBuilder.Reset();
		entityQueryBuilder2 = entityQueryBuilder.WithAll<LeisurePathfindParametersData>();
		entityQueryBuilder2 = entityQueryBuilder2.WithOptions(EntityQueryOptions.IncludeSystems);
		__query_1191949483_2 = entityQueryBuilder2.Build(ref state);
		entityQueryBuilder.Reset();
		entityQueryBuilder.Dispose();
	}

	protected override void OnCreateForCompiler()
	{
		base.OnCreateForCompiler();
		__AssignQueries(ref base.CheckedStateRef);
		__TypeHandle.__AssignHandles(ref base.CheckedStateRef);
	}

	[Preserve]
	public Time2WorkLeisureSystem()
	{
	}

    private struct LeisureLogEvent
        {
            public LeisureType leisureType;
            public Resource resource;
            public int startedTrips;
            public int completedTrips;
            public int failedTrips;
            public int failedInactive;
            public int failedNoService;
            public int failedNoResources;
            public int mealVisits;
            public int resourceAmount;
            public int cost;
            public int resourceEvents;
            public float durationMinutes;
        }
private struct LeisureHourlyTotals
        {
            public int startedTrips;
            public int completedTrips;
            public int failedTrips;
            public int failedInactive;
            public int failedNoService;
            public int failedNoResources;
            public int mealVisits;
            public int resourceAmount;
            public int cost;
            public int resourceEvents;
            public float durationMinutes;
        }
private void DrainLeisureLogs(DateTime now)
        {
            EnsureLeisureLogHour(now);

            while (this.m_LeisureLogQueue.TryDequeue(out LeisureLogEvent logEvent))
            {
                if (!this.m_LeisureHourlyTotals.TryGetValue(logEvent.leisureType, out LeisureHourlyTotals totals))
                {
                    totals = default;
                }

                totals.startedTrips += logEvent.startedTrips;
                totals.completedTrips += logEvent.completedTrips;
                totals.failedTrips += logEvent.failedTrips;
                totals.failedInactive += logEvent.failedInactive;
                totals.failedNoService += logEvent.failedNoService;
                totals.failedNoResources += logEvent.failedNoResources;
                totals.mealVisits += logEvent.mealVisits;
                totals.resourceAmount += logEvent.resourceAmount;
                totals.cost += logEvent.cost;
                totals.durationMinutes += logEvent.durationMinutes;
                totals.resourceEvents += logEvent.resourceEvents;
                this.m_LeisureHourlyTotals[logEvent.leisureType] = totals;
            }
        }
private void LogLeisureSettingState(bool logLeisure, DateTime now)
        {
            if (this.m_LeisureLogSettingInitialized && this.m_LastLeisureLogEnabled == logLeisure)
                return;

            this.m_LeisureLogSettingInitialized = true;
            this.m_LastLeisureLogEnabled = logLeisure;

            if (logLeisure)
            {
                EnsureLeisureLogHour(now);
                Mod.log.Info($"Leisure diagnostics log enabled at {now:yyyy-MM-dd HH:mm}; first LeisureHourlyLog is written when the in-game hour changes.");
            }
            else
            {
                Mod.log.Info("Leisure diagnostics log disabled.");
            }
        }
private void EnsureLeisureLogHour(DateTime now)
        {
            DateTime currentHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
            if (!this.m_LeisureLogHourInitialized)
            {
                this.m_LeisureLogHourStart = currentHour;
                this.m_LeisureLogHourInitialized = true;
                return;
            }

            if (currentHour != this.m_LeisureLogHourStart)
            {
                FlushLeisureHourlyTotals();
                this.m_LeisureLogHourStart = currentHour;
            }
        }
private void FlushLeisureHourlyTotals()
        {
            if (!this.m_LeisureLogHourInitialized)
                return;

            int totalStartedTrips = 0;
            int totalCompletedTrips = 0;
            int totalFailedTrips = 0;
            int totalFailedInactive = 0;
            int totalFailedNoService = 0;
            int totalFailedNoResources = 0;
            int totalMealVisits = 0;
            int totalResourceAmount = 0;
            int totalCost = 0;
            int totalResourceEvents = 0;
            float totalDuration = 0f;

            foreach (LeisureHourlyTotals totals in this.m_LeisureHourlyTotals.Values)
            {
                totalStartedTrips += totals.startedTrips;
                totalCompletedTrips += totals.completedTrips;
                totalFailedTrips += totals.failedTrips;
                totalFailedInactive += totals.failedInactive;
                totalFailedNoService += totals.failedNoService;
                totalFailedNoResources += totals.failedNoResources;
                totalMealVisits += totals.mealVisits;
                totalResourceAmount += totals.resourceAmount;
                totalCost += totals.cost;
                totalResourceEvents += totals.resourceEvents;
                totalDuration += totals.durationMinutes;
            }

            StringBuilder typeSummary = new StringBuilder();
            foreach (LeisureType leisureType in Enum.GetValues(typeof(LeisureType)))
            {
                if (!this.m_LeisureHourlyTotals.TryGetValue(leisureType, out LeisureHourlyTotals totals) || (totals.startedTrips == 0 && totals.completedTrips == 0 && totals.failedTrips == 0 && totals.resourceEvents == 0))
                    continue;

                if (typeSummary.Length > 0)
                    typeSummary.Append("; ");

                float avgTypeDuration = totals.completedTrips > 0 ? totals.durationMinutes / totals.completedTrips : 0f;
                typeSummary.Append(leisureType);
                typeSummary.Append("(started=");
                typeSummary.Append(totals.startedTrips);
                typeSummary.Append(",completed=");
                typeSummary.Append(totals.completedTrips);
                typeSummary.Append(",failed=");
                typeSummary.Append(totals.failedTrips);
                if (totals.failedInactive > 0)
                {
                    typeSummary.Append(",failedInactive=");
                    typeSummary.Append(totals.failedInactive);
                }
                if (totals.failedNoService > 0)
                {
                    typeSummary.Append(",failedNoService=");
                    typeSummary.Append(totals.failedNoService);
                }
                if (totals.failedNoResources > 0)
                {
                    typeSummary.Append(",failedNoResources=");
                    typeSummary.Append(totals.failedNoResources);
                }
                if (totals.mealVisits > 0)
                {
                    typeSummary.Append(",mealVisits=");
                    typeSummary.Append(totals.mealVisits);
                }
                typeSummary.Append(",amount=");
                typeSummary.Append(totals.resourceAmount);
                typeSummary.Append(",spend=");
                typeSummary.Append(totals.cost);
                typeSummary.Append(",resourceEvents=");
                typeSummary.Append(totals.resourceEvents);
                typeSummary.Append(",avgDuration=");
                typeSummary.Append(FormatLogFloat(avgTypeDuration));
                typeSummary.Append(")");
            }

            float avgDuration = totalCompletedTrips > 0 ? totalDuration / totalCompletedTrips : 0f;
            string types = typeSummary.Length > 0 ? typeSummary.ToString() : "none";

            Mod.log.Info(
                $"LeisureHourlyLog hour={this.m_LeisureLogHourStart:yyyy-MM-dd HH}:00 started={totalStartedTrips} completed={totalCompletedTrips} failed={totalFailedTrips} failedInactive={totalFailedInactive} failedNoService={totalFailedNoService} failedNoResources={totalFailedNoResources} mealVisits={totalMealVisits} amount={totalResourceAmount} spend={totalCost} resourceEvents={totalResourceEvents} avgDurationMinutes={FormatLogFloat(avgDuration)} types={types}");

            this.m_LeisureHourlyTotals.Clear();
        }
private void ClearLeisureLogState()
        {
            while (this.m_LeisureLogQueue.IsCreated && this.m_LeisureLogQueue.TryDequeue(out LeisureLogEvent _))
            {
            }

            this.m_LeisureHourlyTotals.Clear();
            this.m_LeisureLogHourInitialized = false;
        }        private static string FormatLogFloat(float value) => value.ToString("F1", CultureInfo.InvariantCulture);

}

}
