using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Game.Common;
using Game.Simulation;
using HarmonyLib;

namespace Time2Work.Utils
{
    internal static class HappinessTimeDataPatchContract
    {
        private static FieldInfo TargetField()
        {
            Type job = AccessTools.Inner(typeof(CitizenHappinessSystem), "CitizenHappinessJob");
            FieldInfo field = job == null ? null : AccessTools.Field(job, "m_TimeData");
            if (field == null || field.FieldType != typeof(TimeData))
                throw new NotSupportedException("Realistic Trips happiness/time correction: CitizenHappinessJob.m_TimeData contract changed.");
            return field;
        }

        internal static void ValidateOriginal()
        {
            int count = CountOriginalStores();
            if (count != 1) throw UnexpectedCount(count);
        }

        // Inspect metadata without asking Harmony to initialize a detour runtime.
        // This check runs before any vanilla system is disabled.
        internal static int CountOriginalStores()
        {
            var method = AccessTools.Method(typeof(CitizenHappinessSystem), "OnUpdate");
            var field = TargetField();
            byte[] body = method?.GetMethodBody()?.GetILAsByteArray();
            if (body == null) throw new NotSupportedException("CitizenHappinessSystem.OnUpdate IL is unavailable.");
            var opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null))
                .ToDictionary(op => unchecked((ushort)op.Value));
            int count = 0;
            for (int offset = 0; offset < body.Length;)
            {
                ushort value = body[offset++];
                if (value == 0xFE) value = (ushort)(0xFE00 | body[offset++]);
                OpCode code = opcodes[value];
                int size;
                switch (code.OperandType)
                {
                    case OperandType.InlineNone: size = 0; break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar: size = 1; break;
                    case OperandType.InlineVar: size = 2; break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR: size = 8; break;
                    case OperandType.InlineSwitch: size = 4 + 4 * BitConverter.ToInt32(body, offset); break;
                    default: size = 4; break;
                }
                if (code == OpCodes.Stfld && method.Module == field.Module &&
                    BitConverter.ToInt32(body, offset) == field.MetadataToken) count++;
                offset += size;
            }
            return count;
        }

        internal static List<CodeInstruction> Insert(IEnumerable<CodeInstruction> instructions, MethodInfo correction)
        {
            var source = instructions.ToList();
            var field = TargetField();
            RequireSingleStore(source, field);
            var result = new List<CodeInstruction>(source.Count + 1);
            foreach (var instruction in source)
            {
                if (instruction.opcode == OpCodes.Stfld && Equals(instruction.operand, field))
                {
                    var call = new CodeInstruction(OpCodes.Call, correction);
                    call.labels.AddRange(instruction.labels);
                    instruction.labels.Clear();
                    result.Add(call);
                }
                result.Add(instruction);
            }
            return result;
        }

        private static void RequireSingleStore(IEnumerable<CodeInstruction> instructions, FieldInfo field)
        {
            int count = instructions.Count(i => i.opcode == OpCodes.Stfld && Equals(i.operand, field));
            if (count != 1) throw UnexpectedCount(count);
        }

        private static NotSupportedException UnexpectedCount(int count) => new NotSupportedException(
            $"Realistic Trips happiness/time correction expected 1 m_TimeData store, found {count}. Feature cannot be patched safely.");
    }
}
