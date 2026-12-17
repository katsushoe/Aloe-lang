using System.Globalization;
using System.Text.Json.Nodes;
using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0093 (W16 part 3): the conditional/switch stage (-44, decisions 0055 and 0056) and the while (-51) and map (-52)
/// stages (decision 0077). The VM interprets the stage schema for every element; direct WASM compiles each bound schema to
/// typed code once. A stage context runs one step of the VM's RunConditionalStageQuantum or RunPipelineStageQuantum per
/// scheduler turn, like the other standard filters.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private const int StStopped = 8;
    private const int F32 = 0x7D, F64 = 0x7C;

    private sealed partial class Asm
    {
        public Stream Stream => _s;
    }
    /// <summary>Stage contexts use these function codes: -1000 - n (conditional), -2000 - n (while), -3000 - n (map).</summary>
    private const int ConditionalStageCode = -1000, WhileStageCode = -2000, MapStageCode = -3000;

    private static readonly Failure StageFloatCompare = new("VmException", "The conditional stage comparison expects float values.");

    /// <summary>One bound stage: its function code and parsed schema.</summary>
    private sealed record StageBinding(int Code, int Index, JsonNode Schema);

    /// <summary>The string filters a conditional stage action may apply (the VM's ConditionalStringActions).</summary>
    private static readonly int[] ConditionalStageActions = { -1, -2, -3, -4, -5, -11, -12, -13, -14, -19, -20, -22, -23, -25, -26 };

    private static bool IsStageFilter(int index) => index is -44 or -51 or -52;

    /// <summary>Records the stage bound at ip (the schema constant precedes the function index).</summary>
    private static void CollectStage(Module module, int ip, int index, PipeContext p)
    {
        if (ip < 2 || module.Code[ip - 2].Opcode != EnumOpcode.PushConst ||
            module.Constants[module.Code[ip - 2].Operand0] is not { Kind: EnumValueKind.String } schemaText)
            throw new NotSupportedException("Direct WASM expects a constant stage schema.");
        var schema = JsonNode.Parse(schemaText.AsString) ?? throw new NotSupportedException("The pipeline stage schema is invalid.");
        var count = p.Stages.Count(s => s.Index == index);
        var code = index switch { -44 => ConditionalStageCode, -51 => WhileStageCode, _ => MapStageCode } - count;
        p.Stages.Add(new StageBinding(code, index, schema));
        p.StageCodes[ip] = code;
        if (index == -44)
        {
            foreach (var action in schema["branches"]!.AsArray().Select(b => b!["action"]!).Append(schema["else"]!))
            {
                if (action["kind"]!.GetValue<string>() != "filter") continue;
                var filter = action["index"]!.GetValue<int>();
                if (!ConditionalStageActions.Contains(filter) || !WasmStandardFilters.Contains(filter))
                    throw new NotSupportedException($"Direct WASM does not yet support this standard filter ({filter}) (decision 0093).");
                if (!p.Builtins.Contains(filter)) p.Builtins.Add(filter);
            }
        }
        if (!p.Builtins.Contains(index)) p.Builtins.Add(index);
    }

    /// <summary>The value kind of a stage expression node (the compiler checked the types).</summary>
    private static EnumValueKind StageType(JsonNode node)
    {
        string Op(string name) => node[name]!.GetValue<string>();
        switch (Op("op"))
        {
            case "elem" or "field":
                return node["t"] is { } t ? StageKind(t.GetValue<string>())
                    : throw new NotSupportedException("Direct WASM needs a stage schema with value kinds; recompile the program.");
            case "lit": return StageKind(Op("k"));
            case "cmp" or "and" or "or" or "not": return EnumValueKind.Bool;
            case "concat": return EnumValueKind.String;
            case "neg": return StageType(node["e"]!) is EnumValueKind.Byte ? EnumValueKind.Int : StageType(node["e"]!);
            case "add" or "sub" or "mul" or "div" or "mod":
                var left = StageType(node["l"]!);
                var right = StageType(node["r"]!);
                if (left == EnumValueKind.Decimal || right == EnumValueKind.Decimal) return EnumValueKind.Decimal;
                if (left == EnumValueKind.Float || right == EnumValueKind.Float) return EnumValueKind.Float;
                return EnumValueKind.Int;
            default: throw new NotSupportedException("The pipeline stage schema is invalid.");
        }
    }

    private static EnumValueKind StageKind(string kind) => kind switch
    {
        "int" => EnumValueKind.Int,
        "byte" => EnumValueKind.Byte,
        "bool" => EnumValueKind.Bool,
        "string" => EnumValueKind.String,
        "char" => EnumValueKind.Char,
        "float" => EnumValueKind.Float,
        "decimal" => EnumValueKind.Decimal,
        _ => throw new NotSupportedException($"Direct WASM does not support {kind} values in pipeline stages.")
    };

    /// <summary>
    /// Emits a stage expression with the element in local 0. Scratch locals: 1-2 i64, 3-7 f32, 8-9 f64 (the layout of
    /// function scratch locals), then the decimal scratch.
    /// </summary>
    private static void EmitStageNode(Stream s, JsonNode node, Stack<EnumValueKind> stack, int floatCheck, int stringCompare)
    {
        string Op(string name) => node[name]!.GetValue<string>();
        void Emit(JsonNode child) => EmitStageNode(s, child, stack, floatCheck, stringCompare);
        var op = Op("op");
        switch (op)
        {
            case "elem":
            {
                var kind = StageType(node);
                EmitLocal(s, 0x20, 0);
                if (kind == EnumValueKind.String) EmitGc(s, 0x17, StringType); // a string element may be null
                else EmitUnbox(s, kind);
                stack.Push(kind);
                return;
            }
            case "field":
            {
                var kind = StageType(node);
                EmitLocal(s, 0x20, 0);
                EmitGc(s, 0x17, RecordType);
                EmitFieldGet(s, node["i"]!.GetValue<int>(), kind);
                stack.Push(kind);
                return;
            }
            case "lit":
            {
                var kind = StageKind(Op("k"));
                var text = Op("v");
                switch (kind)
                {
                    case EnumValueKind.Int: s.WriteByte(0x42); WriteS64(s, long.Parse(text, CultureInfo.InvariantCulture)); break;
                    case EnumValueKind.Float: s.WriteByte(0x43); WriteF32(s, (float)double.Parse(text, CultureInfo.InvariantCulture)); break;
                    case EnumValueKind.Decimal: EmitDecimalConstant(s, decimal.Parse(text, CultureInfo.InvariantCulture)); break;
                    case EnumValueKind.String: new Asm(s).Lit(RequireExceptions(s), text); break;
                    case EnumValueKind.Char: EmitI32(s, int.Parse(text, CultureInfo.InvariantCulture)); break;
                    case EnumValueKind.Bool: EmitI32(s, text == "true" ? 1 : 0); break;
                    default: throw new NotSupportedException("The pipeline stage literal is invalid.");
                }
                stack.Push(kind);
                return;
            }
            case "and" or "or":
                Emit(node["l"]!);
                stack.Pop();
                s.Write(new byte[] { 0x04, 0x7F }); // if (result i32)
                if (op == "and") Emit(node["r"]!); else EmitI32(s, 1);
                s.WriteByte(0x05);
                if (op == "and") EmitI32(s, 0); else Emit(node["r"]!);
                s.WriteByte(0x0B);
                stack.Pop();
                stack.Push(EnumValueKind.Bool);
                return;
            case "not":
                Emit(node["e"]!);
                s.WriteByte(0x45); // i32.eqz
                return;
            case "concat":
                Emit(node["l"]!);
                Emit(node["r"]!);
                stack.Pop();
                EmitHelperCall(s, RequireExceptions(s).FirstHelper, ConcatHelper);
                return;
            case "cmp":
            {
                var kind = StageKind(Op("k"));
                Emit(node["l"]!);
                if (kind == EnumValueKind.Float) EmitCallHelper(s, floatCheck);
                Emit(node["r"]!);
                if (kind == EnumValueKind.Float) EmitCallHelper(s, floatCheck);
                stack.Pop(); stack.Pop();
                var c = Op("c");
                switch (kind)
                {
                    case EnumValueKind.Int:
                        s.WriteByte(c switch { "==" => 0x51, "!=" => 0x52, "<" => 0x53, "<=" => 0x57, ">" => 0x55, _ => 0x59 });
                        break;
                    case EnumValueKind.Byte or EnumValueKind.Char or EnumValueKind.Bool:
                        s.WriteByte(c switch { "==" => 0x46, "!=" => 0x47, "<" => I32LtU, "<=" => I32LeU, ">" => I32GtU, _ => I32GeU });
                        break;
                    case EnumValueKind.Float:
                        s.WriteByte(c switch { "==" => 0x5B, "!=" => 0x5C, "<" => 0x5D, "<=" => 0x5F, ">" => 0x5E, _ => 0x60 });
                        break;
                    case EnumValueKind.Decimal or EnumValueKind.String:
                        if (kind == EnumValueKind.Decimal) EmitDecimalHelper(s, DecCmp);
                        else EmitCallHelper(s, stringCompare);
                        EmitI32(s, 0);
                        s.WriteByte(c switch { "==" => 0x46, "!=" => 0x47, "<" => 0x48, "<=" => 0x4C, ">" => 0x4A, _ => 0x4E });
                        break;
                }
                stack.Push(EnumValueKind.Bool);
                return;
            }
            case "neg":
            {
                var operand = StageType(node["e"]!);
                switch (operand)
                {
                    case EnumValueKind.Int or EnumValueKind.Byte: s.WriteByte(0x42); WriteS64(s, 0); stack.Push(EnumValueKind.Int); break;
                    case EnumValueKind.Float: s.WriteByte(0x43); WriteF32(s, 0); stack.Push(EnumValueKind.Float); break;
                    case EnumValueKind.Decimal: EmitDecimalConstant(s, 0m); stack.Push(EnumValueKind.Decimal); break;
                    default: throw new NotSupportedException("Unary '-' expects a numeric value.");
                }
                Emit(node["e"]!);
                EmitStageArithmetic(s, EnumOpcode.Sub, stack);
                return;
            }
            case "add" or "sub" or "mul" or "div" or "mod":
                Emit(node["l"]!);
                Emit(node["r"]!);
                EmitStageArithmetic(s, op switch
                {
                    "add" => EnumOpcode.Add, "sub" => EnumOpcode.Sub, "mul" => EnumOpcode.Mul, "div" => EnumOpcode.Div, _ => EnumOpcode.Mod
                }, stack);
                return;
            default:
                throw new NotSupportedException("The pipeline stage schema is invalid.");
        }
    }

    private static void EmitStageArithmetic(Stream s, EnumOpcode opcode, Stack<EnumValueKind> stack)
    {
        if (TryEmitDecimalBinary(s, opcode, stack)) return;
        if (stack.Peek() == EnumValueKind.Float || stack.ElementAt(1) == EnumValueKind.Float) EmitFloatBinary(s, stack, opcode, 3);
        else EmitIntBinary(s, stack, opcode, 1);
    }

    /// <summary>Adds the evaluation and step helpers of the bound stages (decision 0093 part 3).</summary>
    private static (int Conditional, int WhileMap) AddStageHelpers(ExceptionContext context, PipeContext p,
        Func<int[], int?, Action<Asm>, int[], int> add, int transform, Func<Asm, Asm> begin, StepParts parts)
    {
        if (p.Stages.Count == 0) return (-1, -1);
        var rec = NullableReference(RecordType);
        var str = NullableReference(StringType);
        int Add(int[] parameters, int? result, Action<Asm> body, params int[] locals) => add(parameters, result, body, locals);
        var decimals = context.Decimals >= 0;
        var locals = new List<int> { I64, I64, F32, F32, F32, F32, F32, F64, F64 };
        if (decimals) locals.Add(NullableReference(DecimalType));

        // FloatCheck(value): the VM's IsSortableScalar for float comparisons (finite values only).
        var floatCheck = Add(new[] { F32 }, F32, a => a
            .Get(0).Get(0).Op(0x5C).Get(0).Op(0x8B).Raw(t => { t.WriteByte(0x43); WriteF32(t, float.MaxValue); }).Op(0x5E).Op(I32Or)
            .If(b => b.Fail(StageFloatCompare)).Get(0));
        // StringCompare(x, y): string.CompareOrdinal (null first). n 2, i 3, d 4
        var stringCompare = Add(new[] { str, str }, I32, a => a
            .Get(0).Get(1).Op(RefEq).If(b => b.I32(0).Return())
            .Get(0).Op(RefIsNull).If(b => b.I32(-1).Return())
            .Get(1).Op(RefIsNull).If(b => b.I32(1).Return())
            .Get(0).Len().Get(1).Len().Get(0).Len().Get(1).Len().Op(I32LtS).Op(0x1B).Set(2) // select: min length
            .For(3, 0, b => b.Get(2), b => b
                .Get(0).Get(3).StrGet().Get(1).Get(3).StrGet().Op(I32Sub).Tee(4).If(c => c.Get(4).Return()))
            .Get(0).Len().Get(1).Len().Op(I32Sub),
            I32, I32, I32);

        // One evaluation helper per stage: conditional and while give an i32, map gives the boxed value.
        var evaluators = new Dictionary<int, int>();
        foreach (var stage in p.Stages)
        {
            var isMap = stage.Index == -52;
            evaluators[stage.Code] = Add(new[] { AnyRef }, isMap ? AnyRef : I32, a =>
            {
                var s = (CodeStream)a.Stream;
                if (decimals) s.DecimalScratch = 10;
                var stack = new Stack<EnumValueKind>();
                switch (stage.Index)
                {
                    case -44:
                        foreach (var branch in stage.Schema["branches"]!.AsArray())
                        {
                            EmitStageNode(s, branch!["cond"]!, stack, floatCheck, stringCompare);
                            stack.Clear();
                            a.If(b => b.I32(ActionCode(branch["action"]!)).Return());
                        }
                        a.I32(ActionCode(stage.Schema["else"]!));
                        break;
                    case -51:
                        EmitStageNode(s, stage.Schema["cond"]!, stack, floatCheck, stringCompare);
                        break;
                    default:
                        EmitStageNode(s, stage.Schema["expr"]!, stack, floatCheck, stringCompare);
                        EmitBox(s, stack.Pop());
                        break;
                }
            }, locals.ToArray());
        }
        int Dispatch(bool map) => Add(new[] { I32, AnyRef }, map ? AnyRef : I32, a =>
        {
            foreach (var stage in p.Stages.Where(s => (s.Index == -52) == map))
                a.Get(0).I32(stage.Code).Op(I32Eq).If(b => b.Get(1).H(evaluators[stage.Code]).Return());
            a.Op(0x00);
        });
        var evalI32 = Dispatch(false);
        var evalAny = Dispatch(true);

        // ConditionalStep(context): RunConditionalStageQuantum. in 1, out 2, value 3, action 4
        var conditional = Add(new[] { rec }, I32, a =>
        {
            begin(a);
            parts.InputCount(a).Op(I32Eqz).If(b => { parts.InputOpen(b).If(c => parts.WaitInput(c)); parts.Done(b).Return(); });
            parts.CanWrite(a);
            parts.Pop(a).Set(3)
                .Get(0).Item(CtxFunction).AsInt31().Get(3).H(evalI32).Tee(4)
                .If(b => parts.Output(b, c => c.Get(4).I32(1).Op(I32Eq)
                        .IfValue(AnyRef, d => d.Get(3), d => d.Get(3).AsString().NullStr().Get(4).H(transform)))
                    .Get(2).H(p.WakeReader))
                .Get(1).H(p.WakeWriter).Get(2).H(p.Schedule).I32(StepContinue);
        }, rec, rec, AnyRef, I32);
        // WhileMapStep(context): RunPipelineStageQuantum. in 1, out 2, value 3, state 4, function 5
        var whileMap = Add(new[] { rec }, I32, a =>
        {
            begin(a).Get(0).Item(CtxState).AsInt31().Set(4).Get(0).Item(CtxFunction).AsInt31().Set(5);
            parts.InputCount(a).Op(I32Eqz).If(b =>
            {
                parts.InputOpen(b).If(c => parts.WaitInput(c));
                b.Get(2).Item(PipeClosed).AsInt31().Op(I32Eqz).If(c => c.Get(2).H(p.Close)).I32(StepDone).Return();
            });
            a.Get(4).I32(StStopped).Op(I32And).If(b => { parts.Pop(b).Drop().Get(1).H(p.WakeWriter).I32(StepContinue).Return(); });
            parts.CanWrite(a);
            parts.Pop(a).Set(3)
                .Get(5).I32(MapStageCode).Op(I32GtS).If(b => b
                    .Get(5).Get(3).H(evalI32).Op(I32Eqz).If(c => parts.SetState(c, 4, StStopped)
                        .Get(2).Item(PipeClosed).AsInt31().Op(I32Eqz).If(d => d.Get(2).H(p.Close))
                        .Get(1).H(p.WakeWriter).I32(StepContinue).Return()));
            parts.Output(a, b => b.Get(5).I32(MapStageCode).Op(I32GtS).IfValue(AnyRef, c => c.Get(3), c => c.Get(5).Get(3).H(evalAny)))
                .Get(2).H(p.WakeReader).Get(1).H(p.WakeWriter).Get(2).H(p.Schedule).I32(StepContinue);
        }, rec, rec, AnyRef, I32, I32);
        return (conditional, whileMap);
    }

    private static int ActionCode(JsonNode action) => action["kind"]!.GetValue<string>() switch
    {
        "drop" => 0,
        "keep" => 1,
        _ => action["index"]!.GetValue<int>()
    };

    /// <summary>The pieces of a standard filter step that stage steps share.</summary>
    private sealed record StepParts(Func<Asm, Asm> InputCount, Func<Asm, Asm> InputOpen, Func<Asm, Asm> WaitInput, Func<Asm, Asm> Pop,
        Func<Asm, Asm> CanWrite, Func<Asm, Action<Asm>, Asm> Output, Func<Asm, int, int, Asm> SetState, Func<Asm, Asm> Done);
}
