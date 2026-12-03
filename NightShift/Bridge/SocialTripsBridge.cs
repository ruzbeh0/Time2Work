using Colossal.Entities;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Companies;
using Game.Simulation;
using Game.Tools;
using System;
using System.Reflection;
using Time2Work.Components;
using Time2Work.Systems;
using Time2Work.Utils;
using Unity.Entities;
using Unity.Mathematics;

namespace Time2Work.Bridge
{
    public enum SocialTripTypeBridge
    {
        Unknown = 0,
        VisitFriend = 1,
        VisitFamily = 2,
        BirthdayParty = 3,
        HouseParty = 4,
        Meetup = 5,
        GraduationParty = 6,
        WeddingParty = 7,
        NewBabyCelebration = 8,
        DateNight = 9,
        AfterWorkMeetup = 10,
        HousewarmingParty = 11,
        FirstJobCelebration = 12,
        StudyGroup = 13,
        ShoppingTrip = 14,
        Funeral = 15,
        HospitalVisit = 16,
        SchoolTroubleMeeting = 17,
        PrisonVisit = 18,
        ElectionVote = 19,
        ElectionVictoryParty = 20,
        ElectionBribeMeeting = 21
    }

    public static class SocialTripsBridge
    {
        public const int ApiVersion = 2;
        private static bool s_MacroResolved;
        private static Type s_MacroBridgeType;
        private static MethodInfo s_TryConvertLeisureTrip;
        private static MethodInfo s_NotifySocialTripStarted;
        private delegate int GetLeisureTripConversionChancePercentDelegate();
        private delegate bool TryConvertLeisureTripDelegate(
            Entity citizen,
            Entity originalTarget,
            int originalLeisureType,
            out Entity targetBuilding,
            out Entity hostCitizen,
            out int tripType,
            out float durationMinutes,
            out int priority);

        private delegate void NotifySocialTripStartedDelegate(
            Entity citizen,
            Entity targetBuilding,
            Entity hostCitizen,
            int tripType);

        private static TryConvertLeisureTripDelegate s_TryConvertLeisureTripDelegate;
        private static NotifySocialTripStartedDelegate s_NotifySocialTripStartedDelegate;
        private static GetLeisureTripConversionChancePercentDelegate s_GetLeisureTripConversionChancePercentDelegate;

        public static bool IsAvailable => Mod.m_Setting != null && World.DefaultGameObjectInjectionWorld != null;

        public static bool IsMacroProviderAvailable
        {
            get
            {
                EnsureMacroResolve();
                return s_TryConvertLeisureTrip != null;
            }
        }

        public static int GetApiVersion()
        {
            return ApiVersion;
        }

        public static bool SupportsTripType(int tripType) => SocialTripCompletionPolicy.IsSupportedTripType(tripType);

        // 0 absent, 1 queued, 2 travelling, 3 arrived/dwelling, 4 completed, 5 canceled.
        public static int GetCivicTripStatus(Entity citizen, Entity target, int tripType)
        {
            var world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !RequiresCivicReceipt(tripType)) return 0;
            var em = world.EntityManager;
            if (!em.Exists(citizen)) return 0;
            if (em.TryGetComponent<CivicTripOutcome>(citizen, out var result))
            {
                int status = result.GetStatus(target, tripType);
                if (status != 0) return status;
            }
            if (em.TryGetComponent<SocialTripRequest>(citizen, out var pending) &&
                pending.targetBuilding == target && pending.tripType == tripType) return 1;
            if (em.TryGetComponent<SocialTripData>(citizen, out var active) &&
                active.targetBuilding == target && active.tripType == tripType) return active.HasArrived ? 3 : 2;
            return 0;
        }

        public static bool TryConsumeCivicTripCompletion(Entity citizen, Entity target, int tripType)
        {
            if (GetCivicTripStatus(citizen, target, tripType) != 4) return false;
            World.DefaultGameObjectInjectionWorld.EntityManager.RemoveComponent<CivicTripOutcome>(citizen);
            return true;
        }

        private static bool RequiresCivicReceipt(int tripType)
            => tripType == (int)SocialTripTypeBridge.ElectionVote || tripType == (int)SocialTripTypeBridge.ElectionBribeMeeting;

        internal static void RecordCivicTripOutcome(EntityManager em, Entity citizen, Entity target, int tripType, bool completed)
        {
            if (!RequiresCivicReceipt(tripType)) return;
            var result = new CivicTripOutcome { version = 1, target = target, tripType = tripType, completed = completed };
            if (em.HasComponent<CivicTripOutcome>(citizen)) em.SetComponentData(citizen, result);
            else em.AddComponentData(citizen, result);
        }

