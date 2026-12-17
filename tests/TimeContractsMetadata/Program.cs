using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Time2Work.Utils;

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
        HappinessTimeDataPatchContract.ValidateOriginal();
        Check(HappinessTimeDataPatchContract.CountOriginalStores() == 1,
            "Installed native happiness OnUpdate contains exactly one guarded time-data store");
        var job = HarmonyLib.AccessTools.Inner(typeof(Game.Simulation.CitizenHappinessSystem), "CitizenHappinessJob");
        var field = HarmonyLib.AccessTools.Field(job, "m_TimeData");
        MethodInfo correction = typeof(Program).GetMethod(nameof(Correct), BindingFlags.Static | BindingFlags.NonPublic);
        void ExpectCorrection(FieldInfo target)
        {
            var store = new CodeInstruction(OpCodes.Stfld, target);
            store.labels.Add(default);
            var result = HappinessTimeDataPatchContract.Insert(new[] { store }, correction,
                warning => throw new InvalidOperationException(warning));
            Check(result.Count == 2 && result[0].opcode == OpCodes.Call && Equals(result[0].operand, correction)
                && result[1] == store && store.labels.Count == 0 && result[0].labels.Count == 1,
                "Correction and branch label precede " + target.DeclaringType.FullName);
        }

        void ExpectSkipped(params FieldInfo[] targets)
        {
            var instructions = targets.Select(t => new CodeInstruction(OpCodes.Stfld, t)).ToList();
            instructions.Add(new CodeInstruction(OpCodes.Ret));
            instructions[0].labels.Add(default);
            var warnings = new List<string>();
            var result = HappinessTimeDataPatchContract.Insert(instructions, correction, warnings.Add);
            Check(warnings.Count == 1 && result.SequenceEqual(instructions) && result[0].labels.Count == 1,
                "Unsupported chain stays intact and warns once");
        }

        ExpectCorrection(field);
        foreach (char mode in "ABCD") ExpectCorrection(MapField(mode));
        ExpectSkipped();
        ExpectSkipped(field, field);
        ExpectSkipped(field, MapField('A'));
        ExpectSkipped(MapField('A'), MapField('B'));
        ExpectSkipped(MapField('E'));
        ExpectSkipped(MapField('A', "OtherMod"));
        ExpectSkipped(MapField('A', fieldType: typeof(int)));
        ExpectSkipped(MapField('A', isStatic: true));
        Console.WriteLine($"PASS: {checks} installed-game metadata/IL checks; no Unity objects, jobs, Harmony installation or native calls executed.");
        return 0;
    }

    private static FieldInfo MapField(char mode, string assembly = "MapExt2", Type fieldType = null, bool isStatic = false)
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(assembly), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("TestJobs");
        var job = module.DefineType($"MapExtPDX.Mode{mode}.CitizenHappinessJob",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout, typeof(ValueType));
        job.DefineField("m_TimeData", fieldType ?? typeof(Game.Common.TimeData),
            FieldAttributes.Public | (isStatic ? FieldAttributes.Static : 0));
        return job.CreateType().GetField("m_TimeData");
    }

    private static Game.Common.TimeData Correct(Game.Common.TimeData data) => data;
}
