using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0093 (W16 part 3): Result&lt;T&gt; values in direct WASM. A Result is the record [IsOk, Value, Error] with a
/// fourth marker field, so StructGet can raise the VM's InvalidOperationException for Value of an Err or Error of an Ok.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private const int ResultMarkerLength = 4;

    private static readonly Failure ResultValueOfErr = new("InvalidOperationException", "Result.Value requires an Ok result; check IsOk first.");
    private static readonly Failure ResultErrorOfOk = new("InvalidOperationException", "Result.Error requires an Err result; check IsOk first.");

    private static bool UsesResults(Module module)
        => module.Constants.Any(c => c.Kind == EnumValueKind.String && c.AsString.StartsWith("Result<", StringComparison.Ordinal));

    private static bool IsResultTypeName(Module module, Instruction pushName)
        => pushName.Opcode == EnumOpcode.PushConst && (uint)pushName.Operand0 < (uint)module.Constants.Count &&
           module.Constants[pushName.Operand0] is { Kind: EnumValueKind.String } name && name.AsString.StartsWith("Result<", StringComparison.Ordinal);

    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateResultHelpers(ExceptionContext context, int firstHelper)
    {
        context.ResultCheck = firstHelper;
        var rec = NullableReference(RecordType);
        return new (int[], int?, Action<Stream>)[]
        {
            // ResultCheck(record, field): the record, after the VM's IsOk check for Result records.
            (new[] { rec, I32 }, rec, s => new Asm(s).Raw(t => Locals(t, Array.Empty<int>()))
                .Get(0).Gc(0x0F).I32(ResultMarkerLength).Op(I32Eq).If(a => a
                    .Get(0).Item(0).AsInt31().Get(1).I32(2).Op(I32Eq).Op(I32Eq).If(b => b
                        .Get(1).I32(1).Op(I32Eq).IfElse(c => c.Fail(ResultValueOfErr), c => c.Fail(ResultErrorOfOk))))
                .Get(0))
        };
    }

    /// <summary>The filter `on error` handlers of the compiler's table: per filter type, (descriptor, function) in source order.</summary>
    private static Dictionary<string, List<(string Descriptor, int Function)>> ResultFilterHandlers(Module module)
    {
        const string marker = "\u0001aloe.error-handlers\n";
        var table = new Dictionary<string, List<(string, int)>>(StringComparer.Ordinal);
        foreach (var constant in module.Constants)
        {
            if (constant.Kind != EnumValueKind.String || !constant.AsString.StartsWith(marker, StringComparison.Ordinal)) continue;
            foreach (var line in constant.AsString[marker.Length..].Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('\t');
                if (parts.Length != 5 || parts[0] != "filter") continue;
                if (!table.TryGetValue(parts[1], out var list)) table.Add(parts[1], list = new());
                list.Add((parts[2], int.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture)));
            }
        }
        return table;
    }

    /// <summary>
    /// Runs a Result filter context in Entry (locals: 1 context, 4 exception, 5 error, 6 result, 7 output, 8 capacity).
    /// An exception leaving the bound becomes one Err: the first matching `on error` handler gives the Error, otherwise
    /// (or when the handler throws) the automatic conversion does; the Err is written once there is room and the output
    /// is closed (the VM's BeginResultFilterFailure and CompleteResultFilterFailure).
    /// </summary>
    private static void EmitResultFilterRun(Stream s, Module module, PipeContext p, int filter, List<(string Descriptor, int Function)> handlers)
    {
        var context = RequireExceptions(s);
        var rec = NullableReference(RecordType);
        void TryCatch(Action body)
        {
            s.Write(new byte[] { 0x1F, 0x40, 0x01, 0x00 }); WriteU32(s, (uint)context.AloeTag); s.WriteByte(0x00);
            body();
            s.WriteByte(0x0B);
        }
        var a = new Asm(s);
        s.Write(new byte[] { 0x02, 0x40 });
        s.WriteByte(0x02); WriteValueType(s, rec);
        TryCatch(() =>
        {
            a.Get(1).Item(CtxInput).AsRecord().Get(1).Item(CtxOutput).AsRecord();
            CallImport(s, p.ImportCount + filter);
            if (module.Functions[filter].ReturnType != null) a.Drop();
        });
        s.Write(new byte[] { 0x0C, 0x01 });
        s.WriteByte(0x0B);
        a.Set(4).I64(0).GSet(p.SyncDepth).NullRecord().Set(5);
        foreach (var (descriptor, function) in handlers)
        {
            a.Get(5).Op(RefIsNull);
            EmitCatchTest(s, new CatchClause(4, descriptor, false));
            a.Op(I32And).If(b =>
            {
                b.I64(1).GSet(p.SyncDepth);
                s.WriteByte(0x02); WriteValueType(s, rec);
                s.WriteByte(0x02); WriteValueType(s, rec);
                TryCatch(() => { b.Get(4); CallImport(s, p.ImportCount + function); b.Set(5); });
                b.Get(5).Br(1);
                s.WriteByte(0x0B);
                b.H(p.AutoError);
                s.WriteByte(0x0B);
                b.Set(5).I64(0).GSet(p.SyncDepth);
            });
        }
        a.Get(5).Op(RefIsNull).If(b => b.Get(4).H(p.AutoError).Set(5))
            .Get(5).Get(1).H(p.StampError).Set(5)
            .I32(0).Int31().I32(0).Int31().Get(5).I32(1).Int31().Gc(0x08, RecordType, ResultMarkerLength).Set(6)
            .Get(1).Item(CtxOutput).AsRecord().Set(7)
            .Loop(b => b
                .Get(7).Item(PipeClosed).AsInt31().BrIf(1)
                .Get(7).Item(PipeCapacity).AsInt31().Tee(8).I32(0).Op(I32GeS)
                .Get(7).Item(PipeValues).AsRecord().H(p.QCount).Get(8).Op(I32GeS).Op(I32And)
                .If(c => c.Get(7).Get(1).H(p.WaitWrite).I32(0).H(p.Yield).Br(1))
                .Get(7).Item(PipeValues).AsRecord().Get(6).H(p.QPush).Get(7).H(p.Close).Br(1));
        s.WriteByte(0x0B);
    }
}
