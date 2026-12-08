using System.Globalization;
using System.Runtime.ExceptionServices;
using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

// Decision 0068 filter `on error` handler table, exception type helpers and whole-Tick failure rollback (decision 0065).
// Decision 0088 removed class and Task `on error` handlers and CallBuffer.onError.
public sealed partial class AloeVm
{
    /// <summary>Constant prefix of the compiler-built error handler table (AloeBC container unchanged).</summary>
    public const string ErrorHandlerTableMarker = "\u0001aloe.error-handlers\n";

    private sealed record ErrorHandler(string Descriptor, int FunctionIndex, bool HasCallInfo);

    private readonly Dictionary<(string Kind, string Type), List<ErrorHandler>> _errorHandlers = new();

    private void LoadErrorHandlers()
    {
        _errorHandlers.Clear();
        foreach (var constant in _module.Constants)
        {
            if (!constant.IsString || !constant.AsString.StartsWith(ErrorHandlerTableMarker, StringComparison.Ordinal))
                continue;
            foreach (var line in constant.AsString[ErrorHandlerTableMarker.Length..].Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('\t');
                if (parts.Length != 5 || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                    (uint)index >= (uint)_module.Functions.Count)
                    throw new VmException("The error handler table is malformed.");
                var key = (parts[0], parts[1]);
                if (!_errorHandlers.TryGetValue(key, out var list))
                    _errorHandlers.Add(key, list = new List<ErrorHandler>());
                list.Add(new ErrorHandler(parts[2], index, parts[4] == "1"));
            }
        }
    }

    // Stack: exception value, assignable-type-names constant index ("A|B|..."). Pushes bool.
    private void ExceptionTypeTest()
    {
        var namesIndex = Pop();
        var value = Pop();
        Push(AloeValue.FromBool(IsExceptionValueOf(value, ReadNameSet(namesIndex))));
    }

    // Stack: exception value, names constant index, target type constant index, field count.
    private void ExceptionCast()
    {
        var fieldCount = Pop();
        var targetIndex = Pop();
        var namesIndex = Pop();
        var value = Pop();
        var names = ReadNameSet(namesIndex);
        if (!targetIndex.IsInt || targetIndex.AsInt < 0 || targetIndex.AsInt >= _module.Constants.Count ||
            !_module.Constants[(int)targetIndex.AsInt].IsString || !fieldCount.IsInt || fieldCount.AsInt < 2)
            throw new VmException("Exception cast expects a target type constant and a field count.");
        var target = _module.Constants[(int)targetIndex.AsInt].AsString;
        if (!IsExceptionValueOf(value, names) || value.AsStruct.FieldCount < fieldCount.AsInt)
            throw new InvalidCastException($"The exception value cannot be cast to '{target}'.");
        var fields = new AloeValue[(int)fieldCount.AsInt];
        for (var i = 0; i < fields.Length; i++)
            fields[i] = value.AsStruct.GetField(i);
        Push(AloeValue.FromStruct(new AloeStructValue(target, fields)));
    }

    private HashSet<string> ReadNameSet(AloeValue index)
    {
        if (!index.IsInt || index.AsInt < 0 || index.AsInt >= _module.Constants.Count || !_module.Constants[(int)index.AsInt].IsString)
            throw new VmException("Exception type test expects a type-name set constant.");
        return _module.Constants[(int)index.AsInt].AsString.Split('|').ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsExceptionValueOf(AloeValue value, HashSet<string> names)
        => value.Kind == EnumValueKind.Struct && value.AsStruct.FieldCount >= 2 &&
           value.AsStruct.GetField(1).IsString && names.Contains(value.AsStruct.GetField(1).AsString);

    /// <summary>The exception as an Aloe exception value: thrown values keep all fields; others get Message/TypeName.</summary>
    private static AloeValue ToExceptionValue(Exception exception)
    {
        if (exception is AloeThrownException thrown)
            return thrown.Value;
        var name = BuiltinExceptionName(exception);
        return AloeValue.FromStruct(new AloeStructValue(name, new[]
        {
            AloeValue.FromString(exception.Message), AloeValue.FromString(name)
        }));
    }

    private static string BuiltinExceptionName(Exception exception)
    {
        for (var type = exception.GetType(); type != null; type = type.BaseType)
            if (AloeExceptionTypes.TryResolve(type.Name, out var resolved) && resolved == type)
                return type.Name;
        return "Exception";
    }

    private bool HandlerMatches(string descriptor, Exception exception)
    {
        if (IsThrownExceptionCatchDescriptor(descriptor, out var declared))
            return exception is AloeThrownException thrown && thrown.TypeChain.Contains(declared);
        return AloeExceptionTypes.TryResolve(descriptor, out var type) && AloeExceptionTypes.Matches(type, exception);
    }

    /// <summary>Discards Volatile State and Task changes of a failed Tick and returns the exception to report.</summary>
    private Exception RollBackFailedTick(Exception failure, IReadOnlyList<(AloeValue[] Fields, AloeValue[] Copy)>? taskSnapshot)
    {
        Heap.DiscardVolatileFields();
        DiscardStaticStates();
        if (taskSnapshot != null)
            foreach (var (fields, copy) in taskSnapshot)
                Array.Copy(copy, fields, copy.Length);
        TaskScheduler.RecoverAfterFailure();
        return failure;
    }
}
