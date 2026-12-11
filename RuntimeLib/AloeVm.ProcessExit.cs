using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

/// <summary>
/// Decision 0076: unwinds the host-side VM loops for aloe.system.exit. It is not an Aloe exception:
/// no catch (including catch-all and finally fault epilogues) and no error handler sees it.
/// </summary>
internal sealed class AloeProcessExitSignal : Exception
{
    public AloeProcessExitSignal(int code) : base($"exit({code})") => Code = code;

    public int Code { get; }
}

public sealed partial class AloeVm
{
    /// <summary>Exit code passed to aloe.system.exit during the last run, or null when exit was not called.</summary>
    public int? ExitCode { get; private set; }

    /// <summary>
    /// Process exit code of the last completed run: the exit() code when it was called, otherwise main's int return
    /// value (left on the value stack), otherwise 0.
    /// </summary>
    public int ProcessExitCode
        => ExitCode ?? (_valueStack.Count > 0 && _valueStack.Peek().IsInt ? unchecked((int)_valueStack.Peek().AsInt) : 0);

    // Stack: exit code. Valid only on the main thread state, in the main execution context, outside Tick processing.
    private void RequestProcessExit()
    {
        var code = Pop();
        if (!code.IsInt || code.AsInt is < int.MinValue or > int.MaxValue)
            throw new VmException("exit expects an int exit code.");
        if (_threadState.Value != null || _runningContext is { IsMain: false })
            throw new VmException("exit() can be called only from main and functions it calls synchronously, not from Object, Task, filter or error handler code.");
        lock (_callBufferGate)
        {
            if (_tickCoordinatorActive || _tickActive)
                throw new VmException("exit() cannot be called while tick() is processing the CallBuffer.");
        }
        throw new AloeProcessExitSignal((int)code.AsInt);
    }

    // Pending CallBuffer entries and waiting pipe contexts are discarded; this is not a deadlock.
    private void CompleteProcessExit(int code)
    {
        ExitCode = code;
        _callStack.Clear();
        _valueStack.Clear();
        ResetSchedulerState();
        try
        {
            Console.Out.Flush();
            Console.Error.Flush();
        }
        catch (IOException)
        {
            // A closed console stream must not turn a requested exit into a failure.
        }
    }
}
