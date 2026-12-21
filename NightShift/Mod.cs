using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Colossal.PSI.Environment;
using Colossal.UI;
using Game;
using Game.Modding;
using Game.SceneFlow;
using Game.Serialization;
using Game.Settings;
using Game.Simulation;
using Game.UI.InGame;
using HarmonyLib;
using System;
using System.IO;
using System.Linq;
using System.Runtime.Remoting.Messaging;
using Time2Work.Systems;
using Unity.Entities;
using UnityEngine;
using static Colossal.Json.DiffUtility;
using static Time2Work.Setting;

namespace Time2Work
{
    public class Mod : IMod
    {
        public static readonly string harmonyID = "RealisticTrips";
        public static readonly string Id = "Time2Work";
        private VisitLocationNotificationSystem originalVisitorWarnings;
        private VisitorWarningSystem visitorWarnings;
        public static ILog log = LogManager.GetLogger($"RealisticTrips").SetShowsErrorsInUI(false);
        public static Setting m_Setting;
        public static int numCurrentEvents = 999;
        public static string modPath;
        public static bool realisticPathFindingPresent = false;
        public static bool realLifePresent = false;
        public static Mod Instance { get; private set; }
        internal ILog Log { get; private set; }

        // Mods Settings Folder
        public static string SettingsFolder = Path.Combine(EnvPath.kUserDataPath, "ModsSettings", nameof(Time2Work));
        // Mods Data Folder
        public static string DataFolder = Path.Combine(EnvPath.kUserDataPath, "ModsData", nameof(Time2Work));

