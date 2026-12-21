using System.Collections;

namespace Unity.Entities
{
    public class SystemBaseDelegates { }
    public struct Entity : IEquatable<Entity>
    {
        public int Index; public static Entity Null => default;
        public bool Equals(Entity other) => Index == other.Index;
        public override bool Equals(object other) => other is Entity e && Equals(e);
        public override int GetHashCode() => Index;
        public static bool operator ==(Entity a, Entity b) => a.Equals(b);
        public static bool operator !=(Entity a, Entity b) => !a.Equals(b);
    }
    public interface IComponentData { }
    public struct ComponentType
    {
        public Type Type; public bool Excluded;
        public static ComponentType ReadOnly<T>() => new() { Type = typeof(T) };
        public static ComponentType Exclude<T>() => new() { Type = typeof(T), Excluded = true };
    }
    public class EntityManager
    {
        internal Dictionary<Entity, Dictionary<Type, object>> Data = new();
        public Entity CreateEntity(params Type[] types)
        {
            var entity = new Entity { Index = Data.Count + 1 }; Data[entity] = new();
            foreach (var type in types) Data[entity][type] = Activator.CreateInstance(type);
            return entity;
        }
        public void SetComponentData<T>(Entity entity, T value) => Data[entity][typeof(T)] = value;
        public T GetComponentData<T>(Entity entity) => (T)Data[entity][typeof(T)];
        public bool HasComponent<T>(Entity entity) => Data[entity].ContainsKey(typeof(T));
        public void AddComponent<T>(Entity entity) => Data[entity][typeof(T)] = Activator.CreateInstance<T>();
        public void RemoveComponent<T>(Entity entity) => Data[entity].Remove(typeof(T));
    }
    public class EntityQuery
    {
        private EntityManager manager; private ComponentType[] types;
        public EntityQuery(EntityManager manager, ComponentType[] types) { this.manager = manager; this.types = types; }
        private IEnumerable<Entity> Matching => manager.Data.Where(kv => types.All(t => t.Excluded != kv.Value.ContainsKey(t.Type))).Select(kv => kv.Key);
        public bool IsEmptyIgnoreFilter => !Matching.Any();
        public T GetSingleton<T>() => manager.GetComponentData<T>(Matching.Single());
        public Entity GetSingletonEntity() => Matching.Single();
        public Unity.Collections.NativeArray<Entity> ToEntityArray(Unity.Collections.Allocator allocator) => new(Matching.ToArray());
    }
    public class World
    {
        public EntityManager EntityManager = new(); private Dictionary<Type, object> systems = new();
        public T GetOrCreateSystemManaged<T>() where T : new()
        { if (!systems.ContainsKey(typeof(T))) systems[typeof(T)] = new T(); return (T)systems[typeof(T)]; }
        public T GetExistingSystemManaged<T>() where T : class => systems.GetValueOrDefault(typeof(T)) as T;
    }
    public class SystemBase
    {
        public class SystemBaseDelegates { }
    }
}
namespace Unity.Entities.UniversalDelegates { }
namespace Unity.Collections
{
    public enum Allocator { Temp }
    public struct NativeList<T> : IDisposable
    {
        private List<T> items;
        public NativeList(Allocator allocator) { items = new(); }
        public bool IsCreated => items != null;
        public int Length
        {
            get => items.Count;
            set
            {
                if (value < items.Count) items.RemoveRange(value, items.Count - value);
                else while (items.Count < value) items.Add(default);
            }
        }
        public T this[int index] { get => items[index]; set => items[index] = value; }
        public void Add(T value) => items.Add(value);
        public void Clear() => items.Clear();
        public void Dispose() { items = null; }
    }
    public class NativeArray<T> : IDisposable, IEnumerable<T>
    {
        private readonly T[] array; public NativeArray(T[] array) { this.array = array; }
        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)array).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator(); public void Dispose() { }
    }
}
namespace Game
{
    public enum GameMode { Game, Editor }
    public class GameSystemBase
    {
        public Unity.Entities.World World; public Unity.Entities.EntityManager EntityManager => World.EntityManager;
        protected Unity.Entities.EntityQuery GetEntityQuery(params Unity.Entities.ComponentType[] types) => new(EntityManager, types);
        protected void RequireForUpdate(Unity.Entities.EntityQuery query) { }
        protected virtual void OnCreate() { } protected virtual void OnUpdate() { } protected virtual void OnDestroy() { }
        protected virtual void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode) { }
        protected virtual void OnGameLoaded(Colossal.Serialization.Entities.Context context) { }
        public void Initialize(Unity.Entities.World world) { World = world; OnCreate(); }
        public void Tick() => OnUpdate(); public void Destroy() => OnDestroy();
        public void Preload() => OnGamePreload(Colossal.Serialization.Entities.Purpose.LoadGame, GameMode.Game);
    }
}
namespace Colossal.Serialization.Entities { public enum Purpose { LoadGame } public struct Context { } }
namespace Colossal.PSI.Common
{
    public interface IPlatformServiceIntegration { }
    public enum AppState { Default, Constrained }
    public class PlatformManager
    {
        public static PlatformManager instance = new();
        public event Action<IPlatformServiceIntegration, AppState> onAppStateChanged;
        public void Change(AppState state) => onAppStateChanged?.Invoke(null, state);
    }
}
namespace Game.Input
{
    public class InputBarrier : IDisposable { public bool blocked; public bool Disposed; public void Dispose() => Disposed = true; }
    public class InputManager
    {
        public static InputManager instance = new(); public event Action EventActiveDeviceDisconnected;
        public InputBarrier LastBarrier;
        public InputBarrier CreateMapBarrier(string map, string name) => LastBarrier = new();
        public void Disconnect() => EventActiveDeviceDisconnected?.Invoke();
    }
}
namespace Game.Serialization { }
namespace Game.Simulation
{
    public class SimulationSystem { public uint frameIndex; public float selectedSpeed = 1; }
    public static class TimeSystem { public const int kTicksPerDay = 262144; }
}
namespace Game.Rendering { public class LightingSystem { public enum State { Invalid, Day, Night } public State state; } }
namespace Game.Common { public struct Deleted { } public struct TimeData { public uint m_FirstFrame; public float TimeOffset; public int m_StartingYear; public float GetDateOffset(int days) => 0; public static TimeData GetSingleton(Unity.Entities.EntityQuery query) => query.GetSingleton<TimeData>(); } }
namespace Game.Tools { public struct Temp { } public struct Hidden { } }
namespace Game.Notifications { public struct Icon { } public enum IconPriority { Info, Problem } }
namespace Game.Prefabs
{
    public struct TimeSettingsData { public int m_DaysPerYear; }
    public struct PrefabRef { public Unity.Entities.Entity m_Prefab; }
    public struct CompanyNotificationParameterData { public Unity.Entities.Entity m_NoCustomersNotificationPrefab; }
    public struct VisitorNotificationParameterData { public Unity.Entities.Entity m_NoVisitorsNotificationPrefab; }
    public struct BuildingConfigurationData { public Unity.Entities.Entity m_HighRentNotification; }
}
namespace Colossal.UI.Binding
{
    public interface IJsonWriter { void TypeBegin(string type); void PropertyName(string name); void Write(int value); void TypeEnd(); }
    public interface IJsonWritable { void Write(IJsonWriter writer); }
    public interface IWriter<T> { }
    public interface IBinding { string Key { get; } }
    public interface IUpdateBinding : IBinding { }
    public class ValueWriter<T> : IWriter<T> { }
    public delegate void WriterDelegate<T>(IJsonWriter writer, T value);
    public class DelegateWriter<T> : IWriter<T> { public DelegateWriter(WriterDelegate<T> writer) { } }
    public class GetterValueBinding<T> : IUpdateBinding
    {
        public string Key { get; } public Func<T> Getter;
        public GetterValueBinding(string group, string key, Func<T> getter, IWriter<T> writer = null) { Key = key; Getter = getter; }
    }
    public class EventBinding<T> : IBinding
    {
        public string Key { get; } public int observerCount;
        public EventBinding(string group, string key) { Key = key; }
    }
    public class TriggerBinding<T> : IBinding
    {
        public string Key { get; } public Action<T> Action;
        public TriggerBinding(string group, string key, Action<T> action) { Key = key; Action = action; }
    }
}
namespace Game.UI
{
    public class UISystemBase : Game.GameSystemBase
    {
        public Dictionary<string, Colossal.UI.Binding.IBinding> Bindings = new();
        protected void AddBinding(Colossal.UI.Binding.IBinding binding) => Bindings.Add(binding.Key, binding);
        protected void AddUpdateBinding(Colossal.UI.Binding.IUpdateBinding binding) => Bindings.Add(binding.Key, binding);
    }
}
namespace Game.UI.InGame
{
    public class GameScreenUISystem { public bool isMenuActive; }
    public class InfoSectionBase : Game.GameSystemBase { public bool visible { get; protected set; } }
    public class NotificationsSection : InfoSectionBase
    {
        private Unity.Collections.NativeList<Notification> m_NotificationsResult;
        public void SetResults(Unity.Collections.NativeList<Notification> results) { m_NotificationsResult = results; visible = results.Length > 0; }
        public ref Unity.Collections.NativeList<Notification> ResultsRef() => ref m_NotificationsResult;
    }
    public readonly struct Notification
    {
        public Unity.Entities.Entity entity { get; }
        public Unity.Entities.Entity target { get; }
        public Game.Notifications.IconPriority priority { get; }
        public Notification(Unity.Entities.Entity prefab, Unity.Entities.Entity target, Game.Notifications.IconPriority priority = Game.Notifications.IconPriority.Info)
        { entity = prefab; this.target = target; this.priority = priority; }
    }
}
// The game's pinned Harmony runs on Unity Mono. These explicit accessors avoid
// executing its legacy MonoMod dynamic-code generator under the .NET 11 harness.
namespace HarmonyLib
{
    [AttributeUsage(AttributeTargets.Class)]
    public class HarmonyPatch : Attribute { public HarmonyPatch(Type type, string name) { } }
    public static class AccessTools
    {
        public delegate ref F FieldRef<T, F>(T instance);
        public static FieldRef<T, F> FieldRefAccess<T, F>(string name)
        {
            if (typeof(T) != typeof(Game.UI.InGame.NotificationsSection) || name != "m_NotificationsResult" ||
                typeof(F) != typeof(Unity.Collections.NativeList<Game.UI.InGame.Notification>))
                throw new InvalidOperationException("Unexpected notification accessor contract");
            return (T instance) => ref System.Runtime.CompilerServices.Unsafe.As<Unity.Collections.NativeList<Game.UI.InGame.Notification>, F>(
                ref ((Game.UI.InGame.NotificationsSection)(object)instance).ResultsRef());
        }
        public static System.Reflection.MethodInfo PropertySetter(Type type, string name) => type.GetProperty(name).GetSetMethod(true);
        public static T MethodDelegate<T>(System.Reflection.MethodInfo method) where T : Delegate => (T)method.CreateDelegate(typeof(T));
    }
}
namespace UnityEngine
{
    public static class Mathf
    {
        public static int RoundToInt(float value) => (int)MathF.Round(value);
        public static int FloorToInt(float value) => (int)MathF.Floor(value);
        public static float Floor(float value) => MathF.Floor(value);
        public static float Repeat(float value, float length) => value - MathF.Floor(value / length) * length;
        public static int Clamp(int value, int min, int max) => Math.Clamp(value, min, max);
        public static float Pow(float value, float power) => MathF.Pow(value, power);
        public static float Log(float value, float power) => MathF.Log(value, power);
    }
}
namespace UnityEngine.Scripting { [AttributeUsage(AttributeTargets.All)] public class PreserveAttribute : Attribute { } }
namespace Time2Work
{
    public class Setting { public float slow_time_factor = 2; }
    public class TestLog { public void Info(string message) { } }
    public static class Mod { public static Setting m_Setting = new(); public static TestLog log = new(); }
    public partial class Time2WorkTimeSystem
    {
        // Place the production clock inside a specific hour for notification tests.
        public int Hour { set => m_Time = (value + 0.5f) / 24f; }
    }
}
