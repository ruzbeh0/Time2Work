using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

internal static class Program
{
    private static int Main(string[] args)
    {
        string managed = args.Length == 0 ? @"C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II\Cities2_Data\Managed" : args[0];
        AppDomain.CurrentDomain.AssemblyResolve += (_, request) =>
        {
            string path = Path.Combine(managed, new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        return Run();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            checks++;
        }
        Time2Work.Utils.GameApiCompatibility.Validate();
        Check(Time2Work.Utils.GameApiCompatibility.ValidatedHappinessTimeDataStores == 1,
            "Installed native happiness OnUpdate contains exactly one guarded time-data store");
        var method = HarmonyLib.AccessTools.Method(typeof(Game.Simulation.CitizenHappinessSystem), "OnUpdate");
        var job = HarmonyLib.AccessTools.Inner(typeof(Game.Simulation.CitizenHappinessSystem), "CitizenHappinessJob");
        var field = HarmonyLib.AccessTools.Field(job, "m_TimeData");
        var original = new List<HarmonyLib.CodeInstruction> { new HarmonyLib.CodeInstruction(OpCodes.Stfld, field) };
        MethodInfo correction = typeof(Program).GetMethod(nameof(Correct), BindingFlags.Static | BindingFlags.NonPublic);
        var result = Time2Work.Utils.HappinessTimeDataPatchContract.Insert(original, correction);
        Check(result.Count == original.Count + 1 && result.Count(i => Equals(i.operand, correction)) == 1,
            "Production insertion adds one correction for the validated field");
        bool refusedMissing = false;
        try { Time2Work.Utils.HappinessTimeDataPatchContract.Insert(Array.Empty<HarmonyLib.CodeInstruction>(), correction); }
        catch (NotSupportedException) { refusedMissing = true; }
        Check(refusedMissing, "Missing target fails explicitly");
        var store = original[0];
        bool refusedDuplicate = false;
        try { Time2Work.Utils.HappinessTimeDataPatchContract.Insert(new[] { store, store }, correction); }
        catch (NotSupportedException) { refusedDuplicate = true; }
        Check(refusedDuplicate, "Duplicate target fails explicitly");
        Console.WriteLine($"PASS: {checks} installed-game metadata/IL checks; no Unity objects, jobs, Harmony installation or native calls executed.");
        return 0;
    }

    private static Game.Common.TimeData Correct(Game.Common.TimeData data) => data;
}
