using Game;
using Game.Areas;
using Game.Common;
using Game.Prefabs;
using Game.Simulation;
using Time2Work.Utils;
using Unity.Entities;

namespace Time2Work.Systems
{
    // Native land upkeep runs 32 times per simulation day. Refresh its raw
    // calculation only when the night policy changes, so cash and forecasts
    // agree at opening/closing boundaries and after an in-city setting change.
    [DisableAutoCreation]
    public partial class ParkNightLandBoundarySystem : GameSystemBase
    {
        private DistrictUpkeepSystem m_NativeUpkeep;
        private LeisureDistrictEconomySystem m_NativeEconomy;
        private EntityQuery m_TimeData;
        private EntityQuery m_LeisureConfig;
        private EntityQuery m_ParkEconomies;
        private float m_LastScale;
        private int m_LastReduction;
        private int m_LastGeneralReduction;
        private bool m_HasRun;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_NativeUpkeep = World.GetOrCreateSystemManaged<DistrictUpkeepSystem>();
            m_NativeEconomy = World.GetOrCreateSystemManaged<LeisureDistrictEconomySystem>();
            m_TimeData = GetEntityQuery(ComponentType.ReadOnly<TimeData>());
            m_LeisureConfig = GetEntityQuery(ComponentType.ReadOnly<LeisureConfigData>());
            m_ParkEconomies = GetEntityQuery(ComponentType.ReadOnly<LeisureDistrictEconomy>());
            RequireForUpdate(m_TimeData);
            RequireForUpdate(m_LeisureConfig);
            RequireForUpdate(m_ParkEconomies);
            m_LastReduction = -1;
            m_LastGeneralReduction = -1;
        }

        protected override void OnUpdate()
        {
            int reduction = ParkNightCostPolicy.TryGetReductions(World, out int general, out int park) ? park : 0;
            float scale = ParkNightCostPolicy.DistrictFactor;
            bool landChanged = reduction != m_LastReduction || scale != m_LastScale;
            if ((!landChanged && general == m_LastGeneralReduction) ||
                !m_NativeUpkeep.Enabled || !m_NativeEconomy.Enabled) return;
            // SystemBase.Update executes the native writer directly; its usual
            // 8192-frame cadence is imposed by the outer simulation scheduler.
            // The native writer and appended relief job own their dependencies.
            if (landChanged) m_NativeUpkeep.Update();
            // The native economy pass also runs 32 times/day. Refresh its
            // stored staff/maintenance forecasts used by visit progression.
            // It preserves the land amount just written above.
            m_NativeEconomy.Update();
            m_LastScale = scale;
            m_LastReduction = reduction;
            m_LastGeneralReduction = general;
            m_HasRun = true;
        }

        // Called after Harmony teardown while the world still exists. Rebuild
        // from raw geometry/config rather than reversing a rounded percentage.
        internal void Restore()
        {
            if (!m_HasRun || World == null || !World.IsCreated || !m_NativeUpkeep.Enabled || !m_NativeEconomy.Enabled ||
                m_TimeData.IsEmptyIgnoreFilter || m_LeisureConfig.IsEmptyIgnoreFilter ||
                m_ParkEconomies.IsEmptyIgnoreFilter) return;
            m_NativeUpkeep.Update();
            m_NativeEconomy.Update();
            m_LastReduction = -1;
            m_LastGeneralReduction = -1;
            m_HasRun = false;
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            m_LastReduction = -1;
            m_LastGeneralReduction = -1;
            m_HasRun = false;
            base.OnGamePreload(purpose, mode);
        }
    }
}
