using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using System.Buffers.Binary;
using System.Text;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Minimal AloeBC -> WebAssembly backend for the v0.1 core subset.
/// Supported values: Int(i64), Float(f32), Bool(i32), Byte(i32), Char(i32 UTF-16 code unit),
/// and strings, arrays and exception values as WasmGC references (decisions 0081 and 0082). Supported control flow is structured.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    public byte[] Compile(Module module)
    {
        ArgumentNullException.ThrowIfNull(module);
        s_collections = new List<CollectionInfo>(); // decision 0091 (13c-2)
        s_floatPrint = s_floatPrintFound = false; // decision 0096
        try { return CompileModule(WithCollectionKinds(module)); }
        finally { s_collections = null; s_floatPrint = s_floatPrintFound = false; }
    }

    private byte[] CompileModule(Module module)
    {
        ValidateModule(module);

        var layout = Layout.Create(module);
        // Reuse stack-type validation to discover only the typed output imports used by this module.
        var printImports = new List<HostImport>();
        for (var i = 0; i < module.Functions.Count; i++)
            EmitFunctionBody(new CodeStream(layout.Exceptions) { CollectionScratch = 0, DecimalScratch = 0, PipeScratch = 0 }, module, i, printImports, collectPrintImports: true);
        if (s_floatPrintFound && !s_floatPrint)
        {
            // decision 0096: a printed float becomes text in the module, with the decimal helpers
            s_floatPrint = true;
            layout = Layout.Create(module);
            printImports.Clear();
            for (var i = 0; i < module.Functions.Count; i++)
                EmitFunctionBody(new CodeStream(layout.Exceptions) { CollectionScratch = 0, DecimalScratch = 0, PipeScratch = 0 }, module, i, printImports, collectPrintImports: true);
        }
        if (layout.Exceptions?.Pipes is { } pipes) // decision 0093: the scheduler's host imports
        {
            pipes.SwitchImport = ImportIndex(printImports, PipeSwitchImport, collect: true);
            pipes.DeadlockImport = ImportIndex(printImports, PipeDeadlockImport, collect: true);
            pipes.ImportCount = printImports.Count;
        }
        if (layout.Exceptions != null) layout.Exceptions.FirstHelper = printImports.Count + module.Functions.Count;

        using var output = new MemoryStream();
        output.Write(new byte[] { 0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00 });

        WriteSection(output, 1, section => WriteTypeSection(section, module, printImports, layout));
        if (printImports.Count > 0 || layout.Exceptions?.JsTag >= 0)
            WriteSection(output, 2, section => WritePrintImportSection(section, module, printImports, layout));
        WriteSection(output, 3, section => WriteFunctionSection(section, module, printImports.Count, layout));
        if (layout.Exceptions != null)
            WriteSection(output, 13, section => // one tag whose type follows all other types
            {
                WriteU32(section, 1);
                section.WriteByte(0x00);
                WriteU32(section, (uint)(layout.GcTypes + module.Functions.Count + printImports.Count + layout.Helpers.Length));
                // with an imported JS tag (decision 0086) this defined tag is tag 1
            });
        if (module.Code.Any(instruction => instruction.Opcode == EnumOpcode.Syscall &&
            instruction.Operand0 is (int)EnumSyscall.GCSetDebug or (int)EnumSyscall.GCGetDebug) || layout.Exceptions?.Objects?.GlobalCount > 1)
            WriteSection(output, 6, section => WriteGlobalSection(section, layout.Exceptions?.Objects));
        WriteSection(output, 7, section => WriteExportSection(section, module, printImports, layout));
        if (layout.UsesReferences) WriteSection(output, 12, section => WriteU32(section, 1)); // data count, required by array.new_data
        WriteSection(output, 10, section => WriteCodeSection(section, module, printImports, layout));
        if (layout.UsesReferences) WriteSection(output, 11, section => WriteStringDataSection(section, module, layout));
        return output.ToArray();
    }

    private static void ValidateModule(Module module)
    {
        if (module.Functions.Count == 0)
            throw new NotSupportedException("WASM backend requires at least one function.");
        if ((uint)module.EntryPointIndex >= (uint)module.Functions.Count)
            throw new InvalidOperationException("EntryPointIndex is out of range.");

        foreach (var f in module.Functions)
        {
            if (!f.HasTypeMetadata)
                throw new NotSupportedException($"Function '{f.Name}' has no type metadata; aloe2wasm v0.1 requires typed functions.");
            foreach (var t in f.ParameterTypes) EnsureValueType(t, $"parameter of {f.Name}");
            foreach (var t in f.LocalTypes) EnsureValueType(t, $"local of {f.Name}");
            if (f.ReturnType is { } rt) EnsureValueType(rt, $"return type of {f.Name}");
        }
    }

    private static void EnsureValueType(EnumValueKind kind, string where)
    {
        if (kind is not (EnumValueKind.Int or EnumValueKind.Float or EnumValueKind.Bool or EnumValueKind.Byte or EnumValueKind.Char) && !IsReference(kind))
            throw new NotSupportedException($"aloe2wasm v0.1 does not support {kind} in {where}.");
    }

    private static void WriteTypeSection(Stream s, Module module, List<HostImport> printImports, Layout layout)
    {
        WriteU32(s, (uint)(module.Functions.Count + printImports.Count + layout.GcTypes + layout.Helpers.Length +
            (layout.Exceptions == null ? 0 : layout.Exceptions.JsTag >= 0 ? 2 : 1)));
        if (layout.UsesReferences) WriteGcTypes(s);
        if (layout.Exceptions != null) WriteExceptionGcTypes(s);
        if (UsesDecimals(module)) WriteDecimalGcType(s); // decision 0091 (13c-3)
        foreach (var f in module.Functions)
        {
            s.WriteByte(0x60);
            WriteU32(s, (uint)f.ParameterTypes.Count);
            foreach (var t in f.ParameterTypes) WriteValueType(s, ToWasmValueType(t));
            if (f.ReturnType is { } rt)
            {
                WriteU32(s, 1);
                WriteValueType(s, ToWasmValueType(rt));
            }
            else
            {
                WriteU32(s, 0);
            }
        }
        foreach (var import in printImports)
        {
            s.WriteByte(0x60);
            WriteU32(s, (uint)import.Parameters.Length);
            foreach (var parameter in import.Parameters) WriteValueType(s, parameter);
            WriteU32(s, import.Result.HasValue ? 1u : 0u);
            if (import.Result is { } result) WriteValueType(s, result);
        }
        foreach (var helper in layout.Helpers)
        {
            s.WriteByte(0x60);
            WriteU32(s, (uint)helper.Parameters.Length);
            foreach (var parameter in helper.Parameters) WriteValueType(s, parameter);
            WriteU32(s, helper.Result.HasValue ? 1u : 0u);
            if (helper.Result is { } result) WriteValueType(s, result);
        }
        if (layout.Exceptions == null) return;
        s.WriteByte(0x60); // exception tag: one exception value
        WriteU32(s, 1); WriteValueType(s, NullableReference(RecordType));
        WriteU32(s, 0);
        if (layout.Exceptions.JsTag < 0) return;
        s.WriteByte(0x60); // WebAssembly.JSTag: the thrown JavaScript value
        WriteU32(s, 1); WriteValueType(s, ExternRef);
        WriteU32(s, 0);
    }

    private static void WritePrintImportSection(Stream s, Module module, List<HostImport> printImports, Layout layout)
    {
        var jsTag = layout.Exceptions?.JsTag >= 0;
        WriteU32(s, (uint)(printImports.Count + (jsTag ? 1 : 0)));
        for (var i = 0; i < printImports.Count; i++)
        {
            WriteName(s, printImports[i].Module);
            WriteName(s, printImports[i].Name);
            s.WriteByte(0x00); // function import; defined function types retain their original indices
            WriteU32(s, (uint)(layout.GcTypes + module.Functions.Count + i));
        }
        if (!jsTag) return;
        WriteName(s, "aloe");
        WriteName(s, "js_tag");
        s.WriteByte(0x04); // tag import
        s.WriteByte(0x00); // exception attribute
        WriteU32(s, (uint)(layout.GcTypes + module.Functions.Count + printImports.Count + layout.Helpers.Length + 1));
    }

    private static void WriteFunctionSection(Stream s, Module module, int importCount, Layout layout)
    {
        var firstType = layout.GcTypes;
        var helperCount = layout.Helpers.Length;
        var wrappers = ExportWrappers(module, layout);
        WriteU32(s, (uint)(module.Functions.Count + helperCount + wrappers.Length));
        for (var i = 0; i < module.Functions.Count; i++)
            WriteU32(s, (uint)(firstType + i));
        for (var i = 0; i < helperCount; i++)
            WriteU32(s, (uint)(firstType + module.Functions.Count + importCount + i));
        foreach (var function in wrappers)
            WriteU32(s, (uint)(firstType + function));
    }

    private static void WriteExportSection(Stream s, Module module, List<HostImport> printImports, Layout layout)
    {
        var exports = new List<(string Name, int Index)>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var wrappers = ExportWrappers(module, layout);
        int Exported(int function) => layout.Exceptions?.Pipes is { } pipes && function == module.EntryPointIndex
                ? module.Functions.Count + pipes.Main
            : Array.IndexOf(wrappers, function) is >= 0 and var wrapper ? module.Functions.Count + layout.Helpers.Length + wrapper
            : function;
        if (layout.Exceptions?.Pipes is { } scheduler) // decision 0093: the host starts filter contexts through this export
        {
            used.Add("aloe_pipe_context"); exports.Add(("aloe_pipe_context", module.Functions.Count + scheduler.Entry));
        }
        if (layout.Exceptions?.Tasks is { } tasks) // decision 0101: the host reads the last failure of run()
        {
            used.Add("aloe_task_failure_id"); exports.Add(("aloe_task_failure_id", module.Functions.Count + tasks.FailureId));
            used.Add("aloe_task_failure_text"); exports.Add(("aloe_task_failure_text", module.Functions.Count + tasks.FailureText));
        }
        var boundary = BoundaryKinds(module); // decision 0104
        if (printImports.Any(import => import.TakesStrings) || layout.Exceptions?.Tasks != null ||
            boundary.Contains(EnumValueKind.String) || boundary.Contains(EnumValueKind.StringArray))
        {
            // Host accessors for the opaque string references passed to imports.
            used.Add("aloe_string_length"); exports.Add(("aloe_string_length", module.Functions.Count + LengthHelper));
            used.Add("aloe_string_char"); exports.Add(("aloe_string_char", module.Functions.Count + CharHelper));
        }
        if (layout.StringBuilders >= 0)
        {
            // Host functions that create the strings imports return (decision 0086).
            used.Add("aloe_string_new"); exports.Add(("aloe_string_new", module.Functions.Count + layout.StringBuilders));
            used.Add("aloe_string_set_char"); exports.Add(("aloe_string_set_char", module.Functions.Count + layout.StringBuilders + 1));
        }
        foreach (var (name, helper) in layout.BoundaryExports)
            if (used.Add(name)) exports.Add((name, module.Functions.Count + helper));
        for (var i = 0; i < module.Functions.Count; i++)
        {
            // Decision 0104: strings, scalar arrays and decimals cross the boundary; other references do not.
            if (!IsExportable(module.Functions[i]) || IsExtern(module, i)) continue;
            var name = string.IsNullOrWhiteSpace(module.Functions[i].Name) ? $"fn{i}" : module.Functions[i].Name;
            if (used.Add(name)) exports.Add((name, Exported(i)));
        }
        if (!HasReferenceSignature(module.Functions[module.EntryPointIndex]) && used.Add("_start")) exports.Add(("_start", Exported(module.EntryPointIndex)));

        WriteU32(s, (uint)exports.Count);
        foreach (var export in exports)
        {
            WriteName(s, export.Name);
            s.WriteByte(0x00); // function export
            WriteU32(s, (uint)(export.Index + printImports.Count));
        }
    }

    private static void WriteCodeSection(Stream s, Module module, List<HostImport> printImports, Layout layout)
    {
        var wrappers = ExportWrappers(module, layout);
        WriteU32(s, (uint)(module.Functions.Count + layout.Helpers.Length + wrappers.Length));
        for (var functionIndex = 0; functionIndex < module.Functions.Count; functionIndex++)
        {
            using var body = new CodeStream(layout.Exceptions);
            var function = module.Functions[functionIndex];
            var usesScratch = module.Code.Skip(function.EntryIp).Take(
                (functionIndex + 1 < module.Functions.Count ? module.Functions[functionIndex + 1].EntryIp : module.Code.Count) - function.EntryIp)
                .Any(i => IsBitwise(i.Opcode) || IsNumericConversion(i) || IsSyscall(i, EnumSyscall.LogWrite) || IsSyscall(i, EnumSyscall.HostSleep) || i.Opcode is EnumOpcode.Add or EnumOpcode.Sub or EnumOpcode.Mul or EnumOpcode.Div or EnumOpcode.Mod
                    or EnumOpcode.CmpEq or EnumOpcode.CmpNe or EnumOpcode.CmpLt or EnumOpcode.CmpLe or EnumOpcode.CmpGt or EnumOpcode.CmpGe);
            var usesFloat = function.ParameterTypes.Contains(EnumValueKind.Float) || function.LocalTypes.Contains(EnumValueKind.Float) ||
                function.ReturnType == EnumValueKind.Float || module.Code.Skip(function.EntryIp).Take(
                    (functionIndex + 1 < module.Functions.Count ? module.Functions[functionIndex + 1].EntryIp : module.Code.Count) - function.EntryIp)
                    .Any(i => i.Opcode == EnumOpcode.Syscall && i.Operand0 is (int)EnumSyscall.NumericToFloat or (int)EnumSyscall.FloatParse or (int)EnumSyscall.ArrayGet or (int)EnumSyscall.MapGet or (int)EnumSyscall.MapKeyAt ||
                        MayProduceFloat(i) || // object fields, statics and calls (decision 0089)
                        i.Opcode == EnumOpcode.StructGet && i.Operand1 == (int)EnumValueKind.Float ||
                        i.Opcode == EnumOpcode.PushConst && (uint)i.Operand0 < (uint)module.Constants.Count && module.Constants[i.Operand0].Kind == EnumValueKind.Float ||
                        i.Opcode == EnumOpcode.Call && (uint)i.Operand0 < (uint)module.Functions.Count && module.Functions[i.Operand0].ReturnType == EnumValueKind.Float);
            var functionEnd = functionIndex + 1 < module.Functions.Count ? module.Functions[functionIndex + 1].EntryIp : module.Code.Count;
            var records = layout.Exceptions == null ? 0 // one for type tests and casts, and one per try
                : 1 + Enumerable.Range(function.EntryIp, functionEnd - function.EntryIp).Count(ip => module.Code[ip].Opcode == EnumOpcode.TryBegin);
            var usesLog = Enumerable.Range(function.EntryIp, functionEnd - function.EntryIp).Any(ip => IsSyscall(module.Code[ip], EnumSyscall.LogWrite));
            var tries = Math.Max(0, records - 1);
            // Decisions 0090 and 0093: one i64 per try for the Task clock, and one for the synchronous call depth of pipes.
            var stamps = (layout.Exceptions?.Tasks == null ? 0 : tries) + (layout.Exceptions?.Pipes == null ? 0 : tries);
            var pendingScratch = layout.Exceptions?.Tasks != null && tries > 0; // the pending cleanup exception at the entry
            var collectionScratch = NeedsCollectionScratch(module, function.EntryIp, functionEnd);
            var decimalScratch = UsesDecimals(module);
            var pipeScratch = layout.Exceptions?.Pipes != null; // decision 0093
            WriteLocals(body, function, usesScratch, usesFloat, records, usesLog, stamps, collectionScratch, decimalScratch, pipeScratch, pendingScratch);
            var firstRecord = function.LocalCount + (usesScratch ? 2 : 0) + (usesFloat ? 7 : 0);
            if (collectionScratch) body.CollectionScratch = firstRecord + records + (usesLog ? 1 : 0) + stamps;
            if (decimalScratch)
                body.DecimalScratch = firstRecord + records + (usesLog ? 1 : 0) + stamps + (collectionScratch ? CollectionScratchTypes.Length : 0);
            if (pipeScratch)
                body.PipeScratch = firstRecord + records + (usesLog ? 1 : 0) + stamps + (collectionScratch ? CollectionScratchTypes.Length : 0) + (decimalScratch ? 1 : 0);
            if (pendingScratch)
                body.PendingScratch = firstRecord + records + (usesLog ? 1 : 0) + stamps + (collectionScratch ? CollectionScratchTypes.Length : 0) +
                    (decimalScratch ? 1 : 0) + (pipeScratch ? 1 : 0);
            EmitFunctionBody(body, module, functionIndex, printImports, firstRecord: firstRecord, textScratch: firstRecord + records,
                firstStamp: firstRecord + records + (usesLog ? 1 : 0));
            // unreachable: every path has returned or thrown. WASM validation does not see that after an if whose branches
            // both return, or after an endless loop.
            if (layout.Exceptions != null || function.ReturnType != null && module.Code[functionEnd - 1].Opcode != EnumOpcode.Return)
                body.WriteByte(0x00);
            body.WriteByte(0x0B); // function end

            WriteU32(s, (uint)body.Length);
            body.Position = 0;
            body.CopyTo(s);
        }
        foreach (var helper in layout.Helpers) WriteBody(s, layout, helper.Body);
        foreach (var function in wrappers)
            WriteBody(s, layout, body => EmitExportWrapper(body, module.Functions[function], function + printImports.Count));
    }

    private static bool IsNumericConversion(Instruction instruction) => instruction.Opcode == EnumOpcode.Syscall &&
        instruction.Operand0 is (int)EnumSyscall.NumericToInt or (int)EnumSyscall.NumericToFloat or
            (int)EnumSyscall.NumericToByte or (int)EnumSyscall.NumericToChar or (int)EnumSyscall.NumericToDecimal;

    /// <summary>
    /// Decision 0080 without decimal: integer targets truncate toward zero (i64.trunc_f32_s traps beyond i64) and
    /// trap outside the target range; to_float rounds to the nearest binary32 like the VM.
    /// </summary>
    private static void EmitNumericConversion(Stream s, Stack<EnumValueKind> stack, EnumSyscall target, int scratch)
    {
        if (stack.Count == 0) throw new InvalidOperationException($"Stack underflow at {target}.");
        var source = stack.Pop();
        var accepted = target switch
        {
            EnumSyscall.NumericToInt or EnumSyscall.NumericToByte =>
                source is EnumValueKind.Int or EnumValueKind.Byte or EnumValueKind.Char or EnumValueKind.Float,
            EnumSyscall.NumericToFloat => source is EnumValueKind.Int or EnumValueKind.Byte or EnumValueKind.Float,
            _ => source is EnumValueKind.Int or EnumValueKind.Byte or EnumValueKind.Char
        };
        if (!accepted) throw new NotSupportedException($"{target} does not accept a {source} operand in direct WASM.");
        if (target == EnumSyscall.NumericToFloat)
        {
            if (source == EnumValueKind.Int) s.WriteByte(0xB4); // f32.convert_i64_s (round to nearest, ties to even)
            else if (source == EnumValueKind.Byte) s.WriteByte(0xB3); // f32.convert_i32_u
            stack.Push(EnumValueKind.Float);
            return;
        }
        switch (source)
        {
            case EnumValueKind.Byte or EnumValueKind.Char: s.WriteByte(0xAD); break; // i64.extend_i32_u
            case EnumValueKind.Float when Exceptions(s) != null:
                s.Write(new byte[] { 0xFC, 0x04 }); break; // i64.trunc_sat_f32_s: the range guard reports the failure
            case EnumValueKind.Float: s.WriteByte(0xAE); break; // i64.trunc_f32_s
        }
        var (minimum, maximum, result) = target switch
        {
            EnumSyscall.NumericToInt => ((long)int.MinValue, (long)int.MaxValue, EnumValueKind.Int),
            EnumSyscall.NumericToByte => (0L, (long)byte.MaxValue, EnumValueKind.Byte),
            _ => (0L, (long)char.MaxValue, EnumValueKind.Char)
        };
        EmitLocal(s, 0x22, scratch); // local.tee keeps the widened value on the stack
        EmitRangeGuard(s, scratch, minimum, maximum,
            new Failure("OverflowException", $"The value is outside the {result.ToString().ToLowerInvariant()} range."));
        if (result != EnumValueKind.Int) s.WriteByte(0xA7); // i32.wrap_i64
        stack.Push(result);
    }

    private static bool IsBitwise(EnumOpcode opcode) => opcode is EnumOpcode.BitAnd or EnumOpcode.BitOr
        or EnumOpcode.BitXor or EnumOpcode.BitNot or EnumOpcode.BitShiftLeft or EnumOpcode.BitShiftRight;

    private static void WriteLocals(Stream s, FunctionInfo f, bool usesScratch, bool usesFloat, int records, bool usesText = false, int stamps = 0, bool collectionScratch = false, bool decimalScratch = false, bool pipeScratch = false, bool pendingScratch = false)
    {
        var nonParameters = f.LocalTypes.Skip(f.ParameterCount).ToArray();
        var groups = new List<(uint Count, int Type)>();
        foreach (var t in nonParameters)
        {
            var wt = ToWasmValueType(t);
            if (groups.Count > 0 && groups[^1].Type == wt)
                groups[^1] = (groups[^1].Count + 1, wt);
            else
                groups.Add((1, wt));
        }

        // Scratch locals follow all source locals, including parameters.
        if (usesScratch) groups.Add((2, 0x7E));
        if (usesFloat) groups.Add((5, 0x7D));
        if (usesFloat) groups.Add((2, 0x7C));
        if (records > 0) groups.Add(((uint)records, NullableReference(RecordType)));
        if (usesText) groups.Add((1, NullableReference(StringType))); // the text passed to aloe.log
        if (stamps > 0) groups.Add(((uint)stamps, I64)); // the clock value at each try (decision 0090)
        if (collectionScratch) groups.AddRange(CollectionScratchTypes.Select(type => (1u, type))); // decision 0091 (13c-2)
        if (decimalScratch) groups.Add((1, NullableReference(DecimalType))); // decision 0091 (13c-3)
        if (pipeScratch) groups.Add((1, EqRef)); // decision 0093: eqref, so it compares with the sentinel
        if (pendingScratch) groups.Add((1, NullableReference(RecordType)));
        WriteU32(s, (uint)groups.Count);
        foreach (var g in groups)
        {
            WriteU32(s, g.Count);
            WriteValueType(s, g.Type);
        }
    }

    private static void EmitFunctionBody(Stream s, Module module, int functionIndex,
        List<HostImport> printImports, bool collectPrintImports = false, int firstRecord = 0, int textScratch = 0, int firstStamp = 0)
    {
        var function = module.Functions[functionIndex];
        var start = function.EntryIp;
        var end = functionIndex + 1 < module.Functions.Count
            ? module.Functions[functionIndex + 1].EntryIp
            : module.Code.Count;

        if (IsExtern(module, functionIndex))
        {
            EmitExternBody(s, module, functionIndex, printImports, collectPrintImports);
            return;
        }
        EmitScalarParameterGuards(s, function);
        var stack = new Stack<EnumValueKind>();
        var controls = new Stack<ControlFrame>();
        var catches = FindCatchClauses(module, start, end, firstRecord + 1, firstStamp, Exceptions(s)?.Tasks != null, out var firstDepth);
        var tries = 0;
        if (PendingScratch(s) >= 0) { EmitGlobal(s, 0x23, Exceptions(s)!.Tasks!.Pending); EmitLocal(s, 0x21, PendingScratch(s)); }
        var firstHelper = printImports.Count + module.Functions.Count;
        var output = s;
        var pipes = Exceptions(s)?.Pipes; // decision 0093: every instruction counts toward the scheduler quantum
        for (var ip = start; ip < end; ip++)
        {
            var ins = module.Code[ip];
            if (catches.TryGetValue(ip, out var clause)) EmitCatchBegin(s, clause, controls, stack);
            var first = ip;
            if (pipes != null && ins.Opcode != EnumOpcode.TryCatch) s = ((CodeStream)output).Fork();
            switch (ins.Opcode)
            {
                case EnumOpcode.Nop:
                    s.WriteByte(0x01);
                    break;
                case EnumOpcode.PushConst:
                    var consumed = TryEmitExceptionGroup(s, module, function, ip, end, stack, controls, firstRecord);
                    if (consumed >= 0)
                    {
                        ip += consumed;
                        break;
                    }
                    if (TryEmitObjectCast(s, module, ip, end, stack, firstRecord))
                    {
                        ip += 1; // the descriptor and its cast were lowered together
                        break;
                    }
                    if (TryEmitCollectionCreate(s, module, ip, end, stack))
                    {
                        ip += 2; // type name, count and ArrayCreate or MapCreate were lowered together
                        break;
                    }
                    if (TryEmitArrayNew(s, module, ip, end, stack))
                    {
                        ip += 1; // the type name and ArrayNew were lowered together
                        break;
                    }
                    if (TryEmitArrayCreate(s, module, ip, end, stack, firstHelper))
                    {
                        ip += 2; // type name, count and ArrayCreate were lowered together
                        break;
                    }
                    EmitConst(s, module, ins.Operand0, stack);
                    break;
                case EnumOpcode.LoadLocal:
                    EnsureLocal(function, ins.Operand0);
                    s.WriteByte(0x20); WriteU32(s, (uint)ins.Operand0);
                    stack.Push(function.LocalTypes[ins.Operand0]);
                    break;
                case EnumOpcode.StoreLocal:
                    EnsureLocal(function, ins.Operand0);
                    RequirePop(stack, function.LocalTypes[ins.Operand0], "StoreLocal");
                    s.WriteByte(0x21); WriteU32(s, (uint)ins.Operand0);
                    break;
                case EnumOpcode.Add:
                case EnumOpcode.Sub:
                case EnumOpcode.Mul:
                case EnumOpcode.Div:
                case EnumOpcode.Mod:
                    if (TryEmitDecimalBinary(s, ins.Opcode, stack)) break; // decision 0091 (13c-3)
                    if (TryEmitReferenceBinary(s, ins.Opcode, stack, firstHelper)) break;
                    if (stack.Count >= 2 &&
                        (stack.Peek() == EnumValueKind.Float || stack.ElementAt(1) == EnumValueKind.Float))
                        EmitFloatBinary(s, stack, ins.Opcode, function.LocalTypes.Count + 2);
                    else
                        EmitIntBinary(s, stack, ins.Opcode, function.LocalTypes.Count);
                    break;
                case EnumOpcode.BitAnd:
                case EnumOpcode.BitOr:
                case EnumOpcode.BitXor:
                case EnumOpcode.BitNot:
                case EnumOpcode.BitShiftLeft:
                case EnumOpcode.BitShiftRight:
                    EmitBitwise(s, stack, ins.Opcode, function.LocalTypes.Count); break;
                case EnumOpcode.CmpEq or EnumOpcode.CmpNe or EnumOpcode.CmpLt or EnumOpcode.CmpLe or EnumOpcode.CmpGt or EnumOpcode.CmpGe
                    when TryEmitDecimalBinary(s, ins.Opcode, stack): break; // decision 0091 (13c-3)
                case EnumOpcode.CmpEq or EnumOpcode.CmpNe when TryEmitReferenceBinary(s, ins.Opcode, stack, firstHelper): break;
                case EnumOpcode.CmpEq: EmitCompare(s, stack, 0x51, 0x46, "CmpEq", function.LocalTypes.Count); break;
                case EnumOpcode.CmpNe: EmitCompare(s, stack, 0x52, 0x47, "CmpNe", function.LocalTypes.Count); break;
                case EnumOpcode.CmpLt: EmitIntCompare(s, stack, 0x53, "CmpLt", function.LocalTypes.Count); break;
                case EnumOpcode.CmpLe: EmitIntCompare(s, stack, 0x57, "CmpLe", function.LocalTypes.Count); break;
                case EnumOpcode.CmpGt: EmitIntCompare(s, stack, 0x55, "CmpGt", function.LocalTypes.Count); break;
                case EnumOpcode.CmpGe: EmitIntCompare(s, stack, 0x59, "CmpGe", function.LocalTypes.Count); break;
                case EnumOpcode.Block:
                    controls.Push(new ControlFrame(stack.Count)); s.WriteByte(0x02); s.WriteByte(0x40); break;
                case EnumOpcode.Loop:
                    controls.Push(new ControlFrame(stack.Count)); s.WriteByte(0x03); s.WriteByte(0x40); break;
                case EnumOpcode.If:
                    RequirePop(stack, EnumValueKind.Bool, "If");
                    controls.Push(new ControlFrame(stack.Count, Kind: 1)); s.WriteByte(0x04); s.WriteByte(0x40); break;
                case EnumOpcode.Else:
                    if (controls.Count == 0) throw new InvalidOperationException("ELSE without control frame.");
                    TrimStack(stack, controls.Peek().Height); s.WriteByte(0x05);
                    controls.Push(controls.Pop() with { Kind = 2 });
                    break;
                case EnumOpcode.End:
                    if (controls.Count == 0) throw new InvalidOperationException("END without control frame.");
                    if (pipes != null && controls.Peek().Kind == 1)
                    {
                        // The VM also executes END when the condition is false; count it on that path too.
                        TrimStack(stack, controls.Peek().Height); s.WriteByte(0x05); EmitTick(s, pipes);
                    }
                    TrimStack(stack, controls.Pop().Height); s.WriteByte(0x0B); break;
                case EnumOpcode.Br:
                    s.WriteByte(0x0C); WriteU32(s, BranchLabel(controls, ins.Operand0)); break;
                case EnumOpcode.BrIf:
                    RequirePop(stack, EnumValueKind.Bool, "BrIf");
                    s.WriteByte(0x0D); WriteU32(s, BranchLabel(controls, ins.Operand0)); break;
                case EnumOpcode.TryBegin:
                    if (Exceptions(s)?.Tasks is { } tasks) EmitTryStamp(s, tasks, firstStamp + tries);
                    if (pipes != null) { EmitGlobal(s, 0x23, pipes.SyncDepth); EmitLocal(s, 0x21, firstDepth + tries); } // decision 0093
                    tries++;
                    EmitTryBegin(s, controls, stack.Count); break;
                case EnumOpcode.TryEnd:
                    EmitSyntheticEnd(s, controls, stack); break;
                case EnumOpcode.CatchEnd:
                    break; // the caught value belongs to the lexical catch region
                case EnumOpcode.TryCatch:
                    EmitCatchTable(s, module, ip, controls, stack); break;
                case EnumOpcode.Rethrow:
                    EmitCaught(s, controls); EmitThrow(s); break;
                case EnumOpcode.StructGet:
                    RequirePop(stack, EnumValueKind.Struct, "StructGet");
                    if (ins.Operand0 is 1 or 2 && Exceptions(s)?.ResultCheck is >= 0 and var resultCheck)
                    {
                        EmitI32(s, ins.Operand0); // decision 0068: Value needs Ok and Error needs Err
                        EmitCallHelper(s, resultCheck);
                    }
                    EmitFieldGet(s, ins.Operand0, (EnumValueKind)ins.Operand1);
                    stack.Push((EnumValueKind)ins.Operand1);
                    break;
                case EnumOpcode.StructSet:
                    EmitFieldSet(s, ins.Operand0, stack); break;
                case EnumOpcode.Call:
                    EmitCall(s, module, ins.Operand0, stack, printImports.Count); break;
                case EnumOpcode.Return:
                    if (function.ReturnType is { } rt) RequirePop(stack, rt, "Return");
                    s.WriteByte(0x0F); break;
                case EnumOpcode.Halt:
                    // HALT is VM-specific. At function scope it lowers to return.
                    s.WriteByte(0x0F); break;
                case EnumOpcode.Syscall:
                    if (ins.Operand0 == (int)EnumSyscall.Print)
                    {
                        if (stack.Count == 0) throw new InvalidOperationException("Print requires a scalar or string argument.");
                        var kind = stack.Pop();
                        EnsureValueType(kind, "print argument");
                        if (kind == EnumValueKind.Decimal)
                        {
                            EmitDecimalHelper(s, DecToString); // decision 0091 (13c-3)
                            kind = EnumValueKind.String;
                        }
                        if (kind == EnumValueKind.Float) // decision 0096: the VM's text, not the host's
                        {
                            if (!UsesDecimals(module))
                            {
                                if (!collectPrintImports) throw new InvalidOperationException("A float print needs the decimal helpers.");
                                s_floatPrintFound = true;
                                s.WriteByte(0x1A); // drop; the module is laid out again with the helpers
                                break;
                            }
                            EmitDecimalHelper(s, FloatToString);
                            kind = EnumValueKind.String;
                        }
                        if (kind == EnumValueKind.Task)
                        {
                            EmitTaskText(s, firstRecord, firstHelper);
                            kind = EnumValueKind.String;
                        }
                        if (IsArray(kind) || IsCollection(kind) || kind is EnumValueKind.Struct or EnumValueKind.Object) throw new NotSupportedException("Direct WASM cannot print arrays, objects or exception values.");
                        if (kind == EnumValueKind.String) EmitGc(s, 0x1B); // extern.convert_any
                        s.WriteByte(0x10); WriteU32(s, (uint)ImportIndex(printImports, PrintImport(kind), collectPrintImports));
                        break;
                    }
                    if (ins.Operand0 == (int)EnumSyscall.TypeNameText)
                    {
                        EmitTypeNameText(s, module, ip, stack, firstRecord);
                        break;
                    }
                    if (ins.Operand0 == (int)EnumSyscall.CaughtExceptionInfo)
                    {
                        EmitCaught(s, controls); // its first fields are those of ExceptionInfo
                        stack.Push(EnumValueKind.Struct);
                        break;
                    }
                    if (ins.Operand0 == (int)EnumSyscall.GCSetDebug)
                    {
                        RequirePop(stack, EnumValueKind.Bool, "GC.debug assignment");
                        s.WriteByte(0x24); WriteU32(s, 0); // global.set
                        break;
                    }
                    if (ins.Operand0 == (int)EnumSyscall.GCGetDebug)
                    {
                        s.WriteByte(0x23); WriteU32(s, 0); // global.get
                        stack.Push(EnumValueKind.Bool);
                        break;
                    }
                    if (ins.Operand0 == (int)EnumSyscall.Tick && Exceptions(s)?.Tasks is { } tickTasks)
                    {
                        EmitTickWithFlag(s, tickTasks.Tick); // decision 0090; decision 0097 item 6
                        break;
                    }
                    if (ins.Operand0 is (int)EnumSyscall.Tick or (int)EnumSyscall.GCRequire or (int)EnumSyscall.GCFinish)
                    {
                        // Strings and arrays belong to the engine's GC and there are no async call buffers,
                        // so these barriers have no state to commit, drain, or collect.
                        break;
                    }
                    if (IsNumericConversion(ins) && TryEmitDecimalConversion(s, stack, (EnumSyscall)ins.Operand0, function.LocalTypes.Count))
                        break; // decision 0091 (13c-3)
                    if (ins.Operand0 is (int)EnumSyscall.NumericToInt or (int)EnumSyscall.NumericToFloat or
                        (int)EnumSyscall.NumericToByte or (int)EnumSyscall.NumericToChar)
                    {
                        EmitNumericConversion(s, stack, (EnumSyscall)ins.Operand0, function.LocalTypes.Count);
                        break;
                    }
                    if (TryEmitParse(s, (EnumSyscall)ins.Operand0, stack)) break; // decision 0120
                    if (TryEmitCollectionSyscall(s, (EnumSyscall)ins.Operand0, stack)) break; // decision 0091 (13c-2)
                    if (TryEmitArrayFill(s, (EnumSyscall)ins.Operand0, stack)) break; // decision 0123
                    if (TryEmitArraySyscall(s, module, ins, stack, firstHelper)) break;
                    if (ins.Operand0 == (int)EnumSyscall.LogWrite)
                    {
                        EmitLogWrite(s, module, ip, stack, printImports, collectPrintImports, firstHelper,
                            function.LocalTypes.Count, firstRecord, textScratch);
                        break;
                    }
                    if (ins.Operand0 == (int)EnumSyscall.ProcessExit)
                    {
                        EmitProcessExit(s, stack, printImports, collectPrintImports);
                        break;
                    }
                    if (TryEmitTaskSyscall(s, module, ip, stack)) break;
                    if (TryEmitBoxSyscall(s, module, ip, stack, firstRecord)) break;
                    if (TryEmitObjectSyscall(s, module, ip, stack, printImports.Count)) break;
                    if (TryEmitPipeSyscall(s, module, function, ip, end, stack)) break; // decision 0093
                    if (ins.Operand0 == (int)EnumSyscall.ErrorHandlerSet) // decision 0097 item 6
                    {
                        EmitErrorHandlerSet(s, stack);
                        break;
                    }
                    if (ins.Operand0 == (int)EnumSyscall.HostReadLine)
                    {
                        EmitReadLine(s, stack, printImports, collectPrintImports);
                        break;
                    }
                    if (ins.Operand0 == (int)EnumSyscall.HostSleep)
                    {
                        EmitSleep(s, stack, printImports, collectPrintImports, function.LocalTypes.Count);
                        break;
                    }
                    throw new NotSupportedException("aloe2wasm v0.1 does not yet lower this Syscall; other runtime imports are pending.");
                default:
                    throw new NotSupportedException($"aloe2wasm v0.1 does not support opcode {ins.Opcode}.");
            }
            if (!ReferenceEquals(s, output))
            {
                // ELSE ends the then branch: the VM executes ELSE and then END. Fused groups count every instruction.
                var ticks = ins.Opcode == EnumOpcode.Else ? 2 : ip - first + 1;
                for (var tick = 0; tick < ticks; tick++) EmitTick(output, pipes!);
                ((MemoryStream)s).WriteTo(output);
                s = output;
            }
        }
    }

    private static void EmitScalarParameterGuards(Stream s, FunctionInfo function)
    {
        for (var index = 0; index < function.ParameterCount; index++)
        {
            if (function.ParameterTypes[index] == EnumValueKind.Int)
            {
                EmitRangeGuard(s, index, int.MinValue, int.MaxValue);
            }
            else if (function.ParameterTypes[index] is EnumValueKind.Bool or EnumValueKind.Byte or EnumValueKind.Char)
            {
                int maximum = function.ParameterTypes[index] switch
                {
                    EnumValueKind.Bool => 1,
                    EnumValueKind.Byte => byte.MaxValue,
                    _ => char.MaxValue,
                };
                s.WriteByte(0x20); WriteU32(s, (uint)index); // local.get
                s.WriteByte(0x41); WriteS32(s, maximum); // i32.const scalar maximum
                s.WriteByte(0x4B); // i32.gt_u also rejects negative values.
                EmitTrapIf(s);
            }
            else if (function.ParameterTypes[index] == EnumValueKind.Float)
            {
                EmitLocal(s, 0x20, index);
                EmitLocal(s, 0x20, index);
                s.WriteByte(0x5C); // f32.ne detects NaN.
                EmitTrapIf(s);
                EmitLocal(s, 0x20, index);
                s.WriteByte(0x8B); // f32.abs
                s.WriteByte(0x43); WriteF32(s, float.MaxValue);
                s.WriteByte(0x5E); // f32.gt detects infinity.
                EmitTrapIf(s);
            }
        }
    }

    private static void EmitConst(Stream s, Module module, int index, Stack<EnumValueKind> stack)
    {
        if ((uint)index >= (uint)module.Constants.Count) throw new IndexOutOfRangeException("Constant index out of range.");
        var value = module.Constants[index];
        switch (value.Kind)
        {
            case EnumValueKind.Int:
                s.WriteByte(0x42); WriteS64(s, value.AsInt); stack.Push(EnumValueKind.Int); break;
            case EnumValueKind.Bool:
                s.WriteByte(0x41); WriteS32(s, value.AsBool ? 1 : 0); stack.Push(EnumValueKind.Bool); break;
            case EnumValueKind.Byte:
                s.WriteByte(0x41); WriteS32(s, value.AsByte); stack.Push(EnumValueKind.Byte); break;
            case EnumValueKind.Char:
                s.WriteByte(0x41); WriteS32(s, value.AsChar); stack.Push(EnumValueKind.Char); break;
            case EnumValueKind.Float:
                s.WriteByte(0x43); WriteF32(s, (float)value.AsFloat); stack.Push(EnumValueKind.Float); break;
            case EnumValueKind.String:
                EmitStringConstant(s, module, index, stack); break;
            case EnumValueKind.Decimal: // decision 0091 (13c-3)
                EmitDecimalConstant(s, value.AsDecimal); stack.Push(EnumValueKind.Decimal); break;
            default:
                throw new NotSupportedException($"aloe2wasm v0.1 does not support {value.Kind} constants.");
        }
    }

    private static void EmitCall(Stream s, Module module, int index, Stack<EnumValueKind> stack, int importCount)
    {
        if ((uint)index >= (uint)module.Functions.Count) throw new IndexOutOfRangeException("Function index out of range.");
        var callee = module.Functions[index];
        for (var i = callee.ParameterTypes.Count - 1; i >= 0; i--)
            RequirePop(stack, callee.ParameterTypes[i], "Call");
        s.WriteByte(0x10); WriteU32(s, (uint)(index + importCount));
        if (callee.ReturnType is { } rt) stack.Push(rt);
    }

    private static void EmitBitwise(Stream s, Stack<EnumValueKind> stack, EnumOpcode opcode, int scratch)
    {
        var unary = opcode == EnumOpcode.BitNot;
        var right = PopIntegerOperand(stack, opcode.ToString());
        var left = unary ? EnumValueKind.Int : PopIntegerOperand(stack, opcode.ToString());
        PromoteTopToInt64(s, right, opcode.ToString());
        EmitLocal(s, 0x21, scratch + 1);
        EmitRangeGuard(s, scratch + 1, int.MinValue, int.MaxValue, BitwiseOperand);
        if (opcode is EnumOpcode.BitShiftLeft or EnumOpcode.BitShiftRight)
            EmitRangeGuard(s, scratch + 1, 0, 31, ShiftCount);
        if (!unary)
        {
            PromoteTopToInt64(s, left, opcode.ToString());
            EmitLocal(s, 0x21, scratch);
            EmitRangeGuard(s, scratch, int.MinValue, int.MaxValue, BitwiseOperand);
            EmitLocal(s, 0x20, scratch);
            s.WriteByte(0xA7); // i32.wrap_i64
        }
        EmitLocal(s, 0x20, scratch + 1);
        s.WriteByte(0xA7);
        if (unary) { s.WriteByte(0x41); WriteS32(s, -1); }
        s.WriteByte(opcode switch
        {
            EnumOpcode.BitAnd => 0x71,
            EnumOpcode.BitOr => 0x72,
            EnumOpcode.BitXor or EnumOpcode.BitNot => 0x73,
            EnumOpcode.BitShiftLeft => 0x74,
            EnumOpcode.BitShiftRight => 0x75,
            _ => throw new InvalidOperationException($"Invalid bitwise opcode {opcode}.")
        });
        s.WriteByte(0xAC); // i64.extend_i32_s: preserve the signed int32 result
        stack.Push(EnumValueKind.Int);
    }

    private static void EmitLocal(Stream s, byte opcode, int index)
    {
        s.WriteByte(opcode); WriteU32(s, checked((uint)index));
    }

    private static void EmitRangeGuard(Stream s, int local, long min, long max, Failure? failure = null)
    {
        EmitLocal(s, 0x20, local);
        s.WriteByte(0x42); WriteS64(s, min);
        s.WriteByte(0x53); // i64.lt_s
        EmitLocal(s, 0x20, local);
        s.WriteByte(0x42); WriteS64(s, max);
        s.WriteByte(0x55); // i64.gt_s
        s.WriteByte(0x72); // i32.or
        s.WriteByte(0x04); s.WriteByte(0x40); // if (no result)
        EmitFailure(s, failure); // reject invalid input rather than wrapping it
        s.WriteByte(0x0B);
    }

    private static void EmitIntBinary(Stream s, Stack<EnumValueKind> stack, EnumOpcode opcode, int scratch)
    {
        var right = PopIntegerOperand(stack, opcode.ToString());
        var left = PopIntegerOperand(stack, opcode.ToString());
        PromoteTopToInt64(s, right, opcode.ToString());
        EmitLocal(s, 0x21, scratch + 1);
        PromoteTopToInt64(s, left, opcode.ToString());
        EmitLocal(s, 0x21, scratch);
        EmitRangeGuard(s, scratch, int.MinValue, int.MaxValue, IntOverflow);
        EmitRangeGuard(s, scratch + 1, int.MinValue, int.MaxValue, IntOverflow);
        if (opcode is EnumOpcode.Div or EnumOpcode.Mod && Exceptions(s) != null)
        {
            EmitLocal(s, 0x20, scratch + 1);
            s.WriteByte(0x50); // i64.eqz
            EmitTrapIf(s, opcode == EnumOpcode.Div ? DivisionByZero : ModuloByZero);
        }
        EmitLocal(s, 0x20, scratch);
        EmitLocal(s, 0x20, scratch + 1);
        // Valid int32 operands fit in i64 intermediates. Signed i64 division
        // truncates toward zero; MinValue / -1 is rejected by the result guard.
        s.WriteByte(opcode switch
        {
            EnumOpcode.Add => 0x7C,
            EnumOpcode.Sub => 0x7D,
            EnumOpcode.Mul => 0x7E,
            EnumOpcode.Div => 0x7F,
            EnumOpcode.Mod => 0x81,
            _ => throw new InvalidOperationException($"Invalid integer opcode {opcode}.")
        });
        EmitLocal(s, 0x22, scratch); // local.tee: retain the result on the stack
        EmitRangeGuard(s, scratch, int.MinValue, int.MaxValue, IntOverflow);
        stack.Push(EnumValueKind.Int);
    }

    private static void EmitFloatBinary(Stream s, Stack<EnumValueKind> stack, EnumOpcode opcode, int scratch)
    {
        if (stack.Count < 2) throw new InvalidOperationException($"Stack underflow at {opcode}.");
        var right = stack.Pop();
        var left = stack.Pop();
        if (!IsFloatArithmeticOperand(left) || !IsFloatArithmeticOperand(right))
            throw new NotSupportedException($"WASM float arithmetic requires Float, Int, or Byte operands, got {left} and {right}.");
        var integerScratch = scratch - 2;
        ConvertTopToFloat32(s, right, scratch + 1, integerScratch + 1, opcode.ToString());
        ConvertTopToFloat32(s, left, scratch, integerScratch, opcode.ToString());
        if (opcode == EnumOpcode.Mod)
        {
            EmitFloatModulo(s, stack, scratch);
            return;
        }
        if (opcode == EnumOpcode.Div && Exceptions(s) != null)
        {
            EmitLocal(s, 0x20, scratch + 1);
            s.WriteByte(0x43); WriteF32(s, 0);
            s.WriteByte(0x5B); // f32.eq
            EmitTrapIf(s, DivisionByZero);
        }
        var overflow = new Failure("OverflowException", "Floating-point " + opcode switch
        {
            EnumOpcode.Add => "addition",
            EnumOpcode.Sub => "subtraction",
            EnumOpcode.Mul => "multiplication",
            _ => "division"
        } + " overflowed or underflowed.");
        EmitLocal(s, 0x20, scratch);
        EmitLocal(s, 0x20, scratch + 1);
        s.WriteByte(opcode switch
        {
            EnumOpcode.Add => 0x92,
            EnumOpcode.Sub => 0x93,
            EnumOpcode.Mul => 0x94,
            EnumOpcode.Div => 0x95,
            _ => throw new InvalidOperationException($"Invalid float opcode {opcode}.")
        });
        EmitLocal(s, 0x22, scratch + 2); // local.tee leaves the result on the value stack.
        EmitLocal(s, 0x20, scratch + 2);
        EmitLocal(s, 0x20, scratch + 2);
        s.WriteByte(0x5C); // f32.ne detects NaN.
        EmitTrapIf(s, overflow);
        EmitLocal(s, 0x20, scratch + 2);
        s.WriteByte(0x8B); // f32.abs
        s.WriteByte(0x43); WriteF32(s, float.MaxValue);
        s.WriteByte(0x5E); // f32.gt detects infinity.
        EmitTrapIf(s, overflow);
        if (opcode is EnumOpcode.Mul or EnumOpcode.Div)
        {
            EmitLocal(s, 0x20, scratch + 2);
            s.WriteByte(0x43); WriteF32(s, 0);
            s.WriteByte(0x5B); // result == 0
            EmitLocal(s, 0x20, scratch);
            s.WriteByte(0x43); WriteF32(s, 0);
            s.WriteByte(0x5C); // left != 0
            EmitLocal(s, 0x20, scratch + 1);
            s.WriteByte(0x43); WriteF32(s, 0);
            s.WriteByte(0x5C); // right != 0
            s.WriteByte(0x71); // i32.and
            s.WriteByte(0x71);
            EmitTrapIf(s, overflow);
        }
        stack.Push(EnumValueKind.Float);
    }

    private static void EmitFloatModulo(Stream s, Stack<EnumValueKind> stack, int scratch)
    {
        EmitFiniteFloatGuard(s, scratch);
        EmitNaNFloatGuard(s, scratch + 1);

        EmitLocal(s, 0x20, scratch + 1);
        s.WriteByte(0x43); WriteF32(s, 0);
        s.WriteByte(0x5B); // f32.eq
        EmitTrapIf(s, ModuloByZero);

        EmitLocal(s, 0x20, scratch);
        s.WriteByte(0x8B); // f32.abs
        EmitLocal(s, 0x21, scratch + 2); // remainder = abs(dividend)
        EmitLocal(s, 0x20, scratch + 1);
        s.WriteByte(0x8B); // f32.abs
        EmitLocal(s, 0x21, scratch + 1); // divisor = abs(divisor)

        s.WriteByte(0x02); s.WriteByte(0x40); // block: modulo complete
        s.WriteByte(0x03); s.WriteByte(0x40); // loop: subtract a scaled divisor
        EmitLocal(s, 0x20, scratch + 2);
        EmitLocal(s, 0x20, scratch + 1);
        s.WriteByte(0x5D); // f32.lt
        s.WriteByte(0x0D); WriteU32(s, 1); // br_if modulo complete

        EmitLocal(s, 0x20, scratch + 1);
        EmitLocal(s, 0x21, scratch + 3); // scaled divisor
        s.WriteByte(0x02); s.WriteByte(0x40); // block: scaling complete
        s.WriteByte(0x03); s.WriteByte(0x40); // loop: double while it fits
        EmitLocal(s, 0x20, scratch + 3);
        s.WriteByte(0x43); WriteF32(s, 2);
        s.WriteByte(0x94); // f32.mul
        EmitLocal(s, 0x22, scratch + 4); // doubled divisor
        EmitLocal(s, 0x20, scratch + 2);
        s.WriteByte(0x5F); // f32.le
        s.WriteByte(0x04); s.WriteByte(0x40); // if (fits)
        EmitLocal(s, 0x20, scratch + 4);
        EmitLocal(s, 0x21, scratch + 3);
        s.WriteByte(0x0C); WriteU32(s, 1); // repeat inner loop
        s.WriteByte(0x05); // else: the next doubling would exceed remainder
        s.WriteByte(0x0C); WriteU32(s, 2); // leave scaling block
        s.WriteByte(0x0B); // end if
        s.WriteByte(0x0B); // end scaling loop
        s.WriteByte(0x0B); // end scaling block

        EmitLocal(s, 0x20, scratch + 2);
        EmitLocal(s, 0x20, scratch + 3);
        s.WriteByte(0x93); // f32.sub; exact here because scaled is in [remainder/2, remainder]
        EmitLocal(s, 0x21, scratch + 2);
        s.WriteByte(0x0C); WriteU32(s, 0); // repeat outer loop
        s.WriteByte(0x0B); // end outer loop
        s.WriteByte(0x0B); // end modulo block

        EmitLocal(s, 0x20, scratch + 2);
        EmitLocal(s, 0x20, scratch);
        s.WriteByte(0x98); // f32.copysign preserves the dividend sign, including negative zero
        stack.Push(EnumValueKind.Float);
    }

    private static void EmitFiniteFloatGuard(Stream s, int local)
    {
        EmitLocal(s, 0x20, local);
        EmitLocal(s, 0x20, local);
        s.WriteByte(0x5C); // f32.ne detects NaN
        EmitTrapIf(s);
        EmitLocal(s, 0x20, local);
        s.WriteByte(0x8B); // f32.abs
        s.WriteByte(0x43); WriteF32(s, float.MaxValue);
        s.WriteByte(0x5E); // f32.gt detects infinity
        EmitTrapIf(s);
    }

    private static void EmitNaNFloatGuard(Stream s, int local)
    {
        EmitLocal(s, 0x20, local);
        EmitLocal(s, 0x20, local);
        s.WriteByte(0x5C); // f32.ne detects NaN while allowing an infinite divisor.
        EmitTrapIf(s);
    }

    private static bool IsFloatArithmeticOperand(EnumValueKind kind)
        => kind is EnumValueKind.Float or EnumValueKind.Int or EnumValueKind.Byte;

    private static void ConvertTopToFloat32(Stream s, EnumValueKind kind, int floatLocal, int integerLocal, string name)
    {
        if (kind == EnumValueKind.Float)
        {
            EmitLocal(s, 0x21, floatLocal);
            return;
        }

        PromoteTopToInt64(s, kind, name);
        EmitLocal(s, 0x21, integerLocal);
        EmitRangeGuard(s, integerLocal, kind == EnumValueKind.Byte ? 0 : int.MinValue,
            kind == EnumValueKind.Byte ? byte.MaxValue : int.MaxValue);
        EmitLocal(s, 0x20, integerLocal);
        s.WriteByte(0xB4); // f32.convert_i64_s; matches VM Float promotion to binary32.
        EmitLocal(s, 0x21, floatLocal);
    }

    private static void EmitTrapIf(Stream s, Failure? failure = null)
    {
        s.WriteByte(0x04); s.WriteByte(0x40); // if (no result)
        EmitFailure(s, failure);
        s.WriteByte(0x0B);
    }

    private static void EmitIntCompare(Stream s, Stack<EnumValueKind> stack, byte opcode, string name, int scratch)
    {
        if (stack.Count < 2) throw new InvalidOperationException($"Stack underflow at {name}.");
        var right = stack.Pop(); var left = stack.Pop();
        if (IsFloatArithmeticOperand(left) && IsFloatArithmeticOperand(right) &&
            (left == EnumValueKind.Float || right == EnumValueKind.Float))
        {
            EmitFloatComparison(s, left, right, opcode, scratch + 2);
            stack.Push(EnumValueKind.Bool);
            return;
        }
        if (left is not (EnumValueKind.Int or EnumValueKind.Byte or EnumValueKind.Char) ||
            right is not (EnumValueKind.Int or EnumValueKind.Byte or EnumValueKind.Char) ||
            left != right && (left == EnumValueKind.Char || right == EnumValueKind.Char))
            throw new InvalidOperationException($"{name} requires matching Int/Byte/Char or mixed Int/Byte operands, got {left} and {right}.");
        if (left != right)
        {
            EmitPromotedIntComparison(s, left, right, opcode, scratch, name);
            stack.Push(EnumValueKind.Bool);
            return;
        }
        // Byte and Char values are zero-extended, so relational operations use unsigned i32 comparisons.
        // Int comparisons use i64 opcodes; Byte/Char comparisons must use the corresponding i32 opcode.
        s.WriteByte((byte)(left == EnumValueKind.Int ? opcode : (opcode switch
        {
            0x53 => left == EnumValueKind.Char ? 0x49 : 0x48, // i32.lt_u / i32.lt_s
            0x57 => left == EnumValueKind.Char ? 0x4D : 0x4C, // i32.le_u / i32.le_s
            0x55 => left == EnumValueKind.Char ? 0x4B : 0x4A, // i32.gt_u / i32.gt_s
            0x59 => left == EnumValueKind.Char ? 0x4F : 0x4E, // i32.ge_u / i32.ge_s
            _ => throw new InvalidOperationException($"Invalid integer comparison opcode 0x{opcode:X2}.")
        })));
        stack.Push(EnumValueKind.Bool);
    }

    private static void EmitCompare(Stream s, Stack<EnumValueKind> stack, byte i64Opcode, byte i32Opcode, string name, int scratch)
    {
        if (stack.Count < 2) throw new InvalidOperationException($"Stack underflow at {name}.");
        var right = stack.Pop(); var left = stack.Pop();
        if (IsFloatArithmeticOperand(left) && IsFloatArithmeticOperand(right) &&
            (left == EnumValueKind.Float || right == EnumValueKind.Float))
        {
            if (left == EnumValueKind.Float && right == EnumValueKind.Float)
                s.WriteByte(name == "CmpEq" ? (byte)0x5B : (byte)0x5C);
            else
                EmitMixedFloatEquality(s, left, right, name == "CmpEq", scratch + 2);
            stack.Push(EnumValueKind.Bool);
            return;
        }
        if (left is not (EnumValueKind.Int or EnumValueKind.Bool or EnumValueKind.Byte or EnumValueKind.Char) ||
            right is not (EnumValueKind.Int or EnumValueKind.Bool or EnumValueKind.Byte or EnumValueKind.Char) ||
            left != right && (left != EnumValueKind.Int && left != EnumValueKind.Byte || right != EnumValueKind.Int && right != EnumValueKind.Byte))
            throw new NotSupportedException($"{name} requires matching Int, Bool, Byte, or Char operands in aloe2wasm v0.1.");
        if (left != right)
            EmitPromotedIntComparison(s, left, right, i64Opcode, scratch, name);
        else
            s.WriteByte(left == EnumValueKind.Int ? i64Opcode : i32Opcode);
        stack.Push(EnumValueKind.Bool);
    }

    private static void EmitFloatComparison(Stream s, EnumValueKind left, EnumValueKind right, byte opcode, int scratch)
    {
        if (left == EnumValueKind.Float && right == EnumValueKind.Float)
        {
            s.WriteByte(opcode switch
            {
                0x53 => 0x5D, 0x57 => 0x5F, 0x55 => 0x5E, 0x59 => 0x60,
                _ => throw new InvalidOperationException($"Invalid float comparison opcode 0x{opcode:X2}.")
            });
            return;
        }

        EmitMixedFloatCompare(s, left, right, opcode switch
        {
            0x53 => 0x63, 0x57 => 0x65, 0x55 => 0x64, 0x59 => 0x66,
            _ => throw new InvalidOperationException($"Invalid mixed float comparison opcode 0x{opcode:X2}.")
        }, scratch);
    }

    private static void EmitMixedFloatEquality(Stream s, EnumValueKind left, EnumValueKind right, bool equal, int scratch)
        => EmitMixedFloatCompare(s, left, right, equal ? (byte)0x61 : (byte)0x62, scratch);

    private static void EmitMixedFloatCompare(Stream s, EnumValueKind left, EnumValueKind right, byte opcode, int floatScratch)
    {
        var integerScratch = floatScratch - 2;
        var doubleScratch = floatScratch + 5;
        ConvertTopToFloat64(s, right, doubleScratch + 1, integerScratch + 1);
        ConvertTopToFloat64(s, left, doubleScratch, integerScratch);
        EmitLocal(s, 0x20, doubleScratch);
        EmitLocal(s, 0x20, doubleScratch + 1);
        s.WriteByte(opcode);
    }

    private static void ConvertTopToFloat64(Stream s, EnumValueKind kind, int doubleLocal, int integerLocal)
    {
        if (kind == EnumValueKind.Float)
        {
            s.WriteByte(0xBB); // f64.promote_f32
            EmitLocal(s, 0x21, doubleLocal);
            return;
        }

        PromoteTopToInt64(s, kind, "Float comparison");
        EmitLocal(s, 0x21, integerLocal);
        EmitRangeGuard(s, integerLocal, kind == EnumValueKind.Byte ? 0 : int.MinValue,
            kind == EnumValueKind.Byte ? byte.MaxValue : int.MaxValue);
        EmitLocal(s, 0x20, integerLocal);
        s.WriteByte(0xB9); // f64.convert_i64_s; int32 values remain exact.
        EmitLocal(s, 0x21, doubleLocal);
    }

    private static EnumValueKind PopIntegerOperand(Stack<EnumValueKind> stack, string name)
    {
        if (stack.Count == 0) throw new InvalidOperationException($"Stack underflow at {name}.");
        var kind = stack.Pop();
        if (kind is not (EnumValueKind.Int or EnumValueKind.Byte))
            throw new InvalidOperationException($"{name} requires Int or Byte operands, got {kind}.");
        return kind;
    }

    private static void PromoteTopToInt64(Stream s, EnumValueKind kind, string name)
    {
        if (kind == EnumValueKind.Byte) s.WriteByte(0xAD); // i64.extend_i32_u
        else if (kind != EnumValueKind.Int) throw new InvalidOperationException($"{name} requires Int or Byte operands, got {kind}.");
    }

    private static void EmitPromotedIntComparison(Stream s, EnumValueKind left, EnumValueKind right,
        byte opcode, int scratch, string name)
    {
        PromoteTopToInt64(s, right, name);
        EmitLocal(s, 0x21, scratch + 1);
        PromoteTopToInt64(s, left, name);
        EmitLocal(s, 0x21, scratch);
        EmitLocal(s, 0x20, scratch);
        EmitLocal(s, 0x20, scratch + 1);
        s.WriteByte(opcode);
    }

    private static void EnsureLocal(FunctionInfo f, int index)
    {
        if ((uint)index >= (uint)f.LocalTypes.Count) throw new IndexOutOfRangeException("Local index out of range.");
    }

    private static void RequirePop(Stack<EnumValueKind> stack, EnumValueKind expected, string op)
    {
        if (stack.Count == 0) throw new InvalidOperationException($"Stack underflow at {op}.");
        var actual = stack.Pop();
        if (actual == EnumValueKind.Null && IsReference(expected)) return; // decision 0091: the invalid reference
        if (actual is EnumValueKind.ObjectArray or EnumValueKind.ReferenceArray && expected == EnumValueKind.Object) return; // the same WASM type
        if (IsCollection(actual) && expected == EnumValueKind.Object) return; // a List, Set or Map stored in object is the same record
        if (actual != expected) throw new InvalidOperationException($"{op} expected {expected}, got {actual}.");
    }

    private static void TrimStack(Stack<EnumValueKind> stack, int height)
    {
        while (stack.Count > height) stack.Pop();
        if (stack.Count != height) throw new InvalidOperationException("Structured control stack height mismatch.");
    }

    private static int ToWasmValueType(EnumValueKind kind) => kind switch
    {
        EnumValueKind.Int => 0x7E,  // i64
        EnumValueKind.Float => 0x7D, // f32
        EnumValueKind.Bool => 0x7F, // i32
        EnumValueKind.Byte => 0x7F, // i32, zero-extended byte
        EnumValueKind.Char => 0x7F, // i32, zero-extended UTF-16 code unit
        EnumValueKind.String => NullableReference(StringType),
        EnumValueKind.Decimal => NullableReference(DecimalType), // decision 0091 (13c-3)
        EnumValueKind.Struct or EnumValueKind.Object or EnumValueKind.Task => NullableReference(RecordType),
        _ when IsArray(kind) => NullableReference(ArrayType(kind)),
        _ when IsCollection(kind) => NullableReference(RecordType), // decision 0091 (13c-2)
        _ => throw new NotSupportedException($"Unsupported WASM value kind {kind}.")
    };

    private static void WriteSection(Stream output, byte id, Action<Stream> writePayload)
    {
        using var payload = new MemoryStream();
        writePayload(payload);
        output.WriteByte(id);
        WriteU32(output, (uint)payload.Length);
        payload.Position = 0;
        payload.CopyTo(output);
    }

    private static void WriteName(Stream s, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteU32(s, (uint)bytes.Length); s.Write(bytes);
    }

    private static void WriteU32(Stream s, uint value)
    {
        do { var b = (byte)(value & 0x7F); value >>= 7; if (value != 0) b |= 0x80; s.WriteByte(b); } while (value != 0);
    }

    private static void WriteS32(Stream s, int value)
    {
        var more = true;
        while (more)
        {
            var b = (byte)(value & 0x7F); value >>= 7;
            var sign = (b & 0x40) != 0;
            more = !((value == 0 && !sign) || (value == -1 && sign));
            if (more) b |= 0x80; s.WriteByte(b);
        }
    }

    private static void WriteS64(Stream s, long value)
    {
        var more = true;
        while (more)
        {
            var b = (byte)(value & 0x7F); value >>= 7;
            var sign = (b & 0x40) != 0;
            more = !((value == 0 && !sign) || (value == -1 && sign));
            if (more) b |= 0x80; s.WriteByte(b);
        }
    }

    private static void WriteF32(Stream stream, float value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(float)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, BitConverter.SingleToInt32Bits(value));
        stream.Write(bytes);
    }
}
