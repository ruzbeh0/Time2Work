using Colossal.PSI.Common;
using Colossal.UI.Binding;
using Game.Common;
using Game.Input;
using Game.Notifications;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.UI;
using Game.UI.InGame;
using Time2Work;
using Time2Work.Systems;
using Time2Work.Patches;
using Unity.Collections;
using Unity.Entities;

int checks = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
var world = new World(); var em = world.EntityManager;
Entity Data<T>(T data) { var entity = em.CreateEntity(typeof(T)); em.SetComponentData(entity, data); return entity; }
Data(new TimeData { m_FirstFrame = 0, m_StartingYear = 2026 });
Data(new TimeSettingsData { m_DaysPerYear = 12 });
var clock = world.GetOrCreateSystemManaged<Time2WorkTimeSystem>();
Mod.m_Setting = null;
Check(Time2WorkTimeSystem.CurrentTimeFactor == 1f, "UI reads before the first clock initialization have a usable factor");
clock.Initialize(world);
clock.Tick();
Check(Time2WorkTimeSystem.kTicksPerDay == TimeSystem.kTicksPerDay, "Fresh clock without settings uses a vanilla day");
var ui = new Time2WorkTimeUISystem(); ui.Initialize(world);
var sim = world.GetExistingSystemManaged<SimulationSystem>();
var ticks = (GetterValueBinding<int>)ui.Bindings["ticks"];
sim.frameIndex = 300;
Check(ticks.Getter() == 182 && ui.GetTicks() == 182, "Early subscription without settings uses the initialized clock");
Mod.m_Setting = new Setting { slow_time_factor = 2f };
Check(Time2WorkTimeSystem.CurrentTimeFactor == 2f && ticks.Getter() == 0,
    "UI reads live settings even before the next simulation update");
clock.Tick();
Check(Time2WorkTimeSystem.kTicksPerDay == 524288 && ticks.Getter() == 0, "Clock adopts restored settings");
Mod.m_Setting = null;
Check(ticks.Getter() == 0, "Subscription after disposal preserves the last factor before any UI update");
clock.Tick();
Check(Time2WorkTimeSystem.kTicksPerDay == 524288 && ui.GetTicks() == 0 && ticks.Getter() == 0,
    "Simulation and UI retain the extended day after disposal");
Mod.m_Setting = new Setting { slow_time_factor = 1f };
clock.Tick();
Check(Time2WorkTimeSystem.kTicksPerDay == TimeSystem.kTicksPerDay && ticks.Getter() == 182, "Clock resumes live settings");
Mod.m_Setting.slow_time_factor = 3.5f;
sim.frameIndex = 700;
clock.Tick();
Mod.m_Setting = null;
clock.Tick();
Check(Time2WorkTimeSystem.kTicksPerDay == 917504 && ticks.Getter() == 637 && ui.GetTicks() == 637,
    "A fractional day length survives settings disposal");