        public void OnLoad(UpdateSystem updateSystem)
        {
#if !DEBUG
            log.effectivenessLevel = Level.Warn;
#endif
            Time2Work.Utils.GameApiCompatibility.Validate();
            Time2Work.Patches.PathfindSetupSystem_LeisureEventBiasPatch.ValidateTargets();

            if(!Directory.Exists(SettingsFolder))
            {
                Directory.CreateDirectory(SettingsFolder);
            }
            
            if (!Directory.Exists(DataFolder))
            {
                Directory.CreateDirectory(DataFolder);
            }

            if (GameManager.instance.modManager.TryGetExecutableAsset(this, out var asset))
            {
                modPath = Path.GetDirectoryName(asset.path);
                log.Info($"Current mod asset at {asset.path}");
            }

            m_Setting = new Setting(this);
            //m_ModData = new ModData();

            realisticPathFindingPresent = false;
            realLifePresent = false;

            foreach (var modInfo in GameManager.instance.modManager)
            {
                if (modInfo.asset.name.Equals("RealPop"))
                {
                    Mod.log.Info($"Loaded mod with conflict: {modInfo.asset.name}");
                }
                if (modInfo.asset.name.Equals("RealisticPathFinding"))
                {
                    Mod.log.Info($"RealisticPathFinding Mod present");
                    realisticPathFindingPresent = true;
                }
                if (modInfo.asset.name.Equals("RealLife"))
                {
                    Mod.log.Info($"RealLife Mod present; Realistic Trips mortality compensation disabled");
                    realLifePresent = true;
                }
                
            }

            m_Setting.RegisterInOptionsUI();
            GameManager.instance.localizationManager.AddSource("en-US", new LocaleEN(m_Setting));
            GameManager.instance.localizationManager.AddSource("pt-BR", new LocalePT(m_Setting));

            AssetDatabase.global.LoadSettings(nameof(Time2Work), m_Setting, new Setting(this));
            //AssetDatabase.global.LoadSettings("data_" + nameof(Time2Work), m_ModData, new ModData(this));

            // Finish required patches before replacing or scheduling any systems.
            var harmony = new Harmony(harmonyID);
            try
            {
                harmony.PatchAll(typeof(Mod).Assembly);
            }
            catch
            {
                harmony.UnpatchAll(harmonyID);
                throw;
            }

            if (realLifePresent)
                Patches.Time2WorkPatches.TryPatchCitizenHappiness(harmony);

            foreach (var patchedMethod in harmony.GetPatchedMethods())
                log.Info($"Patched: {patchedMethod.DeclaringType?.FullName}.{patchedMethod.Name}");

            // Disable original systems
            World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.Simulation.CitizenBehaviorSystem>().Enabled = false;
            World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.Simulation.CitizenTravelPurposeSystem>().Enabled = false;
            World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.Simulation.WorkerSystem>().Enabled = false;
            World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.Simulation.LeisureSystem>().Enabled = false;
            World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.Simulation.StudentSystem>().Enabled = false;

            World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.Simulation.TourismSystem>().Enabled = false;
            World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.Simulation.TouristSpawnSystem>().Enabled = false;
            World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.Simulation.AttractionSystem>().Enabled = false;
            //World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.Simulation.ResourceBuyerSystem>().Enabled = false;
            World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.Simulation.BuyingCompanySystem>().Enabled = false;
            World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.UI.InGame.TimeUISystem>().Enabled = false;
            World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.UI.InGame.StatisticsUISystem>().Enabled = false;
            if (!realLifePresent)
            {
                World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Game.Simulation.DeathCheckSystem>().Enabled = false;
            }
            else
            {
                World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<Time2WorkDeathCheckSystem>().Enabled = false;
                Mod.log.Info("Time2WorkDeathCheckSystem registered for save compatibility only");
            }

            // Consume RT's leisure events in the frame that produced them. A queued
            // departure must not survive into next frame's Deleted-entity cleanup.
            // Keep the supporting clock/shift systems and RT's internal order together.
            updateSystem.UpdateBefore<Time2WorkTimeSystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<Time2WorkTimeSystem>(SystemUpdatePhase.EditorSimulation);
            updateSystem.UpdateAfter<Time2WorkTimeSystem>(SystemUpdatePhase.Deserialize);
            updateSystem.UpdateBefore<WorkPlaceShiftUpdateSystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<WorkerShiftUpdateSystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<Time2WorkCitizenBehaviorSystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<OrphanLeisureRecoverySystem, Time2WorkCitizenBehaviorSystem>(SystemUpdatePhase.GameSimulation);
#if DEBUG
            updateSystem.UpdateBefore<PersonalCarDebugSystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
#endif
            updateSystem.UpdateBefore<Time2WorkCitizenTravelPurposeSystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
            if (!realLifePresent)
            {
                updateSystem.UpdateBefore<Time2WorkDeathCheckSystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
            }
            updateSystem.UpdateBefore<SocialTripSystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<HospitalStaySystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<Time2WorkWorkerSystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
#if RT_STALE_LEISURE_RECOVERY
            updateSystem.UpdateBefore<StaleLeisureWorkRecoverySystem, Time2WorkWorkerSystem>(SystemUpdatePhase.GameSimulation);
#endif
#if RT_ABANDONED_WORK_RECOVERY
            updateSystem.UpdateBefore<AbandonedWorkTripRecoverySystem, Time2WorkWorkerSystem>(SystemUpdatePhase.GameSimulation);
#endif
            updateSystem.UpdateBefore<Time2WorkLeisureSystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<SocialLeisureOpportunitySystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<Time2WorkStudentSystem, AreaVisitorEventSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<WeekSystem>(SystemUpdatePhase.GameSimulation);
            
            //updateSystem.UpdateAt<Time2WorkStorageTransferSystem>(SystemUpdatePhase.GameSimulation);
            var nativeWarnings = World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<VisitLocationNotificationSystem>();
            if (nativeWarnings.Enabled)
            {
                visitorWarnings = World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<VisitorWarningSystem>();
                updateSystem.UpdateBefore<VisitorWarningSystem, VisitLocationNotificationSystem>(SystemUpdatePhase.GameSimulation);
                originalVisitorWarnings = nativeWarnings;
                nativeWarnings.Enabled = false;
                visitorWarnings.Enabled = true;
            }
            updateSystem.UpdateBefore<CompanyDisableNightNotificationSystem,
                Game.Rendering.NotificationIconBufferSystem>(SystemUpdatePhase.Rendering);
            updateSystem.UpdateAfter<ParkNightCostCollectionSystem, CityServiceBudgetSystem>(SystemUpdatePhase.ModificationEnd);
            updateSystem.UpdateAfter<ParkNightLandBoundarySystem, DistrictUpkeepSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<Time2WorkTourismSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<Time2WorkTouristSpawnSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<Time2WorkAttractionSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<EconomyParameterUpdaterSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<CitizenScheduleSystem>(SystemUpdatePhase.GameSimulation);
#if RT_WORK_PROBES
            WorkJourneyProbeSystem.Register(updateSystem);
            updateSystem.UpdateAfter<WorkDepartureProbeSystem, CitizenScheduleSystem>(SystemUpdatePhase.GameSimulation);
#endif
#if DEBUG
            updateSystem.UpdateAfter<WorkAttendanceSystem, CitizenScheduleSystem>(SystemUpdatePhase.GameSimulation);
#endif
            updateSystem.UpdateAfter<SpecialEventSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<SpecialEventChirpSystem>(SystemUpdatePhase.GameSimulation);
            //updateSystem.UpdateAt<Time2Work.Systems.Time2WorkResourceBuyerSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<Time2Work.Systems.Time2WorkBuyingCompanySystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<SpecialEventsUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<Time2WorkTimeUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<Time2WorkUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<Time2WorkStatisticsUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAfter<TimeSettingsMultiplierSystem>(SystemUpdatePhase.PrefabUpdate);
            updateSystem.UpdateBefore<TimeSettingsMultiplierSystem>(SystemUpdatePhase.PrefabReferences);
            updateSystem.UpdateAfter<HealthEventProbabilityScalerSystem>(SystemUpdatePhase.PrefabUpdate);
            updateSystem.UpdateBefore<HealthEventProbabilityScalerSystem>(SystemUpdatePhase.PrefabReferences);
            updateSystem.UpdateAfter<DemandParameterUpdaterSystem>(SystemUpdatePhase.PrefabUpdate);
            updateSystem.UpdateBefore<DemandParameterUpdaterSystem>(SystemUpdatePhase.PrefabReferences);
            CitizenScheduleSection citizenScheduleSection = World.DefaultGameObjectInjectionWorld?.GetOrCreateSystemManaged<CitizenScheduleSection>();
            

#if DEBUG
            Tests.EventSnapshotRegressionScenario.Register();
            Tests.LeisureMigrationRegressionScenario.Register();
#endif

            //Unity.Collections.NativeLeakDetection.Mode = Unity.Collections.NativeLeakDetectionMode.EnabledWithStackTrace;
        }

        public void OnDispose()
        {
            log.Info(nameof(OnDispose));

            var world = World.DefaultGameObjectInjectionWorld;
            if (world != null && world.IsCreated && originalVisitorWarnings != null &&
                world.GetExistingSystemManaged<VisitLocationNotificationSystem>() == originalVisitorWarnings)
            {
                if (world.GetExistingSystemManaged<VisitorWarningSystem>() == visitorWarnings)
                    visitorWarnings.Enabled = false;
                originalVisitorWarnings.Enabled = true;
            }
            if (world != null && world.IsCreated)
                world.GetExistingSystemManaged<CompanyDisableNightNotificationSystem>()?.RestoreOwnedHidden();

            var harmony = new Harmony(harmonyID);
            harmony.UnpatchAll(harmonyID);
            if (world != null && world.IsCreated)
                world.GetExistingSystemManaged<ParkNightLandBoundarySystem>()?.Restore();

            if (m_Setting != null)
            {
                m_Setting.UnregisterInOptionsUI();
                m_Setting = null;
            }
        }
    }
}
