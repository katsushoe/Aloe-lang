using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using System.Buffers.Binary;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0081: string and array values as WasmGC references. Modules without them are emitted exactly as before.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    // GC types precede all function types. Strings are physically mutable because concatenation fills a new array;
    // generated code never writes to a string after creating it.
    private const int StringType = 0, Int64ArrayType = 1, Float32ArrayType = 2, Int32ArrayType = 3, StringArrayType = 4;
    private const int GcTypeCount = 5;

    // V8 rejects larger array.new_fixed operand counts.
    private const int MaxArrayLiteralLength = 10000;

    private const int ExternRef = 0x6F, I32 = 0x7F, I64 = 0x7E;
    private const int ConcatHelper = 0, EqualHelper = 1, LengthHelper = 2, CharHelper = 3, CheckIntsHelper = 4, FirstAccessHelper = 5;

    private static bool IsArray(EnumValueKind kind) => kind is >= EnumValueKind.IntArray and <= EnumValueKind.ObjectArray or EnumValueKind.ReferenceArray;

    private static bool IsReference(EnumValueKind kind) => kind is EnumValueKind.String or EnumValueKind.Decimal or EnumValueKind.Struct or EnumValueKind.Object or EnumValueKind.Task || IsArray(kind) || IsCollection(kind);

    private static bool HasReferenceSignature(FunctionInfo function)
        => function.ParameterTypes.Any(IsReference) || function.ReturnType is { } returnType && IsReference(returnType);

    private static bool UsesReferences(Module module)
        => module.Functions.Any(f => HasReferenceSignature(f) || f.LocalTypes.Any(IsReference)) || UsesReadLine(module) ||
           module.Code.Any(i => i.Opcode == EnumOpcode.PushConst && (uint)i.Operand0 < (uint)module.Constants.Count &&
               module.Constants[i.Operand0].Kind == EnumValueKind.String);

    private static int ArrayType(EnumValueKind array) => array switch
    {
        EnumValueKind.IntArray => Int64ArrayType,
        EnumValueKind.FloatArray => Float32ArrayType,
        EnumValueKind.BoolArray or EnumValueKind.ByteArray or EnumValueKind.CharArray => Int32ArrayType,
        EnumValueKind.StringArray => StringArrayType,
        EnumValueKind.ObjectArray => RecordType, // decision 0091: (array (mut anyref)) of records
        EnumValueKind.ReferenceArray => RecordType, // decision 0097 item 5
        _ => throw new InvalidOperationException($"{array} is not an array type.")
    };

    private static EnumValueKind ElementKind(EnumValueKind array) => array switch
    {
        EnumValueKind.IntArray => EnumValueKind.Int,
        EnumValueKind.FloatArray => EnumValueKind.Float,
        EnumValueKind.BoolArray => EnumValueKind.Bool,
        EnumValueKind.ByteArray => EnumValueKind.Byte,
        EnumValueKind.CharArray => EnumValueKind.Char,
        EnumValueKind.StringArray => EnumValueKind.String,
        EnumValueKind.ObjectArray => EnumValueKind.Object,
        _ => throw new InvalidOperationException($"{array} is not an array type.")
    };

    private static EnumValueKind ArrayKind(string runtimeName) => runtimeName switch
    {
        "int[]" => EnumValueKind.IntArray,
        "float[]" => EnumValueKind.FloatArray,
        "bool[]" => EnumValueKind.BoolArray,
        "byte[]" => EnumValueKind.ByteArray,
        "char[]" => EnumValueKind.CharArray,
        "string[]" => EnumValueKind.StringArray,
        "object[]" => EnumValueKind.ObjectArray,
        _ when runtimeName.EndsWith("[]", StringComparison.Ordinal) && !runtimeName[..^2].Contains('[') &&
            (runtimeName.StartsWith("class:", StringComparison.Ordinal) || runtimeName.StartsWith("box:", StringComparison.Ordinal))
            => EnumValueKind.ObjectArray, // decision 0091
        _ when runtimeName.StartsWith("enum:", StringComparison.Ordinal) && !runtimeName.EndsWith("[][]", StringComparison.Ordinal)
            => EnumValueKind.IntArray,
        _ when IsReferenceArrayName(runtimeName) => EnumValueKind.ReferenceArray, // decision 0097 item 5
        _ => throw new NotSupportedException($"Direct WASM does not support arrays of type '{runtimeName}'.")
    };

    private static int NullableReference(int typeIndex) => 0x6300 | typeIndex;

    /// <summary>A one-byte value type, or 0x63 followed by a (small) GC type index for a nullable reference.</summary>
    private static void WriteValueType(Stream s, int type)
    {
        if (type > 0xFF) s.WriteByte((byte)(type >> 8));
        s.WriteByte((byte)type);
    }

    private static void WriteGcTypes(Stream s)
    {
        s.Write(new byte[] { 0x5E, 0x77, 0x01 }); // string: (array (mut i16))
        s.Write(new byte[] { 0x5E, 0x7E, 0x01 }); // int and enum elements: (array (mut i64))
        s.Write(new byte[] { 0x5E, 0x7D, 0x01 }); // float elements: (array (mut f32))
        s.Write(new byte[] { 0x5E, 0x7F, 0x01 }); // bool, byte and char elements: (array (mut i32))
        s.Write(new byte[] { 0x5E, 0x63, StringType, 0x01 }); // string elements
    }

    private static readonly int[] ElementTypes = { 0, I64, 0x7D, I32, NullableReference(StringType) };

    private static readonly (int[] Parameters, int? Result, Action<Stream> Body)[] Helpers = CreateHelpers();

    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateHelpers()
    {
        var text = NullableReference(StringType);
        var helpers = new List<(int[], int?, Action<Stream>)>
        {
            (new[] { text, text }, text, EmitConcatBody),
            (new[] { text, text }, I32, EmitEqualBody),
            (new[] { text }, I32, s => { s.WriteByte(0); EmitLocal(s, 0x20, 0); EmitGc(s, 0x0F); }),
            (new[] { text, I32 }, I32, s => { s.WriteByte(0); EmitLocal(s, 0x20, 0); EmitLocal(s, 0x20, 1); EmitGc(s, 0x0D, StringType); }),
            (new[] { NullableReference(Int64ArrayType) }, NullableReference(Int64ArrayType), EmitCheckIntsBody)
        };
        for (var arrayType = Int64ArrayType; arrayType <= StringArrayType; arrayType++)
        {
            var type = arrayType;
            helpers.Add((new[] { NullableReference(type), I64 }, ElementTypes[type], s =>
            {
                EmitElementAddress(s);
                EmitGc(s, 0x0B, type); // array.get
            }));
            helpers.Add((new[] { NullableReference(type), I64, ElementTypes[type] }, null, s =>
            {
                EmitElementAddress(s);
                EmitLocal(s, 0x20, 2);
                if (type == Int64ArrayType) EmitRangeGuard(s, 2, int.MinValue, int.MaxValue, ArrayElement);
                EmitGc(s, 0x0E, type); // array.set
            }));
        }
        return helpers.ToArray();
    }

    /// <summary>No extra locals; pushes the array and its i32 index. array.get/set trap beyond the length.</summary>
    private static void EmitElementAddress(Stream s)
    {
        s.WriteByte(0);
        EmitRangeGuard(s, 1, 0, int.MaxValue, ArrayIndex);
        if (Exceptions(s) != null)
        {
            EmitLocal(s, 0x20, 1); s.WriteByte(0xA7);
            EmitLength(s, 0); s.WriteByte(0x4F); // i32.ge_u
            EmitTrapIf(s, ArrayIndex);
        }
        EmitLocal(s, 0x20, 0);
        EmitLocal(s, 0x20, 1);
        s.WriteByte(0xA7); // i32.wrap_i64
    }

    private static void EmitConcatBody(Stream s)
    {
        WriteU32(s, 1); WriteU32(s, 1); WriteValueType(s, NullableReference(StringType)); // local 2: result
        EmitLength(s, 0); EmitLength(s, 1); s.WriteByte(0x6A); // i32.add
        EmitGc(s, 0x07, StringType); // array.new_default
        EmitLocal(s, 0x21, 2);
        EmitLocal(s, 0x20, 2); EmitI32(s, 0);
        EmitLocal(s, 0x20, 0); EmitI32(s, 0); EmitLength(s, 0);
        EmitGc(s, 0x11, StringType, StringType); // array.copy
        EmitLocal(s, 0x20, 2); EmitLength(s, 0);
        EmitLocal(s, 0x20, 1); EmitI32(s, 0); EmitLength(s, 1);
        EmitGc(s, 0x11, StringType, StringType);
        EmitLocal(s, 0x20, 2);
    }

    private static void EmitEqualBody(Stream s)
    {
        WriteU32(s, 1); WriteU32(s, 1); WriteValueType(s, I32); // local 2: index
        EmitLength(s, 0); EmitLength(s, 1); s.WriteByte(0x47); // i32.ne
        EmitReturnIf(s, 0);
        s.WriteByte(0x03); s.WriteByte(0x40); // loop
        EmitLocal(s, 0x20, 2); EmitLength(s, 0); s.WriteByte(0x4F); // i32.ge_u
        EmitReturnIf(s, 1);
        EmitLocal(s, 0x20, 0); EmitLocal(s, 0x20, 2); EmitGc(s, 0x0D, StringType); // array.get_u
        EmitLocal(s, 0x20, 1); EmitLocal(s, 0x20, 2); EmitGc(s, 0x0D, StringType);
        s.WriteByte(0x47);
        EmitReturnIf(s, 0);
        EmitAdvance(s, 2);
        s.WriteByte(0x0B);
        s.WriteByte(0x00); // unreachable
    }

    /// <summary>Like the VM, an array literal rejects int elements outside int32.</summary>
    private static void EmitCheckIntsBody(Stream s)
    {
        WriteU32(s, 2);
        WriteU32(s, 1); WriteValueType(s, I32); // local 1: index
        WriteU32(s, 1); WriteValueType(s, I64); // local 2: element
        s.WriteByte(0x03); s.WriteByte(0x40); // loop
        EmitLocal(s, 0x20, 1); EmitLength(s, 0); s.WriteByte(0x49); // i32.lt_u
        s.WriteByte(0x04); s.WriteByte(0x40); // if
        EmitLocal(s, 0x20, 0); EmitLocal(s, 0x20, 1); EmitGc(s, 0x0B, Int64ArrayType);
        EmitLocal(s, 0x21, 2);
        EmitRangeGuard(s, 2, int.MinValue, int.MaxValue, ArrayElement);
        EmitAdvance(s, 1, depth: 1);
        s.WriteByte(0x0B);
        s.WriteByte(0x0B);
        EmitLocal(s, 0x20, 0);
    }

    private static void EmitAdvance(Stream s, int local, uint depth = 0)
    {
        EmitLocal(s, 0x20, local); EmitI32(s, 1); s.WriteByte(0x6A);
        EmitLocal(s, 0x21, local);
        s.WriteByte(0x0C); WriteU32(s, depth); // br to the loop
    }

    private static void EmitReturnIf(Stream s, int value)
    {
        s.WriteByte(0x04); s.WriteByte(0x40);
        EmitI32(s, value); s.WriteByte(0x0F);
        s.WriteByte(0x0B);
    }

    private static void EmitLength(Stream s, int local) { EmitLocal(s, 0x20, local); EmitGc(s, 0x0F); }

    private static void EmitI32(Stream s, int value) { s.WriteByte(0x41); WriteS32(s, value); }

    private static void EmitGc(Stream s, uint opcode, params int[] immediates)
    {
        s.WriteByte(0xFB); WriteU32(s, opcode);
        foreach (var immediate in immediates) WriteU32(s, (uint)immediate);
    }

    private static void EmitHelperCall(Stream s, int firstHelper, int helper)
    {
        s.WriteByte(0x10); WriteU32(s, (uint)(firstHelper + helper));
    }

    private static void WriteBody(Stream s, Layout layout, Action<Stream> emit)
    {
        using var body = new CodeStream(layout.Exceptions);
        emit(body);
        body.WriteByte(0x0B);
        WriteU32(s, (uint)body.Length);
        body.Position = 0;
        body.CopyTo(s);
    }

    /// <summary>One passive segment holds every string constant as UTF-16LE, in constant order.</summary>
    private static void WriteStringDataSection(Stream s, Module module, Layout layout)
    {
        using var data = new MemoryStream();
        foreach (var constant in module.Constants)
            if (constant.Kind == EnumValueKind.String) WriteUtf16(data, constant.AsString);
        if (layout.Exceptions != null)
            foreach (var text in layout.Exceptions.Text) WriteUtf16(data, text);
        WriteU32(s, 1);
        s.WriteByte(0x01); // passive
        WriteU32(s, (uint)data.Length);
        data.Position = 0;
        data.CopyTo(s);
    }

    // Encoding.Unicode would replace unpaired surrogates, which Aloe strings preserve.
    private static void WriteUtf16(Stream s, string value)
    {
        Span<byte> unit = stackalloc byte[2];
        foreach (var character in value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(unit, character);
            s.Write(unit);
        }
    }

    private static void EmitStringConstant(Stream s, Module module, int index, Stack<EnumValueKind> stack)
    {
        var offset = module.Constants.Take(index).Where(c => c.Kind == EnumValueKind.String).Sum(c => c.AsString.Length * 2);
        EmitI32(s, offset);
        EmitI32(s, module.Constants[index].AsString.Length);
        EmitGc(s, 0x09, StringType, 0); // array.new_data
        stack.Push(EnumValueKind.String);
    }

    /// <summary>
    /// The compiler emits ArrayCreate as the elements followed by PushConst name, PushConst count, Syscall ArrayCreate.
    /// </summary>
    private static bool TryEmitArrayCreate(Stream s, Module module, int ip, int end, Stack<EnumValueKind> stack, int firstHelper)
    {
        if (ip + 2 >= end || module.Code[ip + 1].Opcode != EnumOpcode.PushConst ||
            module.Code[ip + 2].Opcode != EnumOpcode.Syscall || module.Code[ip + 2].Operand0 != (int)EnumSyscall.ArrayCreate)
            return false;
        var name = module.Constants[module.Code[ip].Operand0];
        var count = module.Constants[module.Code[ip + 1].Operand0];
        if (name.Kind != EnumValueKind.String || count.Kind != EnumValueKind.Int) return false;
        if (count.AsInt is < 0 or > MaxArrayLiteralLength)
            throw new NotSupportedException($"Direct WASM supports array literals of at most {MaxArrayLiteralLength} elements.");
        var array = ArrayKind(name.AsString);
        for (var i = 0; i < count.AsInt; i++) RequirePop(stack, ElementKindOfName(name.AsString), "ArrayCreate");
        if (array is EnumValueKind.ObjectArray or EnumValueKind.ReferenceArray) RequireExceptions(s); // object arrays use the object layout
        EmitGc(s, 0x08, ArrayType(array), (int)count.AsInt); // array.new_fixed
        if (array == EnumValueKind.IntArray) EmitHelperCall(s, firstHelper, CheckIntsHelper);
        if (array == EnumValueKind.ReferenceArray) EmitNestedElementsCheck(s, name.AsString);
        stack.Push(array);
        return true;
    }

    private static bool TryEmitArraySyscall(Stream s, Module module, Instruction instruction, Stack<EnumValueKind> stack, int firstHelper)
    {
        var syscall = (EnumSyscall)instruction.Operand0;
        switch (syscall)
        {
            case EnumSyscall.ReferenceRequireLive:
                // Arrays cannot be deleted or left uninitialized in direct WASM, so they are always live.
                if (stack.Count != 0 && stack.Peek() == EnumValueKind.Object) return false; // objects (decision 0089)
                if (stack.Count == 0 || !IsArray(stack.Peek()))
                    throw new NotSupportedException("Direct WASM supports reference checks only for arrays.");
                if (Exceptions(s)?.ReferenceArrays >= 0) EmitLiveArrayCheck(s, stack.Peek()); // an element array may be deleted
                return true;
            case EnumSyscall.ArrayLength:
                PopArray(stack, syscall);
                EmitGc(s, 0x0F); // array.len
                s.WriteByte(0xAD); // i64.extend_i32_u
                stack.Push(EnumValueKind.Int);
                return true;
            case EnumSyscall.ArrayGet:
            {
                RequirePop(stack, EnumValueKind.Int, "ArrayGet index");
                var array = PopArray(stack, syscall);
                if (array == EnumValueKind.ReferenceArray)
                {
                    var element = OperandElementKind(module, instruction);
                    EmitCallHelper(s, RequireExceptions(s).ReferenceArrays);
                    EmitUnbox(s, element);
                    stack.Push(element);
                    return true;
                }
                if (array == EnumValueKind.ObjectArray) EmitCallHelper(s, RequireExceptions(s).ObjectArrays); // decision 0091
                else EmitHelperCall(s, firstHelper, FirstAccessHelper + 2 * (ArrayType(array) - Int64ArrayType));
                stack.Push(ElementKind(array));
                return true;
            }
            case EnumSyscall.ArraySet:
            {
                if (stack.Count == 0) throw new InvalidOperationException("Stack underflow at ArraySet.");
                var value = stack.Pop();
                RequirePop(stack, EnumValueKind.Int, "ArraySet index");
                var array = PopArray(stack, syscall);
                if (array == EnumValueKind.ReferenceArray)
                {
                    if (!IsReference(value) && value != EnumValueKind.Null) throw new InvalidOperationException($"ArraySet expected a reference element, got {value}.");
                    if (IsArray(value) || IsCollection(value)) EmitLiveElement(s, IsCollection(value));
                    EmitCallHelper(s, RequireExceptions(s).ReferenceArrays + 1);
                    return true;
                }
                if (value != ElementKind(array) && !(value == EnumValueKind.Null && IsReference(ElementKind(array))))
                    throw new InvalidOperationException($"ArraySet expected {ElementKind(array)}, got {value}.");
                if (array == EnumValueKind.ObjectArray) EmitCallHelper(s, RequireExceptions(s).ObjectArrays + 1); // decision 0091
                else EmitHelperCall(s, firstHelper, FirstAccessHelper + 2 * (ArrayType(array) - Int64ArrayType) + 1);
                return true;
            }
            default:
                return false;
        }
    }

    private static EnumValueKind PopArray(Stack<EnumValueKind> stack, EnumSyscall syscall)
    {
        if (stack.Count == 0 || !IsArray(stack.Peek())) throw new NotSupportedException($"{syscall} requires an array in direct WASM.");
        return stack.Pop();
    }

    /// <summary>String + and ==/!= compare or combine UTF-16 code units; arrays compare by identity.</summary>
    private static bool TryEmitReferenceBinary(Stream s, EnumOpcode opcode, Stack<EnumValueKind> stack, int firstHelper)
    {
        if (stack.Count < 2) return false;
        var kind = stack.Peek() == EnumValueKind.Null ? stack.ElementAt(1) : stack.Peek(); // decision 0091: x == invalid
        var other = stack.Peek() == EnumValueKind.Null ? stack.Peek() : stack.ElementAt(1);
        // An object and a List, Set or Map are the same record type, so == compares them by identity too.
        static bool IsRecord(EnumValueKind k) => k == EnumValueKind.Object || IsCollection(k);
        // Decision 0104: an object and an array compare by identity, an array in object being the array it wraps.
        var objects = Exceptions(s)?.Objects is { ArrayBox: >= 0 } boxes ? boxes : null;
        var arrayBoxes = objects != null && (kind == EnumValueKind.Object || other == EnumValueKind.Object);
        if (!IsReference(kind) || kind == EnumValueKind.Struct ||
            other != kind && other != EnumValueKind.Null && !(IsRecord(kind) && IsRecord(other)) &&
            !(arrayBoxes && (IsArray(kind) || IsArray(other)))) return false;
        if (opcode == EnumOpcode.Add && kind == EnumValueKind.String && other == kind)
        {
            stack.Pop(); // both operands become one string
            EmitHelperCall(s, firstHelper, ConcatHelper);
            return true;
        }
        if (opcode is not (EnumOpcode.CmpEq or EnumOpcode.CmpNe)) return false;
        stack.Pop(); stack.Pop();
        if (kind == EnumValueKind.String && other != EnumValueKind.Null) EmitHelperCall(s, firstHelper, EqualHelper);
        else if (arrayBoxes) EmitHelperCall(s, RequireExceptions(s).FirstHelper + objects!.FirstHelper, objects.ArrayBox + 1);
        else s.WriteByte(0xD3); // ref.eq
        if (opcode == EnumOpcode.CmpNe) s.WriteByte(0x45); // i32.eqz
        stack.Push(EnumValueKind.Bool);
        return true;
    }
}