Check(Time2WorkTimeSystem.CurrentTimeFactor == 3.5f, "Statistics and ticks retain the same fractional scale");
Mod.m_Setting = new();
sim.frameIndex = 0;
clock.Tick();
var pauseBarrier = (EventBinding<bool>)ui.Bindings["simulationPausedBarrier"];
var speedBarrier = (EventBinding<bool>)ui.Bindings["simulationSpeedModeBarrier"];
var setPaused = (TriggerBinding<bool>)ui.Bindings["setSimulationPaused"];
var setSpeed = (TriggerBinding<int>)ui.Bindings["setSimulationSpeed"];
Check(!ui.GetSpeedModeStateActive(), "Speed-mode state starts inactive");
speedBarrier.observerCount = 1; ui.Tick();
Check(ui.GetSpeedModeStateActive() && InputManager.instance.LastBarrier.blocked, "Speed-mode observer blocks Navigation and publishes state");
speedBarrier.observerCount = 0; ui.Tick();
Check(!InputManager.instance.LastBarrier.blocked, "Navigation releases with speed mode");
sim.selectedSpeed = 4; ui.Tick(); pauseBarrier.observerCount = 1; ui.Tick();
Check(sim.selectedSpeed == 0 && ui.GetSimulationSpeed() == 2, "Forced pause retains chosen speed");
setSpeed.Action(1); pauseBarrier.observerCount = 0; ui.Tick();
Check(sim.selectedSpeed == 2, "Speed chosen during forced pause restores when barrier ends");
pauseBarrier.observerCount = 1; ui.Tick(); setPaused.Action(true); pauseBarrier.observerCount = 0; ui.Tick();
Check(sim.selectedSpeed == 0, "Explicit pause during forced pause prevents automatic resume");
setPaused.Action(false); ui.Tick(); PlatformManager.instance.Change(AppState.Constrained); ui.Tick();
Check(sim.selectedSpeed == 0, "Lost app focus forces pause");
PlatformManager.instance.Change(AppState.Default); ui.Tick();
Check(sim.selectedSpeed == 2, "Regained focus restores previous running speed");
world.GetExistingSystemManaged<GameScreenUISystem>().isMenuActive = true; InputManager.instance.Disconnect();
Check(sim.selectedSpeed == 2, "Controller disconnect while menu active leaves speed alone");
world.GetExistingSystemManaged<GameScreenUISystem>().isMenuActive = false; InputManager.instance.Disconnect();
Check(sim.selectedSpeed == 0, "Controller disconnect during play pauses simulation");
setSpeed.Action(2); sim.frameIndex = 524288;
Check(ui.GetDay() == 1 && ui.GetSimulationSpeed() == 2, "RT extended-day calendar and speed mapping retained");
var barrier = InputManager.instance.LastBarrier; ui.Destroy(); sim.selectedSpeed = 4;
InputManager.instance.Disconnect();
Check(barrier.Disposed && sim.selectedSpeed == 4, "Destroy disposes Navigation barrier and unsubscribes disconnect handler");

var noCustomers = em.CreateEntity(); var highRent = em.CreateEntity(); var noVisitors = em.CreateEntity(); var unrelated = em.CreateEntity();
Data(new CompanyNotificationParameterData { m_NoCustomersNotificationPrefab = noCustomers });
Data(new BuildingConfigurationData { m_HighRentNotification = highRent });
Data(new VisitorNotificationParameterData { m_NoVisitorsNotificationPrefab = noVisitors });
Entity IconEntity(Entity prefab, bool hidden = false)
{
    var icon = em.CreateEntity(typeof(Icon), typeof(PrefabRef)); em.SetComponentData(icon, new PrefabRef { m_Prefab = prefab });
    if (hidden) em.AddComponent<Hidden>(icon); return icon;
}
var visibleCustomers = IconEntity(noCustomers); var visibleRent = IconEntity(highRent);
var preHidden = IconEntity(noCustomers, true); var other = IconEntity(unrelated);
var visibleVisitors = IconEntity(noVisitors); var preHiddenVisitors = IconEntity(noVisitors, true);
var deleted = IconEntity(highRent); em.AddComponent<Deleted>(deleted);
var temp = IconEntity(noCustomers); em.AddComponent<Temp>(temp);
var deletedVisitors = IconEntity(noVisitors); em.AddComponent<Deleted>(deletedVisitors);
var tempVisitors = IconEntity(noVisitors); em.AddComponent<Temp>(tempVisitors);
var notification = world.GetOrCreateSystemManaged<CompanyDisableNightNotificationSystem>(); notification.Initialize(world);
var time = world.GetExistingSystemManaged<Time2WorkTimeSystem>(); time.Hour = 1; notification.Tick();
Check(em.HasComponent<Hidden>(visibleCustomers) && em.HasComponent<Hidden>(visibleRent), "Only targeted nighttime notifications are hidden");
Check(em.HasComponent<Hidden>(visibleVisitors), "Visitor warning uses the native configured notification prefab");
Check(!em.HasComponent<Hidden>(other) && !em.HasComponent<Hidden>(deleted) && !em.HasComponent<Hidden>(temp), "Unrelated, deleted and preview icons unchanged");
Check(!em.HasComponent<Hidden>(deletedVisitors) && !em.HasComponent<Hidden>(tempVisitors), "Deleted and preview visitor icons remain untouched");
em.RemoveComponent<Hidden>(visibleCustomers); notification.Tick();
Check(em.HasComponent<Hidden>(visibleCustomers), "Native icon refresh is suppressed again while night continues");
em.RemoveComponent<Hidden>(visibleVisitors); notification.Tick();
Check(em.HasComponent<Hidden>(visibleVisitors), "Native visitor icon refresh is suppressed again while night continues");
time.Hour = 6; notification.Tick();
Check(!em.HasComponent<Hidden>(visibleCustomers) && !em.HasComponent<Hidden>(visibleRent) && em.HasComponent<Hidden>(preHidden), "Day restores owned visibility while preserving pre-hidden icon");
Check(!em.HasComponent<Hidden>(visibleVisitors) && em.HasComponent<Hidden>(preHiddenVisitors), "Reopening restores only RT-owned visitor visibility");

