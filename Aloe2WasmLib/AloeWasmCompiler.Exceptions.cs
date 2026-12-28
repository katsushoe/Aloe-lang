using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0082: exception handling with try_table and one tag. An exception value is an array of its fields, which
/// always start with Message and TypeName; scalars are boxed. Modules without exceptions are emitted exactly as before.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private const int RecordType = GcTypeCount, IntBoxType = RecordType + 1, FloatBoxType = RecordType + 2;
    private const int ExceptionGcTypeCount = GcTypeCount + 3;
    private const int AnyRef = 0x6E, I31 = 0x6C;

    private const string ThrownExceptionCatchPrefix = "exception:";

    /// <summary>A runtime failure with the type name and message the VM reports.</summary>
    private sealed record Failure(string TypeName, string Message);

    private static readonly Failure IntOverflow = new("OverflowException", "Arithmetic operation resulted in an overflow.");
    private static readonly Failure DivisionByZero = new("ZeroDivisionException", "Division by zero.");
    private static readonly Failure ModuloByZero = new("ZeroDivisionException", "Modulo by zero.");
    private static readonly Failure BitwiseOperand = new("VmException", "Bitwise opcode requires signed int32 operands.");
    private static readonly Failure ShiftCount = new("ArgumentException", "Shift count must be from 0 to 31.");
    private static readonly Failure ArrayIndex = new("IndexOutOfRangeException", "Array index must be an int within 0..Length-1.");
    private static readonly Failure ArrayElement = new("VmException", "Array element must match its declared element type and range.");

    /// <summary>The GC types and helper functions a module needs.</summary>
    private sealed record Layout(int GcTypes, (int[] Parameters, int? Result, Action<Stream> Body)[] Helpers, ExceptionContext? Exceptions)
    {
        public bool UsesReferences => GcTypes != 0;

        /// <summary>The helper index of aloe_string_new (aloe_string_set_char follows), or -1.</summary>
        public int StringBuilders { get; private init; } = -1;

        /// <summary>Decision 0104: the host accessors of the boundary arrays and decimals, by export name.</summary>
        public (string Name, int Helper)[] BoundaryExports { get; private init; } = Array.Empty<(string, int)>();

        public static Layout Create(Module module)
        {
            var layout = UsesExceptions(module) ? new(ExceptionGcTypeCount, CreateExceptionHelpers(), new ExceptionContext(module))
                : AloeWasmCompiler.UsesReferences(module) ? new Layout(GcTypeCount, AloeWasmCompiler.Helpers, null)
                : new Layout(0, Array.Empty<(int[], int?, Action<Stream>)>(), null);
            if (UsesObjects(module)) // decision 0089: objects use the exception layout
                layout = layout with { Helpers = layout.Helpers.Concat(CreateObjectHelpers(module, layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (UsesObjectArrays(module)) // decision 0091: object arrays use the object layout
                layout = layout with { Helpers = layout.Helpers.Concat(CreateObjectArrayHelpers(layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (UsesReferenceArrays(module)) // decision 0097 item 5
                layout = layout with { Helpers = layout.Helpers.Concat(CreateReferenceArrayHelpers(layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (UsesLiveArrayChecks(module, layout.Exceptions))
                layout = layout with { Helpers = layout.Helpers.Concat(CreateLiveArrayHelpers(layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (UsesBoxes(module)) // decision 0091: boxes use the object layout
                layout = layout with { Helpers = layout.Helpers.Concat(CreateBoxHelpers(layout.Exceptions!, layout.Helpers.Length, UsesDecimals(module))).ToArray() };
            if (UsesCollections(module)) // decision 0091 (13c-2): collections use the exception layout
                layout = layout with { Helpers = layout.Helpers.Concat(CreateCollectionHelpers(layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (UsesDecimals(module)) // decision 0091 (13c-3): decimals use the exception layout and one more GC type
                layout = layout with { GcTypes = layout.GcTypes + 1, Helpers = layout.Helpers.Concat(CreateDecimalHelpers(layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (UsesParse(module)) // decision 0120: Parse uses the exception layout, and Decimal.Parse the decimal helpers
                layout = layout with { Helpers = layout.Helpers.Concat(CreateParseHelpers(layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (UsesArrayFill(module)) // decision 0123
                layout = layout with { Helpers = layout.Helpers.Concat(CreateArrayFillHelpers(layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (UsesTasks(module)) // decision 0090: Tasks use the object layout
                layout = layout with { Helpers = layout.Helpers.Concat(CreateTaskHelpers(module, layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (UsesResults(module)) // decision 0093 part 3: Result<T> records carry a marker
                layout = layout with { Helpers = layout.Helpers.Concat(CreateResultHelpers(layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (UsesPipes(module)) // decision 0093: the pipe scheduler uses the object layout
                layout = layout with { Helpers = layout.Helpers.Concat(CreatePipeHelpers(module, layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (UsesErrorHandler(module)) // decision 0097 item 6
                layout = layout with { Helpers = layout.Helpers.Concat(CreateErrorHandlerHelpers(module, layout.Exceptions!, layout.Helpers.Length)).ToArray() };
            if (NeedsStringBuilders(module, layout))
                layout = layout with { Helpers = layout.Helpers.Concat(StringBuilderHelpers).ToArray(), StringBuilders = layout.Helpers.Length };
            var boundary = CreateBoundaryHelpers(module, layout.Helpers.Length, out var boundaryExports); // decision 0104
            return boundary.Length == 0 ? layout
                : layout with { Helpers = layout.Helpers.Concat(boundary).ToArray(), BoundaryExports = boundaryExports };
        }
    }

    private sealed class ExceptionContext
    {
        private readonly Dictionary<string, int> _offsets = new(StringComparer.Ordinal);
        private int _length;

        public ExceptionContext(Module module)
        {
            if (Enumerable.Range(0, module.Functions.Count).Any(i => IsExtern(module, i)))
            {
                JsTag = 0; // an imported tag precedes the defined one
                AloeTag = 1;
            }
            _length = module.Constants.Where(c => c.Kind == EnumValueKind.String).Sum(c => c.AsString.Length * 2);
            // "Thrown|Base|...|BuiltinRoot" lines precede every throw of an exception value.
            for (var ip = 1; ip < module.Code.Count; ip++)
                if (IsSyscall(module.Code[ip], EnumSyscall.ExceptionThrow))
                    foreach (var line in ReferencedString(module, module.Code[ip - 1]).Split('\n'))
                        Chains[line.Split('|')[0]] = line.Split('|');
        }

        /// <summary>Each exception type the module can throw, with its bases.</summary>
        public Dictionary<string, string[]> Chains { get; } = new(StringComparer.Ordinal);

        /// <summary>Text used only by generated code; it follows the module's string constants in the data segment.</summary>
        public List<string> Text { get; } = new();

        /// <summary>The tag of Aloe exceptions.</summary>
        public int AloeTag { get; }

        /// <summary>The imported WebAssembly.JSTag that catches exceptions thrown by extern implementations, or -1.</summary>
        public int JsTag { get; } = -1;

        /// <summary>Objects, static fields and virtual calls (decision 0089), or null.</summary>
        public ObjectContext? Objects { get; set; }

        /// <summary>
        /// Decision 0097 item 6: the globals of set_error_handler (handler function index, LogLevel mask, and whether
        /// the last exception was thrown by Aloe code) and the helper that reports to it, or -1.
        /// </summary>
        public int ReportHandler { get; set; } = -1;
        public int ReportLevels { get; set; } = -1;
        public int ReportUserThrow { get; set; } = -1;
        public int ReportHelper { get; set; } = -1;
        public int ReportTickActive { get; set; } = -1;

        /// <summary>The Task runtime (decision 0090), or null.</summary>
        public TaskContext? Tasks { get; set; }

        /// <summary>The box helpers (decision 0091), or null.</summary>
        public BoxContext? Boxes { get; set; }

        /// <summary>The element get and set helpers of object arrays (decision 0091), relative to the first helper, or -1.</summary>
        public int ObjectArrays { get; set; } = -1;

        /// <summary>Decision 0097 item 5: the first helper of arrays with decimal, struct, array or List elements, or -1.</summary>
        public int ReferenceArrays { get; set; } = -1;

        /// <summary>Set once the print imports are known.</summary>
        public int FirstHelper { get; set; }

        /// <summary>The first helper that checks that an array is valid (one per array GC type), relative to the first helper, or -1.</summary>
        public int LiveArrays { get; set; } = -1;

        /// <summary>1 while the handler of set_error_handler runs, or -1.</summary>
        public int ReportActive { get; set; } = -1;

        /// <summary>The first collection helper (decision 0091, 13c-2), relative to the first helper, or -1.</summary>
        public int Collections { get; set; } = -1;

        /// <summary>The Result field check helper (decision 0093 part 3), relative to the first helper, or -1.</summary>
        public int ResultCheck { get; set; } = -1;

        /// <summary>The first decimal helper (decision 0091, 13c-3), relative to the first helper, or -1.</summary>
        public int Decimals { get; set; } = -1;

        /// <summary>The first helper of Integer.Parse and the others (decision 0120), relative to the first helper, or -1.</summary>
        public int Parse { get; set; } = -1;

        /// <summary>The first helper of new T[n] and Array.fill (decision 0123), relative to the first helper, or -1.</summary>
        public int ArrayFill { get; set; } = -1;

        /// <summary>The pipe scheduler (decision 0093), or null.</summary>
        public PipeContext? Pipes { get; set; }

        public int Offset(string text)
        {
            if (_offsets.TryGetValue(text, out var offset)) return offset;
            offset = _length;
            _offsets.Add(text, offset);
            Text.Add(text);
            _length += text.Length * 2;
            return offset;
        }
    }

    /// <summary>A function body; failures throw when the module handles exceptions and trap otherwise.</summary>
    private sealed class CodeStream : MemoryStream
    {
        public CodeStream(ExceptionContext? exceptions) => Exceptions = exceptions;

        public ExceptionContext? Exceptions { get; }

        /// <summary>The first collection scratch local (decision 0091, 13c-2), or -1.</summary>
        public int CollectionScratch { get; set; } = -1;

        /// <summary>The decimal scratch local (decision 0091, 13c-3), or -1.</summary>
        public int DecimalScratch { get; set; } = -1;

        /// <summary>The anyref scratch local of PipeTryRead (decision 0093), or -1.</summary>
        public int PipeScratch { get; set; } = -1;

        /// <summary>The local with the pending cleanup exception at the function's entry (see TaskContext.Pending), or -1.</summary>
        public int PendingScratch { get; set; } = -1;

        /// <summary>An empty stream with the same context and scratch locals.</summary>
        public CodeStream Fork() => new(Exceptions) { CollectionScratch = CollectionScratch, DecimalScratch = DecimalScratch, PipeScratch = PipeScratch, PendingScratch = PendingScratch };
    }

    /// <summary>
    /// An open WASM block. Synthetic frames do not exist in AloeBC, so branches skip them. Kind (pipe modules, decision
    /// 0093): 1 for an IF, 2 for an IF after its ELSE. IsCleanup: the body of a finally that runs for the caught exception.
    /// </summary>
    private readonly record struct ControlFrame(int Height, bool Synthetic = false, int CaughtLocal = -1, int Kind = 0, bool IsCleanup = false);

    /// <summary>IsCleanup: a finally handler; Stamp: the clock local of its try (decision 0090); Depth: its call depth local (0093).</summary>
    private sealed record CatchClause(int Local, string? Descriptor, bool IsFirst, bool IsCleanup = false, int Stamp = 0, int Depth = 0);

    private static bool UsesExceptions(Module module)
        => module.Code.Any(i => i.Opcode is EnumOpcode.TryBegin or EnumOpcode.StructCreate || IsSyscall(i, EnumSyscall.ExceptionThrow)) ||
           module.Functions.Any(f => f.ReturnType == EnumValueKind.Struct || f.LocalTypes.Contains(EnumValueKind.Struct)) ||
           UsesObjects(module) || UsesCollections(module) || UsesDecimals(module) || UsesPipes(module) || UsesErrorHandler(module) || UsesParse(module) || UsesArrayFill(module);

    private static bool IsSyscall(Instruction instruction, EnumSyscall syscall)
        => instruction.Opcode == EnumOpcode.Syscall && instruction.Operand0 == (int)syscall;

    private static ExceptionContext? Exceptions(Stream s) => (s as CodeStream)?.Exceptions;

    private static ExceptionContext RequireExceptions(Stream s)
        => Exceptions(s) ?? throw new InvalidOperationException("Exception code requires an exception module.");

    private static int ThrowHelper => Helpers.Length;
    private static int CopyHelper => Helpers.Length + 1;
    private static int WithHelper => Helpers.Length + 2;

    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateExceptionHelpers()
    {
        var record = NullableReference(RecordType);
        return Helpers.Concat(new (int[], int?, Action<Stream>)[]
        {
            (new[] { I32, I32, I32, I32 }, null, s => // message offset and length, type name offset and length
            {
                s.WriteByte(0);
                EmitUserThrowFlag(s, 0);
                EmitLocal(s, 0x20, 0); EmitLocal(s, 0x20, 1); EmitGc(s, 0x09, StringType, 0); // array.new_data
                EmitLocal(s, 0x20, 2); EmitLocal(s, 0x20, 3); EmitGc(s, 0x09, StringType, 0);
                EmitGc(s, 0x08, RecordType, 2); // array.new_fixed
                EmitThrow(s);
            }),
            (new[] { record, I32 }, record, s => // the first fields of an exception value
            {
                WriteU32(s, 1); WriteU32(s, 1); WriteValueType(s, record);
                EmitLocal(s, 0x20, 1); EmitGc(s, 0x07, RecordType); // array.new_default
                EmitLocal(s, 0x21, 2);
                EmitLocal(s, 0x20, 2); EmitI32(s, 0);
                EmitLocal(s, 0x20, 0); EmitI32(s, 0); EmitLocal(s, 0x20, 1);
                EmitGc(s, 0x11, RecordType, RecordType); // array.copy
                EmitLocal(s, 0x20, 2);
            }),
            (new[] { record, AnyRef, I32 }, record, s => // a copy with one field replaced
            {
                s.WriteByte(0);
                EmitLocal(s, 0x20, 0); EmitLength(s, 0);
                EmitHelperCall(s, RequireExceptions(s).FirstHelper, CopyHelper);
                EmitLocal(s, 0x22, 0); // local.tee
                EmitLocal(s, 0x20, 2); EmitLocal(s, 0x20, 1);
                EmitGc(s, 0x0E, RecordType); // array.set
                EmitLocal(s, 0x20, 0);
            })
        }).ToArray();
    }

    private static void WriteExceptionGcTypes(Stream s)
    {
        s.Write(new byte[] { 0x5E, AnyRef, 0x01 }); // exception value: (array (mut anyref))
        s.Write(new byte[] { 0x5F, 0x01, I64, 0x00 }); // boxed int or enum field
        s.Write(new byte[] { 0x5F, 0x01, 0x7D, 0x00 }); // boxed float field
    }

    private static void EmitThrow(Stream s) { s.WriteByte(0x08); WriteU32(s, (uint)(Exceptions(s)?.AloeTag ?? 0)); }

    /// <summary>Throws the failure when the module handles exceptions; otherwise, or for a null failure, traps.</summary>
    private static void EmitFailure(Stream s, Failure? failure)
    {
        if (failure != null && Exceptions(s) is { } context)
        {
            EmitI32(s, context.Offset(failure.Message)); EmitI32(s, failure.Message.Length);
            EmitI32(s, context.Offset(failure.TypeName)); EmitI32(s, failure.TypeName.Length);
            EmitHelperCall(s, context.FirstHelper, ThrowHelper);
        }
        s.WriteByte(0x00); // unreachable
    }

    private static Dictionary<int, CatchClause> FindCatchClauses(Module module, int start, int end, int firstLocal, int firstStamp,
        bool tasks, out int firstDepth)
    {
        firstDepth = firstStamp + (tasks ? Enumerable.Range(start, end - start).Count(ip => module.Code[ip].Opcode == EnumOpcode.TryBegin) : 0);
        var depth = firstDepth;
        var clauses = new Dictionary<int, CatchClause>();
        for (var ip = start; ip < end; ip++)
        {
            if (module.Code[ip].Opcode != EnumOpcode.TryBegin) continue;
            var table = module.Code[ip].Operand0;
            if (table <= ip || table >= end || module.Code[table].Opcode != EnumOpcode.TryCatch)
                throw new NotSupportedException("Direct WASM requires a catch table for TryBegin.");
            for (var entry = table; entry < end && module.Code[entry].Opcode == EnumOpcode.TryCatch; entry++)
                clauses.Add(module.Code[entry].Operand0, new CatchClause(firstLocal,
                    module.Code[entry].Operand1 is 0 or AloeCatchDescriptor.Cleanup ? null : module.Constants[module.Code[entry].Operand1 - 1].AsString,
                    entry == table, module.Code[entry].Operand1 == AloeCatchDescriptor.Cleanup, firstStamp, depth));
            firstLocal++;
            depth++;
            firstStamp++;
        }
        return clauses;
    }

    private static void EmitTryBegin(Stream s, Stack<ControlFrame> controls, int height)
    {
        s.WriteByte(0x02); WriteValueType(s, NullableReference(RecordType)); // block: receives the caught value
        controls.Push(new ControlFrame(height, Synthetic: true));
        s.Write(new byte[] { 0x1F, 0x40, 0x01, 0x00 }); // try_table (catch the Aloe tag -> the block above)
        WriteU32(s, (uint)RequireExceptions(s).AloeTag); s.WriteByte(0x00);
        controls.Push(new ControlFrame(height, Synthetic: true));
    }

    private static void EmitSyntheticEnd(Stream s, Stack<ControlFrame> controls, Stack<EnumValueKind> stack)
    {
        if (controls.Count == 0 || !controls.Peek().Synthetic) throw new InvalidOperationException("Exception region is not properly nested.");
        TrimStack(stack, controls.Pop().Height);
        s.WriteByte(0x0B);
    }

    /// <summary>Clauses are tested in order; each body is an if (or a block for catch-all) that the bytecode branches out of.</summary>
    private static void EmitCatchBegin(Stream s, CatchClause clause, Stack<ControlFrame> controls, Stack<EnumValueKind> stack)
    {
        EmitSyntheticEnd(s, controls, stack); // the handler block, or the previous clause
        if (clause.IsFirst) EmitLocal(s, 0x21, clause.Local);
        if (clause.IsFirst && Exceptions(s)?.Pipes is { } pipes) // decision 0093: the depth at the try
        {
            EmitLocal(s, 0x20, clause.Depth); EmitGlobal(s, 0x24, pipes.SyncDepth);
        }
        if (clause.IsFirst) EmitPending(s, controls); // the exception may come out of an inner finally
        var tasks = Exceptions(s)?.Tasks;
        if (clause.Descriptor == null && (tasks == null || clause.IsCleanup)) s.WriteByte(0x02);
        else
        {
            if (clause.Descriptor == null) EmitI32(s, 1);
            else EmitCatchTest(s, clause);
            if (tasks != null) EmitTaskCatchCondition(s, clause, tasks);
            s.WriteByte(0x04);
        }
        s.WriteByte(0x40);
        controls.Push(new ControlFrame(stack.Count, Synthetic: true, CaughtLocal: clause.Local, IsCleanup: clause.IsCleanup));
        if (clause.IsCleanup) EmitPending(s, controls);
    }

    private static int PendingScratch(Stream s) => (s as CodeStream)?.PendingScratch ?? -1;

    /// <summary>
    /// Sets TaskContext.Pending for code inside the open blocks: the exception of the innermost finally that runs for an
    /// exception, or the value at the function's entry. Only an exception leaves such a finally (the compiler rejects
    /// return, break and continue there), so the handlers are the only places that restore it.
    /// </summary>
    private static void EmitPending(Stream s, IEnumerable<ControlFrame> controls)
    {
        if (PendingScratch(s) < 0) return;
        EmitLocal(s, 0x20, controls.Where(frame => frame.IsCleanup).Select(frame => frame.CaughtLocal).DefaultIfEmpty(PendingScratch(s)).First());
        EmitGlobal(s, 0x24, Exceptions(s)!.Tasks!.Pending);
    }

    /// <summary>At the catch table: closes the last clause and passes an exception that no clause handles on.</summary>
    private static void EmitCatchTable(Stream s, Module module, int ip, Stack<ControlFrame> controls, Stack<EnumValueKind> stack)
    {
        if (module.Code[ip - 1].Opcode == EnumOpcode.TryCatch) return;
        var caught = controls.Peek().CaughtLocal;
        EmitSyntheticEnd(s, controls, stack);
        for (; ip < module.Code.Count && module.Code[ip].Opcode == EnumOpcode.TryCatch; ip++)
            if (module.Code[ip].Operand1 == AloeCatchDescriptor.Cleanup ||
                module.Code[ip].Operand1 == 0 && Exceptions(s)?.Tasks == null) return; // a Task module's catch-all may decline
        EmitLocal(s, 0x20, caught);
        EmitThrow(s);
    }

    private static void EmitCatchTest(Stream s, CatchClause clause)
    {
        var chains = RequireExceptions(s).Chains;
        if (clause.Descriptor!.StartsWith(ThrownExceptionCatchPrefix, StringComparison.Ordinal))
        {
            var declared = clause.Descriptor[ThrownExceptionCatchPrefix.Length..];
            EmitTypeNameTest(s, clause.Local, chains.Values.Where(chain => chain.Contains(declared)).Select(chain => chain[0]));
            return;
        }
        if (!AloeExceptionTypes.TryResolve(clause.Descriptor, out var catchType))
            throw new InvalidOperationException($"Unknown exception type '{clause.Descriptor}'.");
        if (catchType == typeof(Exception)) { EmitI32(s, 1); return; }
        bool Handles(string builtin) => AloeExceptionTypes.TryResolve(builtin, out var type) && catchType.IsAssignableFrom(type);
        EmitTypeNameTest(s, clause.Local, AloeExceptionTypes.Names.Where(Handles)
            .Concat(chains.Values.Where(chain => Handles(chain[^1])).Select(chain => chain[0])).Distinct(StringComparer.Ordinal));
    }

    private static void EmitTypeNameTest(Stream s, int local, IEnumerable<string> names)
    {
        var context = RequireExceptions(s);
        EmitI32(s, 0);
        foreach (var name in names)
        {
            EmitLocal(s, 0x20, local);
            EmitFieldGet(s, 1, EnumValueKind.String);
            EmitI32(s, context.Offset(name)); EmitI32(s, name.Length); EmitGc(s, 0x09, StringType, 0);
            EmitHelperCall(s, context.FirstHelper, EqualHelper);
            s.WriteByte(0x72); // i32.or
        }
    }

    private static void EmitCaught(Stream s, Stack<ControlFrame> controls)
    {
        foreach (var frame in controls)
        {
            if (frame.CaughtLocal < 0) continue;
            EmitLocal(s, 0x20, frame.CaughtLocal);
            return;
        }
        throw new InvalidOperationException("The caught exception is used outside a catch region.");
    }

    /// <summary>Converts an AloeBC branch depth to a WASM label, skipping the frames added for exception regions.</summary>
    private static uint BranchLabel(Stack<ControlFrame> controls, int depth)
    {
        var label = 0;
        foreach (var frame in controls)
        {
            if (!frame.Synthetic && depth-- == 0) return (uint)label;
            label++;
        }
        return checked((uint)(label + depth));
    }

    private static void EmitBox(Stream s, EnumValueKind kind)
    {
        switch (kind)
        {
            case EnumValueKind.Int: EmitGc(s, 0x00, IntBoxType); break; // struct.new
            case EnumValueKind.Float: EmitGc(s, 0x00, FloatBoxType); break;
            case EnumValueKind.Bool or EnumValueKind.Byte or EnumValueKind.Char: EmitGc(s, 0x1C); break; // ref.i31
            case EnumValueKind.String or EnumValueKind.Decimal or EnumValueKind.Object or EnumValueKind.Struct or EnumValueKind.Task or EnumValueKind.Null: break;
            case var array when IsArray(array): break;
            default: throw new NotSupportedException(
                $"Direct WASM cannot box {(IsCollection(kind) ? Collection(kind).Name : kind.ToString())} values.");
        }
    }

    private static void EmitFieldGet(Stream s, int index, EnumValueKind kind)
    {
        EmitI32(s, index);
        EmitGc(s, 0x0B, RecordType); // array.get
        switch (kind)
        {
            case EnumValueKind.Int: EmitGc(s, 0x16, IntBoxType); EmitGc(s, 0x02, IntBoxType, 0); break; // ref.cast, struct.get
            case EnumValueKind.Float: EmitGc(s, 0x16, FloatBoxType); EmitGc(s, 0x02, FloatBoxType, 0); break;
            case EnumValueKind.Bool or EnumValueKind.Byte or EnumValueKind.Char:
                s.Write(new byte[] { 0xFB, 0x16, I31 }); EmitGc(s, 0x1E); break; // ref.cast i31, i31.get_u
            case EnumValueKind.String: EmitGc(s, 0x17, StringType); break; // ref.cast null
            default: EmitUnbox(s, kind); break; // struct, object and array fields (decision 0091)
        }
    }

    private static void EmitFieldSet(Stream s, int index, Stack<EnumValueKind> stack)
    {
        if (stack.Count == 0) throw new InvalidOperationException("Stack underflow at StructSet.");
        EmitBox(s, stack.Pop());
        RequirePop(stack, EnumValueKind.Struct, "StructSet");
        EmitI32(s, index);
        EmitHelperCall(s, RequireExceptions(s).FirstHelper, WithHelper);
        stack.Push(EnumValueKind.Struct);
    }

    private static string ReferencedString(Module module, Instruction pushIndex)
        => module.Constants[checked((int)module.Constants[pushIndex.Operand0].AsInt)].AsString;

    /// <summary>
    /// Lowers the instruction groups the compiler emits for exception values, starting at their first PushConst:
    /// a literal (type name, fields, StructCreate), throw, a catch binding, a type test and a cast.
    /// Returns the number of instructions consumed after the first, or -1.
    /// </summary>
    private static int TryEmitExceptionGroup(Stream s, Module module, FunctionInfo function, int ip, int end,
        Stack<EnumValueKind> stack, Stack<ControlFrame> controls, int scratchRecord)
    {
        if (Exceptions(s) is not { } context) return -1;
        var last = ip + 1;
        while (last < end && module.Code[last].Opcode is EnumOpcode.PushConst or EnumOpcode.LoadLocal) last++;
        if (last >= end) return -1;
        var count = last - ip; // instructions before the one that uses them
        var instruction = module.Code[last];
        if (instruction.Opcode == EnumOpcode.StructCreate && instruction.Operand0 == count - 1)
        {
            for (var field = ip + 1; field < last; field++)
            {
                var value = module.Code[field];
                if (value.Opcode == EnumOpcode.PushConst) EmitConst(s, module, value.Operand0, stack);
                else
                {
                    EnsureLocal(function, value.Operand0);
                    EmitLocal(s, 0x20, value.Operand0);
                    stack.Push(function.LocalTypes[value.Operand0]);
                }
                EmitBox(s, stack.Pop());
            }
            if (IsResultTypeName(module, module.Code[ip]))
            {
                EmitI32(s, 1); EmitGc(s, 0x1C); // ref.i31: the Result marker (decision 0093 part 3)
                EmitGc(s, 0x08, RecordType, count);
                stack.Push(EnumValueKind.Struct);
                return count;
            }
            EmitGc(s, 0x08, RecordType, count - 1); // array.new_fixed
            stack.Push(EnumValueKind.Struct);
            return count;
        }
        if (instruction.Opcode != EnumOpcode.Syscall) return -1;
        switch ((EnumSyscall)instruction.Operand0)
        {
            case EnumSyscall.ExceptionThrow when count == 1:
                RequirePop(stack, EnumValueKind.Struct, "ExceptionThrow");
                EmitUserThrowFlag(s, 1);
                EmitThrow(s);
                return count;
            case EnumSyscall.CaughtExceptionValue when count == 2:
                EmitCaught(s, controls);
                stack.Push(EnumValueKind.Struct);
                return count;
            case EnumSyscall.ExceptionTypeTest when count == 1:
                RequirePop(stack, EnumValueKind.Struct, "ExceptionTypeTest");
                EmitLocal(s, 0x21, scratchRecord);
                EmitTypeNameTest(s, scratchRecord, ReferencedString(module, module.Code[ip]).Split('|'));
                stack.Push(EnumValueKind.Bool);
                return count;
            case EnumSyscall.ExceptionCast when count == 3:
            {
                var fieldCount = checked((int)module.Constants[module.Code[ip + 2].Operand0].AsInt);
                RequirePop(stack, EnumValueKind.Struct, "ExceptionCast");
                EmitLocal(s, 0x21, scratchRecord);
                EmitTypeNameTest(s, scratchRecord, ReferencedString(module, module.Code[ip]).Split('|'));
                s.WriteByte(0x45); // i32.eqz
                EmitLength(s, scratchRecord); EmitI32(s, fieldCount); s.WriteByte(0x49); // i32.lt_u
                s.WriteByte(0x72); // i32.or
                EmitTrapIf(s, new Failure("InvalidCastException",
                    $"The exception value cannot be cast to '{ReferencedString(module, module.Code[ip + 1])}'."));
                EmitLocal(s, 0x20, scratchRecord); EmitI32(s, fieldCount);
                EmitHelperCall(s, context.FirstHelper, CopyHelper);
                stack.Push(EnumValueKind.Struct);
                return count;
            }
            default:
                return -1;
        }
    }

    /// <summary>
    /// Functions called by the host turn an uncaught exception into a trap, as in modules without exceptions. Decision
    /// 0104: functions with reference parameters also trap on an invalid (null) argument.
    /// </summary>
    private static int[] ExportWrappers(Module module, Layout layout)
        => Enumerable.Range(0, module.Functions.Count).Where(i => IsExportable(module.Functions[i]) && !IsExtern(module, i) &&
            (layout.Exceptions != null || module.Functions[i].ParameterTypes.Any(IsReference))).ToArray();

    private static void EmitExportWrapper(Stream s, FunctionInfo function, int functionIndex)
    {
        s.WriteByte(0);
        for (var parameter = 0; parameter < function.ParameterCount; parameter++)
        {
            if (!IsReference(function.ParameterTypes[parameter])) continue;
            EmitLocal(s, 0x20, parameter); s.WriteByte(0xD1); // ref.is_null
            s.Write(new byte[] { 0x04, 0x40, 0x00, 0x0B }); // if: unreachable
        }
        if (Exceptions(s) == null)
        {
            for (var parameter = 0; parameter < function.ParameterCount; parameter++) EmitLocal(s, 0x20, parameter);
            s.WriteByte(0x10); WriteU32(s, (uint)functionIndex);
            return;
        }
        s.WriteByte(0x02); WriteValueType(s, NullableReference(RecordType)); // block
        s.WriteByte(0x1F); // try_table
        WriteValueType(s, function.ReturnType is { } result ? ToWasmValueType(result) : 0x40);
        s.Write(new byte[] { 0x01, 0x00 }); // catch the Aloe tag -> the block above
        WriteU32(s, (uint)RequireExceptions(s).AloeTag); s.WriteByte(0x00);
        for (var parameter = 0; parameter < function.ParameterCount; parameter++) EmitLocal(s, 0x20, parameter);
        s.WriteByte(0x10); WriteU32(s, (uint)functionIndex);
        s.WriteByte(0x0B);
        s.WriteByte(0x0F); // return
        s.WriteByte(0x0B);
        EmitReportFatal(s);
        s.WriteByte(0x00); // unreachable
    }
}
