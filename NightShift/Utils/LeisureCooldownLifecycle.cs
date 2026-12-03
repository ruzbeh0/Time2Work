using Game.Citizens;
using Unity.Entities;

namespace Time2Work.Utils
{
    internal static class LeisureCooldownLifecycle
    {
        // Cooldown is a permanent native citizen component. Add-with-value also
        // repairs citizens that an earlier RT version stripped it from. Unlike
        // SetComponent, playback is safe when the component is absent.
        public static void Write(EntityCommandBuffer.ParallelWriter commands, int sortKey,
            Entity citizen, LeisureSeekerCooldown cooldown)
        {
            commands.AddComponent(sortKey, citizen, cooldown);
        }
    }
}
