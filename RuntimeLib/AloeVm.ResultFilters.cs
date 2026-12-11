using System.Text.Json;
using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

// Decision 0068: Result<T> filter outputs, failure pass-through at the filter entry and exceptions at the bound boundary.
// Result<T> is the struct "Result<T>" { IsOk: bool, Value: T, Error: Error }; the unused slot holds false.
// Error is the struct { code, message, cause: ExceptionInfo, filter, stage, $origin }; the hidden $origin is true once the
// failure's place is fixed: at its first write to a Result pipe, as the writing filter's name and stage or as "" and 0.
public sealed partial class AloeVm
{
    private const int ResultErrorField = 2;
    private const int ErrorFilterField = 3;
    private const int ErrorStageField = 4;
    private const int ErrorOriginField = 5;
    private const int ErrorFieldCount = 6;

    /// <summary>A user filter bound by PipeBindResultFilter: its internal name, qualified name, pipeline stage and entry mode.</summary>
    private sealed record ResultFilterInfo(string TypeName, string FilterName, int Stage, bool Unwrap);

    private void BindResultFilter()
    {
        var functionIndex = Pop();
        var schema = Pop();
        var outputValue = Pop();
        var inputValue = Pop();
        if (!functionIndex.IsInt || functionIndex.AsInt < 0 || functionIndex.AsInt >= _module.Functions.Count)
            throw new VmException("PipeBindResultFilter expects a valid filter function index.");
        if (!schema.IsString)
            throw new VmException("PipeBindResultFilter expects a filter schema string.");
        var info = ParseResultFilterSchema(schema.AsString);
        var input = GetPipe(inputValue);
        var output = GetPipe(outputValue);
        if (!IsResultPipe(output.TypeName))
            throw new VmException("A Result filter requires a pipe<Result<T>> output.");
        if (info.Unwrap && !IsResultPipe(input.TypeName))
            throw new VmException("A Result filter that receives failures requires a pipe<Result<T>> input.");
        input.Filters.Add(new FilterBinding((int)functionIndex.AsInt, outputValue.AsObjectId) { Result = info });
        if (input.IsClosed || input.Values.Count > 0)
            SchedulePipeFilters(inputValue.AsObjectId, input);
    }

