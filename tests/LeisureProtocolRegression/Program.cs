using System.Reflection;
using System.Runtime.CompilerServices;
using Game.Citizens;
using Game.Prefabs;
using Game.Simulation;
using Time2Work.Utils;
using Unity.Entities;
using Game.Agents;

internal static class Program
{
    private static int Main()
    {
        const string managed = @"C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II\Cities2_Data\Managed";
        AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
        {
            string path = Path.Combine(managed, new AssemblyName(args.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        return Run();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        { if (!condition) throw new Exception(message); checks++; }
        var config = new LeisureConfigData { m_LeisureWellbeingThreshold = 100, m_LeisureCounterSeekThreshold = 8 };
        var citizen = new Citizen { m_PseudoRandom = 2718, m_Health = 63, m_State = CitizenFlags.Male };
        citizen.SetLeisureCounter(5); citizen.SetLeisureQuality(8);
        Check(LeisureCompatibility.MaySeek(in citizen, in config, false, false, out int deficit) && deficit == 60,
            "Seeking uses native counter-times-quality wellbeing");
        Check(!LeisureCompatibility.MaySeek(in citizen, in config, true, true, out _), "Outside connection never bypassed by event demand");
        citizen.SetLeisureCounter(9);
        Check(!LeisureCompatibility.MaySeek(in citizen, in config, false, false, out _), "Ordinary seeking respects native counter threshold");
        Check(LeisureCompatibility.MaySeek(in citizen, in config, true, false, out deficit) && deficit == 43,
            "RT event bonus creates discretionary event demand without corrupting packed data");
        citizen.SetLeisureCounter(15); citizen.SetLeisureQuality(15);
        Check(!LeisureCompatibility.MaySeek(in citizen, in config, true, false, out _), "Event bonus does not force fully satisfied citizen to seek");
        citizen.SetLeisureCounter(8); citizen.SetLeisureQuality(8);
        Check(LeisureCompatibility.MaySeek(in citizen, in config, false, false, out _), "Native counter threshold is inclusive");

        bool packedRange = true, monotonic = true, preserved = true;
        for (int counter = 0; counter <= 15; counter++)
        for (int quality = 0; quality <= 15; quality++)
        foreach (int reward in new[] { 0, 16, 24, 32, 40 })
        {
            Citizen value = citizen; value.SetLeisureCounter(counter); value.SetLeisureQuality(quality);
            int gain = LeisureCompatibility.RewardSocial(ref value, reward);
            packedRange &= value.GetLeisureCounter() is >= 0 and <= 15 && value.GetLeisureQuality() is >= 0 and <= 15;
            monotonic &= gain == value.GetLeisureCounter() - counter && gain >= 0 && gain <= 15 - counter;
            preserved &= value.m_Health == citizen.m_Health && value.m_State == citizen.m_State && value.m_PseudoRandom == citizen.m_PseudoRandom;
            if (reward == 0 || counter == 15) preserved &= value.GetLeisureQuality() == quality;
        }
        Check(packedRange, "All social reward/counter/quality combinations preserve both native nibbles");
        Check(monotonic, "Reward gain is bounded and agrees with actual counter change");
        Check(preserved, "Rewards preserve unrelated state and do not change quality without a gain");
        var noGain = citizen; var unchanged = noGain.m_LeisureData;
        Check(LeisureCompatibility.RewardSocial(ref noGain, 0) == 0 && noGain.m_LeisureData == unchanged, "Non-leisure social purposes award nothing");
        var social = citizen;
        Check(LeisureCompatibility.RewardSocial(ref social, 40) == 2 && social.GetLeisureCounter() == 10 && social.GetLeisureQuality() == 9,
            "Completed celebration blends companionship quality through actual native helper");
        var friend = citizen; var party = citizen;
        Check(LeisureCompatibility.RewardSocial(ref party, 40) >= LeisureCompatibility.RewardSocial(ref friend, 24), "Celebration reward retains ordering above friend visit");

        var normal = LeisureCompatibility.BeforeNextObligation(1000, 0.25f, 262144);
        Check(normal.m_LastPossibleFrame == 66536 && normal.m_LastPossibleFrameSkippingWork == normal.m_LastPossibleFrame,
            "Both native deadlines honor RT obligation rather than granting a missed shift");
        var slowed = LeisureCompatibility.BeforeNextObligation(1000, 0.25f, 524288);
        Check(slowed.m_LastPossibleFrame == 132072, "Deadline honors configured RT ticks per day");
        Check(LeisureCompatibility.BeforeNextObligation(1000, -1f, 262144).m_LastPossibleFrame == 1000, "Past obligation expires immediately");
        Check(LeisureCompatibility.BeforeNextObligation(1000, float.NaN, 262144).m_LastPossibleFrame == 1000, "Invalid schedule cannot produce indefinite leisure");

        Entity person = new Entity { Index = 11, Version = 3 };
        Entity provider = new Entity { Index = 22, Version = 4 };
        var leisure = new Leisure { m_TargetAgent = provider, m_LastPossibleFrame = 76543 };
        var left = LeisureCompatibility.Departure(person, leisure, AreaVisitorEventReason.GoWork);
        Check(left.m_Citizen == person && left.m_Provider == provider && left.m_Action == AreaVisitorActionType.Leave &&
            left.m_Reason == AreaVisitorEventReason.GoWork && left.m_Source == AreaVisitorEventSource.Leisure && left.m_LastPossibleFrameAtLeave == 76543,
            "Departure preserves all real native visitor-event metadata");
        Check(LeisureCompatibility.Departure(person, leisure, AreaVisitorEventReason.Death).m_Reason == AreaVisitorEventReason.Death,
            "Death uses same native departure contract without changing reason");
        Console.WriteLine($"PASS: {checks} leisure/social protocol checks using production helper and actual installed game structs/math; no Unity jobs/world.");
        return 0;
    }
}
