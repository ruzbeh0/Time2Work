using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Game.UI.InGame;
using HarmonyLib;
using Unity.Collections;
using Unity.Entities;

internal static class Program
{
    private static int Main(string[] args)
    {
        // Harmony 2.2.2's default DynamicMethod generator predates modern .NET.
        // Its managed Cecil generator can bind these delegates without detours.
        Environment.SetEnvironmentVariable("MONOMOD_DMD_TYPE", "cecil");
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
        Action<bool, string> check = (condition, message) =>
        {
            if (!condition) throw new InvalidOperationException(message);
            checks++;
        };
        check(Environment.GetEnvironmentVariable("MONOMOD_DMD_TYPE") == "cecil",
            "Use the managed Cecil accessor generator on the standalone runtime");
        var patchType = typeof(Time2Work.Patches.ParkVisitorNotificationsPatch);
        // Initialize actual pinned-Harmony accessor delegates against installed
        // Game types, without constructing a Unity world, system or NativeList.
        RuntimeHelpers.RunClassConstructor(patchType.TypeHandle);
        check(patchType.GetField("Results", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null) != null,
            "Production NativeList field accessor binds through Harmony 2.2.2");
        check(patchType.GetField("SetVisible", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null) != null,
            "Production protected visible setter binds through Harmony 2.2.2");
        var districtPatch = typeof(Time2Work.Patches.ParkNightLandCollectionPatch);
        RuntimeHelpers.RunClassConstructor(districtPatch.TypeHandle);
        check(new[] { "Query", "GetDependency", "SetDependency" }.All(name => districtPatch.GetField(name,
            BindingFlags.NonPublic | BindingFlags.Static).GetValue(null) != null),
            "Production district query and ECS dependency getter/setter bind through pinned Harmony");
        var resultsField = AccessTools.Field(typeof(NotificationsSection), "m_NotificationsResult");
        check(resultsField != null && resultsField.FieldType == typeof(NativeList<Notification>) && !resultsField.IsStatic,
            "Installed notification result field has the exact expected instance type");
        var setter = AccessTools.PropertySetter(typeof(InfoSectionBase), "visible");
        check(setter != null && setter.ReturnType == typeof(void) && setter.GetParameters().Single().ParameterType == typeof(bool),
            "Installed section visible setter has the expected signature");
        var onUpdate = AccessTools.Method(typeof(NotificationsSection), "OnUpdate");
        var completeCalls = CalledMethods(onUpdate).Count(method => method.Name == "Complete" && method.DeclaringType.FullName == "Unity.Jobs.JobHandle");
        check(completeCalls == 2, "Installed notification OnUpdate completes both result producer jobs before the postfix");
        check(AccessTools.Method(typeof(NotificationsSection), "OnProcess") != null,
            "Installed notification presentation processing remains separate from result collection");
        Console.WriteLine("PASS: " + checks + " installed-game metadata/accessor checks (managed Cecil generator); no Unity instances, native calls, jobs or Harmony patches executed.");
        return 0;
    }

    private static IEnumerable<MethodBase> CalledMethods(MethodBase method)
    {
        var opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(OpCode)).Select(field => (OpCode)field.GetValue(null))
            .ToDictionary(opcode => unchecked((ushort)opcode.Value));
        byte[] il = method.GetMethodBody().GetILAsByteArray();
        for (int offset = 0; offset < il.Length;)
        {
            ushort value = il[offset++];
            if (value == 0xfe) value = (ushort)(0xfe00 | il[offset++]);
            OpCode opcode = opcodes[value];
            int size;
            switch (opcode.OperandType)
            {
                case OperandType.InlineNone: size = 0; break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar: size = 1; break;
                case OperandType.InlineVar: size = 2; break;
                case OperandType.InlineI8:
                case OperandType.InlineR: size = 8; break;
                case OperandType.InlineSwitch: size = 4 + BitConverter.ToInt32(il, offset) * 4; break;
                default: size = 4; break;
            }
            if (opcode.OperandType == OperandType.InlineMethod)
                yield return method.Module.ResolveMethod(BitConverter.ToInt32(il, offset));
            offset += size;
        }
    }
}

namespace Time2Work.Systems
{
    // Satisfies the production UI patch's generic system reference for compile;
    // this class is never instantiated and no game system is requested.
    public class CompanyDisableNightNotificationSystem : Game.GameSystemBase
    {
        internal Entity GetSuppressedVisitorNotificationPrefab() => Entity.Null;
        protected override void OnUpdate() { }
    }
}

namespace Time2Work.Utils
{
    internal static class ParkNightCostPolicy
    {
        internal static bool TryGetReductions(World world, out int general, out int park) { general = park = 0; return false; }
        internal static float DistrictFactor => 1f;
        internal static float LandFactor(World world) => 1f;
        internal static bool InDistrict(Entity building, EntityManager manager) => false;
        internal static bool IsEligible(Entity building, Entity prefab, EntityManager manager) => false;
        internal static float RelativeParkFactor(int general, int park) => 1f;
    }
}
