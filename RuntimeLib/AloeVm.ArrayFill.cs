using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

/// <summary>Decision 0123: new T[n] and Array.fill.</summary>
public sealed partial class AloeVm
{
    private void InvokeArrayNew()
    {
        var type = Pop();
        var length = Pop();
        var value = Pop();
        if (!type.IsString || !IsFixedArrayName(type.AsString))
            throw new VmException("Array creation expects a supported array type name.");
        if (!length.IsInt) throw new VmException("Array length must be an int.");
        if (length.AsInt is < 0 or > AloeArrayLimits.MaxNewLength) throw new ArgumentException(AloeArrayLimits.NewLengthMessage);
        if (!value.IsNull || !IsReferenceArrayName(type.AsString)) ValidateArrayElement(type.AsString, value);
        var handle = Heap.Allocate(ReadOnlySpan<byte>.Empty, fieldCount: (int)length.AsInt, typeName: type.AsString);
        if (!value.IsNull) Heap.FillFields(handle, value);
        Push(AloeValue.FromObject(handle));
    }

    private void InvokeArrayFill()
    {
        var value = Pop();
        var array = Pop();
        if (!array.IsObject || !Heap.TryGetEntry(array.AsObjectId, out var entry) || !IsFixedArrayName(entry.TypeName))
            throw new VmException("Array.fill expects a live array handle.");
        if (_propertyQueryDepth > 0) throw new VmException("Array writes are forbidden during property queries.");
        ValidateArrayElement(entry.TypeName!, value);
        Heap.FillFields(array.AsObjectId, value);
    }

    private static bool IsFixedArrayName(string? name)
        => IsSupportedArrayName(name) && !name!.StartsWith("list:", StringComparison.Ordinal) &&
           !name.StartsWith("set:", StringComparison.Ordinal) && !name.StartsWith("nested:list:", StringComparison.Ordinal);
}
