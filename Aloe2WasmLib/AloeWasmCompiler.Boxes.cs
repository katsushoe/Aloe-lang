using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0091 (13c-1): boxes and invalid references in direct WASM. A box is a record like an object, whose element 0
/// is the VM's box type name ("box:int" and so on) and whose element 1 is the value. The invalid reference is a null
/// reference; on the type stack it is Null, which any reference kind accepts.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private static readonly Failure PrimitiveCastFailure = new("InvalidCastException",
        "Value or box does not contain a valid primitive of the requested type; numeric conversion is unsupported.");
    private static readonly Failure ConsumingUnboxFailure = new("InvalidCastException", "Reference does not contain a valid box of the expected primitive type.");

    private static readonly EnumValueKind[] BoxKinds =
        { EnumValueKind.Int, EnumValueKind.Float, EnumValueKind.Bool, EnumValueKind.Byte, EnumValueKind.Char, EnumValueKind.String };

    private static readonly int[] BoxSyscalls =
    {
        (int)EnumSyscall.PrimitiveBox, (int)EnumSyscall.PrimitiveCast, (int)EnumSyscall.PrimitiveTryCast, (int)EnumSyscall.PrimitiveUnbox,
        (int)EnumSyscall.ReferenceInvalid, (int)EnumSyscall.ReferenceFieldInvalidate, (int)EnumSyscall.ReferenceArrayInvalidate
    };

    private static bool UsesObjectArrays(Module module)
        => module.Functions.Any(f => f.ReturnType == EnumValueKind.ObjectArray || f.LocalTypes.Contains(EnumValueKind.ObjectArray)) ||
           // decision 0097 item 5: an object array read out of an array or List of arrays need not be held in a local
           s_collections?.Any(c => c.Element == EnumValueKind.ObjectArray) == true ||
           module.Code.Any(i => IsSyscall(i, EnumSyscall.ArrayGet) && i.Operand1 == (int)EnumValueKind.ObjectArray);

    /// <summary>Element get and set of an object array, with the index checks of the other arrays.</summary>
    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateObjectArrayHelpers(ExceptionContext context, int firstHelper)
    {
        context.ObjectArrays = firstHelper;
        var record = NullableReference(RecordType);
        return new (int[], int?, Action<Stream>)[]
        {
            (new[] { record, I64 }, record, s => { EmitElementAddress(s); EmitGc(s, 0x0B, RecordType); EmitGc(s, 0x17, RecordType); }),
            (new[] { record, I64, AnyRef }, null, s => { EmitElementAddress(s); EmitLocal(s, 0x20, 2); EmitGc(s, 0x0E, RecordType); })
        };
    }

    private static bool UsesBoxes(Module module)
        => module.Code.Any(i => i.Opcode == EnumOpcode.Syscall && BoxSyscalls.Contains(i.Operand0));

    private static string BoxTypeName(EnumValueKind kind) => "box:" + kind switch
    {
        EnumValueKind.Int => "int", EnumValueKind.Float => "float", EnumValueKind.Bool => "bool",
        EnumValueKind.Byte => "byte", EnumValueKind.Char => "char", EnumValueKind.String => "string",
        EnumValueKind.Decimal => "decimal", // decision 0091 (13c-3)
        _ => throw new NotSupportedException($"Direct WASM does not support {kind} boxes.")
    };

    private static EnumValueKind PrimitiveKind(string descriptor) => descriptor switch
    {
        "int" => EnumValueKind.Int, "float" => EnumValueKind.Float, "bool" => EnumValueKind.Bool,
        "byte" => EnumValueKind.Byte, "char" => EnumValueKind.Char, "string" => EnumValueKind.String,
        "decimal" => EnumValueKind.Decimal, // decision 0091 (13c-3)
        _ => throw new NotSupportedException($"Direct WASM does not support {descriptor} primitive casts.")
    };

    /// <summary>The first box helper, relative to the first helper; for each of Kinds: box, unbox, test.</summary>
    private sealed class BoxContext
    {
        public int FirstHelper { get; init; }

        /// <summary>BoxKinds, and decimal in modules that use decimals (decision 0091, 13c-3).</summary>
        public EnumValueKind[] Kinds { get; init; } = BoxKinds;

        public int Box(EnumValueKind kind) => Array.IndexOf(Kinds, kind) is >= 0 and var index ? FirstHelper + index * 3
            : throw new NotSupportedException($"Direct WASM does not support {kind} boxes.");
        public int Unbox(EnumValueKind kind) => Box(kind) + 1;
        public int Test(EnumValueKind kind) => Box(kind) + 2;
    }

    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateBoxHelpers(ExceptionContext context, int firstHelper, bool decimals)
    {
        context.Boxes = new BoxContext { FirstHelper = firstHelper, Kinds = decimals ? BoxKinds.Append(EnumValueKind.Decimal).ToArray() : BoxKinds };
        var record = NullableReference(RecordType);
        var helpers = new List<(int[], int?, Action<Stream>)>();
        foreach (var kind in context.Boxes.Kinds)
        {
            var name = BoxTypeName(kind);
            var type = ToWasmValueType(kind);
            helpers.Add((new[] { type }, record, s => // a new box
            {
                s.WriteByte(0);
                EmitNewString(s, name);
                EmitLocal(s, 0x20, 0); EmitBox(s, kind);
                EmitGc(s, 0x08, RecordType, 2); // array.new_fixed
            }));
            helpers.Add((new[] { record, I32 }, type, s => // its value; the flag selects the messages of unbox
            {
                s.WriteByte(0);
                EmitLocal(s, 0x20, 1);
                s.Write(new byte[] { 0x04, 0x40 }); // if consuming: an invalid reference fails first
                EmitLocal(s, 0x20, 0); s.WriteByte(0xD1);
                s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, InvalidReference); s.WriteByte(0x0B);
                EmitBoxTest(s, 0, name); s.WriteByte(0x45);
                s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, ConsumingUnboxFailure); s.WriteByte(0x0B);
                s.WriteByte(0x0B);
                EmitBoxTest(s, 0, name); s.WriteByte(0x45);
                s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, PrimitiveCastFailure); s.WriteByte(0x0B);
                EmitLocal(s, 0x20, 0); EmitI32(s, 1); EmitGc(s, 0x0B, RecordType); EmitUnbox(s, kind);
            }));
            helpers.Add((new[] { record }, I32, s => // whether it is a box of this kind
            {
                s.WriteByte(0);
                EmitBoxTest(s, 0, name);
            }));
        }
        return helpers.ToArray();
    }

    /// <summary>Pushes 1 when the record in the local is not null and is a box with the name.</summary>
    private static void EmitBoxTest(Stream s, int local, string name)
    {
        EmitLocal(s, 0x20, local); s.WriteByte(0xD1);
        s.Write(new byte[] { 0x04, I32 }); EmitI32(s, 0); s.WriteByte(0x05);
        EmitClassNameTest(s, local, new[] { name });
        s.WriteByte(0x0B);
    }

    private static void EmitDefault(Stream s, EnumValueKind kind)
    {
        switch (kind)
        {
            case EnumValueKind.Int: s.WriteByte(0x42); WriteS64(s, 0); break;
            case EnumValueKind.Float: s.WriteByte(0x43); WriteF32(s, 0); break;
            case EnumValueKind.String: s.Write(new byte[] { 0xD0, StringType }); break;
            case EnumValueKind.Decimal: EmitDecimalConstant(s, 0m); break; // decision 0091 (13c-3)
            default: EmitI32(s, 0); break;
        }
    }

    private static bool TryEmitBoxSyscall(Stream s, Module module, int ip, Stack<EnumValueKind> stack, int scratchRecord)
    {
        var instruction = module.Code[ip];
        if (!BoxSyscalls.Contains(instruction.Operand0)) return false;
        var syscall = (EnumSyscall)instruction.Operand0;
        switch (syscall)
        {
            case EnumSyscall.ReferenceInvalid:
                s.Write(new byte[] { 0xD0, 0x71 }); // ref.null none: a null of every reference type
                stack.Push(EnumValueKind.Null);
                return true;
            case EnumSyscall.PrimitiveBox:
            {
                if (stack.Count == 0) throw new InvalidOperationException("Stack underflow at PrimitiveBox.");
                var kind = stack.Pop();
                EmitCallHelper(s, RequireBoxes(s).Box(kind));
                stack.Push(EnumValueKind.Object);
                return true;
            }
            case EnumSyscall.ReferenceArrayInvalidate:
            {
                RequirePop(stack, EnumValueKind.Int, "ReferenceArrayInvalidate");
                if (stack.Count != 0 && IsCollection(stack.Peek()))
                {
                    PopCollection(stack, syscall, 'l');
                    s.Write(new byte[] { 0xD0, 0x71 });
                    EmitCollectionHelper(s, SetAtHelper);
                    return true;
                }
                if (stack.Count == 0 || stack.Pop() is not (EnumValueKind.Object or EnumValueKind.ObjectArray or EnumValueKind.ReferenceArray))
                    throw new NotSupportedException("Direct WASM invalidates elements of object arrays only.");
                s.Write(new byte[] { 0xD0, 0x71 });
                EmitCallHelper(s, (RequireExceptions(s).ObjectArrays >= 0 ? RequireExceptions(s).ObjectArrays : RequireExceptions(s).ReferenceArrays) + 1);
                return true;
            }
            case EnumSyscall.ReferenceFieldInvalidate:
            {
                RequirePop(stack, EnumValueKind.Int, "ReferenceFieldInvalidate");
                RequirePop(stack, EnumValueKind.Object, "ReferenceFieldInvalidate");
                s.Write(new byte[] { 0xD0, 0x71 });
                EmitCallHelper(s, RequireObjects(s).FirstHelper + SetFieldHelper);
                return true;
            }
        }
        // PrimitiveCast, PrimitiveTryCast and PrimitiveUnbox follow their descriptor constant.
        var target = PrimitiveKind(module.Constants[module.Code[ip - 1].Operand0].AsString);
        RequirePop(stack, EnumValueKind.String, syscall.ToString());
        s.WriteByte(0x1A); // drop the descriptor
        if (stack.Count == 0) throw new InvalidOperationException($"Stack underflow at {syscall}.");
        var source = stack.Pop();
        var fromReference = source is EnumValueKind.Object or EnumValueKind.Null;
        if (!fromReference && source != target)
        {
            s.WriteByte(0x1A);
            stack.Push(target);
            if (syscall == EnumSyscall.PrimitiveTryCast)
            {
                // decision 0097: the cast fails, so ifnot runs its fallback
                EmitDefault(s, target);
                EmitI32(s, 0);
                stack.Push(EnumValueKind.Bool);
            }
            else EmitFailure(s, PrimitiveCastFailure);
            return true;
        }
        if (syscall == EnumSyscall.PrimitiveTryCast)
        {
            if (fromReference)
            {
                var boxes = RequireBoxes(s);
                EmitLocal(s, 0x21, scratchRecord);
                EmitLocal(s, 0x20, scratchRecord); EmitCallHelper(s, boxes.Test(target));
                s.WriteByte(0x04); WriteValueType(s, ToWasmValueType(target));
                EmitLocal(s, 0x20, scratchRecord); EmitI32(s, 0); EmitCallHelper(s, boxes.Unbox(target));
                s.WriteByte(0x05); EmitDefault(s, target); s.WriteByte(0x0B);
                EmitLocal(s, 0x20, scratchRecord); EmitCallHelper(s, boxes.Test(target));
            }
            else EmitI32(s, 1);
            stack.Push(target);
            stack.Push(EnumValueKind.Bool);
            return true;
        }
        if (fromReference)
        {
            EmitI32(s, syscall == EnumSyscall.PrimitiveUnbox ? 1 : 0);
            EmitCallHelper(s, RequireBoxes(s).Unbox(target));
        }
        stack.Push(target);
        return true;
    }

    private static BoxContext RequireBoxes(Stream s)
        => RequireExceptions(s).Boxes ?? throw new InvalidOperationException("Box code requires a box module.");
}