time.Hour = 23; notification.Tick();
Check(em.HasComponent<Hidden>(visibleVisitors) && !em.HasComponent<Hidden>(visibleCustomers) && !em.HasComponent<Hidden>(visibleRent),
    "Visitor closure begins at 23:00 without widening the existing commercial window");
time.Hour = 0; notification.Tick();
Check(em.HasComponent<Hidden>(visibleVisitors) && em.HasComponent<Hidden>(visibleCustomers) && em.HasComponent<Hidden>(visibleRent),
    "Visitor and commercial suppression overlap after midnight");
time.Hour = 23; notification.Tick();
Check(em.HasComponent<Hidden>(visibleVisitors) && !em.HasComponent<Hidden>(visibleCustomers) && !em.HasComponent<Hidden>(visibleRent),
    "A clock jump from midnight to 23:00 restores commercial icons while preserving visitor suppression");
time.Hour = 12; notification.Tick();
Check(!em.HasComponent<Hidden>(visibleVisitors) && !em.HasComponent<Hidden>(visibleCustomers) && !em.HasComponent<Hidden>(visibleRent),
    "Midday restores all owned warnings");
var freshVisitorIcon = IconEntity(noVisitors); notification.Tick();
Check(!em.HasComponent<Hidden>(freshVisitorIcon), "Visitor warning created during the day remains visible");
time.Hour = 2; notification.Tick(); notification.Preload();
Check(!em.HasComponent<Hidden>(visibleCustomers) && em.HasComponent<Hidden>(preHidden), "Preload restores only mod-owned Hidden state");
Check(!em.HasComponent<Hidden>(visibleVisitors) && em.HasComponent<Hidden>(preHiddenVisitors), "Preload restores only mod-owned visitor Hidden state");
notification.Tick(); Mod.m_Setting = null; notification.Tick();
Check(!em.HasComponent<Hidden>(visibleCustomers), "Removed settings restore owned hidden icons");
Check(!em.HasComponent<Hidden>(visibleVisitors), "Removed settings restore owned visitor icons");
Mod.m_Setting = new(); notification.Tick();
Check(em.HasComponent<Hidden>(freshVisitorIcon), "A daytime visitor warning is suppressed on the next overnight update");
Check(NightNotificationPolicy.ShouldHide(0) && NightNotificationPolicy.ShouldHide(5) && !NightNotificationPolicy.ShouldHide(6) &&
    !NightNotificationPolicy.ShouldHide(23), "Original effective midnight–06:00 notification window retained");
Check(Enumerable.Range(0, 24).All(hour => NightNotificationPolicy.ShouldHideVisitors(hour) == (hour >= 23 || hour < 6)),
    "Visitor presentation uses exactly 23:00–05:59 across every hour");
Check(!NightNotificationPolicy.ShouldHideVisitors(-1) && !NightNotificationPolicy.ShouldHideVisitors(24),
    "Missing or invalid clock hours do not suppress visitor warnings");

