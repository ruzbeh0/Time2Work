using System.Reflection;
using System.Reflection.Emit;

internal record Instruction(OpCode Code, MemberInfo Member = null);

// Metadata-only inspection, adapted from the existing standalone diagnostic contracts.
internal static class Il
{
    private static readonly Dictionary<ushort, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null))
        .ToDictionary(c => unchecked((ushort)c.Value));

    internal static List<Instruction> Read(MethodBase method)
    {
        var bytes = method.GetMethodBody().GetILAsByteArray();
        var result = new List<Instruction>();
        for (int p = 0; p < bytes.Length;)
        {
            ushort value = bytes[p++];
            if (value == 0xfe) value = (ushort)(0xfe00 | bytes[p++]);
            var code = Codes[value];
            MemberInfo member = null;
            switch (code.OperandType)
            {
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                    member = method.Module.ResolveMember(BitConverter.ToInt32(bytes, p), method.DeclaringType.GetGenericArguments(),
                        method.IsGenericMethod ? method.GetGenericArguments() : Type.EmptyTypes);
                    p += 4; break;
                case OperandType.InlineI:
                case OperandType.InlineBrTarget:
                case OperandType.InlineSig:
                case OperandType.InlineString:
                case OperandType.ShortInlineR: p += 4; break;
                case OperandType.InlineI8:
                case OperandType.InlineR: p += 8; break;
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineVar: p++; break;
                case OperandType.InlineVar: p += 2; break;
                case OperandType.InlineSwitch: int count = BitConverter.ToInt32(bytes, p); p += 4 + count * 4; break;
                case OperandType.InlineNone: break;
                default: throw new InvalidOperationException(code.ToString());
            }
            result.Add(new Instruction(code, member));
        }
        return result;
    }
}
