using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>Decision 0123: new T[n] and Array.fill in direct WASM, with one pair of helpers for each array type.</summary>
public sealed partial class AloeWasmCompiler
{
    private static readonly Failure NewArrayLength = new("ArgumentException", AloeArrayLimits.NewLengthMessage);

    private static readonly int[] FillableArrayTypes = { Int64ArrayType, Float32ArrayType, Int32ArrayType, StringArrayType, RecordType };

    private static bool UsesArrayFill(Module module)
        => module.Code.Any(i => IsSyscall(i, EnumSyscall.ArrayNew) || IsSyscall(i, EnumSyscall.ArrayFill));

    /// <summary>For each array type: new (value, length), fill (array, value).</summary>
    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateArrayFillHelpers(ExceptionContext context, int firstHelper)
    {
        context.ArrayFill = firstHelper;
        var helpers = new List<(int[], int?, Action<Stream>)>();
        foreach (var type in FillableArrayTypes)
        {
            var element = type == RecordType ? AnyRef : ElementTypes[type];
            helpers.Add((new[] { element, I64 }, NullableReference(type), s =>
            {
                s.WriteByte(0);
                EmitRangeGuard(s, 1, 0, AloeArrayLimits.MaxNewLength, NewArrayLength);
                Get(s, 0); Get(s, 1); s.WriteByte(I32WrapI64); EmitGc(s, 0x06, type); // array.new
            }));
            helpers.Add((new[] { NullableReference(type), element }, null, s =>
            {
                s.WriteByte(0);
                if (type == Int64ArrayType) EmitRangeGuard(s, 1, int.MinValue, int.MaxValue, ArrayElement);
                Get(s, 0); EmitI32(s, 0); Get(s, 1); Get(s, 0); EmitGc(s, 0x0F); EmitGc(s, 0x10, type); // array.fill
            }));
        }
        return helpers.ToArray();
    }

    private static int ArrayFillHelper(Stream s, EnumValueKind array)
        => RequireExceptions(s).ArrayFill + 2 * Array.IndexOf(FillableArrayTypes, ArrayType(array));

    /// <summary>The compiler emits the value and the length followed by PushConst name, Syscall ArrayNew.</summary>
    private static bool TryEmitArrayNew(Stream s, Module module, int ip, int end, Stack<EnumValueKind> stack)
    {
        if (ip + 1 >= end || !IsSyscall(module.Code[ip + 1], EnumSyscall.ArrayNew)) return false;
        var name = module.Constants[module.Code[ip].Operand0].AsString;
        var array = ArrayKind(name);
        RequirePop(stack, EnumValueKind.Int, "ArrayNew length");
        if (stack.Count == 0) throw new InvalidOperationException("Stack underflow at ArrayNew.");
        var value = stack.Pop();
        if (value != ElementKindOfName(name) && value != EnumValueKind.Null)
            throw new InvalidOperationException($"ArrayNew expected {ElementKindOfName(name)}, got {value}.");
        EmitCallHelper(s, ArrayFillHelper(s, array));
        stack.Push(array);
        return true;
    }

    private static bool TryEmitArrayFill(Stream s, EnumSyscall syscall, Stack<EnumValueKind> stack)
    {
        if (syscall != EnumSyscall.ArrayFill) return false;
        if (stack.Count < 2) throw new InvalidOperationException("Stack underflow at ArrayFill.");
        var value = stack.Pop();
        var array = PopArray(stack, syscall);
        if (array == EnumValueKind.ReferenceArray)
        {
            if (!IsReference(value) && value != EnumValueKind.Null) throw new InvalidOperationException($"ArrayFill expected a reference element, got {value}.");
            if (IsNested(value)) EmitLiveElement(s, IsCollection(value));
        }
        else if (value != ElementKind(array) && !(value == EnumValueKind.Null && IsReference(ElementKind(array))))
            throw new InvalidOperationException($"ArrayFill expected {ElementKind(array)}, got {value}.");
        EmitCallHelper(s, ArrayFillHelper(s, array) + 1);
        return true;
    }
}
