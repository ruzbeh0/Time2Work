using Game;

namespace Time2Work.Systems
{
    // Retained as a compatibility type for older registration lists. Event
    // demand and attendance policy are now instance-scoped in the leisure
    // selector. Never multiply a shared prefab's service/quality efficiency.
    public partial class SpecialEventLeisureEfficiencySystem : GameSystemBase
    {
        protected override void OnUpdate() { Enabled = false; }
    }
}
