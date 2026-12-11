using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

// Decision 0066: set_error_handler is a reporting-only final handler. It never stops termination.
public sealed partial class AloeVm
{
    /// <summary>aloe.log.LogLevel.Fatal.</summary>
    private const long FatalLogLevel = 1;

    // Kept by name so an incremental host that replaces the module (REPL) still finds the handler.
    private string? _reportingHandlerName;
    private long _reportingHandlerLevels;

    // Stack: function index (-1 clears), LogLevel mask. Only valid outside Tick processing.
    private void SetReportingErrorHandler()
    {
        var levels = Pop();
        var index = Pop();
        if (!levels.IsInt || !index.IsInt || index.AsInt < -1 || index.AsInt >= _module.Functions.Count)
            throw new VmException("set_error_handler expects a function index and a LogLevel mask.");
        lock (_callBufferGate)
        {
            if (_tickCoordinatorActive || _tickActive)
                throw new VmException("The error handler cannot be changed while tick() is processing the CallBuffer.");
            _reportingHandlerName = index.AsInt < 0 ? null : _module.Functions[(int)index.AsInt].Name;
            _reportingHandlerLevels = index.AsInt < 0 ? 0 : levels.AsInt;
        }
    }

    /// <summary>
    /// Reports an exception that leaves main (including a failed Tick) or a fatal VM error to the registered
    /// handler at the Fatal level. The caller keeps the default behavior (report and terminate) afterwards.
    /// An exception inside the handler is ignored, and the handler is not called again.
    /// </summary>
    private void ReportFatalToErrorHandler(Exception exception)
    {
        var name = _reportingHandlerName;
        if (name == null || (_reportingHandlerLevels & FatalLogLevel) == 0)
            return;
        var index = -1;
        for (var i = 0; i < _module.Functions.Count; i++)
        {
            if (_module.Functions[i].Name == name)
            {
                index = i;
                break;
            }
        }
        if (index < 0 || _module.Functions[index].ParameterCount != 3)
            return;

        var info = ToExceptionValue(exception).AsStruct;
        var arguments = new[]
        {
            AloeValue.FromInt(FatalLogLevel),
            AloeValue.FromString(exception.Message),
            AloeValue.FromStruct(new AloeStructValue("ExceptionInfo", new[] { info.GetField(0), info.GetField(1) }))
        };
        var function = _module.Functions[index];
        var previousState = _threadState.Value;
        var previousHalt = _haltRequested;
        SetThreadState(new VmThreadState());
        _haltRequested = false;
        try
        {
            var locals = new AloeValue[Math.Max(function.LocalCount, function.ParameterCount)];
            Array.Copy(arguments, locals, arguments.Length);
            _callStack.Push(new CallFrame(module: _module, function: function, ip: function.EntryIp, locals: locals));
            using var fastState = EnterFastThreadState();
            while (!_haltRequested && !_callStack.IsEmpty)
                ExecuteOneInstruction();
        }
        catch (Exception)
        {
            // Decision 0066 item 4: an exception inside the handler is ignored; termination continues.
        }
        finally
        {
            SetThreadState(previousState);
            _haltRequested = previousHalt;
        }
    }
}
