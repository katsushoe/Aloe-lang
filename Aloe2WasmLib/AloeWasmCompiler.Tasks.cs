using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0090 (13b): Tasks in direct WASM. A Task is an object record whose header holds its type name, identity,
/// state, active entry count, slot and type index; its fields follow. Slots, free-slot stacks and identities follow the
/// VM's AloeTaskPool exactly, so tick() order and task#id match. A Task deleting itself throws an internal exception
/// that only finally blocks see; its entry wrapper ends the unwinding.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private const string TaskDeletionName = "<TaskDeletion>";
    private const int TaskHeader = 6; // name, identity, state, active entries, slot, type index
    private const int TaskIdentity = 1, TaskState = 2, TaskActive = 3, TaskSlot = 4, TaskTypeIndex = 5;
    private const int TaskFailureTexts = 4; // decision 0101: the Task type, method, exception type and message
    private const long Stopped = 0, Running = 1, Deleted = 2;

    private static readonly Failure InvalidTask = new("InvalidReferenceException", "Task reference is deleted or invalid.");
    private static readonly Failure InvalidTaskTarget = new("InvalidReferenceException", "Task invocation target is invalid.");
    private static readonly Failure UninitializedTaskField = new("VmException", "Task scalar field is uninitialized.");
    private static readonly Failure TaskDeletion = new(TaskDeletionName, "");

    private static readonly int[] TaskSyscalls =
    {
        (int)EnumSyscall.TaskConstruct, (int)EnumSyscall.TaskInvoke, (int)EnumSyscall.TaskFieldGet, (int)EnumSyscall.TaskFieldSet,
        (int)EnumSyscall.TaskStart, (int)EnumSyscall.TaskStop, (int)EnumSyscall.TaskRequireLive, (int)EnumSyscall.TaskDeleteAndUnwind
    };

    /// <summary>The Task runtime of one module: helper offsets (relative to the first helper) and globals.</summary>
    private sealed class TaskContext
    {
        public int RequireLive, Begin, End, Delete, Release, SetState, FieldGet, FieldSet, Itoa, DeleteSelf, Tick, Ensure;
        public Dictionary<int, int> Create { get; } = new();
        public Dictionary<int, int> Construct { get; } = new();
        public Dictionary<int, int> Wrappers { get; } = new();
        public Dictionary<int, int> ReleaseByType { get; } = new();
        public Dictionary<string, int> Invokers { get; } = new(StringComparer.Ordinal);
        public int Next, Current, Clock, DelStart;

        /// <summary>
        /// The exception for which a finally of the current Task entry (or a function it calls) runs, or null. A Task that
        /// deletes itself there keeps unwinding with that exception, as in the VM.
        /// </summary>
        public int Pending;

        /// <summary>Decision 0101: the failure global and its host accessors (id, text).</summary>
        public int Failure, FailureId, FailureText;

        public int Slots(int type) => FirstTypeGlobal + type * 4;
        public int NextSlot(int type) => FirstTypeGlobal + type * 4 + 1;
        public int Free(int type) => FirstTypeGlobal + type * 4 + 2;
        public int FreeCount(int type) => FirstTypeGlobal + type * 4 + 3;
        public int FirstTypeGlobal;
    }

    private static bool UsesTasks(Module module) => module.TaskTypes.Count != 0;

    private static string InvokerKey(string method, IEnumerable<EnumValueKind> kinds) => method + "(" + string.Join(",", kinds) + ")";

    private static void EmitGlobal(Stream s, byte opcode, int index) { s.WriteByte(opcode); WriteU32(s, (uint)index); }
    private static void EmitI64(Stream s, long value) { s.WriteByte(0x42); WriteS64(s, value); }

    /// <summary>record[index] as an int (the record is on the stack).</summary>
    private static void EmitHeaderGet(Stream s, int index) { EmitI32(s, index); EmitGc(s, 0x0B, RecordType); EmitUnbox(s, EnumValueKind.Int); }

    /// <summary>record[index] = the i64 that emitValue pushes; the record is in the local.</summary>
    private static void EmitHeaderSet(Stream s, int local, int index, Action emitValue)
    {
        EmitLocal(s, 0x20, local); EmitI32(s, index); emitValue(); EmitGc(s, 0x00, IntBoxType); EmitGc(s, 0x0E, RecordType);
    }

    private static void EmitCallHelper(Stream s, int relative) { s.WriteByte(0x10); WriteU32(s, (uint)(RequireExceptions(s).FirstHelper + relative)); }

    private static void EmitNewString(Stream s, string text)
    {
        var context = RequireExceptions(s);
        EmitI32(s, context.Offset(text)); EmitI32(s, text.Length); EmitGc(s, 0x09, StringType, 0);
    }

    /// <summary>Adds the Task helpers and globals. Returns the helpers; their offsets are relative to firstHelper.</summary>
    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateTaskHelpers(Module module, ExceptionContext context, int firstHelper)
    {
        var objects = context.Objects!;
        var tasks = new TaskContext();
        context.Tasks = tasks;
        var record = NullableReference(RecordType);
        var text = NullableReference(StringType);
        tasks.Next = objects.AddGlobal(I64, 1);
        tasks.Current = objects.AddGlobal(record, 0);
        tasks.Clock = objects.AddGlobal(I64, 0);
        tasks.DelStart = objects.AddGlobal(I64, 0);
        tasks.Failure = objects.AddGlobal(record, 0);
        tasks.Pending = objects.AddGlobal(record, 0);
        tasks.FirstTypeGlobal = objects.GlobalCount;
        foreach (var _ in module.TaskTypes)
        {
            objects.AddGlobal(record, 0); objects.AddGlobal(I64, 0); objects.AddGlobal(record, 0); objects.AddGlobal(I64, 0);
        }
        var helpers = new List<(int[], int?, Action<Stream>)>();
        int Add(int[] parameters, int? result, Action<Stream> body)
        {
            helpers.Add((parameters, result, body));
            return firstHelper + helpers.Count - 1;
        }
        void Locals(Stream s, params int[] types)
        {
            WriteU32(s, (uint)types.Length);
            foreach (var type in types) { WriteU32(s, 1); WriteValueType(s, type); }
        }

        tasks.RequireLive = Add(new[] { record }, record, s =>
        {
            s.WriteByte(0);
            EmitLocal(s, 0x20, 0); s.WriteByte(0xD1); // ref.is_null
            s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, InvalidTask); s.WriteByte(0x0B);
            EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskState); EmitI64(s, Deleted); s.WriteByte(0x51); // i64.eq
            s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, InvalidTask); s.WriteByte(0x0B);
            EmitLocal(s, 0x20, 0);
        });
        // Ensure(array, index): the array (created or doubled as needed) with room for index.
        tasks.Ensure = Add(new[] { record, I64 }, record, s =>
        {
            Locals(s, record, I32);
            EmitLocal(s, 0x20, 0); s.WriteByte(0xD1);
            s.Write(new byte[] { 0x04, 0x40 }); EmitI32(s, 8); EmitGc(s, 0x07, RecordType); EmitLocal(s, 0x21, 0); s.WriteByte(0x0B);
            s.Write(new byte[] { 0x03, 0x40 }); // loop: while index >= length, double
            EmitLocal(s, 0x20, 1); EmitLength(s, 0); s.WriteByte(0xAD); s.WriteByte(0x59); // i64.extend_i32_u, i64.ge_s
            s.Write(new byte[] { 0x04, 0x40 });
            EmitLength(s, 0); EmitI32(s, 2); s.WriteByte(0x6C); EmitLocal(s, 0x22, 3); // i32.mul, local.tee
            EmitGc(s, 0x07, RecordType); EmitLocal(s, 0x21, 2);
            EmitLocal(s, 0x20, 2); EmitI32(s, 0); EmitLocal(s, 0x20, 0); EmitI32(s, 0); EmitLength(s, 0);
            EmitGc(s, 0x11, RecordType, RecordType); // array.copy
            EmitLocal(s, 0x20, 2); EmitLocal(s, 0x21, 0);
            s.Write(new byte[] { 0x0C, 0x01 }); // br to the loop
            s.WriteByte(0x0B);
            s.WriteByte(0x0B);
            EmitLocal(s, 0x20, 0);
        });
        for (var type = 0; type < module.TaskTypes.Count; type++)
        {
            var t = type;
            var info = module.TaskTypes[t];
            tasks.ReleaseByType[t] = Add(new[] { record }, null, s =>
            {
                Locals(s, I64);
                EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskSlot); EmitLocal(s, 0x21, 1);
                EmitGlobal(s, 0x23, tasks.Slots(t)); EmitLocal(s, 0x20, 1); s.WriteByte(0xA7); // i32.wrap_i64
                s.Write(new byte[] { 0xD0, AnyRef }); EmitGc(s, 0x0E, RecordType); // slots[slot] = null
                EmitGlobal(s, 0x23, tasks.Free(t)); EmitGlobal(s, 0x23, tasks.FreeCount(t)); EmitCallHelper(s, tasks.Ensure);
                EmitGlobal(s, 0x24, tasks.Free(t));
                EmitGlobal(s, 0x23, tasks.Free(t)); EmitGlobal(s, 0x23, tasks.FreeCount(t)); s.WriteByte(0xA7);
                EmitLocal(s, 0x20, 1); EmitGc(s, 0x00, IntBoxType); EmitGc(s, 0x0E, RecordType); // free.push(slot)
                EmitGlobal(s, 0x23, tasks.FreeCount(t)); EmitI64(s, 1); s.WriteByte(0x7C); EmitGlobal(s, 0x24, tasks.FreeCount(t));
            });
            tasks.Create[t] = Add(Array.Empty<int>(), record, s =>
            {
                Locals(s, I64, I32, record); // slot, reused, task
                EmitGlobal(s, 0x23, tasks.FreeCount(t)); EmitI64(s, 0); s.WriteByte(0x55); EmitLocal(s, 0x22, 1); // i64.gt_s
                s.Write(new byte[] { 0x04, I64 });
                EmitGlobal(s, 0x23, tasks.Free(t)); EmitGlobal(s, 0x23, tasks.FreeCount(t)); EmitI64(s, 1); s.WriteByte(0x7D); s.WriteByte(0xA7);
                EmitGc(s, 0x0B, RecordType); EmitUnbox(s, EnumValueKind.Int);
                s.WriteByte(0x05); EmitGlobal(s, 0x23, tasks.NextSlot(t)); s.WriteByte(0x0B);
                EmitLocal(s, 0x21, 0);
                EmitGlobal(s, 0x23, tasks.Slots(t)); EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.Ensure); EmitGlobal(s, 0x24, tasks.Slots(t));
                EmitI32(s, TaskHeader + info.Fields.Count); EmitGc(s, 0x07, RecordType); EmitLocal(s, 0x21, 2);
                EmitLocal(s, 0x20, 2); EmitI32(s, 0); EmitNewString(s, info.Name); EmitGc(s, 0x0E, RecordType);
                EmitHeaderSet(s, 2, TaskIdentity, () => EmitGlobal(s, 0x23, tasks.Next));
                EmitGlobal(s, 0x23, tasks.Next); EmitI64(s, 1); s.WriteByte(0x7C); EmitGlobal(s, 0x24, tasks.Next);
                EmitHeaderSet(s, 2, TaskState, () => EmitI64(s, Stopped));
                EmitHeaderSet(s, 2, TaskActive, () => EmitI64(s, 0));
                EmitHeaderSet(s, 2, TaskSlot, () => EmitLocal(s, 0x20, 0));
                EmitHeaderSet(s, 2, TaskTypeIndex, () => EmitI64(s, t));
                EmitGlobal(s, 0x23, tasks.Slots(t)); EmitLocal(s, 0x20, 0); s.WriteByte(0xA7); EmitLocal(s, 0x20, 2); EmitGc(s, 0x0E, RecordType);
                EmitLocal(s, 0x20, 1);
                s.Write(new byte[] { 0x04, 0x40 });
                EmitGlobal(s, 0x23, tasks.FreeCount(t)); EmitI64(s, 1); s.WriteByte(0x7D); EmitGlobal(s, 0x24, tasks.FreeCount(t));
                s.WriteByte(0x05);
                EmitGlobal(s, 0x23, tasks.NextSlot(t)); EmitI64(s, 1); s.WriteByte(0x7C); EmitGlobal(s, 0x24, tasks.NextSlot(t));
                s.WriteByte(0x0B);
                EmitLocal(s, 0x20, 2);
            });
        }
        // Release(task): returns the slot of its type to the free stack.
        tasks.Release = Add(new[] { record }, null, s =>
        {
            s.WriteByte(0);
            foreach (var (t, helper) in tasks.ReleaseByType)
            {
                EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskTypeIndex); EmitI64(s, t); s.WriteByte(0x51);
                s.Write(new byte[] { 0x04, 0x40 }); EmitLocal(s, 0x20, 0); EmitCallHelper(s, helper); s.WriteByte(0x0F); s.WriteByte(0x0B);
            }
        });
        tasks.Delete = Add(new[] { record }, null, s =>
        {
            s.WriteByte(0);
            EmitLocal(s, 0x20, 0); s.WriteByte(0xD1); s.Write(new byte[] { 0x04, 0x40, 0x0F, 0x0B }); // null: nothing to do
            EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskState); EmitI64(s, Deleted); s.WriteByte(0x51);
            s.Write(new byte[] { 0x04, 0x40, 0x0F, 0x0B }); // already deleted
            EmitHeaderSet(s, 0, TaskState, () => EmitI64(s, Deleted));
            EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskActive); s.WriteByte(0x50); // i64.eqz
            s.Write(new byte[] { 0x04, 0x40 }); EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.Release); s.WriteByte(0x0B);
        });
        tasks.Begin = Add(new[] { record }, null, s =>
        {
            s.WriteByte(0);
            EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.RequireLive); s.WriteByte(0x1A);
            EmitHeaderSet(s, 0, TaskActive, () => { EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskActive); EmitI64(s, 1); s.WriteByte(0x7C); });
        });
        tasks.End = Add(new[] { record }, null, s =>
        {
            s.WriteByte(0);
            EmitHeaderSet(s, 0, TaskActive, () => { EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskActive); EmitI64(s, 1); s.WriteByte(0x7D); });
            EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskActive); s.WriteByte(0x50);
            EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskState); EmitI64(s, Deleted); s.WriteByte(0x51);
            s.WriteByte(0x71); // i32.and
            s.Write(new byte[] { 0x04, 0x40 }); EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.Release); s.WriteByte(0x0B);
        });
        tasks.SetState = Add(new[] { record, I64 }, null, s =>
        {
            s.WriteByte(0);
            EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.RequireLive); s.WriteByte(0x1A);
            EmitHeaderSet(s, 0, TaskState, () => EmitLocal(s, 0x20, 1));
        });
        tasks.FieldGet = Add(new[] { record, I64, I32 }, AnyRef, s =>
        {
            Locals(s, AnyRef);
            EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.RequireLive);
            EmitLocal(s, 0x20, 1); s.WriteByte(0xA7); EmitI32(s, TaskHeader); s.WriteByte(0x6A);
            EmitGc(s, 0x0B, RecordType); EmitLocal(s, 0x22, 3);
            s.WriteByte(0xD1); EmitLocal(s, 0x20, 2); s.WriteByte(0x45); s.WriteByte(0x71); // is_null and not an object field
            s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, UninitializedTaskField); s.WriteByte(0x0B);
            EmitLocal(s, 0x20, 3);
        });
        tasks.FieldSet = Add(new[] { record, I64, AnyRef }, null, s =>
        {
            s.WriteByte(0);
            EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.RequireLive);
            EmitLocal(s, 0x20, 1); s.WriteByte(0xA7); EmitI32(s, TaskHeader); s.WriteByte(0x6A);
            EmitLocal(s, 0x20, 2); EmitGc(s, 0x0E, RecordType);
        });
        // Itoa(n >= 0): the decimal digits of n.
        tasks.Itoa = Add(new[] { I64 }, text, s =>
        {
            Locals(s, I64, I32, text); // rest, length, result
            EmitLocal(s, 0x20, 0); EmitLocal(s, 0x21, 1);
            s.Write(new byte[] { 0x03, 0x40 }); // count the digits
            EmitLocal(s, 0x20, 2); EmitI32(s, 1); s.WriteByte(0x6A); EmitLocal(s, 0x21, 2);
            EmitLocal(s, 0x20, 1); EmitI64(s, 10); s.WriteByte(0x80); EmitLocal(s, 0x22, 1); // i64.div_u
            s.WriteByte(0x50); s.WriteByte(0x45); s.Write(new byte[] { 0x0D, 0x00 }); // br_if while rest != 0
            s.WriteByte(0x0B);
            EmitLocal(s, 0x20, 2); EmitGc(s, 0x07, StringType); EmitLocal(s, 0x21, 3);
            s.Write(new byte[] { 0x03, 0x40 }); // write from the last digit
            EmitLocal(s, 0x20, 2); EmitI32(s, 1); s.WriteByte(0x6B); EmitLocal(s, 0x21, 2); // i32.sub
            EmitLocal(s, 0x20, 3); EmitLocal(s, 0x20, 2);
            EmitLocal(s, 0x20, 0); EmitI64(s, 10); s.WriteByte(0x82); s.WriteByte(0xA7); EmitI32(s, '0'); s.WriteByte(0x6A); // i64.rem_u
            EmitGc(s, 0x0E, StringType);
            EmitLocal(s, 0x20, 0); EmitI64(s, 10); s.WriteByte(0x80); EmitLocal(s, 0x21, 0);
            EmitLocal(s, 0x20, 2); s.Write(new byte[] { 0x0D, 0x00 });
            s.WriteByte(0x0B);
            EmitLocal(s, 0x20, 3);
        });
        foreach (var info in module.TaskTypes)
        {
            var functions = info.Methods.Select(method => method.FunctionIndex).ToList();
            if (info.ConstructorIndex is int constructor) functions.Add(constructor);
            foreach (var function in functions)
            {
                var target = module.Functions[function];
                if (target.ReturnType != null) throw new NotSupportedException("Direct WASM requires Task entries to return void.");
                tasks.Wrappers[function] = Add(target.ParameterTypes.Select(ToWasmValueType).ToArray(), null, s => EmitTaskEntryWrapper(s, module, target, function, tasks));
            }
        }
        tasks.DeleteSelf = Add(new[] { record }, null, s =>
        {
            Locals(s, I32);
            EmitLocal(s, 0x20, 0); s.WriteByte(0xD1); s.Write(new byte[] { 0x04, 0x40, 0x0F, 0x0B });
            EmitLocal(s, 0x20, 0); EmitGlobal(s, 0x23, tasks.Current); s.WriteByte(0xD3); // ref.eq: deleting the running Task
            s.Write(new byte[] { 0x04, 0x40 });
            EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskState); EmitI64(s, Deleted); s.WriteByte(0x52); EmitLocal(s, 0x21, 1); // i64.ne
            EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.Delete);
            EmitLocal(s, 0x20, 1);
            s.Write(new byte[] { 0x04, 0x40 });
            EmitGlobal(s, 0x23, tasks.Clock); EmitI64(s, 1); s.WriteByte(0x7C); EmitGlobal(s, 0x24, tasks.Clock);
            EmitGlobal(s, 0x23, tasks.Clock); EmitGlobal(s, 0x24, tasks.DelStart);
            EmitThrowPending(s, tasks);
            EmitFailure(s, TaskDeletion);
            s.WriteByte(0x0B);
            s.WriteByte(0x0F);
            s.WriteByte(0x0B);
            EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.Delete);
        });
        for (var type = 0; type < module.TaskTypes.Count; type++)
        {
            var t = type;
            var info = module.TaskTypes[t];
            var parameters = info.ConstructorIndex is int ctor ? module.Functions[ctor].ParameterTypes.Skip(1).Select(ToWasmValueType).ToArray() : Array.Empty<int>();
            tasks.Construct[t] = Add(parameters, record, s =>
            {
                Locals(s, record, record); // task, caught
                var task = parameters.Length; var caught = task + 1;
                EmitCallHelper(s, tasks.Create[t]); EmitLocal(s, 0x21, task);
                if (info.ConstructorIndex is int constructor)
                {
                    s.WriteByte(0x02); WriteValueType(s, record); // block: the caught value
                    s.Write(new byte[] { 0x1F, 0x40, 0x01, 0x00 }); WriteU32(s, (uint)RequireExceptions(s).AloeTag); s.WriteByte(0x00);
                    EmitLocal(s, 0x20, task);
                    for (var p = 0; p < parameters.Length; p++) EmitLocal(s, 0x20, p);
                    EmitCallHelper(s, tasks.Wrappers[constructor]);
                    s.WriteByte(0x0B);
                    EmitLocal(s, 0x20, task); s.WriteByte(0x0F);
                    s.WriteByte(0x0B);
                    EmitLocal(s, 0x21, caught);
                    EmitLocal(s, 0x20, task); EmitCallHelper(s, tasks.Delete); // a failed constructor deletes its Task
                    EmitLocal(s, 0x20, caught); EmitThrow(s);
                    return;
                }
                EmitLocal(s, 0x20, task);
            });
        }
        // Invokers: one per method name and argument kinds, choosing the method by the receiver's type.
        for (var ip = 0; ip < module.Code.Count; ip++)
        {
            if (!IsSyscall(module.Code[ip], EnumSyscall.TaskInvoke)) continue;
            var name = module.Constants[module.Code[ip - 2].Operand0].AsString;
            var count = ConstantInt(module, module.Code[ip - 1]);
            var candidates = module.TaskTypes.Select((info, index) => (index, method: info.Methods.FirstOrDefault(m => m.Name == name)))
                .Where(c => c.method != null && c.method.Parameters.Count == count).ToArray();
            foreach (var group in candidates.GroupBy(c => InvokerKey(name, c.method!.Parameters)))
            {
                if (tasks.Invokers.ContainsKey(group.Key)) continue;
                var entries = group.ToArray();
                var parameters = new[] { record }.Concat(entries[0].method!.Parameters.Select(ToWasmValueType)).ToArray();
                tasks.Invokers[group.Key] = Add(parameters, null, s =>
                {
                    s.WriteByte(0);
                    EmitLocal(s, 0x20, 0); s.WriteByte(0xD1);
                    EmitLocal(s, 0x20, 0); s.WriteByte(0xD1); s.WriteByte(0x45);
                    s.Write(new byte[] { 0x04, I32 }); EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskState); EmitI64(s, Deleted); s.WriteByte(0x51);
                    s.WriteByte(0x05); EmitI32(s, 0); s.WriteByte(0x0B);
                    s.WriteByte(0x72);
                    s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, InvalidTaskTarget); s.WriteByte(0x0B);
                    foreach (var (t, method) in entries)
                    {
                        EmitLocal(s, 0x20, 0); EmitHeaderGet(s, TaskTypeIndex); EmitI64(s, t); s.WriteByte(0x51);
                        s.Write(new byte[] { 0x04, 0x40 });
                        for (var p = 0; p < parameters.Length; p++) EmitLocal(s, 0x20, p);
                        EmitCallHelper(s, tasks.Wrappers[method!.FunctionIndex]); s.WriteByte(0x0F);
                        s.WriteByte(0x0B);
                    }
                    EmitFailure(s, new Failure("VmException", "Unknown Task method: " + name));
                });
            }
        }
        // Tick: run() of each Task that was running when tick() began, in type declaration and slot order.
        tasks.Tick = Add(Array.Empty<int>(), null, s =>
        {
            Locals(s, record, I64, I64, record, record); // snapshot, count, index, task, caught
            EmitI32(s, 0);
            for (var t = 0; t < module.TaskTypes.Count; t++) { EmitGlobal(s, 0x23, tasks.NextSlot(t)); s.WriteByte(0xA7); s.WriteByte(0x6A); }
            EmitGc(s, 0x07, RecordType); EmitLocal(s, 0x21, 0);
            for (var t = 0; t < module.TaskTypes.Count; t++)
            {
                EmitI64(s, 0); EmitLocal(s, 0x21, 2);
                s.Write(new byte[] { 0x02, 0x40, 0x03, 0x40 }); // block, loop
                EmitLocal(s, 0x20, 2); EmitGlobal(s, 0x23, tasks.NextSlot(t)); s.WriteByte(0x59); s.Write(new byte[] { 0x0D, 0x01 }); // done
                EmitGlobal(s, 0x23, tasks.Slots(t)); EmitLocal(s, 0x20, 2); s.WriteByte(0xA7); EmitGc(s, 0x0B, RecordType);
                EmitGc(s, 0x17, RecordType); EmitLocal(s, 0x22, 3);
                s.WriteByte(0xD1); s.WriteByte(0x45);
                s.Write(new byte[] { 0x04, I32 }); EmitLocal(s, 0x20, 3); EmitHeaderGet(s, TaskState); EmitI64(s, Running); s.WriteByte(0x51);
                s.WriteByte(0x05); EmitI32(s, 0); s.WriteByte(0x0B);
                s.Write(new byte[] { 0x04, 0x40 });
                EmitLocal(s, 0x20, 0); EmitLocal(s, 0x20, 1); s.WriteByte(0xA7); EmitLocal(s, 0x20, 3); EmitGc(s, 0x0E, RecordType);
                EmitLocal(s, 0x20, 1); EmitI64(s, 1); s.WriteByte(0x7C); EmitLocal(s, 0x21, 1);
                s.WriteByte(0x0B);
                EmitLocal(s, 0x20, 2); EmitI64(s, 1); s.WriteByte(0x7C); EmitLocal(s, 0x21, 2);
                s.Write(new byte[] { 0x0C, 0x00 }); // next slot
                s.Write(new byte[] { 0x0B, 0x0B });
            }
            EmitI64(s, 0); EmitLocal(s, 0x21, 2);
            s.Write(new byte[] { 0x02, 0x40, 0x03, 0x40 });
            EmitLocal(s, 0x20, 2); EmitLocal(s, 0x20, 1); s.WriteByte(0x59); s.Write(new byte[] { 0x0D, 0x01 });
            EmitLocal(s, 0x20, 0); EmitLocal(s, 0x20, 2); s.WriteByte(0xA7); EmitGc(s, 0x0B, RecordType); EmitGc(s, 0x17, RecordType); EmitLocal(s, 0x21, 3);
            EmitLocal(s, 0x20, 3); EmitHeaderGet(s, TaskState); EmitI64(s, Deleted); s.WriteByte(0x52);
            s.Write(new byte[] { 0x04, 0x40 });
            s.WriteByte(0x02); WriteValueType(s, record); // block: the exception of run()
            s.Write(new byte[] { 0x1F, 0x40, 0x01, 0x00 }); WriteU32(s, (uint)RequireExceptions(s).AloeTag); s.WriteByte(0x00);
            for (var t = 0; t < module.TaskTypes.Count; t++)
            {
                EmitLocal(s, 0x20, 3); EmitHeaderGet(s, TaskTypeIndex); EmitI64(s, t); s.WriteByte(0x51);
                s.Write(new byte[] { 0x04, 0x40 });
                EmitLocal(s, 0x20, 3);
                if (module.TaskTypes[t].Methods.FirstOrDefault(m => m.Name == "run") is { } run)
                    EmitCallHelper(s, tasks.Wrappers[run.FunctionIndex]);
                else
                {
                    s.WriteByte(0x1A);
                    EmitFailure(s, new Failure("VmException", "Unknown Task method: " + module.TaskTypes[t].Name + ".run"));
                }
                s.WriteByte(0x0B);
            }
            s.WriteByte(0x0B); // try_table end
            s.Write(new byte[] { 0x0C, 0x01 }); // run() returned: br past the if
            s.WriteByte(0x0B);
            EmitLocal(s, 0x21, 4);
            // decision 0101: [identity, Task type, method, exception type, message], as the VM's LastTaskFailure
            EmitLocal(s, 0x20, 3); EmitI32(s, TaskIdentity); EmitGc(s, 0x0B, RecordType);
            EmitLocal(s, 0x20, 3); EmitI32(s, 0); EmitGc(s, 0x0B, RecordType);
            EmitNewString(s, "run");
            EmitLocal(s, 0x20, 4); EmitI32(s, 1); EmitGc(s, 0x0B, RecordType);
            EmitLocal(s, 0x20, 4); EmitI32(s, 0); EmitGc(s, 0x0B, RecordType);
            EmitGc(s, 0x08, RecordType, 1 + TaskFailureTexts); // array.new_fixed
            EmitGlobal(s, 0x24, tasks.Failure);
            EmitLocal(s, 0x20, 4); EmitThrow(s);
            s.WriteByte(0x0B);
            EmitLocal(s, 0x20, 2); EmitI64(s, 1); s.WriteByte(0x7C); EmitLocal(s, 0x21, 2);
            s.Write(new byte[] { 0x0C, 0x00 });
            s.Write(new byte[] { 0x0B, 0x0B });
        });
        // aloe_task_failure_id(): the identity of the Task whose run() failed last, or 0 (identities start at 1).
        tasks.FailureId = Add(Array.Empty<int>(), I64, s =>
        {
            s.WriteByte(0);
            EmitGlobal(s, 0x23, tasks.Failure); s.WriteByte(0xD1);
            s.Write(new byte[] { 0x04, I64 });
            EmitI64(s, 0);
            s.WriteByte(0x05);
            EmitGlobal(s, 0x23, tasks.Failure); EmitHeaderGet(s, 0);
            s.WriteByte(0x0B);
        });
        // aloe_task_failure_text(part): Task type 0, method 1, exception type 2, message 3; null without a failure or part.
        tasks.FailureText = Add(new[] { I32 }, ExternRef, s =>
        {
            s.WriteByte(0);
            EmitGlobal(s, 0x23, tasks.Failure); s.WriteByte(0xD1);
            EmitLocal(s, 0x20, 0); EmitI32(s, TaskFailureTexts); s.WriteByte(0x4F); // i32.ge_u
            s.WriteByte(0x72);
            s.WriteByte(0x04); WriteValueType(s, ExternRef);
            s.Write(new byte[] { 0xD0, ExternRef }); // ref.null extern
            s.WriteByte(0x05);
            EmitGlobal(s, 0x23, tasks.Failure); EmitLocal(s, 0x20, 0); EmitI32(s, 1); s.WriteByte(0x6A); EmitGc(s, 0x0B, RecordType);
            EmitGc(s, 0x1B); // extern.convert_any
            s.WriteByte(0x0B);
        });
        return helpers.ToArray();
    }

    /// <summary>
    /// A Task entry: counts the active entry, makes the Task current, and ends the unwinding of its own deletion.
    /// An exception passes through; while the Task is being deleted, a nested entry of the same Task passes the
    /// unwinding on to its caller (the VM continues the deletion in the parent entry).
    /// </summary>
    private static void EmitTaskEntryWrapper(Stream s, Module module, FunctionInfo target, int function, TaskContext tasks)
    {
        var record = NullableReference(RecordType);
        var parameters = target.ParameterTypes.Count;
        int saved = parameters, savedDel = parameters + 1, caught = parameters + 2, pending = parameters + 3;
        WriteU32(s, 3);
        WriteU32(s, 1); WriteValueType(s, record);
        WriteU32(s, 1); WriteValueType(s, I64);
        WriteU32(s, 2); WriteValueType(s, record);
        EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.Begin);
        EmitSyncDepth(s, 1); // decision 0093: a Task entry is a synchronous call, where pipes cannot block
        EmitGlobal(s, 0x23, tasks.Current); EmitLocal(s, 0x21, saved);
        EmitLocal(s, 0x20, 0); EmitGlobal(s, 0x24, tasks.Current);
        EmitGlobal(s, 0x23, tasks.DelStart); EmitLocal(s, 0x21, savedDel);
        EmitGlobal(s, 0x23, tasks.Pending); EmitLocal(s, 0x21, pending);
        s.Write(new byte[] { 0xD0, RecordType }); EmitGlobal(s, 0x24, tasks.Pending); // ref.null
        s.WriteByte(0x02); WriteValueType(s, record);
        s.Write(new byte[] { 0x1F, 0x40, 0x01, 0x00 }); WriteU32(s, (uint)RequireExceptions(s).AloeTag); s.WriteByte(0x00);
        for (var p = 0; p < parameters; p++) EmitLocal(s, 0x20, p);
        s.WriteByte(0x10); WriteU32(s, (uint)(RequireExceptions(s).FirstHelper - module.Functions.Count + function));
        s.WriteByte(0x0B);
        EmitLocal(s, 0x20, saved); EmitGlobal(s, 0x24, tasks.Current);
        EmitLocal(s, 0x20, pending); EmitGlobal(s, 0x24, tasks.Pending);
        EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.End);
        EmitSyncDepth(s, -1);
        s.WriteByte(0x0F);
        s.WriteByte(0x0B);
        EmitLocal(s, 0x21, caught);
        EmitLocal(s, 0x20, saved); EmitGlobal(s, 0x24, tasks.Current);
        EmitLocal(s, 0x20, pending); EmitGlobal(s, 0x24, tasks.Pending);
        EmitLocal(s, 0x20, 0); EmitCallHelper(s, tasks.End);
        EmitSyncDepth(s, -1);
        EmitGlobal(s, 0x23, tasks.DelStart); EmitLocal(s, 0x20, savedDel); s.WriteByte(0x52); // a deletion began inside
        EmitLocal(s, 0x20, saved); EmitLocal(s, 0x20, 0); s.WriteByte(0xD3); s.WriteByte(0x45); // the caller is not this Task
        s.WriteByte(0x71);
        s.Write(new byte[] { 0x04, 0x40 });
        EmitLocal(s, 0x20, savedDel); EmitGlobal(s, 0x24, tasks.DelStart);
        EmitTypeNameTest(s, caught, new[] { TaskDeletionName });
        s.Write(new byte[] { 0x04, 0x40, 0x0F, 0x0B }); // the deletion ends here
        s.WriteByte(0x0B);
        EmitTypeNameTest(s, caught, new[] { TaskDeletionName }); // the deletion goes on in the caller, with its pending exception
        s.Write(new byte[] { 0x04, 0x40 }); EmitThrowPending(s, tasks); s.WriteByte(0x0B);
        EmitLocal(s, 0x20, caught); EmitThrow(s);
    }

    private static void EmitThrowPending(Stream s, TaskContext tasks)
    {
        EmitGlobal(s, 0x23, tasks.Pending); s.WriteByte(0xD1); s.WriteByte(0x45); // ref.is_null, i32.eqz
        s.Write(new byte[] { 0x04, 0x40 }); EmitGlobal(s, 0x23, tasks.Pending); EmitThrow(s); s.WriteByte(0x0B);
    }

    /// <summary>
    /// In a Task module a catch clause other than finally may handle an exception only when it is not the internal
    /// deletion signal and, while a Task is being deleted, only when its try began after the deletion (inside a finally).
    /// Pushes the i32 condition.
    /// </summary>
    private static void EmitTaskCatchCondition(Stream s, CatchClause clause, TaskContext tasks)
    {
        EmitTypeNameTest(s, clause.Local, new[] { TaskDeletionName }); s.WriteByte(0x45);
        EmitGlobal(s, 0x23, tasks.DelStart); s.WriteByte(0x50);
        EmitLocal(s, 0x20, clause.Stamp); EmitGlobal(s, 0x23, tasks.DelStart); s.WriteByte(0x59); // i64.ge_s
        s.WriteByte(0x72);
        s.WriteByte(0x71);
    }

    /// <summary>Advances the clock and records it as the start of this try.</summary>
    private static void EmitTryStamp(Stream s, TaskContext tasks, int stamp)
    {
        EmitGlobal(s, 0x23, tasks.Clock); EmitI64(s, 1); s.WriteByte(0x7C); EmitGlobal(s, 0x24, tasks.Clock);
        EmitGlobal(s, 0x23, tasks.Clock); EmitLocal(s, 0x21, stamp);
    }

    private static bool TryEmitTaskSyscall(Stream s, Module module, int ip, Stack<EnumValueKind> stack)
    {
        var instruction = module.Code[ip];
        if (!TaskSyscalls.Contains(instruction.Operand0)) return false;
        var tasks = RequireExceptions(s).Tasks ?? throw new InvalidOperationException("Task code requires a Task module.");
        switch ((EnumSyscall)instruction.Operand0)
        {
            case EnumSyscall.TaskConstruct:
            {
                var name = module.Constants[module.Code[ip - 2].Operand0].AsString;
                var type = module.TaskTypes.Select((info, index) => (info, index)).First(t => t.info.Name == name).index;
                DropConstants(s, stack, 1, "TaskConstruct");
                RequirePop(stack, EnumValueKind.String, "TaskConstruct"); s.WriteByte(0x1A);
                if (module.TaskTypes[type].ConstructorIndex is int constructor)
                    for (var i = module.Functions[constructor].ParameterTypes.Count - 1; i >= 1; i--)
                        RequirePop(stack, module.Functions[constructor].ParameterTypes[i], "TaskConstruct");
                EmitCallHelper(s, tasks.Construct[type]);
                stack.Push(EnumValueKind.Task);
                return true;
            }
            case EnumSyscall.TaskInvoke:
            {
                var name = module.Constants[module.Code[ip - 2].Operand0].AsString;
                var count = ConstantInt(module, module.Code[ip - 1]);
                DropConstants(s, stack, 1, "TaskInvoke");
                RequirePop(stack, EnumValueKind.String, "TaskInvoke"); s.WriteByte(0x1A);
                var kinds = stack.Take(count).Reverse().ToArray();
                for (var i = 0; i < count; i++) stack.Pop();
                RequirePop(stack, EnumValueKind.Task, "TaskInvoke");
                if (!tasks.Invokers.TryGetValue(InvokerKey(name, kinds), out var invoker))
                    throw new NotSupportedException($"Direct WASM found no Task method '{name}' for these arguments.");
                EmitCallHelper(s, invoker);
                return true;
            }
            case EnumSyscall.TaskFieldGet:
            {
                var kind = (EnumValueKind)instruction.Operand1;
                if (kind == EnumValueKind.Unknown) throw new NotSupportedException("Direct WASM requires the field kind of TaskFieldGet.");
                RequirePop(stack, EnumValueKind.Int, "TaskFieldGet");
                RequirePop(stack, EnumValueKind.Task, "TaskFieldGet");
                EmitI32(s, kind == EnumValueKind.Object ? 1 : 0);
                EmitCallHelper(s, tasks.FieldGet);
                EmitUnbox(s, kind);
                stack.Push(kind);
                return true;
            }
            case EnumSyscall.TaskFieldSet:
                if (stack.Count == 0) throw new InvalidOperationException("Stack underflow at TaskFieldSet.");
                EmitBox(s, stack.Pop());
                RequirePop(stack, EnumValueKind.Int, "TaskFieldSet");
                RequirePop(stack, EnumValueKind.Task, "TaskFieldSet");
                EmitCallHelper(s, tasks.FieldSet);
                return true;
            case EnumSyscall.TaskStart or EnumSyscall.TaskStop:
                RequirePop(stack, EnumValueKind.Task, "TaskStart");
                EmitI64(s, instruction.Operand0 == (int)EnumSyscall.TaskStart ? Running : Stopped);
                EmitCallHelper(s, tasks.SetState);
                return true;
            case EnumSyscall.TaskRequireLive:
                RequirePop(stack, EnumValueKind.Task, "TaskRequireLive");
                EmitCallHelper(s, tasks.RequireLive);
                stack.Push(EnumValueKind.Task);
                return true;
            case EnumSyscall.TaskDeleteAndUnwind:
                RequirePop(stack, EnumValueKind.Task, "TaskDeleteAndUnwind");
                EmitCallHelper(s, tasks.DeleteSelf);
                return true;
            default:
                return false;
        }
    }

    /// <summary>print(task) prints "task#" and the identity, as AloeValue.ToString does.</summary>
    private static void EmitTaskText(Stream s, int scratchRecord, int firstHelper)
    {
        var tasks = RequireExceptions(s).Tasks!;
        EmitLocal(s, 0x21, scratchRecord);
        EmitNewString(s, "task#");
        EmitLocal(s, 0x20, scratchRecord); EmitHeaderGet(s, TaskIdentity);
        EmitCallHelper(s, tasks.Itoa);
        EmitHelperCall(s, firstHelper, ConcatHelper);
    }
}
