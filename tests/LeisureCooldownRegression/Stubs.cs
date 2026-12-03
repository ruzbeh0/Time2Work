// Managed contract doubles. They do not execute Unity ECS or native playback.
namespace Game.Citizens { public struct LeisureSeekerCooldown { public uint m_EndFrame; } }
namespace Unity.Entities
{
    public readonly record struct Entity(int Index, int Version = 1);
    public class Store
    {
        public readonly Dictionary<Entity, Game.Citizens.LeisureSeekerCooldown> Cooldowns = new();
        public readonly List<Action> Commands = new();
        public void Playback() { foreach (var command in Commands) command(); Commands.Clear(); }
    }
    public struct EntityCommandBuffer
    {
        public struct ParallelWriter
        {
            public Store Store;
            // Native AddComponent-with-value ensures presence and writes the value,
            // including when the component already exists.
            public void AddComponent(int sortKey, Entity citizen, Game.Citizens.LeisureSeekerCooldown cooldown)
            { var store = Store; store.Commands.Add(() => store.Cooldowns[citizen] = cooldown); }
        }
    }
}
