using System.Globalization;
using System.Runtime.ExceptionServices;
using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

// Decision 0065: class `on error` handlers, CallBuffer.onError and whole-Tick failure with rollback.
public sealed partial class AloeVm
{
    /// <summary>Constant prefix of the compiler-built error handler table (AloeBC container unchanged).</summary>
    public const string ErrorHandlerTableMarker = "\u0001aloe.error-handlers\n";

    private sealed record ErrorHandler(string Descriptor, int FunctionIndex, bool HasCallInfo);

    private readonly Dictionary<(string Kind, string Type), List<ErrorHandler>> _errorHandlers = new();
    private readonly object _errorHandlerGate = new();
    private int _callBufferErrorHandler = -1;
    private int _tickFailureCount;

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

    // Stack: function index (-1 clears). Only valid outside Tick processing.
    private void SetCallBufferErrorHandler()
    {
        var index = Pop();
        if (!index.IsInt || index.AsInt < -1 || index.AsInt >= _module.Functions.Count)
            throw new VmException("CallBuffer.onError expects a function index or null.");
        lock (_callBufferGate)
        {
            if (_tickCoordinatorActive)
                throw new VmException("CallBuffer.onError cannot be changed while tick() is processing the CallBuffer.");
            _callBufferErrorHandler = (int)index.AsInt;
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

    /// <summary>
    /// Escalates an async failure: class handler, then CallBuffer.onError. Returns true when handled;
    /// otherwise <paramref name="failure"/> is the exception that fails the Tick.
    /// </summary>
    private bool TryHandleAsyncFailure(string kind, string typeName, string methodName, AloeValue? self,
        Exception exception, out Exception failure, long? taskIdentity = null)
    {
        var current = exception;
        var callInfo = AloeValue.FromStruct(new AloeStructValue("CallInfo", new[]
        {
            AloeValue.FromString(kind), AloeValue.FromString(typeName), AloeValue.FromString(methodName)
        }));
        // A deleted Task has no context to run its own handler in; its failure goes straight to CallBuffer.onError.
        if ((kind != "task" || taskIdentity != null) && _errorHandlers.TryGetValue((kind, typeName), out var handlers) &&
            handlers.FirstOrDefault(handler => HandlerMatches(handler.Descriptor, current)) is { } match)
        {
            try
            {
                if (taskIdentity is long identity)
                    InvokeTaskErrorHandler(identity, match.FunctionIndex, current, match.HasCallInfo ? callInfo : null);
                else
                    InvokeErrorHandler(match.FunctionIndex, self, current, match.HasCallInfo ? callInfo : null);
                failure = current;
                return true;
            }
            catch (Exception next) when (next is not TaskDeletionSignal)
            {
                current = next;
            }
        }

        failure = current;
        var global = _callBufferErrorHandler;
        if (global < 0)
            return false;
        lock (_errorHandlerGate)
        {
            try
            {
                InvokeErrorHandler(global, null, current, callInfo);
                return true;
            }
            catch (Exception next) when (next is not TaskDeletionSignal)
            {
                failure = next;
                return false;
            }
        }
    }

    // Runs a handler on a fresh call stack; `throw;` inside it rethrows the handled exception.
    private void InvokeErrorHandler(int functionIndex, AloeValue? self, Exception exception, AloeValue? callInfo)
    {
        var function = _module.Functions[functionIndex];
        var arguments = new List<AloeValue>();
        if (self is { } receiver) arguments.Add(receiver);
        arguments.Add(ToExceptionValue(exception));
        if (callInfo is { } info) arguments.Add(info);
        if (function.ParameterCount != arguments.Count)
            throw new VmException($"Error handler '{function.Name}' has an invalid signature.");

        var previousState = _threadState.Value;
        _threadState.Value = new VmThreadState();
        try
        {
            var locals = new AloeValue[Math.Max(function.LocalCount, function.ParameterCount)];
            for (var i = 0; i < arguments.Count; i++)
                locals[i] = arguments[i];
            var frame = new CallFrame(module: _module, function: function, ip: function.EntryIp, locals: locals);
            PushCaughtContext(frame, exception, cleanup: false);
            _callStack.Push(frame);
            while (!_callStack.IsEmpty)
                ExecuteOneInstruction();
        }
        finally
        {
            _threadState.Value = previousState;
        }
    }

    // A Task `on error` handler runs as a Task entry of the failed Task, inside the same notification dispatch.
    private void InvokeTaskErrorHandler(long identity, int functionIndex, Exception exception, AloeValue? callInfo)
    {
        var arguments = new List<AloeValue> { ToExceptionValue(exception) };
        if (callInfo is { } info) arguments.Add(info);
        if (_module.Functions[functionIndex].ParameterCount != arguments.Count + 1)
            throw new VmException($"Error handler '{_module.Functions[functionIndex].Name}' has an invalid signature.");
        InvokeTaskEntry(identity, functionIndex, arguments, exception);
    }

    // Called from a CallBuffer worker while it still owns its Object or static type.
    private void RecordAsyncFailure(Exception exception, long? targetObjectId, int functionIndex, bool isStatic, string? typeName)
    {
        var failure = exception;
        if (!_tickFaulted && exception is not TaskDeletionSignal && (uint)functionIndex < (uint)_module.Functions.Count)
        {
            var kind = isStatic ? "static" : "instance";
            var runtimeType = isStatic
                ? typeName ?? string.Empty
                : targetObjectId is long id && Heap.ContainsObject(id) ? Heap.GetEntry(id).TypeName ?? string.Empty : string.Empty;
            AloeValue? self = !isStatic && targetObjectId is long objectId ? AloeValue.FromObject(objectId) : null;
            if (TryHandleAsyncFailure(kind, runtimeType, MethodNameOf(_module.Functions[functionIndex].Name), self, exception, out failure))
                return;
        }
        lock (_callBufferGate)
        {
            _tickFailure ??= failure;
            _tickFailureCount++;
            _tickFaulted = true;
        }
    }

    // Task notifications escalate to the Task's `on error`, then CallBuffer.onError, before failing the Tick.
    private void InvokeTaskEntryWithErrorHandling(long identity, string typeName, string methodName, int functionIndex,
        IReadOnlyList<AloeValue> arguments)
    {
        try
        {
            InvokeTaskEntry(identity, functionIndex, arguments);
        }
        catch (Exception exception) when (exception is not TaskDeletionSignal && _tickActive)
        {
            var target = TaskPool.IsLive(identity) ? identity : (long?)null;
            if (!TryHandleAsyncFailure("task", typeName, methodName, null, exception, out var failure, target))
                ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static string MethodNameOf(string functionName)
    {
        var dot = functionName.LastIndexOf('.');
        return dot >= 0 ? functionName[(dot + 1)..] : functionName;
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
        var count = _tickFailureCount;
        _tickFailureCount = 0;
        _tickFailure = null;
        _tickFaulted = false;
        return count <= 1 ? failure : WithFailureCount(failure, count);
    }

    private static Exception WithFailureCount(Exception failure, int count)
    {
        var suffix = $" ({count} failures in this Tick; the first is reported.)";
        if (failure is AloeThrownException thrown)
        {
            var source = thrown.Value.AsStruct;
            var value = AloeValue.FromStruct(source.WithField(0, AloeValue.FromString(thrown.UserMessage + suffix)));
            return new AloeThrownException(value, thrown.TypeChain, thrown.BuiltinBase);
        }
        try
        {
            if (Activator.CreateInstance(failure.GetType(), failure.Message + suffix, failure) is Exception copy)
                return copy;
        }
        catch (MissingMethodException)
        {
            // The type has no (string, Exception) constructor; report the original exception.
        }
        return failure;
    }
}
