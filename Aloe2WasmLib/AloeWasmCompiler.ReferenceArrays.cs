using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0097 item 5: arrays whose elements are decimals, structs, exceptions, arrays or Lists. They share one WASM
/// type with object arrays, (array (mut anyref)), and one kind, ReferenceArray. The element type is not part of the kind:
/// ArrayCreate takes it from the runtime name and ArrayGet from its second operand (a kind, or minus the constant index of
/// a List's runtime name minus 1).
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private const string NestedList = "nested:list:", NestedArray = "nested:array:";

    private static readonly Failure NestedElement = new("VmException", "Nested collection element must be a live handle with the exact child descriptor.");

    private static bool IsReferenceArrayName(string name)
        => name.EndsWith("[]", StringComparison.Ordinal) && (name == "decimal[]" || name.EndsWith("[][]", StringComparison.Ordinal) ||
            name.StartsWith("struct:", StringComparison.Ordinal) || name.StartsWith(NestedArray, StringComparison.Ordinal));

    private static bool IsCollectionLiteralName(string name)
        => name.StartsWith("list:", StringComparison.Ordinal) || name.StartsWith("set:", StringComparison.Ordinal) ||
           name.StartsWith(NestedList, StringComparison.Ordinal);

    /// <summary>The kind of the array, List or Set with the runtime name.</summary>
    private static EnumValueKind KindOfName(string name) => IsCollectionLiteralName(name) ? CollectionKind(name) : ArrayKind(name);

    /// <summary>The kind of the elements of the array with the runtime name.</summary>
    private static EnumValueKind ElementKindOfName(string arrayName)
    {
        var array = ArrayKind(arrayName);
        if (array != EnumValueKind.ReferenceArray) return ElementKind(array);
        if (arrayName.StartsWith(NestedArray, StringComparison.Ordinal)) return KindOfName(arrayName[NestedArray.Length..]);
        if (arrayName.EndsWith("[][]", StringComparison.Ordinal)) return ArrayKind(arrayName[..^2]);
        return arrayName == "decimal[]" ? EnumValueKind.Decimal : EnumValueKind.Struct;
    }

    private static EnumValueKind OperandElementKind(Module module, Instruction instruction) => instruction.Operand1 switch
    {
        > 0 and var kind => (EnumValueKind)kind,
        < 0 and var constant => CollectionKind(module.Constants[-constant - 1].AsString),
        _ => throw new NotSupportedException("Direct WASM requires the element type of this array access.")
    };

    private static bool IsNested(EnumValueKind kind) => IsArray(kind) || IsCollection(kind);

    private static bool UsesReferenceArrays(Module module)
        => module.Functions.Any(f => f.ReturnType == EnumValueKind.ReferenceArray || f.LocalTypes.Contains(EnumValueKind.ReferenceArray)) ||
           s_collections?.Any(c => IsNested(c.Element)) == true ||
           Enumerable.Range(0, module.Code.Count).Any(ip => IsSyscall(module.Code[ip], EnumSyscall.ArrayGet) && module.Code[ip].Operand1 != 0 ||
               IsSyscall(module.Code[ip], EnumSyscall.ArrayCreate) && ip >= 2 && module.Code[ip - 2].Opcode == EnumOpcode.PushConst &&
               module.Constants[module.Code[ip - 2].Operand0] is { Kind: EnumValueKind.String } name &&
               (IsReferenceArrayName(name.AsString) || name.AsString.StartsWith(NestedList, StringComparison.Ordinal)));

    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateReferenceArrayHelpers(ExceptionContext context, int firstHelper)
    {
        context.ReferenceArrays = firstHelper;
        var record = NullableReference(RecordType);
        return new (int[], int?, Action<Stream>)[]
        {
            (new[] { record, I64 }, AnyRef, s => { EmitElementAddress(s); EmitGc(s, 0x0B, RecordType); }), // array.get
            (new[] { record, I64, AnyRef }, null, s => { EmitElementAddress(s); EmitLocal(s, 0x20, 2); EmitGc(s, 0x0E, RecordType); }),
            (new[] { record, I32 }, record, s => // a new array of arrays or Lists: every element must be valid, as in the VM
            {
                Locals(s, I32); // 2: i
                s.Write(new byte[] { 0x02, 0x40, 0x03, 0x40 });
                Get(s, 2); Get(s, 0); EmitGc(s, 0x0F); s.WriteByte(0x4E); s.Write(new byte[] { 0x0D, 0x01 }); // i32.ge_s, br_if 1
                Get(s, 0); Get(s, 2); EmitGc(s, 0x0B, RecordType); Get(s, 1);
                EmitCallHelper(s, RequireExceptions(s).ReferenceArrays + 3); s.WriteByte(0x1A);
                Get(s, 2); EmitI32(s, 1); s.WriteByte(0x6A); Put(s, 2);
                s.Write(new byte[] { 0x0C, 0x00, 0x0B, 0x0B });
                Get(s, 0);
            }),
            (new[] { AnyRef, I32 }, AnyRef, s => // an element that must be valid; the flag selects the message of nested Lists
            {
                s.WriteByte(0);
                Get(s, 0); s.WriteByte(0xD1); // ref.is_null
                s.Write(new byte[] { 0x04, 0x40 });
                Get(s, 1); s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, NestedElement); s.WriteByte(0x0B);
                EmitFailure(s, ArrayElement);
                s.WriteByte(0x0B);
                Get(s, 0);
            })
        };
    }

    /// <summary>delete, invalid and unassigned fields make null arrays only in modules with the exception layout.</summary>
    private static bool UsesLiveArrayChecks(Module module, ExceptionContext? context)
        => context != null && module.Code.Any(i => IsSyscall(i, EnumSyscall.ReferenceRequireLive));

    /// <summary>ReferenceRequireLive of an array: one helper for each array GC type, in type order.</summary>
    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateLiveArrayHelpers(ExceptionContext context, int firstHelper)
    {
        context.LiveArrays = firstHelper;
        return Enumerable.Range(Int64ArrayType, RecordType - Int64ArrayType + 1).Select(NullableReference)
            .Select(type => (new[] { type }, (int?)type, (Action<Stream>)(s =>
            {
                s.WriteByte(0);
                Get(s, 0); s.WriteByte(0xD1); // ref.is_null
                s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, InvalidReference); s.WriteByte(0x0B);
                Get(s, 0);
            }))).ToArray();
    }

    private static void EmitLiveElement(Stream s, bool inCollection)
    {
        EmitI32(s, inCollection ? 1 : 0);
        EmitCallHelper(s, RequireExceptions(s).ReferenceArrays + 3);
    }

    private static void EmitNestedElementsCheck(Stream s, string arrayName)
    {
        if (!IsNested(ElementKindOfName(arrayName))) return;
        EmitI32(s, arrayName.StartsWith(NestedArray, StringComparison.Ordinal) ? 1 : 0);
        EmitCallHelper(s, RequireExceptions(s).ReferenceArrays + 2);
    }

    /// <summary>Fails when the array on the stack is the invalid reference; leaves the array.</summary>
    private static void EmitLiveArrayCheck(Stream s, EnumValueKind array)
    {
        EmitCallHelper(s, RequireExceptions(s).LiveArrays + ArrayType(array) - Int64ArrayType);
    }
}
