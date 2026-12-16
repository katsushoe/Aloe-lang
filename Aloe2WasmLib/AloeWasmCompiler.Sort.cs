using System.Text.Json.Nodes;
using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0093 (W16 part 4): the sort standard filter in direct WASM. Every sort the compiler binds (int -32,
/// keyed struct -35, string -36, byte -38, bool -40 and the element/order form -43) becomes one builtin context with
/// function -32 and a three-character descriptor argument: the key kind, descending, and the struct field + 1.
/// Like the VM it reads every value until the input closes, sorts stably (LINQ OrderBy/OrderByDescending), then
/// writes one value per turn.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private const int SortInt = 0, SortString = 1, SortSmall = 2, SortFloat = 3, SortDecimal = 4;
    private const int StSorted = 8;
    private static readonly Failure SortBadInt = new("VmException", "The sort standard filter expects valid signed int32 values.");
    private static readonly Failure SortBadFloat = new("VmException", "The float sort standard filter expects float values.");

    private static bool IsSortFilter(int index) => index is -32 or -35 or -36 or -38 or -40 or -43;

    private static int SortKind(string type) => type switch
    {
        "int" => SortInt,
        "string" => SortString,
        "byte" or "bool" or "char" => SortSmall,
        "float" => SortFloat,
        "decimal" => SortDecimal,
        _ => throw new NotSupportedException($"Direct WASM does not support sorting {type} values.")
    };

    /// <summary>The descriptor of the sort bound at ip; -35 and -43 read their schema from the constant before the index.</summary>
    private static string SortDescriptor(Module module, int ip, int index)
    {
        JsonNode Schema()
        {
            if (ip < 2 || module.Code[ip - 2].Opcode != EnumOpcode.PushConst ||
                module.Constants[module.Code[ip - 2].Operand0] is not { Kind: EnumValueKind.String } text)
                throw new NotSupportedException("Direct WASM expects a constant sort schema.");
            return JsonNode.Parse(text.AsString) ?? throw new NotSupportedException("The sort schema is invalid.");
        }
        var (kind, descending, field) = index switch
        {
            -32 => (SortInt, false, -1),
            -36 => (SortString, false, -1),
            -38 or -40 => (SortSmall, false, -1),
            -43 => Schema() is var option
                ? (SortKind(option["element"]!.GetValue<string>()), option["descending"]?.GetValue<bool>() ?? false, -1)
                : default,
            _ => Schema() is var keyed
                ? (SortKind(keyed["fieldType"]?.GetValue<string>() ?? "int"), keyed["descending"]?.GetValue<bool>() ?? false,
                    keyed["fieldIndex"]!.GetValue<int>())
                : default
        };
        return new string(new[] { (char)kind, (char)(descending ? 1 : 0), (char)(field + 1) });
    }

    /// <summary>Adds SortStep(context) and its helpers; returns the step.</summary>
    private static int AddSortHelpers(ExceptionContext context, PipeContext p, Func<int[], int?, Action<Asm>, int[], int> add,
        Func<Asm, Asm> begin, StepParts parts)
    {
        var rec = NullableReference(RecordType);
        var str = NullableReference(StringType);
        int Add(int[] parameters, int? result, Action<Asm> body, params int[] locals) => add(parameters, result, body, locals);
        var decimals = context.Decimals >= 0;
        const byte I64GtS = 0x55, F32Eq = 0x5B, F32Lt = 0x5D, F32Sub = 0x93, Select = 0x1B;

        // SortKey(value, field): the struct field, or the value itself.
        var sortKey = Add(new[] { AnyRef, I32 }, AnyRef, a => a
            .Get(1).I32(0).Op(I32GeS).IfValue(AnyRef, b => b.Get(0).AsRecord().Get(1).ArrayGet(), b => b.Get(0)));
        // SortCheck(value, kind, field): the VM's IsSortableScalar for int (signed int32) and float (finite) keys. key 3, x 4, f 5
        var sortCheck = Add(new[] { AnyRef, I32, I32 }, null, a => a
            .Get(0).Get(2).H(sortKey).Set(3)
            .Get(1).I32(SortInt).Op(I32Eq).If(b => b
                .Get(3).Gc(0x16, IntBoxType).Gc(0x02, IntBoxType, 0).Tee(4).Get(4).Op(I32WrapI64).Op(I64ExtendI32S).Op(I64Ne)
                .If(c => c.Fail(SortBadInt)))
            .Get(1).I32(SortFloat).Op(I32Eq).If(b => b
                .Get(3).Gc(0x16, FloatBoxType).Gc(0x02, FloatBoxType, 0).Tee(5).Get(5).Op(F32Sub).Raw(s => s.Write(new byte[] { 0x43, 0, 0, 0, 0 }))
                .Op(F32Eq).Op(I32Eqz).If(c => c.Fail(SortBadFloat))),
            AnyRef, I64, F32);
        // SortCmp(x, y, kind, field): CompareSortScalars of the keys, as a sign.
        // x 4, y 5, a 6, b 7, p 8, q 9, f 10, g 11, i 12, n 13, c 14
        var sortCmp = Add(new[] { AnyRef, AnyRef, I32, I32 }, I32, a =>
        {
            a.Get(0).Get(3).H(sortKey).Set(0).Get(1).Get(3).H(sortKey).Set(1);
            a.Get(2).I32(SortInt).Op(I32Eq).If(b => b
                .Get(0).Gc(0x16, IntBoxType).Gc(0x02, IntBoxType, 0).Set(8)
                .Get(1).Gc(0x16, IntBoxType).Gc(0x02, IntBoxType, 0).Set(9)
                .Get(8).Get(9).Op(I64GtS).Get(8).Get(9).Op(I64LtS).Op(I32Sub).Return());
            a.Get(2).I32(SortSmall).Op(I32Eq).If(b => b
                .Get(0).AsInt31().Set(4).Get(1).AsInt31().Set(5)
                .Get(4).Get(5).Op(I32GtS).Get(4).Get(5).Op(I32LtS).Op(I32Sub).Return());
            a.Get(2).I32(SortFloat).Op(I32Eq).If(b => b
                .Get(0).Gc(0x16, FloatBoxType).Gc(0x02, FloatBoxType, 0).Set(10)
                .Get(1).Gc(0x16, FloatBoxType).Gc(0x02, FloatBoxType, 0).Set(11)
                .Get(10).Get(11).Op(F32Eq).If(c => c.I32(0).Return())
                .Get(10).Get(11).Op(F32Lt).IfValue(I32, c => c.I32(-1), c => c.I32(1)).Return());
            if (decimals)
                a.Get(2).I32(SortDecimal).Op(I32Eq).If(b => b
                    .Get(0).Gc(0x17, DecimalType).Get(1).Gc(0x17, DecimalType).Call(DecCmp).Return());
            a.Get(0).AsString().Set(6).Get(1).AsString().Set(7)
                .Get(6).Len().Set(4).Get(7).Len().Set(5)
                .Get(4).Get(5).Get(4).Get(5).Op(I32LtS).Op(Select).Set(13)
                .For(12, 0, b => b.Get(13), b => b
                    .Get(6).Get(12).StrGet().Get(7).Get(12).StrGet().Op(I32Sub).Tee(14).If(c => c.Get(14).Return()))
                .Get(4).Get(5).Op(I32Sub);
        }, I32, I32, str, str, I64, I64, F32, F32, I32, I32, I32);
        // SortAll(queue, descending, kind, field): every queued value, sorted stably (bottom-up merge sort).
        // arr 4, tmp 5, n 6, width 7, lo 8, mid 9, hi 10, i 11, j 12, k 13, swap 14, order 15
        var sortAll = Add(new[] { rec, I32, I32, I32 }, rec, a => a
            .Get(0).H(p.QCount).Tee(6).Gc(0x07, RecordType).Set(4)
            .For(11, 0, b => b.Get(6), b => b.Get(4).Get(11).Get(0).H(p.QPop).ArraySet())
            .Get(6).Gc(0x07, RecordType).Set(5)
            .I32(1).Set(7)
            .Loop(b => b
                .Get(7).Get(6).Op(I32GeS).BrIf(1)
                .I32(0).Set(8)
                .Loop(c => c
                    .Get(8).Get(6).Op(I32GeS).BrIf(1)
                    .Get(8).Get(7).Op(I32Add).Tee(9).Get(6).Get(9).Get(6).Op(I32LtS).Op(Select).Set(9)
                    .Get(8).Get(7).I32(2).Op(I32Mul).Op(I32Add).Tee(10).Get(6).Get(10).Get(6).Op(I32LtS).Op(Select).Set(10)
                    .Get(8).Set(11).Get(9).Set(12).Get(8).Set(13)
                    .Loop(d => d
                        .Get(13).Get(10).Op(I32GeS).BrIf(1)
                        // take the left value when the right run is done, or when it does not come after the right value
                        .Get(11).Get(9).Op(I32LtS).IfValue(I32,
                            e => e.Get(12).Get(10).Op(I32GeS).IfValue(I32, f => f.I32(1), f => f
                                .Get(4).Get(11).ArrayGet().Get(4).Get(12).ArrayGet().Get(2).Get(3).H(sortCmp).Set(15)
                                .Get(1).IfValue(I32, g => g.Get(15).I32(0).Op(I32GeS), g => g.Get(15).I32(0).Op(I32LeS))),
                            e => e.I32(0))
                        .IfElse(
                            e => e.Get(5).Get(13).Get(4).Get(11).ArrayGet().ArraySet().Get(11).I32(1).Op(I32Add).Set(11),
                            e => e.Get(5).Get(13).Get(4).Get(12).ArrayGet().ArraySet().Get(12).I32(1).Op(I32Add).Set(12))
                        .Get(13).I32(1).Op(I32Add).Set(13).Br(0))
                    .Get(10).Set(8).Br(0))
                .Get(4).Set(14).Get(5).Set(4).Get(14).Set(5)
                .Get(7).I32(1).Op(I32Shl).Set(7).Br(0))
            .Get(4),
            rec, rec, I32, I32, I32, I32, I32, I32, I32, I32, rec, I32);
        // SortStep(context): in 1, out 2, state 3, sorted 4, index 5, argument 6, value 7
        return Add(new[] { rec }, I32, a =>
        {
            Asm Char(Asm b, int position) => b.Get(6).I32(position).StrGet();
            Asm Field(Asm b) => Char(b, 2).I32(1).Op(I32Sub);
            begin(a).Get(0).Item(CtxState).AsInt31().Set(3).Get(0).Item(CtxArgument).AsString().Set(6);
            a.Get(3).I32(StSorted).Op(I32And).Op(I32Eqz).If(b =>
            {
                parts.InputCount(b).If(c =>
                {
                    parts.Pop(c).Set(7);
                    c.Get(7); Char(c, 0); Field(c).H(sortCheck);
                    c.Get(0).Item(CtxB).AsRecord().Get(7).H(p.QPush)
                        .Get(1).H(p.WakeWriter).I32(StepContinue).Return();
                });
                parts.InputOpen(b).If(c => parts.WaitInput(c));
                b.Put(0, CtxA, c => { c.Get(0).Item(CtxB).AsRecord(); Char(c, 1); Char(c, 0); Field(c).H(sortAll); });
                parts.SetState(b, 3, StSorted);
            });
            a.Get(0).Item(CtxA).AsRecord().Set(4).Get(0).Item(CtxIndex).AsInt31().Set(5);
            a.Get(5).Get(4).Gc(0x0F).Op(I32LtS).If(b =>
            {
                parts.CanWrite(b);
                parts.Output(b, c => c.Get(4).Get(5).ArrayGet());
                b.Put(0, CtxIndex, c => c.Get(5).I32(1).Op(I32Add).Int31())
                    .Get(2).H(p.WakeReader).Get(2).H(p.Schedule).I32(StepContinue).Return();
            });
            parts.Done(a);
        }, rec, rec, I32, rec, I32, str, AnyRef);
    }
}
