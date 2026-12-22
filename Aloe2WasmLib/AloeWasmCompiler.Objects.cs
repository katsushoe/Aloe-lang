using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0089 (13a): class objects in direct WASM. An object is a record (the exception value array of decision 0082)
/// whose first element is its class name and whose other elements are its fields; scalars are boxed. Virtual calls and
/// type tests compare the class name with the names the bytecode descriptors list. Static fields are globals.
/// Direct WASM runs one thread, so lock only checks its target.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private static readonly Failure InvalidReference = new("InvalidReferenceException", "Reference variable is invalid or does not identify a live heap object.");
    private static readonly Failure InvalidLockTarget = new("InvalidReferenceException", "lock target is null or invalid.");
    private static readonly Failure InvalidObjectCast = new("InvalidCastException", "Object is not a live reference compatible with the requested type.");

    private const int AllocateObjectHelper = 0, GetFieldHelper = 1, SetFieldHelper = 2, RequireLiveHelper = 3, LockHelper = 4;

    private static readonly int[] ObjectSyscalls =
    {
        (int)EnumSyscall.ObjectAllocate, (int)EnumSyscall.ObjectFieldGet, (int)EnumSyscall.ObjectFieldSet,
        (int)EnumSyscall.ReferenceFieldGet, (int)EnumSyscall.ReferenceRequireLive, (int)EnumSyscall.InstanceDispatchCall, (int)EnumSyscall.InterfacePropertyDispatch,
        (int)EnumSyscall.InstancePropertyGet, (int)EnumSyscall.StaticStateInit, (int)EnumSyscall.StaticFieldGet,
        (int)EnumSyscall.StaticFieldSet, (int)EnumSyscall.StaticMemberInvoke, (int)EnumSyscall.ObjectCast,
        (int)EnumSyscall.ObjectTryCast, (int)EnumSyscall.LockEnter, (int)EnumSyscall.LockExit,
        (int)EnumSyscall.FunctionValueCall, (int)EnumSyscall.FunctionValueCallWithOwner, (int)EnumSyscall.ArrayToObject
    };

    // ReferenceRequireLive also checks arrays, which need no object support; an object always appears in some function type.
    private static bool UsesObjects(Module module)
        => UsesTasks(module) || UsesPipes(module) || UsesBoxes(module) || UsesObjectArrays(module) || UsesReferenceArrays(module) || module.Functions.Any(f => f.ReturnType == EnumValueKind.Object || f.LocalTypes.Contains(EnumValueKind.Object)) ||
           module.Code.Any(i => i.Opcode == EnumOpcode.Syscall && i.Operand0 != (int)EnumSyscall.ReferenceRequireLive && ObjectSyscalls.Contains(i.Operand0));

    /// <summary>The object syscalls that can produce a float, so their functions need the float scratch locals.</summary>
    private static bool MayProduceFloat(Instruction instruction)
        => instruction.Opcode == EnumOpcode.Syscall && instruction.Operand0 is (int)EnumSyscall.ObjectFieldGet or (int)EnumSyscall.TaskFieldGet or
            (int)EnumSyscall.ReferenceFieldGet or (int)EnumSyscall.StaticFieldGet or (int)EnumSyscall.InstanceDispatchCall or
            (int)EnumSyscall.InterfacePropertyDispatch or (int)EnumSyscall.InstancePropertyGet or (int)EnumSyscall.StaticMemberInvoke or
            (int)EnumSyscall.FunctionValueCall or (int)EnumSyscall.FunctionValueCallWithOwner;

    /// <summary>What a module with objects needs besides the exception layout.</summary>
    private sealed class ObjectContext
    {
        /// <summary>The first object helper (see AllocateObjectHelper), relative to the first helper.</summary>
        public int FirstHelper { get; init; }

        /// <summary>The helper of each virtual-call descriptor (relative to the first helper), by its constant index.</summary>
        public Dictionary<int, int> Dispatchers { get; } = new();

        /// <summary>Decision 0094 part 3: the helper that calls a function value, by owner flag and signature.</summary>
        public Dictionary<(bool WithOwner, string Signature), int> FunctionCallers { get; } = new();

        /// <summary>The first global of each type's static fields; global 0 is the GC.debug flag.</summary>
        public Dictionary<string, int> StaticGlobals { get; } = new(StringComparer.Ordinal);

        public int GlobalCount { get; set; } = 1;

        /// <summary>Decision 0104: the helper that wraps an array stored in object (relative to FirstHelper; the identity
        /// comparison follows it), or -1 when no array is stored in object.</summary>
        public int ArrayBox { get; set; } = -1;

        /// <summary>Decision 0104: the record names of the arrays stored in object ("array:" and the runtime name).</summary>
        public string[] ArrayBoxNames { get; set; } = Array.Empty<string>();

        /// <summary>Globals that are not static fields: their value type and initial i64 (decision 0090).</summary>
        public Dictionary<int, (int Type, long Initial)> TypedGlobals { get; } = new();

        public int AddGlobal(int type, long initial)
        {
            TypedGlobals.Add(GlobalCount, (type, initial));
            return GlobalCount++;
        }
    }

    private static int ConstantInt(Module module, Instruction instruction)
    {
        if (instruction.Opcode != EnumOpcode.PushConst || (uint)instruction.Operand0 >= (uint)module.Constants.Count ||
            module.Constants[instruction.Operand0].Kind != EnumValueKind.Int)
            throw new NotSupportedException("Direct WASM expects a constant operand before this object operation.");
        return checked((int)module.Constants[instruction.Operand0].AsInt);
    }

    private static (string Class, int Function)[] DispatchEntries(string descriptor)
        => descriptor.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => (entry[..entry.LastIndexOf('=')], int.Parse(entry[(entry.LastIndexOf('=') + 1)..])))
            .ToArray();

    /// <summary>Adds the object helpers, one dispatcher per virtual-call descriptor, and the static globals.</summary>
    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateObjectHelpers(Module module, ExceptionContext context, int firstHelper)
    {
        var objects = new ObjectContext { FirstHelper = firstHelper };
        context.Objects = objects;
        var record = NullableReference(RecordType);
        var text = NullableReference(StringType);
        var helpers = new List<(int[], int?, Action<Stream>)>
        {
            (new[] { text, I64 }, record, s => // a new object: its class name, then default fields
            {
                WriteU32(s, 1); WriteU32(s, 1); WriteValueType(s, record);
                EmitLocal(s, 0x20, 1); s.WriteByte(0xA7); EmitI32(s, 1); s.WriteByte(0x6A); // i32.wrap_i64, i32.add
                EmitGc(s, 0x07, RecordType); // array.new_default
                EmitLocal(s, 0x22, 2);
                EmitI32(s, 0); EmitLocal(s, 0x20, 0); EmitGc(s, 0x0E, RecordType); // array.set
                EmitLocal(s, 0x20, 2);
            }),
            (new[] { record, I64 }, AnyRef, s => // a field
            {
                s.WriteByte(0);
                EmitLocal(s, 0x20, 0); EmitLocal(s, 0x20, 1); s.WriteByte(0xA7); EmitI32(s, 1); s.WriteByte(0x6A);
                EmitGc(s, 0x0B, RecordType); // array.get
            }),
            (new[] { record, I64, AnyRef }, null, s => // a field write
            {
                s.WriteByte(0);
                EmitLocal(s, 0x20, 0); EmitLocal(s, 0x20, 1); s.WriteByte(0xA7); EmitI32(s, 1); s.WriteByte(0x6A);
                EmitLocal(s, 0x20, 2); EmitGc(s, 0x0E, RecordType);
            }),
            (new[] { record }, record, s => // ReferenceRequireLive
            {
                s.WriteByte(0);
                EmitLocal(s, 0x20, 0); s.WriteByte(0xD1); // ref.is_null
                s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, InvalidReference); s.WriteByte(0x0B);
                EmitLocal(s, 0x20, 0);
            }),
            (new[] { AnyRef }, null, s => // LockEnter
            {
                s.WriteByte(0);
                EmitLocal(s, 0x20, 0); s.WriteByte(0xD1);
                s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, InvalidLockTarget); s.WriteByte(0x0B);
            })
        };
        objects.ArrayBoxNames = Enumerable.Range(1, Math.Max(0, module.Code.Count - 1))
            .Where(ip => IsSyscall(module.Code[ip], EnumSyscall.ArrayToObject))
            .Select(ip => module.Constants[module.Code[ip - 1].Operand0].AsString).Distinct(StringComparer.Ordinal).ToArray();
        if (objects.ArrayBoxNames.Length > 0)
        {
            objects.ArrayBox = helpers.Count;
            helpers.Add((new[] { AnyRef, text }, record, s => // decision 0104: an array stored in object, as [name, array]
            {
                s.WriteByte(0);
                EmitLocal(s, 0x20, 0); s.WriteByte(0xD1); // ref.is_null: an invalid array stays invalid
                s.WriteByte(0x04); WriteValueType(s, record);
                s.Write(new byte[] { 0xD0, (byte)RecordType });
                s.WriteByte(0x05);
                EmitLocal(s, 0x20, 1); EmitLocal(s, 0x20, 0); EmitGc(s, 0x08, RecordType, 2); // array.new_fixed
                s.WriteByte(0x0B);
            }));
            helpers.Add((new[] { AnyRef, AnyRef }, I32, s => // decision 0104: == by identity, an array in object being the array
            {
                WriteU32(s, 1); WriteU32(s, 1); WriteValueType(s, text); // local 2: the record name
                EmitArrayOfBox(s, 0); EmitGc(s, 0x17, EqRef);
                EmitArrayOfBox(s, 1); EmitGc(s, 0x17, EqRef);
                s.WriteByte(0xD3); // ref.eq
            }));
        }
        for (var ip = 2; ip < module.Code.Count; ip++)
        {
            if (!IsSyscall(module.Code[ip], EnumSyscall.InstanceDispatchCall) && !IsSyscall(module.Code[ip], EnumSyscall.InterfacePropertyDispatch)) continue;
            var descriptorIndex = ConstantInt(module, module.Code[ip - 2]);
            if (objects.Dispatchers.ContainsKey(descriptorIndex)) continue;
            var entries = DispatchEntries(module.Constants[descriptorIndex].AsString);
            if (entries.Length == 0) continue; // decision 0106: no class implements the type, so the call site needs no dispatcher
            var target = module.Functions[entries[0].Function];
            objects.Dispatchers.Add(descriptorIndex, firstHelper + helpers.Count);
            helpers.Add((target.ParameterTypes.Select(ToWasmValueType).ToArray(), target.ReturnType is { } result ? ToWasmValueType(result) : null, s =>
            {
                s.WriteByte(0);
                foreach (var (className, function) in entries)
                {
                    EmitClassNameTest(s, 0, new[] { className });
                    s.Write(new byte[] { 0x04, 0x40 }); // if
                    for (var parameter = 0; parameter < target.ParameterTypes.Count; parameter++) EmitLocal(s, 0x20, parameter);
                    s.WriteByte(0x10); WriteU32(s, (uint)(context.FirstHelper - module.Functions.Count + function));
                    s.WriteByte(0x0F); // return
                    s.WriteByte(0x0B);
                }
                EmitFailure(s, null); // the compiler lists every class that can reach this call
            }));
        }
        AddFunctionValueCallers(module, context, objects, firstHelper, helpers);
        for (var ip = 2; ip < module.Code.Count; ip++)
        {
            if (!IsSyscall(module.Code[ip], EnumSyscall.StaticStateInit)) continue;
            var type = ReferencedString(module, module.Code[ip - 2]);
            if (objects.StaticGlobals.ContainsKey(type)) continue;
            objects.StaticGlobals.Add(type, objects.GlobalCount);
            objects.GlobalCount += ConstantInt(module, module.Code[ip - 1]);
        }
        return helpers.ToArray();
    }

    /// <summary>
    /// Decision 0104: pushes the value of the anyref local, or the array it wraps when it is the record of an array
    /// stored in object (two elements, element 0 a name starting with "array:", which no class, box or collection
    /// name does). Uses local 2 for the name.
    /// </summary>
    private static void EmitArrayOfBox(Stream s, int local)
    {
        s.Write(new byte[] { 0x02, AnyRef }); // block (result anyref)
        EmitLocal(s, 0x20, local);
        EmitLocal(s, 0x20, local); EmitGc(s, 0x14, RecordType); s.WriteByte(0x45); s.Write(new byte[] { 0x0D, 0x00 }); // not a record
        EmitLocal(s, 0x20, local); EmitGc(s, 0x16, RecordType); EmitGc(s, 0x0F); EmitI32(s, 2); s.WriteByte(0x47);
        s.Write(new byte[] { 0x0D, 0x00 }); // array.len != 2
        EmitLocal(s, 0x20, local); EmitGc(s, 0x16, RecordType); EmitI32(s, 0); EmitGc(s, 0x0B, RecordType);
        EmitGc(s, 0x14, StringType); s.WriteByte(0x45); s.Write(new byte[] { 0x0D, 0x00 }); // element 0 is no string
        EmitLocal(s, 0x20, local); EmitGc(s, 0x16, RecordType); EmitI32(s, 0); EmitGc(s, 0x0B, RecordType);
        EmitGc(s, 0x16, StringType); EmitLocal(s, 0x21, 2);
        EmitLocal(s, 0x20, 2); EmitGc(s, 0x0F); EmitI32(s, 6); s.WriteByte(0x49); s.Write(new byte[] { 0x0D, 0x00 }); // shorter than "array:"
        for (var i = 0; i < 6; i++)
        {
            EmitLocal(s, 0x20, 2); EmitI32(s, i); EmitGc(s, 0x0D, StringType); // array.get_u
            EmitI32(s, "array:"[i]); s.WriteByte(0x47); s.Write(new byte[] { 0x0D, 0x00 });
        }
        s.WriteByte(0x1A); // drop the record
        EmitLocal(s, 0x20, local); EmitGc(s, 0x16, RecordType); EmitI32(s, 1); EmitGc(s, 0x0B, RecordType);
        s.WriteByte(0x0B);
    }

    private static void WriteGlobalSection(Stream s, ObjectContext? objects)
    {
        WriteU32(s, (uint)(objects?.GlobalCount ?? 1));
        s.Write(new byte[] { 0x7F, 0x01, 0x41, 0x00, 0x0B }); // global 0: GC.debug, initially false
        for (var global = 1; global < (objects?.GlobalCount ?? 1); global++)
        {
            if (objects!.TypedGlobals.TryGetValue(global, out var typed))
            {
                WriteValueType(s, typed.Type); s.WriteByte(0x01);
                if (typed.Type == I64) { s.WriteByte(0x42); WriteS64(s, typed.Initial); }
                else { s.WriteByte(0xD0); s.WriteByte((byte)(typed.Type & 0xFF)); } // ref.null of the record type
                s.WriteByte(0x0B);
                continue;
            }
            s.Write(new byte[] { AnyRef, 0x01, 0xD0, AnyRef, 0x0B }); // a static field: (mut anyref), ref.null any
        }
    }

    /// <summary>Pushes 1 when the class name of the object in the local is one of the names.</summary>
    private static void EmitClassNameTest(Stream s, int local, IEnumerable<string> names)
    {
        var context = RequireExceptions(s);
        EmitI32(s, 0);
        foreach (var name in names)
        {
            EmitLocal(s, 0x20, local);
            EmitI32(s, 0); EmitGc(s, 0x0B, RecordType); EmitGc(s, 0x17, StringType); // array.get, ref.cast null string
            EmitI32(s, context.Offset(name)); EmitI32(s, name.Length); EmitGc(s, 0x09, StringType, 0);
            EmitHelperCall(s, context.FirstHelper, EqualHelper);
            s.WriteByte(0x72); // i32.or
        }
    }

    private static void EmitUnbox(Stream s, EnumValueKind kind)
    {
        switch (kind)
        {
            case EnumValueKind.Int: EmitGc(s, 0x16, IntBoxType); EmitGc(s, 0x02, IntBoxType, 0); break; // ref.cast, struct.get
            case EnumValueKind.Float: EmitGc(s, 0x16, FloatBoxType); EmitGc(s, 0x02, FloatBoxType, 0); break;
            case EnumValueKind.Bool or EnumValueKind.Byte or EnumValueKind.Char:
                s.Write(new byte[] { 0xFB, 0x16, I31 }); EmitGc(s, 0x1E); break; // ref.cast i31, i31.get_u
            case EnumValueKind.String: EmitGc(s, 0x16, StringType); break; // ref.cast: an unassigned string field traps (the VM fails too)
            case EnumValueKind.Decimal: EmitGc(s, 0x16, DecimalType); break;
            case EnumValueKind.Object or EnumValueKind.Struct or EnumValueKind.Task: EmitGc(s, 0x17, RecordType); break;
            case var array when IsArray(array): EmitGc(s, 0x17, ArrayType(array)); break;
            case var collection when IsCollection(collection): EmitGc(s, 0x17, RecordType); break; // decision 0097 item 4
            default: throw new NotSupportedException($"Direct WASM does not support {kind} fields.");
        }
    }

    private static ObjectContext RequireObjects(Stream s)
        => RequireExceptions(s).Objects ?? throw new InvalidOperationException("Object code requires an object module.");

    /// <summary>ObjectCast and ObjectTryCast with their descriptor constant at ip. Returns false for other code.</summary>
    private static bool TryEmitObjectCast(Stream s, Module module, int ip, int end, Stack<EnumValueKind> stack, int scratchRecord)
    {
        if (ip + 1 >= end || module.Code[ip + 1] is not { Opcode: EnumOpcode.Syscall } next ||
            next.Operand0 is not ((int)EnumSyscall.ObjectCast or (int)EnumSyscall.ObjectTryCast) ||
            stack.Count == 0) return false;
        var descriptor = module.Constants[module.Code[ip].Operand0].AsString;
        // A List or Set target is "array:" and its runtime name, a Map target its runtime name; the record's element 0 is that name.
        var collection = CollectionCastTarget(descriptor);
        // Decision 0104: an array target is "array:" and the array's runtime name, which is also the name of its record in object.
        var array = collection == null && descriptor.StartsWith("array:", StringComparison.Ordinal) ? ArrayKind(descriptor[6..]) : (EnumValueKind?)null;
        if (array != null && stack.Peek() == array) // the ifnot fallback, which already has the target type
        {
            if (next.Operand0 == (int)EnumSyscall.ObjectTryCast) { EmitI32(s, 1); stack.Push(EnumValueKind.Bool); }
            return true;
        }
        if (stack.Peek() != EnumValueKind.Object && !IsCollection(stack.Peek())) return false; // an ifnot fallback may be a List
        var names = descriptor == "object" ? null
            : descriptor.StartsWith("class:", StringComparison.Ordinal) ? descriptor[6..].Split('|')
            : descriptor.StartsWith("box:", StringComparison.Ordinal) ? new[] { descriptor } // decision 0091
            : collection != null ? new[] { collection }
            : array != null ? new[] { descriptor }
            : throw new NotSupportedException($"Direct WASM does not support the cast target '{descriptor}'.");
        var result = collection != null ? CollectionKind(collection) : array ?? EnumValueKind.Object;
        stack.Pop();
        EmitLocal(s, 0x21, scratchRecord);
        void Test()
        {
            EmitLocal(s, 0x20, scratchRecord); s.WriteByte(0xD1); // ref.is_null
            s.Write(new byte[] { 0x04, I32 }); EmitI32(s, 0); s.WriteByte(0x05); // if (result i32) 0 else
            if (names == null) EmitI32(s, 1); else EmitClassNameTest(s, scratchRecord, names);
            s.WriteByte(0x0B);
        }
        void Unwrap() // decision 0104: the array in the record
        {
            EmitLocal(s, 0x20, scratchRecord); EmitI32(s, 1); EmitGc(s, 0x0B, RecordType); EmitGc(s, 0x17, ArrayType(array!.Value));
        }
        if (array != null && next.Operand0 == (int)EnumSyscall.ObjectTryCast)
        {
            Test();
            s.WriteByte(0x04); WriteValueType(s, NullableReference(ArrayType(array.Value)));
            Unwrap();
            s.WriteByte(0x05); s.Write(new byte[] { 0xD0, (byte)ArrayType(array.Value) }); s.WriteByte(0x0B);
            Test();
            stack.Push(result);
            stack.Push(EnumValueKind.Bool);
        }
        else if (array != null)
        {
            Test();
            s.WriteByte(0x45); // i32.eqz
            EmitTrapIf(s, InvalidObjectCast);
            Unwrap();
            stack.Push(result);
        }
        else if (next.Operand0 == (int)EnumSyscall.ObjectTryCast)
        {
            EmitLocal(s, 0x20, scratchRecord);
            s.Write(new byte[] { 0xD0, (byte)RecordType }); // ref.null record
            Test();
            s.Write(new byte[] { 0x1C, 0x01 }); WriteValueType(s, NullableReference(RecordType)); // select
            Test();
            stack.Push(result);
            stack.Push(EnumValueKind.Bool);
        }
        else
        {
            Test();
            s.WriteByte(0x45); // i32.eqz
            EmitTrapIf(s, InvalidObjectCast);
            EmitLocal(s, 0x20, scratchRecord);
            stack.Push(result);
        }
        return true;
    }

    /// <summary>The runtime name of a List, Set or Map cast target, or null for other targets.</summary>
    private static string? CollectionCastTarget(string descriptor)
    {
        var name = descriptor.StartsWith("array:", StringComparison.Ordinal) ? descriptor[6..] : descriptor;
        return IsCollectionLiteralName(name) || name.StartsWith("map:", StringComparison.Ordinal) ? name : null;
    }

    private static void DropConstants(Stream s, Stack<EnumValueKind> stack, int count, string operation)
    {
        for (var i = 0; i < count; i++)
        {
            RequirePop(stack, EnumValueKind.Int, operation);
            s.WriteByte(0x1A); // drop
        }
    }

    /// <summary>The object syscalls other than the casts. Returns false for other syscalls.</summary>
    private static bool TryEmitObjectSyscall(Stream s, Module module, int ip, Stack<EnumValueKind> stack, int importCount)
    {
        var instruction = module.Code[ip];
        var syscall = (EnumSyscall)instruction.Operand0;
        if (!ObjectSyscalls.Contains(instruction.Operand0)) return false;
        var objects = RequireObjects(s);
        var first = RequireExceptions(s).FirstHelper + objects.FirstHelper;
        switch (syscall)
        {
            case EnumSyscall.ObjectAllocate:
                RequirePop(stack, EnumValueKind.Int, "ObjectAllocate");
                RequirePop(stack, EnumValueKind.String, "ObjectAllocate");
                EmitHelperCall(s, first, AllocateObjectHelper);
                stack.Push(EnumValueKind.Object);
                return true;
            case EnumSyscall.ObjectFieldGet or EnumSyscall.ReferenceFieldGet:
            {
                // A List, Set or Map field names its collection type in a constant (see OperandElementKind).
                var kind = instruction.Operand1 < 0 ? OperandElementKind(module, instruction) : (EnumValueKind)instruction.Operand1;
                RequirePop(stack, EnumValueKind.Int, syscall.ToString());
                RequirePop(stack, EnumValueKind.Object, syscall.ToString());
                EmitHelperCall(s, first, GetFieldHelper);
                EmitUnbox(s, kind);
                stack.Push(kind);
                return true;
            }
            case EnumSyscall.ObjectFieldSet:
                if (stack.Count == 0) throw new InvalidOperationException("Stack underflow at ObjectFieldSet.");
                var stored = stack.Pop();
                if (!IsCollection(stored)) EmitBox(s, stored); // a collection is a record already (captures and class fields)
                RequirePop(stack, EnumValueKind.Int, "ObjectFieldSet");
                RequirePop(stack, EnumValueKind.Object, "ObjectFieldSet");
                EmitHelperCall(s, first, SetFieldHelper);
                return true;
            case EnumSyscall.ReferenceRequireLive:
                RequirePop(stack, EnumValueKind.Object, "ReferenceRequireLive");
                EmitHelperCall(s, first, RequireLiveHelper);
                stack.Push(EnumValueKind.Object);
                return true;
            case EnumSyscall.ArrayToObject: // decision 0104: [name, array]
                RequirePop(stack, EnumValueKind.String, "ArrayToObject");
                if (stack.Count == 0 || !IsArray(stack.Pop())) throw new NotSupportedException("ArrayToObject requires an array.");
                EmitHelperCall(s, first, objects.ArrayBox);
                stack.Push(EnumValueKind.Object);
                return true;
            case EnumSyscall.LockEnter:
                if (stack.Count == 0 || !IsReference(stack.Pop())) throw new NotSupportedException("lock requires a reference value.");
                EmitHelperCall(s, first, LockHelper);
                return true;
            case EnumSyscall.LockExit:
                if (stack.Count == 0 || !IsReference(stack.Pop())) throw new NotSupportedException("lock requires a reference value.");
                s.WriteByte(0x1A);
                return true;
            case EnumSyscall.InstancePropertyGet:
            {
                var function = ConstantInt(module, module.Code[ip - 1]);
                DropConstants(s, stack, 1, "InstancePropertyGet");
                EmitSyncDepth(s, 1); // decision 0093: a synchronous call in the VM
                EmitCall(s, module, function, stack, importCount);
                EmitSyncDepth(s, -1);
                return true;
            }
            case EnumSyscall.InstanceDispatchCall or EnumSyscall.InterfacePropertyDispatch:
            {
                var descriptorIndex = ConstantInt(module, module.Code[ip - 2]);
                var entries = DispatchEntries(module.Constants[descriptorIndex].AsString);
                if (entries.Length == 0)
                {
                    // Decision 0106: a value of a type without implementing classes is always invalid, and the check before
                    // the arguments has thrown InvalidReferenceException, so this call is never reached.
                    var arguments = ConstantInt(module, module.Code[ip - 1]);
                    DropConstants(s, stack, 2, syscall.ToString());
                    if (stack.Count <= arguments) throw new InvalidOperationException($"Stack underflow at {syscall}.");
                    for (var i = 0; i <= arguments; i++) stack.Pop(); // the arguments and the receiver
                    EmitFailure(s, null);
                    if (instruction.Operand1 != 0) stack.Push(OperandElementKind(module, instruction));
                    return true;
                }
                var target = module.Functions[entries[0].Function];
                DropConstants(s, stack, 2, syscall.ToString());
                for (var i = target.ParameterTypes.Count - 1; i >= 0; i--)
                    RequirePop(stack, target.ParameterTypes[i], syscall.ToString());
                var synchronous = syscall == EnumSyscall.InterfacePropertyDispatch; // decision 0093: a synchronous call in the VM
                if (synchronous) EmitSyncDepth(s, 1);
                s.WriteByte(0x10); WriteU32(s, (uint)(RequireExceptions(s).FirstHelper + objects.Dispatchers[descriptorIndex]));
                if (synchronous) EmitSyncDepth(s, -1);
                if (target.ReturnType is { } result) stack.Push(result);
                return true;
            }
            case EnumSyscall.FunctionValueCall or EnumSyscall.FunctionValueCallWithOwner:
            {
                var withOwner = syscall == EnumSyscall.FunctionValueCallWithOwner;
                var signature = FunctionValueSignature(module, instruction);
                DropConstants(s, stack, 1, syscall.ToString()); // the argument count
                var (parameters, result) = ParseFunctionValueSignature(signature);
                for (var i = parameters.Length - 1; i >= 0; i--) RequirePop(stack, parameters[i], syscall.ToString());
                RequirePop(stack, EnumValueKind.Object, syscall.ToString()); // the function value
                if (withOwner) RequirePop(stack, EnumValueKind.Object, syscall.ToString());
                s.WriteByte(0x10); WriteU32(s, (uint)(RequireExceptions(s).FirstHelper + objects.FunctionCallers[(withOwner, signature)]));
                if (result is { } kind) stack.Push(kind);
                return true;
            }
            case EnumSyscall.StaticMemberInvoke:
            {
                var function = ConstantInt(module, module.Code[ip - 4]);
                DropConstants(s, stack, 4, "StaticMemberInvoke");
                EmitSyncDepth(s, 1); // decision 0093: a synchronous call in the VM
                EmitCall(s, module, function, stack, importCount);
                EmitSyncDepth(s, -1);
                return true;
            }
            case EnumSyscall.StaticStateInit:
                DropConstants(s, stack, 2, "StaticStateInit");
                return true;
            case EnumSyscall.StaticFieldGet:
            {
                var global = StaticGlobal(module, objects, ip - 2);
                var kind = (EnumValueKind)instruction.Operand1;
                DropConstants(s, stack, 2, "StaticFieldGet");
                s.WriteByte(0x23); WriteU32(s, (uint)global); // global.get
                EmitUnbox(s, kind);
                stack.Push(kind);
                return true;
            }
            case EnumSyscall.StaticFieldSet:
            {
                if (instruction.Operand1 <= 0) throw new NotSupportedException("Direct WASM requires the operand offset of StaticFieldSet.");
                var global = StaticGlobal(module, objects, ip - instruction.Operand1);
                if (stack.Count == 0) throw new InvalidOperationException("Stack underflow at StaticFieldSet.");
                EmitBox(s, stack.Pop());
                s.WriteByte(0x24); WriteU32(s, (uint)global); // global.set
                DropConstants(s, stack, 2, "StaticFieldSet");
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>The global of the static field whose type and field constants start at ip.</summary>
    private static int StaticGlobal(Module module, ObjectContext objects, int ip)
    {
        var type = ReferencedString(module, module.Code[ip]);
        if (!objects.StaticGlobals.TryGetValue(type, out var first))
            throw new NotSupportedException($"Direct WASM found no static state for '{type}'.");
        return first + ConstantInt(module, module.Code[ip + 1]);
    }
}
