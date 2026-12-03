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
using Unity.Entities;

int checks = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
var world = new World(); var em = world.EntityManager;
Entity Data<T>(T data) { var entity = em.CreateEntity(typeof(T)); em.SetComponentData(entity, data); return entity; }
Data(new TimeData { m_FirstFrame = 0, m_StartingYear = 2026 });
Data(new TimeSettingsData { m_DaysPerYear = 12 });
var ui = new Time2WorkTimeUISystem(); ui.Initialize(world);
var sim = world.GetExistingSystemManaged<SimulationSystem>();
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

var noCustomers = em.CreateEntity(); var highRent = em.CreateEntity(); var unrelated = em.CreateEntity();
Data(new CompanyNotificationParameterData { m_NoCustomersNotificationPrefab = noCustomers });
Data(new BuildingConfigurationData { m_HighRentNotification = highRent });
Entity IconEntity(Entity prefab, bool hidden = false)
{
    var icon = em.CreateEntity(typeof(Icon), typeof(PrefabRef)); em.SetComponentData(icon, new PrefabRef { m_Prefab = prefab });
    if (hidden) em.AddComponent<Hidden>(icon); return icon;
}
var visibleCustomers = IconEntity(noCustomers); var visibleRent = IconEntity(highRent);
var preHidden = IconEntity(noCustomers, true); var other = IconEntity(unrelated);
var deleted = IconEntity(highRent); em.AddComponent<Deleted>(deleted);
var temp = IconEntity(noCustomers); em.AddComponent<Temp>(temp);
var notification = new CompanyDisableNightNotificationSystem(); notification.Initialize(world);
var time = world.GetExistingSystemManaged<Time2WorkTimeSystem>(); time.Hour = 1; notification.Tick();
Check(em.HasComponent<Hidden>(visibleCustomers) && em.HasComponent<Hidden>(visibleRent), "Only targeted nighttime notifications are hidden");
Check(!em.HasComponent<Hidden>(other) && !em.HasComponent<Hidden>(deleted) && !em.HasComponent<Hidden>(temp), "Unrelated, deleted and preview icons unchanged");
em.RemoveComponent<Hidden>(visibleCustomers); notification.Tick();
Check(em.HasComponent<Hidden>(visibleCustomers), "Native icon refresh is suppressed again while night continues");
time.Hour = 6; notification.Tick();
Check(!em.HasComponent<Hidden>(visibleCustomers) && !em.HasComponent<Hidden>(visibleRent) && em.HasComponent<Hidden>(preHidden), "Day restores owned visibility while preserving pre-hidden icon");
time.Hour = 2; notification.Tick(); notification.Preload();
Check(!em.HasComponent<Hidden>(visibleCustomers) && em.HasComponent<Hidden>(preHidden), "Preload restores only mod-owned Hidden state");
notification.Tick(); Mod.m_Setting = null; notification.Tick();
Check(!em.HasComponent<Hidden>(visibleCustomers), "Removed settings restore owned hidden icons");
Mod.m_Setting = new(); notification.Tick(); notification.Destroy();
Check(!em.HasComponent<Hidden>(visibleCustomers) && em.HasComponent<Hidden>(preHidden), "Disposal restores only owned presentation state");
Check(NightNotificationPolicy.ShouldHide(0) && NightNotificationPolicy.ShouldHide(5) && !NightNotificationPolicy.ShouldHide(6) &&
    !NightNotificationPolicy.ShouldHide(23), "Original effective midnight–06:00 notification window retained");
Console.WriteLine($"PASS: {checks} time UI/night-notification checks (production systems with engine contract doubles).");
