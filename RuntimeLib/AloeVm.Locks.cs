using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

public sealed partial class AloeVm
{
    /// <summary>Decision 0084: the owner of a lock is the OS thread together with the scheduler context running on it.</summary>
    private sealed class LockState
    {
        public int OwnerThread;
        public object? OwnerContext;
        public int Count;
    }

    private readonly object _lockGate = new();
    private readonly Dictionary<(EnumValueKind Kind, long Id), LockState> _locks = new();

    /// <summary>Number of objects currently locked (tests check that every path released its locks).</summary>
    internal int HeldLockCount
    {
        get { lock (_lockGate) return _locks.Count; }
    }

    private static (EnumValueKind Kind, long Id) LockKey(AloeValue target)
        => (target.Kind, target.Kind == EnumValueKind.Task ? target.AsTaskId : target.AsObjectId);

    private void EnterLock(CallFrame frame)
    {
        var target = Pop();
        if (target.Kind == EnumValueKind.Task) { /* Task identities are reference values. */ }
        else if (target.IsObject) RequireLiveReference(target);
        else if (target.Kind == EnumValueKind.Null) throw new InvalidReferenceException("lock target is null or invalid.");
        else throw new VmException($"lock requires a reference value; found {target.Kind}.");
        var key = LockKey(target);
        var thread = Environment.CurrentManagedThreadId;
        object? context = _runningContext;
        lock (_lockGate)
        {
            while (true)
            {
                if (!_locks.TryGetValue(key, out var state))
                {
                    _locks.Add(key, new LockState { OwnerThread = thread, OwnerContext = context, Count = 1 });
                    break;
                }
                if (state.OwnerThread == thread && ReferenceEquals(state.OwnerContext, context))
                {
                    state.Count++;
                    break;
                }
                if (state.OwnerThread == thread)
                    throw new VmException("lock is held by another scheduler context on this thread; waiting would deadlock.");
                Monitor.Wait(_lockGate);
            }
        }
        (frame.HeldLocks ??= new List<AloeValue>()).Add(target);
    }

    private void ExitLock(CallFrame frame)
    {
        var target = Pop();
        var held = frame.HeldLocks;
        if (held == null || held.Count == 0 || LockKey(held[^1]) != LockKey(target))
            throw new VmException("LockExit does not match the innermost lock held by this frame.");
        held.RemoveAt(held.Count - 1);
        ReleaseLock(target);
    }

    private void ReleaseLock(AloeValue target)
    {
        lock (_lockGate)
        {
            var key = LockKey(target);
            if (!_locks.TryGetValue(key, out var state))
                throw new VmException("Releasing a lock that is not held.");
            if (--state.Count == 0)
            {
                _locks.Remove(key);
                Monitor.PulseAll(_lockGate);
            }
        }
    }

    /// <summary>Releases the locks a frame acquired after the given depth (innermost first).</summary>
    private void ReleaseFrameLocks(CallFrame frame, int depth = 0)
    {
        var held = frame.HeldLocks;
        if (held == null) return;
        while (held.Count > depth)
        {
            var target = held[^1];
            held.RemoveAt(held.Count - 1);
            ReleaseLock(target);
        }
    }
}
