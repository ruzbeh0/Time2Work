using Game;
using Colossal.Serialization.Entities;
using Game.Areas;
using Game.Buildings;
using Game.Citizens;
using Game.City;
using Game.Common;
using Game.Notifications;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Time2Work.Components;
using Time2Work.Utils;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace Time2Work.Systems
{
    // Replaces the 1.7 VisitLocationNotificationSystem in its simulation slot.
    // Keep the native arrival checks and crowd smoothing at their original cadence.
    [DisableAutoCreation]
    public partial class VisitorWarningSystem : GameSystemBase, IDefaultSerializable
    {
        private const int ChecksPerSample = 8;
        private EntityQuery locations, parameters, timeData;
        private IconCommandSystem icons;
        private TimeSystem clock;
        private SimulationSystem simulation;
        private int checks;
        // The game saves each location's counter. Save its unit once per city.
        private int sampledDayTicks;

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter =>
            writer.Write(sampledDayTicks);

        public void Deserialize<TReader>(TReader reader) where TReader : IReader =>
            reader.Read(out sampledDayTicks);

        public void SetDefaults(Context context) => sampledDayTicks = 0;

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            checks = 0;
            sampledDayTicks = 0;
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase) =>
            TimeSystem.kTicksPerDay / (VisitLocationNotificationSystem.kUpdatesPerDay * ChecksPerSample);

        protected override void OnCreate()
        {
            base.OnCreate();
            icons = World.GetOrCreateSystemManaged<IconCommandSystem>();
            clock = World.GetOrCreateSystemManaged<TimeSystem>();
            simulation = World.GetOrCreateSystemManaged<SimulationSystem>();
            locations = GetEntityQuery(ComponentType.ReadWrite<VisitorNotifications>(),
                ComponentType.ReadOnly<LocationVisitor>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<UnderConstruction>(), ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
            parameters = GetEntityQuery(ComponentType.ReadOnly<VisitorNotificationParameterData>());
            timeData = GetEntityQuery(ComponentType.ReadOnly<TimeData>());
            RequireForUpdate(locations);
            RequireForUpdate(parameters);
        }

        protected override void OnUpdate()
        {
            var config = parameters.GetSingleton<VisitorNotificationParameterData>();
            JobHandle handle;
            if (++checks < ChecksPerSample)
            {
                handle = new ArrivalJob
                {
                    Entities = GetEntityTypeHandle(),
                    Visitors = GetBufferTypeHandle<LocationVisitor>(true),
                    Notifications = GetComponentTypeHandle<VisitorNotifications>(false),
                    Riders = GetBufferLookup<RideVisitors>(true),
                    NoVisitors = config.m_NoVisitorsNotificationPrefab,
                    Icons = icons.CreateCommandBuffer()
                }.ScheduleParallel(locations, Dependency);
            }
            else
            {
                checks = 0;
                float time = clock.normalizedTime;
                float hour = time * 24f;
                float start = config.m_ActiveHoursStart, end = config.m_ActiveHoursEnd;
                int ticks = Time2WorkTimeSystem.kTicksPerDay;
                if (ticks <= 0) ticks = sampledDayTicks > 0 ? sampledDayTicks : TimeSystem.kTicksPerDay;
                handle = new SampleJob
                {
                    Entities = GetEntityTypeHandle(),
                    Visitors = GetBufferTypeHandle<LocationVisitor>(true),
                    Notifications = GetComponentTypeHandle<VisitorNotifications>(false),
                    Riders = GetBufferLookup<RideVisitors>(true),
                    Prefabs = GetComponentTypeHandle<PrefabRef>(true),
                    DestroyedType = GetComponentTypeHandle<Destroyed>(true),
                    AbandonedType = GetComponentTypeHandle<Abandoned>(true),
                    ParkRoots = GetComponentTypeHandle<ParkVisitorCounter>(true),
                    PublicServices = GetComponentTypeHandle<CityServiceUpkeep>(true),
                    PrefabRefs = GetComponentLookup<PrefabRef>(true),
                    Upgrades = GetBufferLookup<InstalledUpgrade>(true),
                    Locations = GetComponentLookup<VisitLocationData>(true),
                    Rides = GetComponentLookup<AmusementRideData>(true),
                    Buildings = GetComponentLookup<Building>(true),
                    Efficiencies = GetBufferLookup<Efficiency>(true),
                    Electricity = GetComponentLookup<ElectricityConsumer>(true),
                    Renters = GetComponentLookup<PropertyRenter>(true),
                    Owners = GetComponentLookup<Owner>(true),
                    Overlays = GetComponentLookup<CurrentOverlayDistrict>(true),
                    Economies = GetComponentLookup<LeisureDistrictEconomy>(true),
                    Districts = GetComponentLookup<LeisureDistrict>(true),
                    Providers = GetComponentLookup<LeisureProviderData>(true),
                    Events = GetComponentLookup<SpecialEventData>(true),
                    Config = config,
                    PreviousTicks = sampledDayTicks,
                    CurrentTicks = ticks,
                    Policy = new VisitorWarningPolicy(config.m_NoVisitorsDelayDays,
                        (float)ticks / TimeSystem.kTicksPerDay,
                        VisitLocationNotificationSystem.kUpdatesPerDay),
                    Active = end >= start ? hour >= start && hour < end : hour >= start || hour < end,
                    Day = timeData.TryGetSingleton<TimeData>(out var data)
                        ? Time2WorkTimeSystem.GetDay(simulation.frameIndex, data, ticks) : 0,
                    Time = time,
                    Icons = icons.CreateCommandBuffer()
                }.ScheduleParallel(locations, Dependency);
                sampledDayTicks = ticks;
            }
            icons.AddCommandBufferWriter(handle);
            Dependency = handle;
        }

        private static void SetEmpty(Entity entity, ref VisitorNotifications state, bool empty,
            Entity prefab, ref IconCommandBuffer icons)
        {
            if (((state.m_Flags & VisitorNotificationFlags.NoVisitors) != 0) == empty) return;
            if (empty)
            {
                icons.Add(entity, prefab);
                state.m_Flags |= VisitorNotificationFlags.NoVisitors;
            }
            else
            {
                icons.Remove(entity, prefab);
                state.m_Flags &= ~VisitorNotificationFlags.NoVisitors;
            }
        }

        [BurstCompile]
        private struct ArrivalJob : IJobChunk
        {
            [ReadOnly] public EntityTypeHandle Entities;
            [ReadOnly] public BufferTypeHandle<LocationVisitor> Visitors;
            public ComponentTypeHandle<VisitorNotifications> Notifications;
            [ReadOnly] public BufferLookup<RideVisitors> Riders;
            public Entity NoVisitors;
            public IconCommandBuffer Icons;

            public void Execute(in ArchetypeChunk chunk, int index, bool useEnabledMask, in v128 mask)
            {
                var entities = chunk.GetNativeArray(Entities);
                var states = chunk.GetNativeArray(ref Notifications);
                var visitors = chunk.GetBufferAccessor(ref Visitors);
                for (int i = 0; i < chunk.Count; i++)
                {
                    var state = states[i];
                    bool warned = (state.m_Flags & VisitorNotificationFlags.NoVisitors) != 0;
                    if (!VisitorArrivalPolicy.NeedsCheck(state.m_EmptyCounter, warned)) continue;
                    int present = LeisureUtils.CountPresent(entities[i], visitors[i], ref Riders);
                    if (!VisitorArrivalPolicy.ResetOnArrival(ref state.m_EmptyCounter, present)) continue;
                    SetEmpty(entities[i], ref state, false, NoVisitors, ref Icons);
                    states[i] = state;
                }
            }
        }

        [BurstCompile]
        private struct SampleJob : IJobChunk
        {
            [ReadOnly] public EntityTypeHandle Entities;
            [ReadOnly] public BufferTypeHandle<LocationVisitor> Visitors;
            public ComponentTypeHandle<VisitorNotifications> Notifications;
            [ReadOnly] public BufferLookup<RideVisitors> Riders;
            [ReadOnly] public ComponentTypeHandle<PrefabRef> Prefabs;
            [ReadOnly] public ComponentTypeHandle<Destroyed> DestroyedType;
            [ReadOnly] public ComponentTypeHandle<Abandoned> AbandonedType;
            [ReadOnly] public ComponentTypeHandle<ParkVisitorCounter> ParkRoots;
            [ReadOnly] public ComponentTypeHandle<CityServiceUpkeep> PublicServices;
            [ReadOnly] public ComponentLookup<PrefabRef> PrefabRefs;
            [ReadOnly] public BufferLookup<InstalledUpgrade> Upgrades;
            [ReadOnly] public ComponentLookup<VisitLocationData> Locations;
            [ReadOnly] public ComponentLookup<AmusementRideData> Rides;
            [ReadOnly] public ComponentLookup<Building> Buildings;
            [ReadOnly] public BufferLookup<Efficiency> Efficiencies;
            [ReadOnly] public ComponentLookup<ElectricityConsumer> Electricity;
            [ReadOnly] public ComponentLookup<PropertyRenter> Renters;
            [ReadOnly] public ComponentLookup<Owner> Owners;
            [ReadOnly] public ComponentLookup<CurrentOverlayDistrict> Overlays;
            [ReadOnly] public ComponentLookup<LeisureDistrictEconomy> Economies;
            [ReadOnly] public ComponentLookup<LeisureDistrict> Districts;
            [ReadOnly] public ComponentLookup<LeisureProviderData> Providers;
            [ReadOnly] public ComponentLookup<SpecialEventData> Events;
            public VisitorNotificationParameterData Config;
            public VisitorWarningPolicy Policy;
            public int PreviousTicks, CurrentTicks;
            public bool Active;
            public int Day;
            public float Time;
            public IconCommandBuffer Icons;

            public void Execute(in ArchetypeChunk chunk, int index, bool useEnabledMask, in v128 mask)
            {
                var entities = chunk.GetNativeArray(Entities);
                var prefabs = chunk.GetNativeArray(ref Prefabs);
                var states = chunk.GetNativeArray(ref Notifications);
                var visitors = chunk.GetBufferAccessor(ref Visitors);
                bool inactive = chunk.Has(ref DestroyedType) || chunk.Has(ref AbandonedType);
                bool park = chunk.Has(ref ParkRoots) && chunk.Has(ref PublicServices);
                var context = new AmusementRideOperationContext
                {
                    m_BuildingLookup = Buildings, m_EfficiencyLookup = Efficiencies,
                    m_ElectricityConsumerLookup = Electricity, m_PropertyRenterLookup = Renters,
                    m_OwnerLookup = Owners
                };
                for (int i = 0; i < chunk.Count; i++)
                {
                    Entity e = entities[i], prefab = prefabs[i].m_Prefab;
                    var state = states[i];
                    Entity district = AreaUtils.GetOverlayDistrict(e, ref Overlays, ref Renters).m_District;
                    if (inactive || AmusementRideOperationUtils.IsOutOfOrder(e, ref context) ||
                        (Economies.TryGetComponent(district, out var economy) && !economy.parkOpen))
                    {
                        SetEmpty(e, ref state, false, Config.m_NoVisitorsNotificationPrefab, ref Icons);
                        if ((state.m_Flags & VisitorNotificationFlags.Crowded) != 0)
                            Icons.Remove(e, Config.m_CrowdedNotificationPrefab);
                        states[i] = default;
                        continue;
                    }
                    int present = LeisureUtils.CountPresent(e, visitors[i], ref Riders);
                    bool known = LeisureUtils.TryGetProviderCapacity(e, prefab, ref PrefabRefs,
                        ref Upgrades, ref Locations, ref Rides, out int capacity);
                    bool ordinary = park && capacity <= 50 && !Districts.HasComponent(district)
                        && !Rides.HasComponent(prefab) && !Renters.HasComponent(e)
                        && Providers.TryGetComponent(prefab, out var provider)
                        && provider.m_LeisureType == Game.Agents.LeisureType.CityPark;
                    if (PreviousTicks != CurrentTicks)
                        state.m_EmptyCounter = VisitorWarningPolicy.Rescale(state.m_EmptyCounter, PreviousTicks, CurrentTicks,
                            (state.m_Flags & VisitorNotificationFlags.NoVisitors) != 0);
                    short delay = Policy.Delay(ordinary, capacity);
                    bool empty;
                    if (delay != Policy.Normal && Events.TryGetComponent(e, out var ev) &&
                        SpecialEventAttendancePolicy.IsActive(in ev, Day, Time))
                    {
                        empty = Policy.UpdateDuringEvent(ref state.m_EmptyCounter, delay, present, Active,
                            ev.start_time, Day - ev.day + Time, Config.m_ActiveHoursStart, Config.m_ActiveHoursEnd);
                    }
                    else
                        empty = VisitorWarningPolicy.Update(ref state.m_EmptyCounter, delay, present, Active);
                    SetEmpty(e, ref state, empty, Config.m_NoVisitorsNotificationPrefab, ref Icons);
                    if (known) UpdateCrowding(e, ref state, (float)present / capacity);
                    states[i] = state;
                }
            }

            private void UpdateCrowding(Entity e, ref VisitorNotifications state, float occupancy)
            {
                float average = math.lerp(state.m_CrowdedOccupancy / 100f, occupancy, Config.m_OccupancySmoothing);
                state.m_CrowdedOccupancy = (short)math.clamp((int)math.round(average * 100f), 0, short.MaxValue);
                if ((state.m_Flags & VisitorNotificationFlags.Crowded) != 0)
                {
                    if (average >= Config.m_CrowdedClearLimit) return;
                    Icons.Remove(e, Config.m_CrowdedNotificationPrefab);
                    state.m_Flags &= ~VisitorNotificationFlags.Crowded;
                }
                else if (average >= Config.m_CrowdedLimit)
                {
                    Icons.Add(e, Config.m_CrowdedNotificationPrefab, IconPriority.Problem);
                    state.m_Flags |= VisitorNotificationFlags.Crowded;
                }
            }
        }
    }
}