        private static void ClearCivicTripOutcome(EntityManager em, Entity citizen, int tripType)
        {
            if (RequiresCivicReceipt(tripType) && em.HasComponent<CivicTripOutcome>(citizen))
                em.RemoveComponent<CivicTripOutcome>(citizen);
        }

        public static int GetLeisureTripConversionChancePercent()
        {
            EnsureMacroResolve();
            if (s_TryConvertLeisureTrip == null)
                return 0;

            if (s_GetLeisureTripConversionChancePercentDelegate == null)
                return 100;

            try
            {
                return math.clamp(s_GetLeisureTripConversionChancePercentDelegate(), 0, 100);
            }
            catch (Exception ex)
            {
                Mod.log.Warn($"SocialTrips macro chance lookup failed: {ex.Message}");
                return 0;
            }
        }

        public static DateTime GetCurrentDateTime()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null)
                return DateTime.UtcNow;

            Time2WorkTimeSystem time2WorkTimeSystem = world.GetExistingSystemManaged<Time2WorkTimeSystem>();
            if (time2WorkTimeSystem != null)
                return time2WorkTimeSystem.GetCurrentDateTime();

            TimeSystem timeSystem = world.GetExistingSystemManaged<TimeSystem>();
            return timeSystem != null ? timeSystem.GetCurrentDateTime() : DateTime.UtcNow;
        }

        public static float GetNormalizedTime()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            return world != null ? GetCurrentTimeOfDay(world) : 0f;
        }

        public static float GetNormalizedDate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null)
                return 0f;

            Time2WorkTimeSystem time2WorkTimeSystem = world.GetExistingSystemManaged<Time2WorkTimeSystem>();
            if (time2WorkTimeSystem != null)
                return time2WorkTimeSystem.normalizedDate;

            TimeSystem timeSystem = world.GetExistingSystemManaged<TimeSystem>();
            return timeSystem != null ? timeSystem.normalizedDate : 0f;
        }

        public static int GetCurrentYear()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null)
                return GetCurrentDateTime().Year;

            Time2WorkTimeSystem time2WorkTimeSystem = world.GetExistingSystemManaged<Time2WorkTimeSystem>();
            if (time2WorkTimeSystem != null)
                return time2WorkTimeSystem.year;

            TimeSystem timeSystem = world.GetExistingSystemManaged<TimeSystem>();
            return timeSystem != null ? timeSystem.year : GetCurrentDateTime().Year;
        }

        public static int GetDaysPerYear()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null)
                return 365;

            Time2WorkTimeSystem time2WorkTimeSystem = world.GetExistingSystemManaged<Time2WorkTimeSystem>();
            if (time2WorkTimeSystem != null)
                return math.max(1, time2WorkTimeSystem.daysPerYear);

            TimeSystem timeSystem = world.GetExistingSystemManaged<TimeSystem>();
            return timeSystem != null ? math.max(1, timeSystem.daysPerYear) : 365;
        }

        public static int GetCurrentDayOfYearIndex()
        {
            int daysPerYear = GetDaysPerYear();
            return math.clamp((int)Math.Floor(math.saturate(GetNormalizedDate()) * daysPerYear), 0, daysPerYear - 1);
        }

        public static int GetCurrentDay()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null)
                return 0;

            SimulationSystem simulationSystem = world.GetExistingSystemManaged<SimulationSystem>();
            if (simulationSystem == null)
                return 0;

            EntityQuery timeDataQuery = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<TimeData>());
            try
            {
                if (timeDataQuery.IsEmptyIgnoreFilter)
                    return 0;

                int ticksPerDay = Time2WorkTimeSystem.kTicksPerDay > 0
                    ? Time2WorkTimeSystem.kTicksPerDay
                    : TimeSystem.kTicksPerDay;
                return Time2WorkTimeSystem.GetDay(simulationSystem.frameIndex, timeDataQuery.GetSingleton<TimeData>(), ticksPerDay);
            }
            finally
            {
                timeDataQuery.Dispose();
            }
        }

        public static bool CanRequestSocialTrip(Entity citizen, Entity targetBuilding)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null)
                return false;

            EntityManager entityManager = world.EntityManager;
            return entityManager.Exists(citizen) &&
                   entityManager.Exists(targetBuilding) &&
                   entityManager.HasComponent<Citizen>(citizen) &&
                   entityManager.HasComponent<Building>(targetBuilding) &&
                   !entityManager.HasComponent<Deleted>(targetBuilding) &&
                   !entityManager.HasComponent<Temp>(targetBuilding) &&
                   !entityManager.HasComponent<Destroyed>(targetBuilding) &&
                   entityManager.HasBuffer<TripNeeded>(citizen) &&
                   entityManager.HasComponent<CurrentBuilding>(citizen) &&
                   !entityManager.HasComponent<Deleted>(citizen) &&
                   !entityManager.HasComponent<Temp>(citizen) &&
                   !entityManager.HasComponent<HealthProblem>(citizen) &&
                   !entityManager.HasComponent<EngagedInActivity>(citizen) &&
                   !(entityManager.HasComponent<AreaVisitor>(citizen) && entityManager.IsComponentEnabled<AreaVisitor>(citizen)) &&
                   entityManager.GetBuffer<TripNeeded>(citizen).Length == 0 &&
                   IsCitizenOutsideWorkHours(citizen) &&
                   !entityManager.HasComponent<TravelPurpose>(citizen) &&
                   !entityManager.HasComponent<SocialTripData>(citizen);
        }

        public static bool IsSocialVenueAvailable(Entity citizen, Entity targetBuilding)
            => IsSocialVenueAvailable(citizen, targetBuilding, 1);

        public static bool IsSocialVenueAvailable(Entity citizen, Entity targetBuilding, int participants)
        {
            var world = World.DefaultGameObjectInjectionWorld;
            var admission = world?.GetExistingSystemManaged<SocialVenueAdmissionSystem>();
            return Mod.m_Setting != null && admission != null && admission.IsAvailable(citizen, targetBuilding, participants);
        }

        internal static bool IsVenueVisit(EntityManager entities, Entity target, Entity host, int tripType)
        {
            // A residential floor in a mixed-use building is not the cafe below
            // it. Care visits also do not consume that cafe's visitor capacity.
            bool hostResidence = host != Entity.Null && entities.Exists(host) &&
                entities.TryGetComponent<HouseholdMember>(host, out var member) &&
                entities.Exists(member.m_Household) &&
                entities.TryGetComponent<PropertyRenter>(member.m_Household, out var home) && home.m_Property == target;
            return SocialTripCompletionPolicy.UsesVenueCapacity(tripType, hostResidence,
                entities.HasComponent<AdminBuilding>(target));
        }

        public static bool IsCitizenOutsideWorkHours(Entity citizen)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null)
                return false;

            EntityManager entityManager = world.EntityManager;
            if (!entityManager.Exists(citizen) ||
                !entityManager.HasComponent<Citizen>(citizen) ||
                entityManager.HasComponent<Deleted>(citizen) ||
                entityManager.HasComponent<Temp>(citizen))
            {
                return false;
            }

            if (entityManager.HasComponent<TravelPurpose>(citizen))
            {
                Purpose purpose = entityManager.GetComponentData<TravelPurpose>(citizen).m_Purpose;
                if (purpose == Purpose.GoingToWork || purpose == Purpose.Working ||
                    purpose == Purpose.GoingToSchool || purpose == Purpose.Studying || purpose == Purpose.Sleeping)
                    return false;
            }

            if (!entityManager.HasComponent<Worker>(citizen) && !entityManager.HasComponent<Game.Citizens.Student>(citizen))
                return true;

            float timeOfDay = GetCurrentTimeOfDay(world);
            if (entityManager.HasComponent<CitizenSchedule>(citizen))
            {
                CitizenSchedule schedule = entityManager.GetComponentData<CitizenSchedule>(citizen);
                return SocialTripCompletionPolicy.IsFreeScheduledTime(timeOfDay, schedule.go_to_work, schedule.end_work,
                    schedule.start_lunch, schedule.end_lunch, schedule.dayoff,
                    entityManager.HasComponent<Worker>(citizen) && !entityManager.HasComponent<Game.Citizens.Student>(citizen));
            }

            // A student's timetable is owned by RT's schedule system. Wait for
            // it rather than inventing free time from a worker shift fallback.
            if (entityManager.HasComponent<Game.Citizens.Student>(citizen)) return false;
            Worker worker = entityManager.GetComponentData<Worker>(citizen);
            switch (worker.m_Shift)
            {
                case Workshift.Evening:
                    return !IsInTimeRange(timeOfDay, 14f / 24f, 22f / 24f);
                case Workshift.Night:
                    return !IsInTimeRange(timeOfDay, 22f / 24f, 6f / 24f);
                default:
                    return !IsInTimeRange(timeOfDay, 8f / 24f, 17f / 24f);
            }
        }

        public static bool RequestSocialTrip(
            Entity citizen,
            Entity targetBuilding,
            Entity hostCitizen,
            int tripType,
            float durationMinutes,
            int priority)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null)
                return false;

            EntityManager entityManager = world.EntityManager;
            if (!CanRequestSocialTrip(citizen, targetBuilding) || !math.isfinite(durationMinutes) || !SupportsTripType(tripType) ||
                (tripType == (int)SocialTripTypeBridge.ElectionBribeMeeting &&
                    (hostCitizen == citizen || !CanRequestSocialTrip(hostCitizen, targetBuilding))) ||
                (IsVenueVisit(entityManager, targetBuilding, hostCitizen, tripType) && !IsSocialVenueAvailable(citizen, targetBuilding)) ||
                !entityManager.Exists(citizen) ||
                !entityManager.Exists(targetBuilding) ||
                !entityManager.HasComponent<Citizen>(citizen) ||
                !entityManager.HasComponent<Building>(targetBuilding) ||
                !entityManager.HasBuffer<TripNeeded>(citizen) ||
                !entityManager.HasComponent<CurrentBuilding>(citizen) ||
                entityManager.HasComponent<TravelPurpose>(citizen) ||
                entityManager.HasComponent<SocialTripData>(citizen))
            {
                return false;
            }

            if (IsHomeVisitTrip(tripType) &&
                !IsHostAvailableAtHome(entityManager, hostCitizen, targetBuilding))
            {
                return false;
            }

            float duration = SocialTripCompletionPolicy.NormalizeDuration(durationMinutes);
            uint frame = 0;
            SimulationSystem simulationSystem = world.GetExistingSystemManaged<SimulationSystem>();
            if (simulationSystem != null)
            {
                frame = simulationSystem.frameIndex;
            }

            SocialTripRequest request = new SocialTripRequest()
            {
                version = 1,
                targetBuilding = targetBuilding,
                hostCitizen = hostCitizen,
                tripType = tripType,
                duration = duration,
                priority = priority,
                requestedFrame = frame
            };

            if (entityManager.HasComponent<SocialTripRequest>(citizen))
            {
                SocialTripRequest existing = entityManager.GetComponentData<SocialTripRequest>(citizen);
                if (existing.priority > priority)
                    return false;

                ClearCivicTripOutcome(entityManager, citizen, tripType);
                entityManager.SetComponentData(citizen, request);
            }
            else
            {
                ClearCivicTripOutcome(entityManager, citizen, tripType);
                entityManager.AddComponentData(citizen, request);
            }

            world.GetExistingSystemManaged<SocialVenueAdmissionSystem>().RecordAccepted(citizen,
                IsVenueVisit(entityManager, targetBuilding, hostCitizen, tripType) ? targetBuilding : Entity.Null);
            return true;
        }

        // Paired political meetings reserve both people before either request is
        // committed. An unavailable partner or a full venue never leaves one actor
        // travelling alone after Elections' second request fails.
        public static bool RequestElectionBribeMeetingPair(Entity first, Entity second, Entity targetBuilding,
            float durationMinutes, int priority)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || first == second || !math.isfinite(durationMinutes) ||
                !CanRequestSocialTrip(first, targetBuilding) || !CanRequestSocialTrip(second, targetBuilding)) return false;
            var admission = world.GetExistingSystemManaged<SocialVenueAdmissionSystem>();
            if (admission == null || !admission.IsPairAvailable(first, second, targetBuilding)) return false;
            EntityManager em = world.EntityManager;
            if ((em.TryGetComponent<SocialTripRequest>(first, out var firstPrevious) && firstPrevious.priority > priority) ||
                (em.TryGetComponent<SocialTripRequest>(second, out var secondPrevious) && secondPrevious.priority > priority)) return false;
            uint frame = world.GetExistingSystemManaged<SimulationSystem>()?.frameIndex ?? 0;
            var firstRequest = new SocialTripRequest { version = 1, targetBuilding = targetBuilding,
                hostCitizen = second, tripType = (int)SocialTripTypeBridge.ElectionBribeMeeting,
                duration = SocialTripCompletionPolicy.NormalizeDuration(durationMinutes), priority = priority, requestedFrame = frame };
            var secondRequest = firstRequest;
            secondRequest.hostCitizen = first;
            ClearCivicTripOutcome(em, first, firstRequest.tripType);
            ClearCivicTripOutcome(em, second, secondRequest.tripType);
            if (em.HasComponent<SocialTripRequest>(first)) em.SetComponentData(first, firstRequest);
            else em.AddComponentData(first, firstRequest);
            if (em.HasComponent<SocialTripRequest>(second)) em.SetComponentData(second, secondRequest);
            else em.AddComponentData(second, secondRequest);
            admission.RecordAccepted(first, targetBuilding);
            admission.RecordAccepted(second, targetBuilding);
            return true;
        }

        private static bool IsHomeVisitTrip(int tripType)
        {
            return tripType == (int)SocialTripTypeBridge.VisitFriend ||
                   tripType == (int)SocialTripTypeBridge.VisitFamily;
        }

        private static bool IsHostAvailableAtHome(EntityManager entityManager, Entity hostCitizen, Entity targetBuilding)
        {
            if (hostCitizen == Entity.Null ||
                !entityManager.Exists(hostCitizen) ||
                !entityManager.HasComponent<Citizen>(hostCitizen) ||
                !entityManager.HasComponent<HouseholdMember>(hostCitizen) ||
                !entityManager.HasComponent<CurrentBuilding>(hostCitizen) ||
                !entityManager.HasBuffer<TripNeeded>(hostCitizen) ||
                entityManager.HasComponent<TravelPurpose>(hostCitizen) ||
                entityManager.HasComponent<SocialTripData>(hostCitizen) ||
                entityManager.HasComponent<Deleted>(hostCitizen) ||
                entityManager.HasComponent<Temp>(hostCitizen) ||
                entityManager.HasComponent<HealthProblem>(hostCitizen))
            {
                return false;
            }

            if (!IsCitizenOutsideWorkHours(hostCitizen) || entityManager.HasComponent<EngagedInActivity>(hostCitizen))
                return false;

            CurrentBuilding currentBuilding = entityManager.GetComponentData<CurrentBuilding>(hostCitizen);
            if (currentBuilding.m_CurrentBuilding != targetBuilding)
                return false;

            Entity household = entityManager.GetComponentData<HouseholdMember>(hostCitizen).m_Household;
            if (household == Entity.Null ||
                !entityManager.Exists(household) ||
                !entityManager.HasComponent<PropertyRenter>(household))
            {
                return false;
            }

            return entityManager.GetComponentData<PropertyRenter>(household).m_Property == targetBuilding;
        }

        public static bool TryConvertLeisureTrip(
            Entity citizen,
            Entity originalTarget,
            int originalLeisureType,
            out Entity targetBuilding,
            out Entity hostCitizen,
            out int tripType,
            out float durationMinutes,
            out int priority)
        {
            targetBuilding = Entity.Null;
            hostCitizen = Entity.Null;
            tripType = (int)SocialTripTypeBridge.Unknown;
            durationMinutes = 0f;
            priority = 0;

            EnsureMacroResolve();
            if (s_TryConvertLeisureTrip == null)
                return false;

            try
            {
                bool converted;
                if (s_TryConvertLeisureTripDelegate != null)
                {
                    converted = s_TryConvertLeisureTripDelegate(
                        citizen,
                        originalTarget,
                        originalLeisureType,
                        out targetBuilding,
                        out hostCitizen,
                        out tripType,
                        out durationMinutes,
                        out priority);
                }
                else
                {
                    object[] args =
                    {
                        citizen,
                        originalTarget,
                        originalLeisureType,
                        targetBuilding,
                        hostCitizen,
                        tripType,
                        durationMinutes,
                        priority
                    };

                    converted = (bool)s_TryConvertLeisureTrip.Invoke(null, args);
                    targetBuilding = (Entity)args[3];
                    hostCitizen = (Entity)args[4];
                    tripType = (int)args[5];
                    durationMinutes = (float)args[6];
                    priority = (int)args[7];
                }

                if (!converted)
                    return false;

                return true;
            }
            catch (Exception ex)
            {
                Mod.log.Warn($"SocialTrips macro conversion failed: {ex.Message}");
                return false;
            }
        }

        public static void NotifySocialTripStarted(
            Entity citizen,
            Entity targetBuilding,
            Entity hostCitizen,
            int tripType)
        {
            if (tripType > (int)SocialTripTypeBridge.ElectionVote) return;
            EnsureMacroResolve();
            if (s_NotifySocialTripStarted == null)
                return;

            try
            {
                if (s_NotifySocialTripStartedDelegate != null)
                {
                    s_NotifySocialTripStartedDelegate(citizen, targetBuilding, hostCitizen, tripType);
                }
                else
                {
                    s_NotifySocialTripStarted.Invoke(null, new object[] { citizen, targetBuilding, hostCitizen, tripType });
                }
            }
            catch (Exception ex)
            {
                Mod.log.Warn($"SocialTrips macro notification failed: {ex.Message}");
            }
        }

        private static TDelegate CreateBridgeDelegate<TDelegate>(MethodInfo method)
            where TDelegate : class
        {
            if (method == null)
                return null;

            try
            {
                return Delegate.CreateDelegate(typeof(TDelegate), method) as TDelegate;
            }
            catch
            {
                return null;
            }
        }

        private static void EnsureMacroResolve()
        {
            if (s_MacroResolved && s_TryConvertLeisureTrip != null)
                return;

            s_MacroResolved = true;
            s_MacroBridgeType = Type.GetType("SocialTrips.Bridge.SocialTripsMacroBridge, SocialTrips") ??
                                FindType("SocialTrips.Bridge.SocialTripsMacroBridge");

            if (s_MacroBridgeType == null)
            {
                s_MacroResolved = false;
                return;
            }

            s_TryConvertLeisureTrip = s_MacroBridgeType.GetMethod(
                "TryConvertPreRolledLeisureTrip",
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[]
                {
                    typeof(Entity),
                    typeof(Entity),
                    typeof(int),
                    typeof(Entity).MakeByRefType(),
                    typeof(Entity).MakeByRefType(),
                    typeof(int).MakeByRefType(),
                    typeof(float).MakeByRefType(),
                    typeof(int).MakeByRefType()
                },
                null);

            if (s_TryConvertLeisureTrip == null)
            {
                s_TryConvertLeisureTrip = s_MacroBridgeType.GetMethod(
                    "TryConvertLeisureTrip",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[]
                    {
                        typeof(Entity),
                        typeof(Entity),
                        typeof(int),
                        typeof(Entity).MakeByRefType(),
                        typeof(Entity).MakeByRefType(),
                        typeof(int).MakeByRefType(),
                        typeof(float).MakeByRefType(),
                        typeof(int).MakeByRefType()
                    },
                    null);
            }

            s_NotifySocialTripStarted = s_MacroBridgeType.GetMethod(
                "NotifySocialTripStarted",
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[]
                {
                    typeof(Entity),
                    typeof(Entity),
                    typeof(Entity),
                    typeof(int)
                },
                null);

            MethodInfo getLeisureTripConversionChancePercent = s_MacroBridgeType.GetMethod(
                "GetLeisureTripConversionChancePercent",
                BindingFlags.Public | BindingFlags.Static,
                null,
                Type.EmptyTypes,
                null);

            s_TryConvertLeisureTripDelegate = CreateBridgeDelegate<TryConvertLeisureTripDelegate>(s_TryConvertLeisureTrip);
            s_NotifySocialTripStartedDelegate = CreateBridgeDelegate<NotifySocialTripStartedDelegate>(s_NotifySocialTripStarted);
            s_GetLeisureTripConversionChancePercentDelegate =
                CreateBridgeDelegate<GetLeisureTripConversionChancePercentDelegate>(getLeisureTripConversionChancePercent);

            if (s_TryConvertLeisureTrip == null)
                s_MacroResolved = false;
        }

        private static Type FindType(string fullName)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Type type = assembly.GetType(fullName, throwOnError: false);
                    if (type != null)
                        return type;
                }
                catch
                {
                }
            }

            return null;
        }

        private static float GetCurrentTimeOfDay(World world)
        {
            Time2WorkTimeSystem time2WorkTimeSystem = world.GetExistingSystemManaged<Time2WorkTimeSystem>();
            if (time2WorkTimeSystem != null)
                return time2WorkTimeSystem.normalizedTime;

            TimeSystem timeSystem = world.GetExistingSystemManaged<TimeSystem>();
            return timeSystem != null ? timeSystem.normalizedTime : 0f;
        }

        private static bool IsInTimeRange(float timeOfDay, float start, float end)
        {
            timeOfDay = math.frac(timeOfDay);
            start = math.frac(start);
            end = math.frac(end);

            return start >= end
                ? timeOfDay >= start || timeOfDay <= end
                : timeOfDay >= start && timeOfDay <= end;
        }
    }
}
