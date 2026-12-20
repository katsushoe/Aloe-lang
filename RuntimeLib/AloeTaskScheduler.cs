using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

/// <summary>Public diagnostic snapshot; no exception object or stack trace is exposed.</summary>
public sealed record AloeTaskFailure(long TaskId, string TaskType, string MethodName, string ExceptionType, string Message);

/// <summary>
/// Single-coordinator Task phase: tick() calls run() of each running Task once in source order (decision 0088).
/// Task method calls from outside run at the call site, so there is no notification queue.
/// </summary>
internal sealed class AloeTaskScheduler
{
    private sealed record Binding(EnumValueKind[] Parameters, Action<long, IReadOnlyList<AloeValue>> Execute);
    private readonly AloeTaskPool _pool;
    private readonly Dictionary<(string Type, string Method), Binding> _bindings = new();
    private IReadOnlyList<AloeValue>? _activeArguments;
    private bool _inTick;
    private bool _faulted;

    internal AloeTaskScheduler(AloeTaskPool pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        _pool = pool;
    }

    internal AloeTaskFailure? LastFailure { get; private set; }

    internal void Bind(string type, string method, Action<long, IReadOnlyList<AloeValue>> execute,
        params EnumValueKind[] parameters)
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(parameters);
        if (!_pool.HasType(type)) throw new VmException("Unknown Task type: " + type);
        if (method is "start" or "stop" || method == "run" && parameters.Length != 0)
            throw new VmException("Invalid reserved Task method binding.");
        if (parameters.Any(kind => !AloeTaskPool.IsSupportedKind(kind)))
            throw new VmException("Task parameters require scalar or ordinary Object kinds.");
        if (!_bindings.TryAdd((type, method), new Binding((EnumValueKind[])parameters.Clone(), execute)))
            throw new VmException("Task method is already bound.");
    }

    internal void Tick()
    {
        if (_inTick) throw new VmException("Nested Task Tick is not supported.");
        if (_faulted) throw new VmException("Task scheduler is faulted; reset is required.");
        var tasks = _pool.CaptureTasks();
        var running = _pool.CaptureRunningTasks().ToHashSet();
        _inTick = true;
        try
        {
            foreach (var identity in tasks)
                if (_pool.IsLive(identity) && running.Contains(identity))
                    Invoke(identity, "run", Array.Empty<AloeValue>());
        }
        catch
        {
            _faulted = true;
            throw;
        }
        finally
        {
            _inTick = false;
        }
    }

    internal IReadOnlyList<long> GetObjectRoots()
    {
        var roots = new List<long>();
        if (_activeArguments != null)
            foreach (var value in _activeArguments)
                if (value.IsObject) roots.Add(value.AsObjectId);
        return roots;
    }

    /// <summary>Decision 0065: after a whole-Tick failure, accept the next Tick.</summary>
    internal void RecoverAfterFailure() => _faulted = false;

    internal void Reset()
    {
        if (_inTick) throw new InvalidOperationException("An active Task scheduler cannot be reset.");
        _pool.ResetInstances();
        LastFailure = null;
        _faulted = false;
    }

    private void Invoke(long identity, string method, IReadOnlyList<AloeValue> arguments)
    {
        var type = _pool.LocationOf(identity).TypeName;
        _pool.BeginExecution(identity);
        _activeArguments = arguments;
        try
        {
            RequireBinding(type, method).Execute(identity, arguments);
        }
        catch (Exception exception)
        {
            // Decision 0101: an exception thrown by Aloe code is recorded with its Aloe type and message, as catch sees it.
            var thrown = exception as AloeThrownException;
            LastFailure = new AloeTaskFailure(identity, type, method,
                thrown?.TypeName ?? exception.GetType().Name, thrown?.UserMessage ?? exception.Message);
            throw;
        }
        finally
        {
            _activeArguments = null;
            _pool.EndExecution(identity);
        }
    }

    private Binding RequireBinding(string type, string method)
        => _bindings.TryGetValue((type, method), out var binding) ? binding
            : throw new VmException("Unknown Task method: " + type + "." + method);
}
