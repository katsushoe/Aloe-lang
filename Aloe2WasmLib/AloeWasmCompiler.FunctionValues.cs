using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0094 part 3: function values in direct WASM. A function value is an object record like in the VM: its class
/// name is "&lt;function&gt;" or "&lt;guarded-function&gt;", field 0 is the function index and the other fields are the
/// captured values. Each call signature gets a caller helper that compares the function index with every function the
/// module turns into a value with that signature and calls it with the owner (guarded), the captures and the arguments.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private sealed record FunctionValueTarget(int Function, int Captures, bool Guarded, EnumValueKind[] Parameters, EnumValueKind? Result);

    private static string FunctionValueSignature(Module module, Instruction instruction)
    {
        if (instruction.Operand1 <= 0 || instruction.Operand1 > module.Constants.Count ||
            module.Constants[instruction.Operand1 - 1].Kind != EnumValueKind.String)
            throw new NotSupportedException("Direct WASM requires the signature of a function value call.");
        return module.Constants[instruction.Operand1 - 1].AsString;
    }

    private static (EnumValueKind[] Parameters, EnumValueKind? Result) ParseFunctionValueSignature(string signature)
    {
        var arrow = signature.IndexOf("->", StringComparison.Ordinal);
        var parameters = signature[..arrow].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(SignatureKind).ToArray();
        var result = arrow + 2 == signature.Length ? (EnumValueKind?)null : SignatureKind(signature[(arrow + 2)..]);
        return (parameters, result);
    }

    /// <summary>A kind name, or the runtime name of a List, Set or Map (decision 0097 item 4).</summary>
    private static EnumValueKind SignatureKind(string name)
        => name.Contains(':') ? CollectionKind(name) : Enum.Parse<EnumValueKind>(name);

    /// <summary>Whether the module calls a function value whose signature names a List, Set or Map.</summary>
    private static bool CallsWithCollections(Module module)
        => module.Code.Any(i => i.Opcode == EnumOpcode.Syscall &&
            i.Operand0 is (int)EnumSyscall.FunctionValueCall or (int)EnumSyscall.FunctionValueCallWithOwner &&
            FunctionValueSignature(module, i).Contains(':'));

    /// <summary>The functions the module turns into values: PushConst type name, count, ObjectAllocate, StoreLocal, LoadLocal,
    /// 0, function index, ObjectFieldSet (see the compiler's EmitFunctionValue).</summary>
    private static List<FunctionValueTarget> FunctionValueTargets(Module module)
    {
        var targets = new List<FunctionValueTarget>();
        for (var ip = 0; ip + 7 < module.Code.Count; ip++)
        {
            if (module.Code[ip] is not { Opcode: EnumOpcode.PushConst } push || (uint)push.Operand0 >= (uint)module.Constants.Count ||
                module.Constants[push.Operand0].Kind != EnumValueKind.String ||
                module.Constants[push.Operand0].AsString is not ("<function>" or "<guarded-function>") ||
                !IsSyscall(module.Code[ip + 2], EnumSyscall.ObjectAllocate)) continue;
            var guarded = module.Constants[push.Operand0].AsString == "<guarded-function>";
            var captures = ConstantInt(module, module.Code[ip + 1]) - 1;
            var function = ConstantInt(module, module.Code[ip + 6]);
            if (targets.Any(t => t.Function == function)) continue;
            var types = module.Functions[function].ParameterTypes;
            var skip = captures + (guarded ? 1 : 0);
            targets.Add(new FunctionValueTarget(function, captures, guarded, types.Skip(skip).ToArray(), module.Functions[function].ReturnType));
        }
        return targets;
    }

    private static void AddFunctionValueCallers(Module module, ExceptionContext context, ObjectContext objects, int firstHelper,
        List<(int[], int?, Action<Stream>)> helpers)
    {
        List<FunctionValueTarget>? targets = null;
        foreach (var instruction in module.Code)
        {
            if (instruction.Opcode != EnumOpcode.Syscall ||
                instruction.Operand0 is not ((int)EnumSyscall.FunctionValueCall or (int)EnumSyscall.FunctionValueCallWithOwner)) continue;
            var withOwner = instruction.Operand0 == (int)EnumSyscall.FunctionValueCallWithOwner;
            var signature = FunctionValueSignature(module, instruction);
            if (objects.FunctionCallers.ContainsKey((withOwner, signature))) continue;
            targets ??= FunctionValueTargets(module);
            var (parameters, result) = ParseFunctionValueSignature(signature);
            var matching = targets.Where(t => t.Result == result && t.Parameters.SequenceEqual(parameters) && (withOwner || !t.Guarded)).ToArray();
            var record = NullableReference(RecordType);
            var wasmParameters = (withOwner ? new[] { record, record } : new[] { record })
                .Concat(parameters.Select(ToWasmValueType)).ToArray();
            objects.FunctionCallers.Add((withOwner, signature), firstHelper + helpers.Count);
            helpers.Add((wasmParameters, result is { } kind ? ToWasmValueType(kind) : null, s =>
            {
                var objectHelpers = context.FirstHelper + firstHelper;
                var value = withOwner ? 1 : 0;
                s.WriteByte(0);
                EmitLocal(s, 0x20, value); s.WriteByte(0xD1); // ref.is_null: calling an invalid function value fails, as in the VM
                s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, null); s.WriteByte(0x0B);
                foreach (var target in matching)
                {
                    EmitLocal(s, 0x20, value); EmitI64(s, 0); EmitHelperCall(s, objectHelpers, GetFieldHelper);
                    EmitUnbox(s, EnumValueKind.Int);
                    EmitI64(s, target.Function); s.WriteByte(0x51); // i64.eq
                    s.Write(new byte[] { 0x04, 0x40 }); // if
                    if (target.Guarded) EmitLocal(s, 0x20, 0); // the owner is this
                    var types = module.Functions[target.Function].ParameterTypes;
                    for (var capture = 0; capture < target.Captures; capture++)
                    {
                        EmitLocal(s, 0x20, value); EmitI64(s, capture + 1); EmitHelperCall(s, objectHelpers, GetFieldHelper);
                        EmitUnbox(s, types[capture + (target.Guarded ? 1 : 0)]);
                    }
                    for (var parameter = 0; parameter < parameters.Length; parameter++) EmitLocal(s, 0x20, value + 1 + parameter);
                    s.WriteByte(0x10); WriteU32(s, (uint)(context.FirstHelper - module.Functions.Count + target.Function));
                    s.WriteByte(0x0F); // return
                    s.WriteByte(0x0B);
                }
                EmitFailure(s, null); // the compiler only makes values of these functions
            }));
        }
    }
}
