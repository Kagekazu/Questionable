using Questionable.AutoGen.Lua;

namespace Questionable.AutoGen.Analysis;

internal sealed record HandIn(string? Sequence, string? Npc, string Item, int Count, bool HighQuality, IReadOnlyList<uint> Materia, bool AnyMateria)
{
    internal bool NeedsMateria => AnyMateria || Materia.Count > 0;

    // Each hand-in entry is a 14-value table: item, count, HQ, 5 materia/grade pairs, any materia.
    internal static IEnumerable<HandIn> Read(LuaProto proto)
    {
        if (string.Equals(proto.Name, "GetNpcTradeItemInfo", StringComparison.OrdinalIgnoreCase))
        {
            string? sequence = null, npc = null;
            for (int i = 0; i < proto.Code.Count; i++)
            {
                if (LuaInstruction.Op(proto.Code[i]) == LuaOp.GetTable && Value(proto, proto.Code[i]) is string symbol)
                {
                    if (symbol.StartsWith("SEQ_", StringComparison.Ordinal))
                        (sequence, npc) = (symbol, null);
                    else if (symbol.StartsWith("ACTOR", StringComparison.Ordinal))
                        npc = symbol;
                }

                if (LuaInstruction.Op(proto.Code[i]) != LuaOp.NewTable)
                    continue;

                List<object?> values = [];
                for (int j = i + 1; j < proto.Code.Count && LuaInstruction.Op(proto.Code[j]) != LuaOp.SetList; j++)
                    values.Add(Value(proto, proto.Code[j]));

                if (values.Count == 14 && values[0] is string item)
                {
                    List<uint> materia = [];
                    for (int m = 3; m < 13; m += 2)
                        if (Number(values[m]) is > 0 and var id)
                            materia.Add(id);
                    yield return new(sequence, npc, item, (int)Number(values[1]), values[2] is true, materia, Number(values[13]) > 0);
                }
            }
        }

        foreach (LuaProto child in proto.Protos)
            foreach (HandIn handIn in Read(child))
                yield return handIn;
    }

    private static object? Value(LuaProto proto, uint instruction) => LuaInstruction.Op(instruction) switch
    {
        LuaOp.LoadK => proto.Constants[LuaInstruction.Bx(instruction)],
        LuaOp.LoadBool => LuaInstruction.B(instruction) != 0,
        LuaOp.GetTable when LuaInstruction.IsConstant(LuaInstruction.C(instruction)) =>
            proto.ConstantString(LuaInstruction.ConstantIndex(LuaInstruction.C(instruction))),
        _ => null,
    };

    private static uint Number(object? value) => value is double d && d > 0 ? (uint)d : 0;
}