var target = em.CreateEntity();
using (var mixedResults = new NativeList<Notification>(Allocator.Temp))
{
    mixedResults.Add(new Notification(unrelated, target));
    mixedResults.Add(new Notification(noVisitors, target));
    mixedResults.Add(new Notification(highRent, target, IconPriority.Problem));
    mixedResults.Add(new Notification(noVisitors, target));
    Check(ParkVisitorNotificationsPatch.FilterCompletedResults(mixedResults, noVisitors) && mixedResults.Length == 2 &&
        mixedResults[0].entity == unrelated && mixedResults[1].entity == highRent && mixedResults[1].target == target && mixedResults[1].priority == IconPriority.Problem,
        "Selected-info filter removes matching visitor warnings and preserves unrelated order, targets and priority");
    Check(!ParkVisitorNotificationsPatch.FilterCompletedResults(mixedResults, noVisitors) && mixedResults.Length == 2,
        "Selected-info filter is idempotent when no visitor warning remains");
    Check(!ParkVisitorNotificationsPatch.FilterCompletedResults(mixedResults, Entity.Null) && mixedResults.Length == 2,
        "Missing notification configuration leaves selected-info results untouched");
}
Check(!ParkVisitorNotificationsPatch.FilterCompletedResults(default, noVisitors),
    "Uncreated selected-info native list is safe");
using (var results = new NativeList<Notification>(Allocator.Temp))
{
    Check(!ParkVisitorNotificationsPatch.FilterCompletedResults(results, noVisitors), "Empty selected-info list is unchanged");
    results.Add(new Notification(noVisitors, target));
    var section = new NotificationsSection(); section.Initialize(world); section.SetResults(results);
    time.Hour = 23; ParkVisitorNotificationsPatch.Postfix(section);
    Check(results.Length == 0 && !section.visible, "A visitor-only selected-info section becomes invisible overnight");
    results.Add(new Notification(noVisitors, target)); results.Add(new Notification(highRent, target)); section.SetResults(results);
    ParkVisitorNotificationsPatch.Postfix(section);
    Check(results.Length == 1 && results[0].entity == highRent && section.visible,
        "Mixed selected-info section keeps unrelated warnings visible overnight");
    results.Clear(); results.Add(new Notification(noVisitors, target)); section.SetResults(results);
    time.Hour = 6; ParkVisitorNotificationsPatch.Postfix(section);
    Check(results.Length == 1 && section.visible, "Daytime selected-info visitor warning remains visible");
    time.Hour = 23; Mod.m_Setting = null; ParkVisitorNotificationsPatch.Postfix(section);
    Check(results.Length == 1 && section.visible, "Absent mod settings leave selected-info warnings untouched");
    Mod.m_Setting = new();
}
time.Hour = 2; notification.Tick(); notification.Destroy();
Check(!em.HasComponent<Hidden>(visibleCustomers) && em.HasComponent<Hidden>(preHidden), "Disposal restores only owned presentation state");
Check(!em.HasComponent<Hidden>(visibleVisitors) && em.HasComponent<Hidden>(preHiddenVisitors), "Disposal restores only owned visitor presentation state");

// A missing visitor singleton must not suppress unrelated or null-prefab icons.
var unconfiguredWorld = new World();
var unconfiguredTime = unconfiguredWorld.GetOrCreateSystemManaged<Time2WorkTimeSystem>(); unconfiguredTime.Hour = 23;
var unconfiguredEm = unconfiguredWorld.EntityManager;
var unconfiguredTimeData = unconfiguredEm.CreateEntity(typeof(TimeData));
unconfiguredEm.SetComponentData(unconfiguredTimeData, new TimeData());
var unconfiguredIcon = unconfiguredEm.CreateEntity(typeof(Icon), typeof(PrefabRef));
unconfiguredEm.SetComponentData(unconfiguredIcon, new PrefabRef { m_Prefab = Entity.Null });
var unconfiguredSystem = new CompanyDisableNightNotificationSystem(); unconfiguredSystem.Initialize(unconfiguredWorld); unconfiguredSystem.Tick();
Check(!unconfiguredEm.HasComponent<Hidden>(unconfiguredIcon) && unconfiguredSystem.GetSuppressedVisitorNotificationPrefab() == Entity.Null,
    "Missing visitor configuration never treats a null prefab as a targeted warning");
Console.WriteLine($"PASS: {checks} time UI/night-notification checks (production systems with engine contract doubles).");
