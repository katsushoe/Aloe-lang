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

    private static readonly Failure ExitOutsideMain = new("VmException",
        "exit() can be called only from main and functions it calls synchronously, not from Object, Task, filter or error handler code.");

    private static readonly HostImport LogImport = new("aloe", "log", new[] { I32, ExternRef }, null, TakesStrings: true);
    private static readonly HostImport ExitImport = new("aloe", "exit", new[] { I32 }, null);
    private static readonly HostImport ErrorMessageImport = new("aloe", "error_message", new[] { ExternRef }, ExternRef);
    private static readonly HostImport ReadLineImport = new("aloe", "read_line", Array.Empty<int>(), ExternRef);
    private static readonly HostImport SleepImport = new("aloe", "sleep", new[] { I32 }, null);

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
        EmitUserThrowFlag(s, 0);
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
        EmitExitCheck(s);
        s.WriteByte(0xA7); // i32.wrap_i64: int values are within int32
        s.WriteByte(0x10); WriteU32(s, (uint)ImportIndex(imports, ExitImport, collect));
        s.WriteByte(0x00); // unreachable
    }

    /// <summary>Decision 0076: exit() fails in a Task entry, in a filter context and in the handler of set_error_handler.</summary>
    private static void EmitExitCheck(Stream s)
    {
        if (Exceptions(s) is not { } context) return;
        if (context.Tasks is { } tasks)
        {
            EmitGlobal(s, 0x23, tasks.Current); s.WriteByte(0xD1); s.WriteByte(0x45); // ref.is_null, i32.eqz
            EmitTrapIf(s, ExitOutsideMain);
        }
        if (context.Pipes is { } pipes)
        {
            EmitGlobal(s, 0x23, pipes.Running); s.WriteByte(0xD1);
            s.Write(new byte[] { 0x04, I32 }); EmitI32(s, 0); s.WriteByte(0x05); // if (result i32) 0 else the id; main is 0
            EmitGlobal(s, 0x23, pipes.Running); EmitI32(s, CtxId); EmitGc(s, 0x0B, RecordType);
            s.Write(new byte[] { 0xFB, 0x16, I31 }); EmitGc(s, 0x1D); // ref.cast i31, i31.get_s
            s.WriteByte(0x0B);
            EmitTrapIf(s, ExitOutsideMain);
        }
        if (context.ReportActive >= 0)
        {
            EmitGlobal(s, 0x23, context.ReportActive); s.WriteByte(0xA7); // i32.wrap_i64
            EmitTrapIf(s, ExitOutsideMain);
        }
    }

    /// <summary>
    /// Decision 0097 item 6: readLine() calls aloe.read_line, which returns a string made with aloe_string_new. Like the
    /// VM at the end of input, a null result is the empty string.
    /// </summary>
    private static void EmitReadLine(Stream s, Stack<EnumValueKind> stack, List<HostImport> imports, bool collect)
    {
        s.WriteByte(0x02); WriteValueType(s, NullableReference(StringType)); // block: the string
        s.WriteByte(0x02); s.WriteByte(0x40); // block: a null result
        s.WriteByte(0x10); WriteU32(s, (uint)ImportIndex(imports, ReadLineImport, collect));
        EmitGc(s, 0x1A); // any.convert_extern
        EmitGc(s, 0x17, StringType); // ref.cast null
        s.WriteByte(0xD6); WriteU32(s, 1); // br_on_non_null to the outer block
        s.WriteByte(0x0B);
        EmitI32(s, 0); EmitGc(s, 0x07, StringType); // array.new_default: the empty string
        s.WriteByte(0x0B);
        stack.Push(EnumValueKind.String);
    }

    /// <summary>Decision 0097 item 6: sleep(ms) checks the duration like the VM, then calls aloe.sleep.</summary>
    private static void EmitSleep(Stream s, Stack<EnumValueKind> stack, List<HostImport> imports, bool collect, int scratch)
    {
        RequirePop(stack, EnumValueKind.Int, "sleep");
        EmitLocal(s, 0x22, scratch); // local.tee
        s.WriteByte(0x42); WriteS64(s, int.MaxValue); s.WriteByte(0x56); // i64.gt_u: negative values are large unsigned
        EmitTrapIf(s, new Failure("VmException", "sleep(ms) expects a non-negative int within Int32 range."));
        EmitLocal(s, 0x20, scratch); s.WriteByte(0xA7); // i32.wrap_i64
        s.WriteByte(0x10); WriteU32(s, (uint)ImportIndex(imports, SleepImport, collect));
    }

    private static bool UsesErrorHandler(Module module) => module.Code.Any(i => IsSyscall(i, EnumSyscall.ErrorHandlerSet));

    /// <summary>Functions that set_error_handler accepts: (level: LogLevel, message: string, ex: ExceptionInfo): void.</summary>
    private static bool IsReportHandlerShape(FunctionInfo function)
        => function.ReturnType == null && function.ParameterTypes.SequenceEqual(new[] { EnumValueKind.Int, EnumValueKind.String, EnumValueKind.Struct });

    /// <summary>Stack: function index (-1 clears), LogLevel mask. The last registration wins, as in the VM.</summary>
    private static void EmitErrorHandlerSet(Stream s, Stack<EnumValueKind> stack)
    {
        var context = RequireExceptions(s);
        RequirePop(stack, EnumValueKind.Int, "set_error_handler levels");
        RequirePop(stack, EnumValueKind.Int, "set_error_handler handler");
        if (context.ReportTickActive >= 0)
        {
            EmitGlobal(s, 0x23, context.ReportTickActive); s.WriteByte(0xA7); // i32.wrap_i64
            EmitTrapIf(s, new Failure("VmException", "The error handler cannot be changed while tick() is processing the CallBuffer."));
        }
        EmitGlobal(s, 0x24, context.ReportLevels);
        EmitGlobal(s, 0x24, context.ReportHandler);
    }

    /// <summary>Calls the Tick helper with the tick-active flag set, clearing it however the Tick ends.</summary>
    private static void EmitTickWithFlag(Stream s, int tick)
    {
        if (Exceptions(s) is not { ReportTickActive: >= 0 } context)
        {
            EmitCallHelper(s, tick);
            return;
        }
        s.Write(new byte[] { 0x02, 0x40 }); // block: done
        s.WriteByte(0x02); WriteValueType(s, NullableReference(RecordType)); // block: the exception
        s.Write(new byte[] { 0x1F, 0x40, 0x01, 0x00 }); WriteU32(s, (uint)context.AloeTag); s.WriteByte(0x00);
        EmitI64(s, 1); EmitGlobal(s, 0x24, context.ReportTickActive);
        EmitCallHelper(s, tick);
        s.WriteByte(0x0B);
        EmitI64(s, 0); EmitGlobal(s, 0x24, context.ReportTickActive);
        s.Write(new byte[] { 0x0C, 0x01 }); // br to done
        s.WriteByte(0x0B);
        EmitI64(s, 0); EmitGlobal(s, 0x24, context.ReportTickActive);
        EmitThrow(s);
        s.WriteByte(0x0B);
    }

    /// <summary>Records whether the exception being thrown comes from Aloe code (1) or from the runtime (0).</summary>
    private static void EmitUserThrowFlag(Stream s, long value)
    {
        if (Exceptions(s) is not { ReportUserThrow: >= 0 } context) return;
        EmitI64(s, value);
        EmitGlobal(s, 0x24, context.ReportUserThrow);
    }

    /// <summary>Stack: the uncaught exception record. Reports it to the registered handler, if any; the caller then traps.</summary>
    private static void EmitReportFatal(Stream s)
    {
        if (Exceptions(s) is not { ReportHelper: >= 0 } context) return;
        EmitHelperCall(s, context.FirstHelper, context.ReportHelper);
    }

    /// <summary>
    /// Decision 0097 item 6: an exception that leaves a function the host called is reported to the handler at
    /// LogLevel.Fatal when its mask includes Fatal, with the VM's message (TypeName: Message for exceptions thrown by
    /// Aloe code, the Message for runtime failures) and an ExceptionInfo copy. Any exception inside the handler is ignored.
    /// </summary>
    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateErrorHandlerHelpers(Module module, ExceptionContext context, int firstHelper)
    {
        var objects = context.Objects ??= new ObjectContext { FirstHelper = firstHelper };
        context.ReportHandler = objects.AddGlobal(I64, -1);
        context.ReportLevels = objects.AddGlobal(I64, 0);
        context.ReportUserThrow = objects.AddGlobal(I64, 0);
        context.ReportActive = objects.AddGlobal(I64, 0);
        context.ReportHelper = firstHelper;
        if (UsesTasks(module)) context.ReportTickActive = objects.AddGlobal(I64, 0); // like the VM, not while tick() runs
        var handlers = Enumerable.Range(0, module.Functions.Count).Where(i => IsReportHandlerShape(module.Functions[i])).ToArray();
        return new (int[], int?, Action<Stream>)[]
        {
            (new[] { NullableReference(RecordType) }, null, s =>
            {
                s.WriteByte(0);
                EmitGlobal(s, 0x23, context.ReportHandler); EmitI64(s, 0); s.WriteByte(0x53); // i64.lt_s: no handler
                EmitGlobal(s, 0x23, context.ReportLevels); EmitI64(s, 1); s.WriteByte(0x83); s.WriteByte(0x50); // Fatal not in the mask
                s.WriteByte(0x72); // i32.or
                s.Write(new byte[] { 0x04, 0x40, 0x0F, 0x0B }); // if return end
                EmitI64(s, 1); EmitGlobal(s, 0x24, context.ReportActive);
                s.Write(new byte[] { 0x02, 0x40, 0x1F, 0x40, 0x01, 0x02, 0x00 }); // block, try_table (catch_all -> block)
                foreach (var handler in handlers)
                {
                    EmitGlobal(s, 0x23, context.ReportHandler); EmitI64(s, handler); s.WriteByte(0x51); // i64.eq
                    s.Write(new byte[] { 0x04, 0x40 });
                    EmitI64(s, 1); // LogLevel.Fatal
                    EmitGlobal(s, 0x23, context.ReportUserThrow); s.WriteByte(0x50); // i64.eqz
                    s.WriteByte(0x04); WriteValueType(s, NullableReference(StringType));
                    EmitLocal(s, 0x20, 0); EmitFieldGet(s, 0, EnumValueKind.String);
                    s.WriteByte(0x05); // else: TypeName: Message
                    EmitLocal(s, 0x20, 0); EmitFieldGet(s, 1, EnumValueKind.String);
                    EmitI32(s, context.Offset(": ")); EmitI32(s, 2); EmitGc(s, 0x09, StringType, 0); // array.new_data
                    EmitHelperCall(s, context.FirstHelper, ConcatHelper);
                    EmitLocal(s, 0x20, 0); EmitFieldGet(s, 0, EnumValueKind.String);
                    EmitHelperCall(s, context.FirstHelper, ConcatHelper);
                    s.WriteByte(0x0B);
                    EmitLocal(s, 0x20, 0); EmitI32(s, 2); EmitHelperCall(s, context.FirstHelper, CopyHelper); // ExceptionInfo
                    s.WriteByte(0x10); WriteU32(s, (uint)(context.FirstHelper - module.Functions.Count + handler));
                    s.WriteByte(0x0B);
                }
                s.Write(new byte[] { 0x0B, 0x0B }); // try_table end, block end
                EmitI64(s, 0); EmitGlobal(s, 0x24, context.ReportActive);
            })
        };
    }

    private static bool UsesReadLine(Module module) => module.Code.Any(i => IsSyscall(i, EnumSyscall.HostReadLine));

    private static bool NeedsStringBuilders(Module module, Layout layout)
        => UsesReadLine(module) || BoundaryKinds(module).Overlaps(new[] { EnumValueKind.String, EnumValueKind.StringArray }) || // decision 0104
           Enumerable.Range(0, module.Functions.Count).Any(i => TryReadExtern(module, i, out _, out var signature) &&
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
