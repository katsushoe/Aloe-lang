using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

// Decision 0085: an embedding host runs main once and then calls functions by name on the same VM. Objects, static state
// and the heap are kept between calls. tick() is not called automatically.
public sealed partial class AloeVm
{
    /// <summary>Runs one function as a new root call on a quiescent VM, keeping the runtime state.
    /// Returns the result, or null for a void function or an exit() request (see <see cref="ExitCode"/>).</summary>
    internal AloeValue? CallFunctionAsRoot(int functionIndex, ReadOnlySpan<AloeValue> arguments)
    {
        if (functionIndex < 0 || functionIndex >= _module.Functions.Count)
            throw new ArgumentOutOfRangeException(nameof(functionIndex));
        if (!_callStack.IsEmpty || _runningContext != null || _tickCoordinatorActive || _tickInFlight != 0)
            throw new InvalidOperationException("The VM is already running.");
        if (_allContexts.Any(context => !context.IsCompleted))
            throw new InvalidOperationException("A call cannot start while an earlier pipe context is still active.");
        var function = _module.Functions[functionIndex];
        if (arguments.Length != function.ParameterCount)
            throw new ArgumentException($"'{function.Name}' takes {function.ParameterCount} argument(s), not {arguments.Length}.", nameof(arguments));
        var locals = new AloeValue[function.LocalCount];
        arguments.CopyTo(locals);

        _readyContexts.Clear();
        _allContexts.Clear();
        _callStack.Clear();
        _valueStack.Clear();
        _haltRequested = false;
        ExitCode = null;
        _callStack.Push(new CallFrame(_module, function, function.EntryIp, locals, returnAddress: -1));
        try
        {
            Run();
        }
        catch (AloeProcessExitSignal signal)
        {
            CompleteProcessExit(signal.Code);
            return null;
        }
        catch (Exception exception)
        {
            ReportFatalToErrorHandler(exception);
            // The failed call is abandoned; the heap and static state stay for the next call.
            _callStack.Clear();
            _valueStack.Clear();
            _readyContexts.Clear();
            _allContexts.Clear();
            _runningContext = null;
            throw exception is AloeThrownException thrown
                ? new AloeScriptException(thrown.TypeName, thrown.UserMessage, thrown)
                : new AloeScriptException(exception.GetType().Name, exception.Message, exception);
        }
        return _valueStack.Count > 0 ? _valueStack.Pop() : null;
    }

    internal int FindFunction(string name)
    {
        for (var i = 0; i < _module.Functions.Count; i++)
            if (string.Equals(_module.Functions[i].Name, name, StringComparison.Ordinal))
                return i;
        return -1;
    }
}
