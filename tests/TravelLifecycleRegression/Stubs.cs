namespace Unity.Entities
{
    public readonly record struct Entity(int Index) { public static Entity Null => default; }
    public struct ComponentLookup<T> where T : struct
    {
        readonly Dictionary<Entity,T> data;
        readonly HashSet<Entity> enabled;
        public ComponentLookup() { data = new(); enabled = new(); }
        public bool HasComponent(Entity entity) => data.ContainsKey(entity);
        public bool TryGetComponent(Entity entity,out T value) => data.TryGetValue(entity,out value);
        public T this[Entity entity] { get => data[entity]; set => data[entity] = value; }
        public bool IsComponentEnabled(Entity entity) => enabled.Contains(entity);
        public void SetComponentEnabled(Entity entity,bool value) { if (value) enabled.Add(entity); else enabled.Remove(entity); }
    }
    public struct DynamicBuffer<T> where T : struct
    {
        readonly List<T> items;
        public DynamicBuffer() { items = new(); }
        public int Length => items.Count;
        public T this[int index] { get => items[index]; set => items[index] = value; }
        public void Add(T value) => items.Add(value);
    }
    public struct BufferLookup<T> where T : struct
    {
        readonly Dictionary<Entity,DynamicBuffer<T>> data;
        public BufferLookup() { data = new(); }
        public bool HasBuffer(Entity entity) => data.ContainsKey(entity);
        public DynamicBuffer<T> this[Entity entity] { get => data[entity]; set => data[entity] = value; }
    }
}
namespace Unity.Collections
{
    public struct NativeQueue<T>
    {
        readonly Queue<T> items;
        public NativeQueue() { items = new(); }
        public int Count => items.Count;
        public T Dequeue() => items.Dequeue();
        public ParallelWriter AsParallelWriter() => new(items);
        public readonly struct ParallelWriter(Queue<T> queue) { public void Enqueue(T value) => queue.Enqueue(value); }
    }
}
namespace Game.Buildings
{
    public struct LocationVisitor { public Unity.Entities.Entity m_Visitor; }
    public struct ParkVisitorCounter { public int m_CurrentMonthVisitors,m_CurrentYearVisitors; public uint m_FirstVisitFrame; }
}
namespace Game.Citizens
{
    using Unity.Entities;
    public struct CurrentVisit { }
    public struct CurrentBuilding { public Entity m_CurrentBuilding; }
    public struct Leisure { public uint m_LastPossibleFrame; }
    public struct AreaVisitor { public Entity m_VisitorEntity; }
    public struct LeisureState { }
    public static class LeisureUtils
    {
        // Inspected native 1.6.5 predicate: active visitor + Leisure + visitor state.
        public static bool IsOnLeisureDistrictRound(Entity citizen, ref ComponentLookup<Leisure> leisure,
            ref ComponentLookup<AreaVisitor> visitors, ref ComponentLookup<LeisureState> states) =>
            leisure.HasComponent(citizen) && visitors.TryGetComponent(citizen,out var visitor) &&
            visitors.IsComponentEnabled(citizen) && states.HasComponent(visitor.m_VisitorEntity);
    }
}
namespace Game.Simulation
{
    public struct VisitorLeftEvent { public Unity.Entities.Entity m_Citizen,m_Building; }
}
