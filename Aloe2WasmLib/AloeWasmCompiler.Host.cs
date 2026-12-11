using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0086 (W14): functions the host provides. extern static methods are imported from "aloe_extern" under their
/// binding name; log/log_ex and exit() call aloe.log and aloe.exit. Imports are added only for what a module uses.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private const string ExternModule = "aloe_extern";

    /// <summary>An imported function. TakesStrings: the host reads string arguments through aloe_string_length/char.</summary>
    private sealed record HostImport(string Module, string Name, int[] Parameters, int? Result, bool TakesStrings = false);

    private static HostImport PrintImport(EnumValueKind kind) => kind switch
    {
        EnumValueKind.Int => new("aloe", "print_int", new[] { I64 }, null),
        EnumValueKind.Float => new("aloe", "print_float", new[] { 0x7D }, null),
        EnumValueKind.Bool => new("aloe", "print_bool", new[] { I32 }, null),
        EnumValueKind.Byte => new("aloe", "print_byte", new[] { I32 }, null),
        EnumValueKind.Char => new("aloe", "print_char", new[] { I32 }, null),
        EnumValueKind.String => new("aloe", "print_string", new[] { ExternRef }, null, TakesStrings: true),
        _ => throw new InvalidOperationException("Unsupported print import type.")
    };

    private static readonly HostImport LogImport = new("aloe", "log", new[] { I32, ExternRef }, null, TakesStrings: true);
    private static readonly HostImport ExitImport = new("aloe", "exit", new[] { I32 }, null);
    private static readonly HostImport ErrorMessageImport = new("aloe", "error_message", new[] { ExternRef }, ExternRef);

    /// <summary>The function index of an import; the first (discovery) pass adds imports in the order they are used.</summary>
    private static int ImportIndex(List<HostImport> imports, HostImport import, bool collect)
    {
        var index = imports.FindIndex(existing => existing.Module == import.Module && existing.Name == import.Name);
        if (index >= 0) return index;
        if (!collect) throw new InvalidOperationException($"Import {import.Module}.{import.Name} was not discovered.");
        imports.Add(import);
        return imports.Count - 1;
    }

    /// <summary>The compiler emits an extern body as PushConst name, PushConst signature, Syscall HostCall, Return.</summary>
    private static bool IsExtern(Module module, int functionIndex)
        => TryReadExtern(module, functionIndex, out _, out _);

    private static bool TryReadExtern(Module module, int functionIndex, out string name, out string signature)
    {
        name = signature = "";
        var ip = module.Functions[functionIndex].EntryIp;
        if (ip + 3 >= module.Code.Count || !IsSyscall(module.Code[ip + 2], EnumSyscall.HostCall) ||
            module.Code[ip + 3].Opcode != EnumOpcode.Return ||
            ExternConstant(module, module.Code[ip]) is not { } bindingName ||
            ExternConstant(module, module.Code[ip + 1]) is not { } types || types.IndexOf(':') < 0)
            return false;
        name = bindingName;
        signature = types;
        return true;
    }

    private static string? ExternConstant(Module module, Instruction instruction)
        => instruction.Opcode == EnumOpcode.PushConst && (uint)instruction.Operand0 < (uint)module.Constants.Count &&
           module.Constants[instruction.Operand0].Kind == EnumValueKind.String
            ? module.Constants[instruction.Operand0].AsString
            : null;

    private static int ExternWasmType(char code) => code switch
    {
        'i' or 'e' => I64,
        'f' => 0x7D,
        'b' => I32,
        's' => ExternRef,
        _ => throw new NotSupportedException($"Direct WASM does not support extern type code '{code}'.")
    };

    /// <summary>
    /// Passes the parameters to the import and returns its result. In a module that handles exceptions, a JavaScript
    /// exception thrown by the implementation becomes HostException with the text aloe.error_message returns.
    /// </summary>
    private static void EmitExternBody(Stream s, Module module, int functionIndex, List<HostImport> imports, bool collect)
    {
        TryReadExtern(module, functionIndex, out var name, out var signature);
        if (!module.Code.Any(instruction => instruction.Opcode == EnumOpcode.Call && instruction.Operand0 == functionIndex))
        {
            s.WriteByte(0x00); // like the VM, an extern method nothing calls needs no implementation
            return;
        }
        var separator = signature.IndexOf(':');
        var parameters = signature[..separator].Select(ExternWasmType).ToArray();
        int? result = signature[separator + 1] == 'v' ? null : ExternWasmType(signature[separator + 1]);
        var import = ImportIndex(imports, new HostImport(ExternModule, name, parameters, result,
            TakesStrings: parameters.Contains(ExternRef)), collect);
        var context = Exceptions(s);
        if (context != null)
        {
            s.WriteByte(0x02); WriteValueType(s, ExternRef); // block: receives the thrown JavaScript value
            s.WriteByte(0x1F); WriteValueType(s, result ?? 0x40); // try_table
            s.Write(new byte[] { 0x01, 0x00 }); WriteU32(s, (uint)context.JsTag); s.WriteByte(0x00); // catch the JS tag -> the block
        }
        for (var i = 0; i < parameters.Length; i++)
        {
            EmitLocal(s, 0x20, i);
            if (parameters[i] == ExternRef) EmitGc(s, 0x1B); // extern.convert_any
        }
        s.WriteByte(0x10); WriteU32(s, (uint)import);
        if (context != null) s.WriteByte(0x0B); // try_table end
        if (result == ExternRef)
        {
            EmitGc(s, 0x1A); // any.convert_extern
            EmitGc(s, 0x17, StringType); // ref.cast null: the host made it with aloe_string_new
        }
        s.WriteByte(0x0F); // return
        if (context == null) return;
        s.WriteByte(0x0B); // block end: the JavaScript value
        s.WriteByte(0x10); WriteU32(s, (uint)ImportIndex(imports, ErrorMessageImport, collect));
        EmitGc(s, 0x1A); EmitGc(s, 0x17, StringType);
        const string typeName = nameof(Aloe.CommonLib.Exceptions.HostException);
        EmitI32(s, context.Offset(typeName)); EmitI32(s, typeName.Length); EmitGc(s, 0x09, StringType, 0); // array.new_data
        EmitGc(s, 0x08, RecordType, 2); // array.new_fixed: Message, TypeName
        EmitThrow(s);
    }

    /// <summary>
    /// Stack: level, message[, exception value], flag. Like the VM, log_ex appends " (TypeName: Message)" and a level
    /// other than exactly one LogLevel fails with VmException. The host receives the level value and the text.
    /// </summary>
    private static void EmitLogWrite(Stream s, Module module, int ip, Stack<EnumValueKind> stack, List<HostImport> imports,
        bool collect, int firstHelper, int scratch, int record, int text)
    {
        if (ip == 0 || module.Code[ip - 1].Opcode != EnumOpcode.PushConst || module.Constants[module.Code[ip - 1].Operand0].Kind != EnumValueKind.Int)
            throw new NotSupportedException("Direct WASM requires the LogWrite flag constant.");
        var withException = module.Constants[module.Code[ip - 1].Operand0].AsInt == 1;
        RequirePop(stack, EnumValueKind.Int, "LogWrite flag");
        s.WriteByte(0x1A); // drop the flag
        if (withException)
        {
            RequirePop(stack, EnumValueKind.Struct, "log_ex");
            EmitLocal(s, 0x21, record);
            void Append(string literal)
            {
                var context = RequireExceptions(s);
                EmitI32(s, context.Offset(literal)); EmitI32(s, literal.Length); EmitGc(s, 0x09, StringType, 0);
                EmitHelperCall(s, firstHelper, ConcatHelper);
            }
            void AppendField(int field)
            {
                EmitLocal(s, 0x20, record);
                EmitFieldGet(s, field, EnumValueKind.String);
                EmitHelperCall(s, firstHelper, ConcatHelper);
            }
            Append(" (");
            AppendField(1);
            Append(": ");
            AppendField(0);
            Append(")");
        }
        RequirePop(stack, EnumValueKind.String, "log message");
        RequirePop(stack, EnumValueKind.Int, "log level");
        EmitLocal(s, 0x21, text);
        EmitLocal(s, 0x21, scratch);
        // exactly one of 1, 2, 4, 8, 16 and 32
        EmitLocal(s, 0x20, scratch); s.WriteByte(0x42); WriteS64(s, 1); s.WriteByte(0x53); // i64.lt_s
        EmitLocal(s, 0x20, scratch); s.WriteByte(0x42); WriteS64(s, 32); s.WriteByte(0x55); // i64.gt_s
        s.WriteByte(0x72);
        EmitLocal(s, 0x20, scratch); EmitLocal(s, 0x20, scratch); s.WriteByte(0x42); WriteS64(s, 1); s.WriteByte(0x7D); // i64.sub
        s.WriteByte(0x83); // i64.and
        s.WriteByte(0x50); s.WriteByte(0x45); // i64.eqz, i32.eqz
        s.WriteByte(0x72); // i32.or
        EmitTrapIf(s, new Failure("VmException", "aloe.log needs exactly one LogLevel (Fatal, Error, Warn, Info, Debug or Trace)."));
        EmitLocal(s, 0x20, scratch); s.WriteByte(0xA7); // i32.wrap_i64
        EmitLocal(s, 0x20, text); EmitGc(s, 0x1B); // extern.convert_any
        s.WriteByte(0x10); WriteU32(s, (uint)ImportIndex(imports, LogImport, collect));
    }

    /// <summary>aloe.exit should end the run by throwing; Aloe catch and finally never see it. If it returns, the module traps.</summary>
    private static void EmitProcessExit(Stream s, Stack<EnumValueKind> stack, List<HostImport> imports, bool collect)
    {
        RequirePop(stack, EnumValueKind.Int, "exit");
        s.WriteByte(0xA7); // i32.wrap_i64: int values are within int32
        s.WriteByte(0x10); WriteU32(s, (uint)ImportIndex(imports, ExitImport, collect));
        s.WriteByte(0x00); // unreachable
    }

    private static bool NeedsStringBuilders(Module module, Layout layout)
        => Enumerable.Range(0, module.Functions.Count).Any(i => TryReadExtern(module, i, out _, out var signature) &&
            (signature[^1] == 's' || layout.Exceptions != null));

    private static readonly (int[] Parameters, int? Result, Action<Stream> Body)[] StringBuilderHelpers =
    {
        (new[] { I32 }, NullableReference(StringType), s => // aloe_string_new(length)
        {
            s.WriteByte(0);
            EmitLocal(s, 0x20, 0); EmitGc(s, 0x07, StringType); // array.new_default
        }),
        (new[] { NullableReference(StringType), I32, I32 }, null, s => // aloe_string_set_char(text, index, code unit)
        {
            s.WriteByte(0);
            EmitLocal(s, 0x20, 0); EmitLocal(s, 0x20, 1); EmitLocal(s, 0x20, 2);
            EmitGc(s, 0x0E, StringType); // array.set
        })
    };
}
