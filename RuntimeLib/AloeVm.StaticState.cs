using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

// Decision 0069: the static state of a type follows the Object state model. Writes during a Tick update the
// Volatile State and are committed at the end of the Tick (or discarded when the Tick fails); writes outside a
// Tick go straight to the Committed State. Static code of one type runs one at a time during a Tick.
public sealed partial class AloeVm
{
    private sealed class StaticState
    {
        public StaticState(int fieldCount)
        {
            Committed = new AloeValue[fieldCount];
            Volatile = new AloeValue[fieldCount];
            Dirty = new bool[fieldCount];
        }

        public AloeValue[] Committed { get; }
        public AloeValue[] Volatile { get; }
        public bool[] Dirty { get; }
    }

    private readonly Dictionary<string, StaticState> _staticStates = new(StringComparer.Ordinal);
    private readonly object _staticStateGate = new();

    [ThreadStatic] private static HashSet<(AloeVm Vm, string Type)>? _ownedStaticTypes;

    // Stack: type-name constant index, field count. Creates (or resets) the type's static state.
    private void InitializeStaticState()
    {
        var fieldCount = Pop();
        var type = ReadStaticTypeName(Pop());
        if (!fieldCount.IsInt || fieldCount.AsInt < 0 || fieldCount.AsInt > ushort.MaxValue)
            throw new VmException("Static state initialization expects a field count.");
        lock (_staticStateGate)
            _staticStates[type] = new StaticState((int)fieldCount.AsInt);
    }

    // Stack: type-name constant index, field index. Pushes the field value.
    private void GetStaticField()
    {
        var index = Pop();
        var state = GetStaticState(ReadStaticTypeName(Pop()), index, out var field);
        lock (_staticStateGate)
            Push(_committedQueryDepth == 0 && state.Dirty[field] ? state.Volatile[field] : state.Committed[field]);
    }

    // Stack: type-name constant index, field index, value.
    private void SetStaticField()
    {
        var value = Pop();
        var index = Pop();
        var state = GetStaticState(ReadStaticTypeName(Pop()), index, out var field);
        lock (_staticStateGate)
        {
            if (_tickActive && _committedQueryDepth == 0)
            {
                state.Volatile[field] = value;
                state.Dirty[field] = true;
            }
            else
            {
                state.Committed[field] = value;
                state.Volatile[field] = value;
                state.Dirty[field] = false;
            }
        }
    }

    // Stack: arguments..., function index, argument count, type-name constant index, committed-query flag.
    // Runs a synchronous static method or static property accessor while owning its type.
    private void InvokeStaticMember()
    {
        var committed = Pop();
        var type = ReadStaticTypeName(Pop());
        var argumentCount = Pop();
        var functionIndex = Pop();
        if (!committed.IsInt || !argumentCount.IsInt || argumentCount.AsInt < 0 || argumentCount.AsInt > 255 ||
            !functionIndex.IsInt || functionIndex.AsInt < 0 || functionIndex.AsInt >= _module.Functions.Count)
            throw new VmException("Static member invocation expects a function index, an argument count and a flag.");
        var arguments = new AloeValue[(int)argumentCount.AsInt];
        for (var i = arguments.Length - 1; i >= 0; i--)
            arguments[i] = Pop();

        var acquired = AcquireStaticType(type);
        if (committed.AsInt != 0) _committedQueryDepth++;
        try
        {
            InvokeStaticFunction((int)functionIndex.AsInt, arguments);
        }
        finally
        {
            if (committed.AsInt != 0) _committedQueryDepth--;
            if (acquired) ReleaseStaticType(type);
        }
    }

    private void InvokeStaticFunction(int functionIndex, AloeValue[] arguments)
    {
        var function = _module.Functions[functionIndex];
        if (function.ParameterCount != arguments.Length || function.Name.IndexOf('.', StringComparison.Ordinal) <= 0)
            throw new VmException("Static member invocation target has an invalid signature.");
        var caller = CurrentFrame ?? throw new VmException("Static member invocation requires an active caller frame.");
        var depthBeforeCall = _callStack.Count;
        var callerIp = caller.Ip;
        foreach (var argument in arguments)
            Push(argument);
        _synchronousCallDepth++;
        try
        {
            var instruction = new Instruction(EnumOpcode.Call, functionIndex);
            new CallCommand().Execute(this, caller, in instruction);
            RunUntilCallDepth(depthBeforeCall);
            // After an exception dispatched to a catch in the caller, its IP already points at the handler.
            if (_callStack.Count == depthBeforeCall && ReferenceEquals(CurrentFrame, caller) && caller.Ip == callerIp + 1)
                caller.Ip = callerIp;
        }
        finally
        {
            _synchronousCallDepth--;
        }
    }

    // Outside a Tick there is one thread; during a Tick a type runs one static writer at a time (decision 0069 item 4).
    private bool AcquireStaticType(string type)
    {
        if (!_tickActive) return false;
        var owned = _ownedStaticTypes ??= new HashSet<(AloeVm, string)>();
        if (owned.Contains((this, type))) return false;
        lock (_callBufferGate)
        {
            while (_runningStaticTypes.Contains(type))
                Monitor.Wait(_callBufferGate);
            _runningStaticTypes.Add(type);
        }
        owned.Add((this, type));
        return true;
    }

    private void ReleaseStaticType(string type)
    {
        _ownedStaticTypes?.Remove((this, type));
        lock (_callBufferGate)
        {
            _runningStaticTypes.Remove(type);
            Monitor.PulseAll(_callBufferGate);
        }
    }

    // A static async call already owns its type through the CallBuffer scheduler.
    private void MarkStaticTypeOwned(string type)
        => (_ownedStaticTypes ??= new HashSet<(AloeVm, string)>()).Add((this, type));

    private void UnmarkStaticTypeOwned(string type) => _ownedStaticTypes?.Remove((this, type));

    private int CommitStaticStates()
    {
        var count = 0;
        lock (_staticStateGate)
        {
            foreach (var state in _staticStates.Values)
            {
                for (var i = 0; i < state.Dirty.Length; i++)
                {
                    if (!state.Dirty[i]) continue;
                    state.Committed[i] = state.Volatile[i];
                    state.Dirty[i] = false;
                    count++;
                }
            }
        }
        return count;
    }

    private void DiscardStaticStates()
    {
        lock (_staticStateGate)
        {
            foreach (var state in _staticStates.Values)
            {
                for (var i = 0; i < state.Dirty.Length; i++)
                {
                    if (!state.Dirty[i]) continue;
                    state.Volatile[i] = state.Committed[i];
                    state.Dirty[i] = false;
                }
            }
        }
    }

    private string ReadStaticTypeName(AloeValue index)
    {
        if (!index.IsInt || index.AsInt < 0 || index.AsInt >= _module.Constants.Count || !_module.Constants[(int)index.AsInt].IsString)
            throw new VmException("Static state access expects a type-name constant.");
        return _module.Constants[(int)index.AsInt].AsString;
    }

    private StaticState GetStaticState(string type, AloeValue index, out int field)
    {
        StaticState? state;
        lock (_staticStateGate)
            _staticStates.TryGetValue(type, out state);
        if (state == null)
            throw new VmException($"The static state of '{type}' is not initialized.");
        if (!index.IsInt || index.AsInt < 0 || index.AsInt >= state.Committed.Length)
            throw new VmException($"Static field index {index} is out of range for '{type}'.");
        field = (int)index.AsInt;
        return state;
    }
}
