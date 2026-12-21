namespace Colossal.Entities { }
namespace Unity.Entities
{
    public readonly record struct Entity(int Index) { public static Entity Null => default; }
    public class World
    {
        public bool IsCreated = true;
        public bool QueriesEmpty;
        private readonly Dictionary<Type, object> systems = new();
        public T GetExistingSystemManaged<T>() where T : class => systems.GetValueOrDefault(typeof(T)) as T;
        public void Add<T>(T system) => systems[typeof(T)] = system;
        public T GetOrCreateSystemManaged<T>() where T : class, new()
        {
            var system = GetExistingSystemManaged<T>();
            if (system == null) { system = new T(); Add(system); }
            return system;
        }
    }
    public class EntityManager
    {
        public World World { get; }
        private readonly Dictionary<(Entity, Type), object> data = new();
        public int WriteCount { get; private set; }
        public EntityManager(World world) { World = world; }
        public void Set<T>(Entity entity, T value) { data[(entity, typeof(T))] = value; WriteCount++; }
        public bool HasComponent<T>(Entity entity) => data.ContainsKey((entity, typeof(T)));
        public bool TryGetComponent<T>(Entity entity, out T value)
        {
            if (data.TryGetValue((entity, typeof(T)), out var item)) { value = (T)item; return true; }
            value = default; return false;
        }
    }
    public class DisableAutoCreationAttribute : Attribute { }
    public readonly struct ComponentType { public static ComponentType ReadOnly<T>() => default; }
    public class EntityQuery
    {
        private readonly World world;
        public EntityQuery(World world) { this.world = world; }
        public bool IsEmptyIgnoreFilter => world.QueriesEmpty;
    }
}
namespace Game
{
    public enum GameMode { Game }
    public abstract class GameSystemBase
    {
        public Unity.Entities.World World;
        public void Initialize(Unity.Entities.World world) { World = world; OnCreate(); }
        public void Tick() => OnUpdate();
        public void Preload() => OnGamePreload(Colossal.Serialization.Entities.Purpose.LoadGame, GameMode.Game);
        protected virtual void OnCreate() { }
        protected abstract void OnUpdate();
        protected virtual void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode) { }
        protected Unity.Entities.EntityQuery GetEntityQuery(params Unity.Entities.ComponentType[] components) => new(World);
        protected void RequireForUpdate(Unity.Entities.EntityQuery query) { }
    }
}
namespace Colossal.Serialization.Entities { public enum Purpose { LoadGame } }
namespace Game.Common { public struct TimeData { } }
namespace Game.Simulation
{
    public class DistrictUpkeepSystem { public bool Enabled = true; public int Updates; public void Update() => Updates++; }
    public class LeisureDistrictEconomySystem { public bool Enabled = true; public int Updates; public void Update() => Updates++; }
}
namespace Unity.Mathematics { public static class math { public static int clamp(int n, int a, int b) => Math.Clamp(n, a, b); public static int max(int a, int b) => Math.Max(a, b); } }
namespace Game.City { }
namespace Game.Buildings { public struct CityServiceUpkeep { } }
namespace Game.Areas
{
    public struct LeisureDistrict { }
    public struct LeisureDistrictEconomy { }
    public struct CurrentOverlayDistrict { public Unity.Entities.Entity m_District; }
}
namespace Game.Prefabs
{
    public struct LeisureConfigData { }
    public struct ParkData { }
    public struct ServiceObjectData { public Unity.Entities.Entity m_Service; }
}
namespace Time2Work
{
    public class Setting { public int service_expenses_night_reduction = 30; public int park_expenses_night_reduction = 100; public bool scale_park_district_costs = true; public float slow_time_factor = 1f; }
    public static class Mod { public static Setting m_Setting = new(); }
}
namespace Time2Work.Systems
{
    public class Time2WorkTimeSystem { public int Hour; public DateTime GetCurrentDateTime() => new(2026, 1, 1, Hour, 0, 0); }
    public class ParkNightCostCollectionSystem { public Unity.Entities.Entity ParkServicePrefab; }
}
