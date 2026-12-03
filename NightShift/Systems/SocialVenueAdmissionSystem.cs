using Colossal.Entities;
using System.Collections.Generic;
using Game;
using Game.Agents;
using Game.Areas;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Companies;
using Game.Economy;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Time2Work.Components;
using Time2Work.Utils;
using Unity.Collections;
using Unity.Entities;

namespace Time2Work.Systems
{
    // Main-thread admission for explicit social outings. The small reservation
    // snapshot scans only social requests/trips, once per simulation frame.
    public partial class SocialVenueAdmissionSystem : GameSystemBase
    {
        private EntityQuery m_SocialTrips;
        private EntityQuery m_PathfindParameters;
        private EntityQuery m_EconomyParameters;
        private SimulationSystem m_Simulation;
        private bool m_HasFrame;
        private uint m_Frame;
        private readonly Dictionary<Entity, int> m_Incoming = new Dictionary<Entity, int>();
        private readonly Dictionary<Entity, Entity> m_ByCitizen = new Dictionary<Entity, Entity>();

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Simulation = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_SocialTrips = GetEntityQuery(new EntityQueryDesc
            {
                Any = new[] { ComponentType.ReadOnly<SocialTripRequest>(), ComponentType.ReadOnly<SocialTripData>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
            });
            m_PathfindParameters = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<LeisurePathfindParametersData>() },
                Options = EntityQueryOptions.IncludeSystems
            });
            m_EconomyParameters = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<EconomyParameterData>() },
                Options = EntityQueryOptions.IncludeSystems
            });
        }

        protected override void OnUpdate() { }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            Clear();
            base.OnGamePreload(purpose, mode);
        }

        private void Clear()
        {
            m_HasFrame = false;
            m_Incoming.Clear();
            m_ByCitizen.Clear();
        }

        public bool IsAvailable(Entity citizen, Entity target, int participants = 1)
            => IsAvailable(citizen, target, participants, Entity.Null);

        public bool IsPairAvailable(Entity first, Entity second, Entity target)
            => first != second && IsAvailable(first, target, 2, second);

        private bool IsAvailable(Entity citizen, Entity target, int participants, Entity companion)
        {
            if (participants < 1 || !Valid(target)) return false;
            // A study group at the student's own school is not a visit to a
            // cafeteria renter in the same building. RT's actor/schedule gate
            // remains responsible for permitting only after-class requests.
            if (IsOwnSchool(citizen, target))
            {
                if (Inactive(target) || OutsideRequiredDistrict(target)) return false;
                if (!EntityManager.HasBuffer<LocationVisitor>(target)) return true;
                return EntityManager.TryGetComponent<PrefabRef>(target, out var schoolPrefab) &&
                    HasAdmissionCapacity(citizen, target, target, schoolPrefab.m_Prefab, participants, companion);
            }
            bool leisure = TryProvider(target, out Entity provider, out Entity prefab);
            if (!leisure && !TryRetailProvider(target, out provider, out prefab)) return false;
            Entity location = LeisureUtils.GetVisitLocation(EntityManager, provider);
            if (!Valid(provider) || !Valid(location)) return false;
            if (leisure && EntityManager.TryGetComponent<LeisureProviderData>(prefab, out var data) &&
                (data.m_LeisureType == LeisureType.Travel || data.m_LeisureType == LeisureType.Amenities)) return false;
            if (EntityManager.HasComponent<Game.Buildings.AmusementRideBuilding>(location) ||
                EntityManager.HasComponent<AmusementRideData>(prefab)) return false;
            if (Inactive(provider) || Inactive(location) || OutsideRequiredDistrict(location)) return false;
            Entity district = Entity.Null;
            if (EntityManager.TryGetComponent<CurrentOverlayDistrict>(provider, out var ownOverlay)) district = ownOverlay.m_District;
            if (district == Entity.Null && EntityManager.TryGetComponent<CurrentOverlayDistrict>(location, out var overlay)) district = overlay.m_District;
            if (district != Entity.Null && EntityManager.HasComponent<LeisureDistrict>(district)) return false;
            if (EntityManager.TryGetComponent<PrefabRef>(location, out var buildingPrefab) &&
                EntityManager.HasComponent<AmusementRideData>(buildingPrefab.m_Prefab)) return false;
            if (EntityManager.TryGetComponent<ServiceAvailable>(provider, out var service))
            {
                if (service.m_ServiceAvailable <= 0) return false;
            }
            if (EntityManager.TryGetComponent<IndustrialProcessData>(prefab, out var process) &&
                process.m_Output.m_Resource != Resource.NoResource &&
                EntityManager.TryGetBuffer(provider, true, out DynamicBuffer<Resources> resources) &&
                EconomyUtils.GetResources(process.m_Output.m_Resource, resources) <= 0) return false;
            // Ordinary retailers may have no native leisure visitor buffer.
            // Preserve companion shopping without fabricating a capacity or
            // converting retail into a leisure service.
            if (!leisure && !EntityManager.HasBuffer<LocationVisitor>(location)) return true;
            return HasAdmissionCapacity(citizen, location, provider, prefab, participants, companion);
        }

        private bool IsOwnSchool(Entity citizen, Entity target)
            => EntityManager.HasComponent<Game.Buildings.School>(target) &&
                EntityManager.TryGetComponent<Game.Citizens.Student>(citizen, out var student) && student.m_School == target;

        private bool HasAdmissionCapacity(Entity citizen, Entity location, Entity provider, Entity prefab, int participants, Entity companion)
        {
            if (!m_PathfindParameters.TryGetSingleton<LeisurePathfindParametersData>(out var parameters) ||
                !m_EconomyParameters.TryGetSingleton<EconomyParameterData>(out var economy)) return false;
            LeisureUtils.GetProviderVisitors(EntityManager, provider, prefab, economy.m_MixedBuildingCompanyRentPercentage,
                out int present, out int capacity);
            EnsureFrame();
            m_Incoming.TryGetValue(location, out int incoming);
            if (m_ByCitizen.TryGetValue(citizen, out var own) && own == location) incoming--;
            if (companion != Entity.Null && m_ByCitizen.TryGetValue(companion, out var other) && other == location) incoming--;
            int additional = participants - (AlreadyAt(citizen, location) ? 1 : 0) -
                (companion != Entity.Null && AlreadyAt(companion, location) ? 1 : 0);
            return SocialVisitPolicy.HasCapacity(present, incoming, additional, capacity, parameters.m_CapacityHardCapMultiplier);
        }

        public void RecordAccepted(Entity citizen, Entity target)
        {
            EnsureFrame();
            if (m_ByCitizen.TryGetValue(citizen, out var previous))
            {
                m_Incoming[previous] = System.Math.Max(0, m_Incoming[previous] - 1);
                m_ByCitizen.Remove(citizen);
            }
            if (target != Entity.Null) AddReservation(citizen, target);
        }

        private void EnsureFrame()
        {
            uint frame = m_Simulation.frameIndex;
            if (m_HasFrame && frame == m_Frame) return;
            m_Incoming.Clear();
            m_ByCitizen.Clear();
            m_Frame = frame;
            m_HasFrame = true;
            using (var citizens = m_SocialTrips.ToEntityArray(Allocator.Temp))
                foreach (Entity citizen in citizens)
                {
                    if (EntityManager.TryGetComponent<SocialTripData>(citizen, out var active))
                    {
                        if (!active.HasArrived && Time2Work.Bridge.SocialTripsBridge.IsVenueVisit(EntityManager,
                            active.targetBuilding, active.hostCitizen, active.tripType))
                            AddReservation(citizen, active.targetBuilding);
                    }
                    else if (EntityManager.TryGetComponent<SocialTripRequest>(citizen, out var request))
                    {
                        if (Time2Work.Bridge.SocialTripsBridge.IsVenueVisit(EntityManager,
                            request.targetBuilding, request.hostCitizen, request.tripType))
                            AddReservation(citizen, request.targetBuilding);
                    }
                }
        }

        private void AddReservation(Entity citizen, Entity target)
        {
            if (!Valid(target) || EntityManager.HasComponent<HealthProblem>(citizen)) return;
            Entity location = LeisureUtils.GetVisitLocation(EntityManager, target);
            if (AlreadyAt(citizen, location) || m_ByCitizen.ContainsKey(citizen)) return;
            m_ByCitizen[citizen] = location;
            m_Incoming.TryGetValue(location, out int count);
            m_Incoming[location] = count + 1;
        }

        private bool AlreadyAt(Entity citizen, Entity location)
            => EntityManager.HasComponent<CurrentVisit>(citizen) && EntityManager.IsComponentEnabled<CurrentVisit>(citizen) &&
                EntityManager.TryGetComponent<CurrentBuilding>(citizen, out var building) && building.m_CurrentBuilding == location;

        private bool TryProvider(Entity target, out Entity provider, out Entity prefab)
        {
            provider = target;
            prefab = Entity.Null;
            if (EntityManager.TryGetComponent<PrefabRef>(target, out var reference) &&
                EntityManager.HasComponent<LeisureProviderData>(reference.m_Prefab))
                prefab = reference.m_Prefab;
            else if (!LeisureUtils.TryGetRenterLeisureProvider(EntityManager, target, out provider, out prefab)) return false;
            return EntityManager.HasComponent<LeisureProviderData>(prefab);
        }

        private bool TryRetailProvider(Entity building, out Entity provider, out Entity prefab)
        {
            provider = Entity.Null;
            prefab = Entity.Null;
            if (!EntityManager.HasComponent<CommercialProperty>(building) ||
                !EntityManager.TryGetComponent<PrefabRef>(building, out var reference) ||
                !EntityManager.TryGetComponent<BuildingPropertyData>(reference.m_Prefab, out var property) ||
                property.m_AllowedSold == Resource.NoResource ||
                !EntityManager.TryGetBuffer(building, true, out DynamicBuffer<Renter> renters)) return false;
            for (int i = 0; i < renters.Length; i++)
            {
                Entity company = renters[i].m_Renter;
                if (!Valid(company) || !EntityManager.HasComponent<CompanyData>(company) ||
                    !EntityManager.TryGetComponent<PropertyRenter>(company, out var rented) || rented.m_Property != building ||
                    !EntityManager.TryGetComponent<PrefabRef>(company, out var companyPrefab) ||
                    !EntityManager.HasComponent<CommercialCompanyData>(companyPrefab.m_Prefab) ||
                    !EntityManager.TryGetComponent<IndustrialProcessData>(companyPrefab.m_Prefab, out var process) ||
                    !SocialVisitPolicy.IsRetailOutputAllowed(true, (ulong)property.m_AllowedSold, (ulong)process.m_Output.m_Resource))
                    continue;
                provider = company;
                prefab = companyPrefab.m_Prefab;
                return true;
            }
            return false;
        }

        private bool Valid(Entity entity)
            => entity != Entity.Null && EntityManager.Exists(entity) && !EntityManager.HasComponent<Deleted>(entity) &&
                !EntityManager.HasComponent<Temp>(entity) && !EntityManager.HasComponent<Destroyed>(entity);

        private bool Inactive(Entity entity)
            => EntityManager.TryGetComponent<Building>(entity, out var building) && BuildingUtils.CheckOption(building, BuildingOption.Inactive);

        private bool OutsideRequiredDistrict(Entity entity)
        {
            // Match the native efficiency-owner walk using main-thread manager
            // accessors, which complete any outstanding buffer writer safely.
            for (int depth = 0; depth < 16 && Valid(entity); depth++)
            {
                if (EntityManager.TryGetBuffer(entity, true, out DynamicBuffer<Efficiency> efficiencies))
                    return OverlayDistrictUtils.IsOutsideRequiredDistrict(efficiencies);
                if (!EntityManager.TryGetComponent<Owner>(entity, out var owner) || owner.m_Owner == entity) return false;
                entity = owner.m_Owner;
            }
            return false;
        }
    }
}
