using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

/// <summary>An Aloe exception that escaped a function called by <see cref="AloeHost"/>.</summary>
public sealed class AloeScriptException : Exception
{
    public AloeScriptException(string typeName, string scriptMessage, Exception innerException)
        : base(typeName + ": " + scriptMessage, innerException)
    {
        TypeName = typeName;
        ScriptMessage = scriptMessage;
    }

    /// <summary>The Aloe exception type name (a declared exception or a built-in one such as ZeroDivisionException).</summary>
    public string TypeName { get; }

    /// <summary>The Aloe exception's Message.</summary>
    public string ScriptMessage { get; }
}

/// <summary>
/// Decision 0085: keeps one VM for an embedding host. <see cref="Load"/> checks the extern static methods and runs
/// main once as initialization; <see cref="Call"/> then calls a top-level function or a public static synchronous method
/// ("update" or "Game.update") by name. Objects, static state and the heap are kept between calls, and tick() is not called
/// automatically. Calls on one host must not overlap.
/// </summary>
public sealed class AloeHost
{
    private int _calling;

    private AloeHost(AloeVm vm, AloeValue? initResult)
    {
        Vm = vm;
        InitResult = initResult;
    }

    /// <summary>The VM kept by this host.</summary>
    public AloeVm Vm { get; }

    /// <summary>What main returned (null for void main or exit()).</summary>
    public AloeValue? InitResult { get; }

    /// <summary>Creates the VM (VmException when an extern static method is missing or mismatched) and runs main once.</summary>
    public static AloeHost Load(Module module, AloeVmSettings? settings = null, AloeExternRegistry? externs = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        var vm = new AloeVm(module, settings ?? new AloeVmSettings(), externs);
        var initResult = Invoke(vm, module.EntryPointIndex, ReadOnlySpan<AloeValue>.Empty);
        return new AloeHost(vm, initResult);
    }

    /// <summary>Calls a function by name and returns its result (null for void). Aloe exceptions become
    /// <see cref="AloeScriptException"/>.</summary>
    public AloeValue? Call(string name, params AloeValue[] arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(arguments);
        if (string.Equals(name, "main", StringComparison.Ordinal))
            throw new ArgumentException("main runs once in Load; call another function.", nameof(name));
        var index = Vm.FindFunction(name);
        if (index < 0)
            throw new ArgumentException($"Function '{name}' is not defined.", nameof(name));
        if (Interlocked.Exchange(ref _calling, 1) != 0)
            throw new InvalidOperationException("AloeHost.Call cannot run while another call on the same host is running.");
        try
        {
            return Invoke(Vm, index, arguments);
        }
        finally
        {
            Volatile.Write(ref _calling, 0);
        }
    }

    private static AloeValue? Invoke(AloeVm vm, int index, ReadOnlySpan<AloeValue> arguments)
        => vm.CallFunctionAsRoot(index, arguments);
}
