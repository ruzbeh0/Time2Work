using Game.Citizens;
using Game.Simulation;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;

namespace Time2Work.Utils
{
    internal static class LeisureCompatibility
    {
        internal static bool MaySeek(in Citizen citizen, in LeisureConfigData config,
            bool specialEvent, bool outsideConnection, out int deficit)
        {
            deficit = config.m_LeisureWellbeingThreshold - citizen.GetLeisureWellbeing() + (specialEvent ? 15 : 0);
            return !outsideConnection && deficit > 0 &&
                (specialEvent || citizen.GetLeisureCounter() <= config.m_LeisureCounterSeekThreshold);
        }

        internal static Leisure BeforeNextObligation(uint frame, float dayFraction, int ticksPerDay)
        {
            if (!math.isfinite(dayFraction)) dayFraction = 0f;
            uint deadline = frame + (uint)(math.clamp(dayFraction, 0f, 1f) * math.max(1, ticksPerDay));
            return new Leisure { m_LastPossibleFrame = deadline, m_LastPossibleFrameSkippingWork = deadline };
        }

        internal static AreaVisitorEvent Departure(Entity citizen, Leisure leisure, AreaVisitorEventReason reason)
        {
            return new AreaVisitorEvent
            {
                m_Citizen = citizen,
                m_Provider = leisure.m_TargetAgent,
                m_Action = AreaVisitorActionType.Leave,
                m_Reason = reason,
                m_Source = AreaVisitorEventSource.Leisure,
                m_LastPossibleFrameAtLeave = leisure.m_LastPossibleFrame
            };
        }

        // Convert the old 0..255 social rewards into counter units, retaining
        // their ordering. Social companionship has its own quality; no fake
        // commercial provider or service consumption is created.
        internal static int RewardSocial(ref Citizen citizen, int legacyReward)
        {
            if (legacyReward <= 0) return 0;
            int counter = citizen.GetLeisureCounter();
            int gain = math.min(15 - counter, math.max(1, (int)math.round(legacyReward * (15f / 255f))));
            if (gain <= 0) return 0;
            const int socialQuality = 12;
            float blended = LeisureUtils.GetBlendedLeisureQuality(citizen.GetLeisureQuality(), counter, gain, socialQuality);
            citizen.SetLeisureQuality((int)math.round(blended));
            citizen.SetLeisureCounter(counter + gain);
            return gain;
        }
    }
}