    private static ResultFilterInfo ParseResultFilterSchema(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            return new ResultFilterInfo(root.GetProperty("type").GetString() ?? string.Empty,
                root.GetProperty("filter").GetString() ?? string.Empty, root.GetProperty("stage").GetInt32(),
                root.GetProperty("unwrap").GetBoolean());
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new VmException("The Result filter schema is malformed.");
        }
    }

    private static bool IsResultPipe(string pipeTypeName)
        => pipeTypeName.StartsWith("pipe<Result<", StringComparison.Ordinal);

    private static bool IsResultFailure(AloeValue value)
        => value.Kind == EnumValueKind.Struct && value.AsStruct.TypeName.StartsWith("Result<", StringComparison.Ordinal) &&
           value.AsStruct.FieldCount == 3 && value.AsStruct.GetField(0).IsBool && !value.AsStruct.GetField(0).AsBool;

    // The first write of a failure fixes its origin: a Result filter's own output records that filter and its stage;
    // any other write (main, functions, other pipes) keeps "" and 0. Failures passed on keep their origin.
    private AloeValue StampResultFailure(AloeValue value, long pipeId)
    {
        if (!IsResultFailure(value) || value.AsStruct.GetField(ResultErrorField) is not { Kind: EnumValueKind.Struct } errorValue ||
            errorValue.AsStruct.FieldCount != ErrorFieldCount || errorValue.AsStruct.GetField(ErrorOriginField).AsBool)
            return value;
        var error = errorValue.AsStruct;
        error = _runningContext?.Binding is { Result: { } info } binding && binding.OutputPipeId == pipeId
            ? StampError(error, info)
            : error.WithField(ErrorOriginField, AloeValue.FromBool(true));
        return AloeValue.FromStruct(value.AsStruct.WithField(ResultErrorField, AloeValue.FromStruct(error)));
    }

    private static AloeStructValue StampError(AloeStructValue error, ResultFilterInfo info)
        => error.WithField(ErrorFilterField, AloeValue.FromString(info.FilterName))
                .WithField(ErrorStageField, AloeValue.FromInt(info.Stage))
                .WithField(ErrorOriginField, AloeValue.FromBool(true));

    private bool IsResultUnwrapRead(long pipeId)
        => _runningContext is { Binding.Result.Unwrap: true } context && context.InputPipeId == pipeId;

    /// <summary>
    /// Moves failures at the head of a Result filter's input straight to its output, so the bound reads Ok values only.
    /// Returns false when the output is full and the read was suspended.
    /// </summary>
    private bool ForwardResultFailures(long inputId, PipeState input)
    {
        var context = _runningContext!;
        var outputId = context.Binding!.OutputPipeId;
        var output = _pipes[outputId];
        var elementType = output.TypeName[5..^1];
        while (input.Values.Count > 0 && IsResultFailure(input.Values.Peek()))
        {
            if (!output.IsClosed && output.IsFull)
            {
                WaitForPipeWrite(outputId, output, context);
                _contextSuspendRequested = true;
                _suspendCurrentInstruction = true;
                return false;
            }
            var failure = input.Values.Dequeue();
            WakeOnePipeWriter(inputId, input);
            if (output.IsClosed)
                continue; // the bound closed its output; nothing can receive the failure
            output.Values.Enqueue(AloeValue.FromStruct(new AloeStructValue(elementType, new[]
            {
                AloeValue.FromBool(false), AloeValue.FromBool(false), failure.AsStruct.GetField(ResultErrorField)
            })));
            WakeOnePipeReader(outputId, output);
            SchedulePipeFilters(outputId, output);
        }
        return true;
    }

    // The exception left the bound: `on error` in source order, otherwise the automatic conversion.
    private void BeginResultFilterFailure(VmExecutionContext context, Exception exception)
    {
        var info = context.Binding!.Result!;
        AloeStructValue error;
        try
        {
            error = _errorHandlers.TryGetValue(("filter", info.TypeName), out var handlers) &&
                    handlers.FirstOrDefault(handler => HandlerMatches(handler.Descriptor, exception)) is { } match
                ? InvokeFilterErrorHandler(match.FunctionIndex, exception)
                : AutomaticFilterError(exception);
        }
        catch (Exception next) when (next is not TaskDeletionSignal)
        {
            _callStack.Clear();
            _valueStack.Clear();
            error = AutomaticFilterError(next);
        }
        var output = _pipes[context.Binding.OutputPipeId];
        context.PendingTerminalValue = AloeValue.FromStruct(new AloeStructValue(output.TypeName[5..^1], new[]
        {
            AloeValue.FromBool(false), AloeValue.FromBool(false), AloeValue.FromStruct(StampError(error, info))
        }));
        CompleteResultFilterFailure(context);
    }

    // Writes the boundary Err (waiting while the output is full), closes the output and ends the filter.
    private void CompleteResultFilterFailure(VmExecutionContext context)
    {
        var outputId = context.Binding!.OutputPipeId;
        var output = _pipes[outputId];
        if (!output.IsClosed)
        {
            if (output.IsFull)
            {
                WaitForPipeWrite(outputId, output, context);
                return;
            }
            output.Values.Enqueue(context.PendingTerminalValue!.Value);
            output.IsClosed = true;
            WakeAllPipeWriters(outputId, output);
            WakeAllPipeReaders(outputId, output);
            SchedulePipeFilters(outputId, output);
        }
        context.PendingTerminalValue = null;
        context.IsCompleted = true;
    }

    // Runs `on error (e): Error` on the failed filter's own (already emptied) stacks and returns its Error.
    private AloeStructValue InvokeFilterErrorHandler(int functionIndex, Exception exception)
    {
        var function = _module.Functions[functionIndex];
        if (function.ParameterCount != 1)
            throw new VmException($"Error handler '{function.Name}' has an invalid signature.");
        var locals = new AloeValue[Math.Max(function.LocalCount, 1)];
        locals[0] = ToExceptionValue(exception);
        var frame = new CallFrame(module: _module, function: function, ip: function.EntryIp, locals: locals);
        PushCaughtContext(frame, exception, cleanup: false);
        _synchronousCallDepth++;
        try
        {
            _callStack.Push(frame);
            using var fastState = EnterFastThreadState();
            while (!_callStack.IsEmpty)
                ExecuteOneInstruction();
        }
        finally
        {
            _synchronousCallDepth--;
        }
        if (_valueStack.Count == 0)
            throw new VmException("A filter 'on error' handler must return an Error value.");
        var result = _valueStack.Pop();
        _valueStack.Clear();
        if (result.Kind != EnumValueKind.Struct || result.AsStruct.TypeName != "Error" || result.AsStruct.FieldCount != ErrorFieldCount)
            throw new VmException("A filter 'on error' handler must return an Error value.");
        return result.AsStruct;
    }

    private static AloeStructValue AutomaticFilterError(Exception exception)
    {
        var cause = ToExceptionValue(exception).AsStruct;
        var message = cause.GetField(0);
        return new AloeStructValue("Error", new[]
        {
            AloeValue.FromString("aloe.filter.exception"), message,
            AloeValue.FromStruct(new AloeStructValue("ExceptionInfo", new[] { message, cause.GetField(1) })),
            AloeValue.FromString(string.Empty), AloeValue.FromInt(0), AloeValue.FromBool(false)
        });
    }
}
