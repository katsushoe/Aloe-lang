using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0093 (W16): pipes and user filters in direct WASM. main and every filter are execution contexts; the ready
/// queue, the wait queues and the 1024-instruction quantum follow the VM scheduler exactly. A context that waits or uses
/// up its quantum calls the JSPI-suspending import aloe.pipe_switch(self, next); the host glue
/// (<see cref="PipeSchedulerScript"/>) resumes or starts the next context. Modules without pipes are unchanged.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    /// <summary>
    /// Host glue for modules that use pipes (decision 0093). It needs JSPI (WebAssembly.Suspending and
    /// WebAssembly.promising). Usage: <c>const pipes = createAloePipeScheduler(); imports.aloe = { ...imports.aloe,
    /// ...pipes.imports }; const instance = new WebAssembly.Instance(module, imports); const value = await pipes.run(instance);</c>
    /// </summary>
    public const string PipeSchedulerScript = """
function createAloePipeScheduler() {
  const waiting = new Map();
  let startContext, fail;
  const failed = new Promise((_, reject) => { fail = reject; });
  const dispatch = id => {
    const resume = waiting.get(id);
    if (resume) { waiting.delete(id); resume(); }
    else startContext(id).then(dispatch, fail);
  };
  return {
    imports: {
      pipe_switch: new WebAssembly.Suspending((self, next) => new Promise(resolve => {
        waiting.set(self, resolve);
        queueMicrotask(() => { try { dispatch(next); } catch (error) { fail(error); } });
      })),
      pipe_deadlock(stalled, readers, writers) {
        throw new Error(`Pipe scheduler deadlock: no runnable execution context remains (stalled=${stalled}, readers=${readers}, writers=${writers}).`);
      }
    },
    run(instance, ...args) {
      startContext = WebAssembly.promising(instance.exports.aloe_pipe_context);
      return Promise.race([WebAssembly.promising(instance.exports._start)(...args), failed]);
    }
  };
}
""";

    private const int InstructionQuantum = 1024;
    private const int CtxId = 0, CtxFunction = 1, CtxInput = 2, CtxOutput = 3, CtxFlags = 4, CtxWaitRead = 5, CtxWaitWrite = 6;
    private const int CtxStarted = 1, CtxCompleted = 2, CtxScheduled = 4, CtxCreated = 8;
    private const int PipeCapacity = 1, PipeValues = 2, PipeClosed = 3, PipeFilters = 4, PipeReaders = 5, PipeWriters = 6;
    private const int QueueBuffer = 0, QueueHead = 1, QueueCount = 2;
    private const int PipeResult = 7, PipeLength = 8;
    private const int CtxFilterName = 7, CtxStage = 8, CtxUnwrap = 9, ResultContextLength = 11;
    private const byte I32RemU = 0x70, RefEq = 0xD3, RefIsNull = 0xD1;

    private static readonly Failure ClosedPipeWrite = new("VmException", "Cannot write to a closed pipe.");
    private static readonly Failure BadPipeCapacity = new("VmException", "Pipe capacity must be a positive int.");
    private static readonly Failure PipeWriteInSyncCall = new("VmException",
        "Pipe write would block inside a synchronous instance call or VMThread Pool worker " +
        "(property getter or tick()); blocking pipe operations are not allowed there.");
    private static readonly Failure PipeReadInSyncCall = new("VmException",
        "Pipe read would block inside a synchronous instance call (property getter or tick()); " +
        "blocking pipe operations are not allowed there.");
    private static readonly Failure PipeWriteOutsideScheduler = new("VmException", "Pipe write cannot suspend outside scheduler execution.");

    private static readonly HostImport PipeSwitchImport = new("aloe", "pipe_switch", new[] { I32, I32 }, null);
    private static readonly HostImport PipeDeadlockImport = new("aloe", "pipe_deadlock", new[] { I32, I32, I32 }, null);

    private static readonly int[] PipeSyscalls =
    {
        (int)EnumSyscall.PipeCreate, (int)EnumSyscall.PipeWrite, (int)EnumSyscall.PipeClose, (int)EnumSyscall.PipeTryRead,
        (int)EnumSyscall.PipeBindFilter, (int)EnumSyscall.PipeBindResultFilter
    };

    /// <summary>The scheduler of one module: globals and helper offsets (relative to the first helper).</summary>
    private sealed class PipeContext
    {
        public int Ready, All, Running, Sentinel, Quantum, NextId, SyncDepth;
        public int QNew, QCount, QPush, QPop, QAt, Enqueue, Deadlock, NextRunnable, Yield, Tick, Schedule;
        public int WaitRead, WaitWrite, WakeReader, WakeWriter, WakeAllReaders, WakeAllWriters;
        public int Create, Write, Close, TryRead, Bind, Entry, Main;
        public List<int> Filters { get; } = new();
        /// <summary>The standard filters the module binds (decision 0093 part 2).</summary>
        public List<int> Builtins { get; } = new();
        public int BindBuiltin = -1, BuiltinRun = -1;
        /// <summary>The bound pipeline stages (decision 0093 part 3) and the function code of each bind site.</summary>
        public List<StageBinding> Stages { get; } = new();
        public Dictionary<int, int> StageCodes { get; } = new();
        /// <summary>Result pipes and filters (decision 0093 part 3): bind sites, filter type names and the helpers.</summary>
        public bool Results;
        public Dictionary<int, (string Filter, int Stage, bool Unwrap)> ResultBinds { get; } = new();
        public Dictionary<int, string> ResultTypes { get; } = new();
        public int BindResult = -1, Stamp = -1, AutoError = -1, StampError = -1;
        public int SwitchImport = -1, DeadlockImport = -1, ImportCount;
    }

    private static bool UsesPipes(Module module)
        => module.Code.Any(i => i.Opcode == EnumOpcode.Syscall && PipeSyscalls.Contains(i.Operand0));

    private sealed partial class Asm
    {
        public Asm H(int relative) { EmitCallHelper(_s, relative); return this; }
        public Asm GGet(int global) { EmitGlobal(_s, 0x23, global); return this; }
        public Asm GSet(int global) { EmitGlobal(_s, 0x24, global); return this; }
        public Asm Gc(uint opcode, params int[] immediates) { EmitGc(_s, opcode, immediates); return this; }
        public Asm Raw(Action<Stream> emit) { emit(_s); return this; }
        /// <summary>record[index] (the record is on the stack) as anyref.</summary>
        public Asm Item(int index) { EmitI32(_s, index); EmitGc(_s, 0x0B, RecordType); return this; }
        public Asm ArrayGet() { EmitGc(_s, 0x0B, RecordType); return this; }
        public Asm ArraySet() { EmitGc(_s, 0x0E, RecordType); return this; }
        public Asm AsRecord() { EmitGc(_s, 0x17, RecordType); return this; } // ref.cast null
        public Asm AsInt31() { _s.Write(new byte[] { 0xFB, 0x16, I31 }); EmitGc(_s, 0x1D); return this; } // ref.cast i31, i31.get_s
        public Asm Int31() { EmitGc(_s, 0x1C); return this; } // ref.i31
        public Asm NullAny() { _s.Write(new byte[] { 0xD0, AnyRef }); return this; }
        public Asm NullRecord() { _s.WriteByte(0xD0); _s.WriteByte(RecordType); return this; }
        /// <summary>record.flags |= flag, with the record in the local.</summary>
        public Asm SetFlag(int local, int flag) => Get(local).I32(CtxFlags).Get(local).Item(CtxFlags).AsInt31().I32(flag).Op(I32Or).Int31().ArraySet();
    }

    private static void CallImport(Stream s, int import) { s.WriteByte(0x10); WriteU32(s, (uint)import); }

    /// <summary>Adds the scheduler globals and helpers. Returns the helpers; their offsets are relative to firstHelper.</summary>
    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreatePipeHelpers(Module module, ExceptionContext context, int firstHelper)
    {
        var objects = context.Objects!;
        var p = new PipeContext();
        context.Pipes = p;
        var rec = NullableReference(RecordType);
        p.Ready = objects.AddGlobal(rec, 0);
        p.All = objects.AddGlobal(rec, 0);
        p.Running = objects.AddGlobal(rec, 0);
        p.Sentinel = objects.AddGlobal(rec, 0);
        p.Quantum = objects.AddGlobal(I64, 0);
        p.NextId = objects.AddGlobal(I64, 1);
        p.SyncDepth = objects.AddGlobal(I64, 0);
        p.Results = module.Constants.Any(c => c.Kind == EnumValueKind.String && c.AsString.StartsWith("pipe<Result<", StringComparison.Ordinal));
        var handlerTable = ResultFilterHandlers(module);
        for (var ip = 1; ip < module.Code.Count; ip++)
        {
            if (IsSyscall(module.Code[ip], EnumSyscall.PipeBindResultFilter))
            {
                if (ip < 2 || module.Code[ip - 1].Opcode != EnumOpcode.PushConst || module.Code[ip - 2].Opcode != EnumOpcode.PushConst)
                    throw new NotSupportedException("Direct WASM expects a constant Result filter schema.");
                var resultIndex = (int)module.Constants[module.Code[ip - 1].Operand0].AsInt;
                var schema = System.Text.Json.Nodes.JsonNode.Parse(module.Constants[module.Code[ip - 2].Operand0].AsString)!;
                p.ResultBinds[ip] = (schema["filter"]!.GetValue<string>(), schema["stage"]!.GetValue<int>(), schema["unwrap"]!.GetValue<bool>());
                p.ResultTypes[resultIndex] = schema["type"]!.GetValue<string>();
                if (!p.Filters.Contains(resultIndex)) p.Filters.Add(resultIndex);
                continue;
            }
            if (!IsSyscall(module.Code[ip], EnumSyscall.PipeBindFilter) || module.Code[ip - 1].Opcode != EnumOpcode.PushConst) continue;
            var index = (int)module.Constants[module.Code[ip - 1].Operand0].AsInt;
            if (index < 0)
            {
                if (IsStageFilter(index)) CollectStage(module, ip, index, p);
                else if (IsSortFilter(index)) { if (!p.Builtins.Contains(-32)) p.Builtins.Add(-32); }
                else if (!p.Builtins.Contains(index)) p.Builtins.Add(index);
                continue;
            }
            if (p.Filters.Contains(index)) continue;
            var filter = module.Functions[index];
            if (filter.ParameterCount != 2 || filter.ParameterTypes.Any(t => t != EnumValueKind.Object))
                throw new NotSupportedException($"Filter function '{filter.Name}' must take its input and output pipes.");
            p.Filters.Add(index);
        }

        var helpers = new List<(int[], int?, Action<Stream>)>();
        int Add(int[] parameters, int? result, Action<Asm> body, params int[] locals)
        {
            helpers.Add((parameters, result, s => { Locals(s, locals); body(new Asm(s)); }));
            return firstHelper + helpers.Count - 1;
        }

        p.QNew = Add(Array.Empty<int>(), rec, a => a
            .I32(4).Gc(0x07, RecordType).I32(0).Int31().I32(0).Int31().Gc(0x08, RecordType, 3));
        p.QCount = Add(new[] { rec }, I32, a => a.Get(0).Item(QueueCount).AsInt31());
        // QPush(queue, value): buffer 2, length 3, count 4, head 5, new buffer 6, i 7
        p.QPush = Add(new[] { rec, AnyRef }, null, a => a
            .Get(0).Item(QueueBuffer).AsRecord().Tee(2).Gc(0x0F).Set(3)
            .Get(0).Item(QueueCount).AsInt31().Set(4)
            .Get(0).Item(QueueHead).AsInt31().Set(5)
            .Get(4).Get(3).Op(I32Eq).If(b => b
                .Get(3).I32(2).Op(I32Mul).Gc(0x07, RecordType).Set(6)
                .For(7, 0, c => c.Get(4), c => c
                    .Get(6).Get(7).Get(2).Get(5).Get(7).Op(I32Add).Get(3).Op(I32RemU).ArrayGet().ArraySet())
                .Get(0).I32(QueueBuffer).Get(6).ArraySet()
                .Get(0).I32(QueueHead).I32(0).Int31().ArraySet()
                .Get(6).Set(2).I32(0).Set(5).Get(3).I32(2).Op(I32Mul).Set(3))
            .Get(2).Get(5).Get(4).Op(I32Add).Get(3).Op(I32RemU).Get(1).ArraySet()
            .Get(0).I32(QueueCount).Get(4).I32(1).Op(I32Add).Int31().ArraySet(),
            rec, I32, I32, I32, rec, I32);
        // QPop(queue): buffer 1, head 2, value 3
        p.QPop = Add(new[] { rec }, AnyRef, a => a
            .Get(0).Item(QueueBuffer).AsRecord().Set(1)
            .Get(0).Item(QueueHead).AsInt31().Set(2)
            .Get(1).Get(2).ArrayGet().Set(3)
            .Get(1).Get(2).NullAny().ArraySet()
            .Get(0).I32(QueueHead).Get(2).I32(1).Op(I32Add).Get(1).Gc(0x0F).Op(I32RemU).Int31().ArraySet()
            .Get(0).I32(QueueCount).Get(0).Item(QueueCount).AsInt31().I32(1).Op(I32Sub).Int31().ArraySet()
            .Get(3),
            rec, I32, AnyRef);
        // QAt(queue, i): buffer 2
        p.QAt = Add(new[] { rec, I32 }, AnyRef, a => a
            .Get(0).Item(QueueBuffer).AsRecord().Set(2)
            .Get(2).Get(0).Item(QueueHead).AsInt31().Get(1).Op(I32Add).Get(2).Gc(0x0F).Op(I32RemU).ArrayGet(),
            rec);
        // Enqueue(context): the VM's EnqueueContext
        p.Enqueue = Add(new[] { rec }, null, a => a
            .Get(0).Item(CtxFlags).AsInt31().Tee(1).I32(CtxCompleted | CtxScheduled).Op(I32And).If(b => b.Return())
            .Get(0).GGet(p.Running).Op(RefEq).If(b => b.Return())
            .Get(0).I32(CtxFlags).Get(1).I32(CtxScheduled).Op(I32Or).Int31().ArraySet()
            .GGet(p.Ready).Get(0).H(p.QPush),
            I32);
        // Deadlock(): i 0, context 1, stalled 2, readers 3, writers 4
        p.Deadlock = Add(Array.Empty<int>(), null, a => a
            .For(0, 0, b => b.GGet(p.All).H(p.QCount), b => b
                .GGet(p.All).Get(0).H(p.QAt).AsRecord().Set(1)
                .Get(1).Item(CtxFlags).AsInt31().I32(CtxCompleted).Op(I32And).Op(I32Eqz).If(c => c
                    .Get(2).I32(1).Op(I32Add).Set(2)
                    .Get(1).Item(CtxWaitRead).Op(RefIsNull).Op(I32Eqz).If(d => d.Get(3).I32(1).Op(I32Add).Set(3))
                    .Get(1).Item(CtxWaitWrite).Op(RefIsNull).Op(I32Eqz).If(d => d.Get(4).I32(1).Op(I32Add).Set(4))))
            .Get(2).Get(3).Get(4).Raw(s => CallImport(s, p.DeadlockImport)).Op(0x00),
            I32, rec, I32, I32, I32);
        // NextRunnable(): the next ready context that has not completed; none left is a deadlock. context 0, flags 1
        p.NextRunnable = Add(Array.Empty<int>(), rec, a => a
            .Loop(b => b
                .GGet(p.Ready).H(p.QCount).Op(I32Eqz).If(c => c.H(p.Deadlock))
                .GGet(p.Ready).H(p.QPop).AsRecord().Set(0)
                .Get(0).Item(CtxFlags).AsInt31().Set(1)
                .Get(0).I32(CtxFlags).Get(1).I32(~CtxScheduled).Op(I32And).Int31().ArraySet()
                .Get(1).I32(CtxCompleted).Op(I32And).Op(I32Eqz).If(c => c.Get(0).Return())
                .Br(0))
            .Op(0x00),
            rec, I32);
        // Yield(requeue): ends the running context's quantum and runs the next context. current 1, next 2
        p.Yield = Add(new[] { I32 }, null, a => a
            .GGet(p.Running).Set(1).NullRecord().GSet(p.Running)
            .Get(0).If(b => b.Get(1).H(p.Enqueue))
            .H(p.NextRunnable).Tee(2).GSet(p.Running).I64(InstructionQuantum).GSet(p.Quantum)
            .Get(2).Get(1).Op(RefEq).If(b => b.Return())
            .Get(1).Item(CtxId).AsInt31().Get(2).Item(CtxId).AsInt31().Raw(s => CallImport(s, p.SwitchImport)),
            rec, rec);
        // Tick(): counts one AloeBC instruction of the running context (not inside synchronous calls).
        p.Tick = Add(Array.Empty<int>(), null, a => a
            .GGet(p.Running).Op(RefIsNull).If(b => b.Return())
            .GGet(p.SyncDepth).Op(I64Eqz).Op(I32Eqz).If(b => b.Return())
            .GGet(p.Quantum).Op(I64Eqz).If(b => b.I32(1).H(p.Yield))
            .GGet(p.Quantum).I64(1).Op(I64Sub).GSet(p.Quantum));
        // Schedule(pipe): the VM's SchedulePipeFilters. filters 1, i 2, context 3, flags 4
        p.Schedule = Add(new[] { rec }, null, a => a
            .Get(0).Item(PipeFilters).AsRecord().Set(1)
            .For(2, 0, b => b.Get(1).H(p.QCount), b => b
                .Get(1).Get(2).H(p.QAt).AsRecord().Set(3)
                .Get(3).Item(CtxFlags).AsInt31().Tee(4).I32(CtxCreated).Op(I32And).Op(I32Eqz).If(c => c
                    .Get(3).I32(CtxFlags).Get(4).I32(CtxCreated).Op(I32Or).Int31().ArraySet()
                    .GGet(p.All).Get(3).H(p.QPush))
                .Get(3).Item(CtxWaitRead).Op(RefIsNull).Get(3).Item(CtxWaitWrite).Op(RefIsNull).Op(I32And).If(c => c.Get(3).H(p.Enqueue))),
            rec, I32, rec, I32);
        int Wait(int field, int queue) => Add(new[] { rec, rec }, null, a => a
            .Get(1).Item(field).AsRecord().Get(0).Op(RefEq).If(b => b.Return())
            .Get(1).I32(field).Get(0).ArraySet()
            .Get(0).Item(queue).AsRecord().Get(1).H(p.QPush));
        p.WaitRead = Wait(CtxWaitRead, PipeReaders);
        p.WaitWrite = Wait(CtxWaitWrite, PipeWriters);
        int WakeOne(int field, int queue) => Add(new[] { rec }, null, a => a
            .Get(0).Item(queue).AsRecord().Set(1)
            .Loop(b => b
                .Get(1).H(p.QCount).Op(I32Eqz).BrIf(1)
                .Get(1).H(p.QPop).AsRecord().Set(2)
                .Get(2).Item(CtxFlags).AsInt31().I32(CtxCompleted).Op(I32And).BrIf(0)
                .Get(2).Item(field).AsRecord().Get(0).Op(RefEq).Op(I32Eqz).BrIf(0)
                .Get(2).I32(field).NullAny().ArraySet()
                .Get(2).H(p.Enqueue)
                .Br(1)),
            rec, rec);
        p.WakeReader = WakeOne(CtxWaitRead, PipeReaders);
        p.WakeWriter = WakeOne(CtxWaitWrite, PipeWriters);
        int WakeAll(int queue, int one) => Add(new[] { rec }, null, a => a
            .Loop(b => b.Get(0).Item(queue).AsRecord().H(p.QCount).Op(I32Eqz).BrIf(1).Get(0).H(one).Br(0)));
        p.WakeAllReaders = WakeAll(PipeReaders, p.WakeReader);
        p.WakeAllWriters = WakeAll(PipeWriters, p.WakeWriter);
        // Create(type name, capacity): capacity -1 is unbounded; capacities beyond i31 behave as unbounded. capacity 2
        // Create(type name, capacity, is a Result pipe): field 7 marks pipe<Result<T>> (decision 0093 part 3). capacity 3
        p.Create = Add(new[] { NullableReference(StringType), I64, I32 }, rec, a => a
            .Get(1).I64(-1).Op(I64Eq).IfElse(b => b.I32(-1).Set(3), b => b
                .Get(1).I64(0).Op(0x57).Get(1).I64(int.MaxValue).Op(0x55).Op(I32Or).If(c => c.Fail(BadPipeCapacity)) // i64.le_s, i64.gt_s
                .Get(1).I64(0x3FFFFFFF).Op(0x59).IfElse(c => c.I32(-1).Set(3), c => c.Get(1).Op(I32WrapI64).Set(3))) // i64.ge_s
            .Get(0).Get(3).Int31().H(p.QNew).I32(0).Int31().H(p.QNew).H(p.QNew).H(p.QNew).Get(2).Int31().Gc(0x08, RecordType, PipeLength),
            I32);
        void With(Asm a) => a.Raw(t => EmitHelperCall(t, RequireExceptions(t).FirstHelper, WithHelper));
        void IntBox(Asm a) => a.Op(I64ExtendI32S).Gc(0x00, IntBoxType);
        // StampError(error, context): the error with the Result filter's name and stage, origin fixed.
        p.StampError = Add(new[] { rec, rec }, rec, a =>
        {
            a.Get(0).Get(1).Item(CtxFilterName).I32(3); With(a);
            a.Get(1).Item(CtxStage).AsInt31(); IntBox(a); a.I32(4); With(a);
            a.I32(1).Int31().I32(5); With(a);
        });
        // AutoError(exception): the VM's AutomaticFilterError. message 1
        p.AutoError = Add(new[] { rec }, rec, a => a
            .Get(0).Item(0).Set(1)
            .Lit(context, "aloe.filter.exception").Get(1).Get(1).Get(0).Item(1).Gc(0x08, RecordType, 2)
            .Lit(context, "").I32(0).Raw(t => IntBox(new Asm(t))).I32(0).Int31().Gc(0x08, RecordType, 6),
            AnyRef);
        // Stamp(pipe, value): the VM's StampResultFailure for a write. result 2, error 3, context 4
        p.Stamp = Add(new[] { rec, AnyRef }, AnyRef, a =>
        {
            a.Get(0).Item(PipeResult).AsInt31().Op(I32Eqz).If(b => b.Get(1).Return())
                .Get(1).AsRecord().Tee(2).Gc(0x0F).I32(ResultMarkerLength).Op(I32Ne).If(b => b.Get(1).Return())
                .Get(2).Item(0).AsInt31().If(b => b.Get(1).Return())
                .Get(2).Item(2).AsRecord().Tee(3).Item(5).AsInt31().If(b => b.Get(1).Return())
                .GGet(p.Running).Tee(4).Op(RefIsNull).IfValue(I32, b => b.I32(0), b => b
                    .Get(4).Gc(0x0F).I32(ResultContextLength).Op(I32Eq)
                    .IfValue(I32, c => c.Get(4).Item(CtxOutput).AsRecord().Get(0).Op(RefEq), c => c.I32(0)))
                .IfElse(b => b.Get(3).Get(4).H(p.StampError).Set(3), b => { b.Get(3).I32(1).Int31().I32(5); With(b); b.Set(3); })
                .Get(2).Get(3).I32(2);
            With(a);
        }, rec, rec, rec);
        // Write(pipe, value): waits while the pipe is full and retries like the VM. capacity 2
        p.Write = Add(new[] { rec, AnyRef }, null, a => a
            .Raw(t => { if (p.Results) new Asm(t).Get(0).Get(1).H(p.Stamp).Set(1); })
            .Loop(b => b
                .Get(0).Item(PipeClosed).AsInt31().If(c => c.Fail(ClosedPipeWrite))
                .Get(0).Item(PipeCapacity).AsInt31().Tee(2).I32(0).Op(I32GeS)
                .Get(0).Item(PipeValues).AsRecord().H(p.QCount).Get(2).Op(I32GeS).Op(I32And).If(c => c
                    .GGet(p.SyncDepth).Op(I64Eqz).Op(I32Eqz).If(d => d.Fail(PipeWriteInSyncCall))
                    .GGet(p.Running).Op(RefIsNull).If(d => d.Fail(PipeWriteOutsideScheduler))
                    .Get(0).GGet(p.Running).H(p.WaitWrite).I32(0).H(p.Yield).H(p.Tick).Br(1))
                .Get(0).Item(PipeValues).AsRecord().Get(1).H(p.QPush)
                .Get(0).H(p.Schedule).Get(0).H(p.WakeReader)),
            I32);
        p.Close = Add(new[] { rec }, null, a => a
            .Get(0).I32(PipeClosed).I32(1).Int31().ArraySet()
            .Get(0).H(p.WakeAllWriters).Get(0).H(p.WakeAllReaders).Get(0).H(p.Schedule));
        // TryRead(pipe): the next value, or the sentinel once the pipe is closed and empty. values 1
        // values 1, unwrap 2, context 3, output 4, head 5, capacity 6, value 7. A Result filter reading its own input
        // forwards the failures at the head to its output first and reads the Ok values (the VM's ForwardResultFailures).
        p.TryRead = Add(new[] { rec }, AnyRef, a => a
            .Get(0).Item(PipeValues).AsRecord().Set(1)
            .Raw(t =>
            {
                if (!p.Results) return;
                new Asm(t).GGet(p.Running).Tee(3).Op(RefIsNull).IfValue(I32, b => b.I32(0), b => b
                    .Get(3).Gc(0x0F).I32(ResultContextLength).Op(I32Eq).IfValue(I32, c => c
                        .Get(3).Item(CtxUnwrap).AsInt31().IfValue(I32, d => d.Get(3).Item(CtxInput).AsRecord().Get(0).Op(RefEq), d => d.I32(0)),
                        c => c.I32(0)))
                    .Set(2);
            })
            .Loop(b => b
                .Raw(t =>
                {
                    if (!p.Results) return;
                    new Asm(t).Get(2).If(c => c
                        .Get(3).Item(CtxOutput).AsRecord().Set(4)
                        .Loop(d => d
                            .Get(1).H(p.QCount).Op(I32Eqz).BrIf(1)
                            .Get(1).I32(0).H(p.QAt).AsRecord().Tee(5).Gc(0x0F).I32(ResultMarkerLength).Op(I32Ne).BrIf(1)
                            .Get(5).Item(0).AsInt31().BrIf(1)
                            .Get(4).Item(PipeClosed).AsInt31().Op(I32Eqz)
                            .Get(4).Item(PipeCapacity).AsInt31().Tee(6).I32(0).Op(I32GeS).Op(I32And)
                            .Get(4).Item(PipeValues).AsRecord().H(p.QCount).Get(6).Op(I32GeS).Op(I32And)
                            .If(e => e.Get(4).Get(3).H(p.WaitWrite).I32(0).H(p.Yield).H(p.Tick).Br(4))
                            .Get(1).H(p.QPop).AsRecord().Set(5).Get(0).H(p.WakeWriter)
                            .Get(4).Item(PipeClosed).AsInt31().BrIf(0)
                            .Get(4).Item(PipeValues).AsRecord()
                            .I32(0).Int31().I32(0).Int31().Get(5).Item(2).I32(1).Int31().Gc(0x08, RecordType, ResultMarkerLength).H(p.QPush)
                            .Get(4).H(p.WakeReader).Get(4).H(p.Schedule).Br(0)));
                })
                .Get(1).H(p.QCount).If(c => c.Get(1).H(p.QPop).Set(7).Get(0).H(p.WakeWriter)
                    .Raw(t => { if (p.Results) new Asm(t).Get(2).If(d => d.Get(7).AsRecord().Item(1).Return()); })
                    .Get(7).Return())
                .Get(0).Item(PipeClosed).AsInt31().If(c => c.GGet(p.Sentinel).Return())
                .GGet(p.SyncDepth).Op(I64Eqz).Op(I32Eqz).If(c => c.Fail(PipeReadInSyncCall))
                .GGet(p.Running).Op(RefIsNull).If(c => c.GGet(p.Sentinel).Return())
                .Get(0).GGet(p.Running).H(p.WaitRead).I32(0).H(p.Yield).H(p.Tick).Br(0))
            .Op(0x00),
            rec, I32, rec, rec, rec, I32, AnyRef);
        // Bind(input, output, function): a filter context, created (for the deadlock count) when first scheduled. context 3
        p.Bind = Add(new[] { rec, rec, I32 }, null, a => a
            .GGet(p.NextId).Op(I32WrapI64).Int31().Get(2).Int31().Get(0).Get(1).I32(0).Int31().NullAny().NullAny()
            .Gc(0x08, RecordType, 7).Set(3)
            .GGet(p.NextId).I64(1).Op(I64Add).GSet(p.NextId)
            .Get(0).Item(PipeFilters).AsRecord().Get(3).H(p.QPush)
            .Get(0).Item(PipeClosed).AsInt31().Get(0).Item(PipeValues).AsRecord().H(p.QCount).Op(I32Or).If(b => b.Get(0).H(p.Schedule)),
            rec);
        // BindResult(input, output, filter name, stage, unwrap, function): a Result filter context. context 6
        p.BindResult = Add(new[] { rec, rec, NullableReference(StringType), I32, I32, I32 }, null, a => a
            .GGet(p.NextId).Op(I32WrapI64).Int31().Get(5).Int31().Get(0).Get(1).I32(0).Int31().NullAny().NullAny()
            .Get(2).Get(3).Int31().Get(4).Int31().NullAny().Gc(0x08, RecordType, ResultContextLength).Set(6)
            .GGet(p.NextId).I64(1).Op(I64Add).GSet(p.NextId)
            .Get(0).Item(PipeFilters).AsRecord().Get(6).H(p.QPush)
            .Get(0).Item(PipeClosed).AsInt31().Get(0).Item(PipeValues).AsRecord().H(p.QCount).Op(I32Or).If(b => b.Get(0).H(p.Schedule)),
            rec);
        AddStandardFilterHelpers(context, p, (parameters, result, body, locals) => Add(parameters, result, body, locals));
        // Entry(id): runs a filter context to its end (the host calls it through WebAssembly.promising) and returns the
        // id of the context to run next. context 1, i 2, next 3
        p.Entry = Add(new[] { I32 }, I32, a => a
            .For(2, 0, b => b.GGet(p.All).H(p.QCount), b => b
                .GGet(p.All).Get(2).H(p.QAt).AsRecord().Tee(1).Item(CtxId).AsInt31().Get(0).Op(I32Eq).BrIf(1))
            .SetFlag(1, CtxStarted)
            .Raw(s => EmitTrapOnAloeException(s, () =>
            {
                if (p.BuiltinRun >= 0)
                    new Asm(s).Get(1).Item(CtxFunction).AsInt31().I32(0).Op(I32LtS).If(c => c.Get(1).H(p.BuiltinRun));
                foreach (var filter in p.Filters.Where(f => !p.ResultTypes.ContainsKey(f)))
                {
                    new Asm(s).Get(1).Item(CtxFunction).AsInt31().I32(filter).Op(I32Eq).If(c =>
                    {
                        c.Get(1).Item(CtxInput).AsRecord().Get(1).Item(CtxOutput).AsRecord().Raw(t => CallImport(t, p.ImportCount + filter));
                        if (module.Functions[filter].ReturnType != null) c.Drop();
                    });
                }
            }))
            .Raw(s =>
            {
                foreach (var filter in p.ResultTypes.Keys)
                    new Asm(s).Get(1).Item(CtxFunction).AsInt31().I32(filter).Op(I32Eq)
                        .If(c => c.Raw(t => EmitResultFilterRun(t, module, p, filter, handlerTable.GetValueOrDefault(p.ResultTypes[filter]) ?? new())));
            })
            .SetFlag(1, CtxCompleted)
            .NullRecord().GSet(p.Running)
            .H(p.NextRunnable).Tee(3).GSet(p.Running).I64(InstructionQuantum).GSet(p.Quantum)
            .Get(3).Item(CtxId).AsInt31(),
            rec, I32, rec, rec, rec, rec, rec, I32);
        // Main(entry parameters): main as context 0, then the other contexts until none can run, then the deadlock check.
        var entry = module.Functions[module.EntryPointIndex];
        var parameters = entry.ParameterTypes.Select(ToWasmValueType).ToArray();
        int? result = entry.ReturnType is { } returnType ? ToWasmValueType(returnType) : null;
        var ctx = parameters.Length;
        var i = ctx + 1;
        var value = ctx + 2;
        p.Main = Add(parameters, result, a =>
        {
            a.H(p.QNew).GSet(p.Ready).H(p.QNew).GSet(p.All).I32(0).Gc(0x07, RecordType).GSet(p.Sentinel)
                .I32(0).Int31().I32(-1).Int31().NullAny().NullAny().I32(CtxStarted | CtxCreated).Int31().NullAny().NullAny()
                .Gc(0x08, RecordType, 7).Set(ctx)
                .GGet(p.All).Get(ctx).H(p.QPush)
                .Get(ctx).GSet(p.Running).I64(InstructionQuantum).GSet(p.Quantum).I64(1).GSet(p.NextId).I64(0).GSet(p.SyncDepth)
                .Raw(s => EmitTrapOnAloeException(s, () =>
                {
                    for (var parameter = 0; parameter < parameters.Length; parameter++) EmitLocal(s, 0x20, parameter);
                    CallImport(s, p.ImportCount + module.EntryPointIndex);
                    if (result != null) EmitLocal(s, 0x21, value);
                }))
                .Loop(b => b.GGet(p.Ready).H(p.QCount).Op(I32Eqz).BrIf(1).I32(1).H(p.Yield).Br(0))
                .SetFlag(ctx, CtxCompleted)
                .For(i, 0, b => b.GGet(p.All).H(p.QCount), b => b
                    .GGet(p.All).Get(i).H(p.QAt).AsRecord().Item(CtxFlags).AsInt31().I32(CtxCompleted).Op(I32And).Op(I32Eqz)
                    .If(c => c.H(p.Deadlock)));
            if (result != null) a.Get(value);
        }, result is { } r ? new[] { rec, I32, r } : new[] { rec, I32 });
        return helpers.ToArray();
    }

    /// <summary>block { block (record) { try_table (catch the Aloe tag) { body } br 1 } unreachable }: an uncaught
    /// Aloe exception ends the run like an uncaught exception in the VM.</summary>
    private static void EmitTrapOnAloeException(Stream s, Action body)
    {
        s.Write(new byte[] { 0x02, 0x40 });
        s.WriteByte(0x02); WriteValueType(s, NullableReference(RecordType));
        s.Write(new byte[] { 0x1F, 0x40, 0x01, 0x00 }); WriteU32(s, (uint)RequireExceptions(s).AloeTag); s.WriteByte(0x00);
        body();
        s.WriteByte(0x0B);
        s.Write(new byte[] { 0x0C, 0x01 });
        s.WriteByte(0x0B);
        EmitReportFatal(s);
        s.WriteByte(0x00);
        s.WriteByte(0x0B);
    }

    /// <summary>Counts one AloeBC instruction for the scheduler quantum (decision 0093).</summary>
    private static void EmitTick(Stream s, PipeContext pipes) => EmitCallHelper(s, pipes.Tick);

    /// <summary>Synchronous calls (property getters, static members) neither count instructions nor block, as in the VM.</summary>
    private static void EmitSyncDepth(Stream s, long delta)
    {
        if (Exceptions(s)?.Pipes is not { } pipes) return;
        EmitGlobal(s, 0x23, pipes.SyncDepth); EmitI64(s, delta); s.WriteByte(0x7C); EmitGlobal(s, 0x24, pipes.SyncDepth);
    }

    private static bool TryEmitPipeSyscall(Stream s, Module module, FunctionInfo function, int ip, int end, Stack<EnumValueKind> stack)
    {
        var instruction = module.Code[ip];
        if (!PipeSyscalls.Contains(instruction.Operand0)) return false;
        var pipes = RequireExceptions(s).Pipes ?? throw new InvalidOperationException("Pipe code requires a pipe module.");
        switch ((EnumSyscall)instruction.Operand0)
        {
            case EnumSyscall.PipeCreate:
                RequirePop(stack, EnumValueKind.Int, "PipeCreate");
                RequirePop(stack, EnumValueKind.String, "PipeCreate");
                EmitI32(s, ip >= 2 && module.Code[ip - 2].Opcode == EnumOpcode.PushConst &&
                    (uint)module.Code[ip - 2].Operand0 < (uint)module.Constants.Count &&
                    module.Constants[module.Code[ip - 2].Operand0] is { Kind: EnumValueKind.String } name &&
                    name.AsString.StartsWith("pipe<Result<", StringComparison.Ordinal) ? 1 : 0);
                EmitCallHelper(s, pipes.Create);
                stack.Push(EnumValueKind.Object);
                return true;
            case EnumSyscall.PipeWrite:
            {
                if (stack.Count == 0) throw new InvalidOperationException("PipeWrite requires a value.");
                var kind = stack.Pop();
                if (!IsCollection(kind)) EmitBox(s, kind); // collections are records already (decision 0093 part 3)
                RequirePop(stack, EnumValueKind.Object, "PipeWrite");
                EmitCallHelper(s, pipes.Write);
                return true;
            }
            case EnumSyscall.PipeClose:
                RequirePop(stack, EnumValueKind.Object, "PipeClose");
                EmitCallHelper(s, pipes.Close);
                return true;
            case EnumSyscall.PipeTryRead:
            {
                if (ip + 2 >= end || module.Code[ip + 1].Opcode != EnumOpcode.StoreLocal || module.Code[ip + 2].Opcode != EnumOpcode.StoreLocal)
                    throw new NotSupportedException("Direct WASM expects PipeTryRead to store its flag and value.");
                var kind = function.LocalTypes[module.Code[ip + 2].Operand0];
                var scratch = ((CodeStream)s).PipeScratch;
                RequirePop(stack, EnumValueKind.Object, "PipeTryRead");
                new Asm(s).H(pipes.TryRead).Raw(t => t.Write(new byte[] { 0xFB, 0x17, (byte)EqRef })).Tee(scratch) // ref.cast null eq
                    .GGet(pipes.Sentinel).Op(RefEq)
                    .IfValue(ToWasmValueType(kind), a => a.Raw(t =>
                    {
                        // the value local keeps its default once the pipe is closed; references are null
                        if (kind is EnumValueKind.Struct or EnumValueKind.Object or EnumValueKind.Task || IsCollection(kind)) t.Write(new byte[] { 0xD0, RecordType });
                        else if (IsArray(kind)) { t.WriteByte(0xD0); WriteU32(t, (uint)ArrayType(kind)); }
                        else EmitDefault(t, kind);
                    }), a => a.Get(scratch).Raw(t =>
                    {
                        if (kind == EnumValueKind.String) EmitGc(t, 0x17, StringType); // a string value may be null
                        else if (IsCollection(kind)) EmitGc(t, 0x17, RecordType);
                        else EmitUnbox(t, kind);
                    }))
                    .Get(scratch).GGet(pipes.Sentinel).Op(RefEq).Op(I32Eqz);
                stack.Push(kind);
                stack.Push(EnumValueKind.Bool);
                return true;
            }
            case EnumSyscall.PipeBindFilter:
            {
                var index = ConstantInt(module, module.Code[ip - 1]);
                if (IsStageFilter(index))
                {
                    RequirePop(stack, EnumValueKind.Int, "PipeBindFilter");
                    RequirePop(stack, EnumValueKind.String, "PipeBindFilter");
                    RequirePop(stack, EnumValueKind.Object, "PipeBindFilter");
                    RequirePop(stack, EnumValueKind.Object, "PipeBindFilter");
                    s.WriteByte(0x1A); // drop the function index; the stage code names the compiled schema
                    EmitI32(s, pipes.StageCodes[ip]);
                    EmitCallHelper(s, pipes.BindBuiltin);
                    return true;
                }
                if (IsSortFilter(index))
                {
                    // decision 0093 part 4: every sort is function -32 with a descriptor of its key, order and field
                    var descriptor = SortDescriptor(module, ip, index);
                    var schema = index is -35 or -43;
                    RequirePop(stack, EnumValueKind.Int, "PipeBindFilter");
                    if (schema) RequirePop(stack, EnumValueKind.String, "PipeBindFilter");
                    RequirePop(stack, EnumValueKind.Object, "PipeBindFilter");
                    RequirePop(stack, EnumValueKind.Object, "PipeBindFilter");
                    s.WriteByte(0x1A);
                    if (schema) s.WriteByte(0x1A);
                    new Asm(s).Lit(RequireExceptions(s), descriptor).I32(-32);
                    EmitCallHelper(s, pipes.BindBuiltin);
                    return true;
                }
                if (index < 0)
                {
                    if (!WasmStandardFilters.Contains(index))
                        throw new NotSupportedException($"Direct WASM does not yet support this standard filter ({index}) (decision 0093).");
                    var parameterized = index is -7 or -8 or -9 or -10 or -30 or -34;
                    RequirePop(stack, EnumValueKind.Int, "PipeBindFilter");
                    if (parameterized) RequirePop(stack, EnumValueKind.String, "PipeBindFilter");
                    RequirePop(stack, EnumValueKind.Object, "PipeBindFilter");
                    RequirePop(stack, EnumValueKind.Object, "PipeBindFilter");
                    s.WriteByte(0x1A); // drop the function index; it is known here
                    if (!parameterized) s.Write(new byte[] { 0xD0, StringType });
                    if (index == -34) // decision 0093 part 4: the schema becomes the field descriptor
                    {
                        s.WriteByte(0x1A);
                        new Asm(s).Lit(RequireExceptions(s), JsonDescriptor(module, ip));
                    }
                    if (index == -30) // the spec becomes its descriptor
                    {
                        if (module.Code[ip - 2].Opcode != EnumOpcode.PushConst ||
                            module.Constants[module.Code[ip - 2].Operand0] is not { Kind: EnumValueKind.String } spec)
                            throw new NotSupportedException("Direct WASM expects a constant number_format spec.");
                        s.WriteByte(0x1A);
                        new Asm(s).Lit(RequireExceptions(s), NumberFormatDescriptor(spec.AsString));
                    }
                    EmitI32(s, index);
                    EmitCallHelper(s, pipes.BindBuiltin);
                    return true;
                }
                RequirePop(stack, EnumValueKind.Int, "PipeBindFilter");
                RequirePop(stack, EnumValueKind.Object, "PipeBindFilter");
                RequirePop(stack, EnumValueKind.Object, "PipeBindFilter");
                s.WriteByte(0x1A); // drop the function index; it is known here
                EmitI32(s, index);
                EmitCallHelper(s, pipes.Bind);
                return true;
            }
            case EnumSyscall.PipeBindResultFilter:
            {
                var (filterName, stage, unwrap) = pipes.ResultBinds[ip];
                RequirePop(stack, EnumValueKind.Int, "PipeBindResultFilter");
                RequirePop(stack, EnumValueKind.String, "PipeBindResultFilter");
                RequirePop(stack, EnumValueKind.Object, "PipeBindResultFilter");
                RequirePop(stack, EnumValueKind.Object, "PipeBindResultFilter");
                s.Write(new byte[] { 0x1A, 0x1A }); // the function index and the schema are known here
                new Asm(s).Lit(RequireExceptions(s), filterName).I32(stage).I32(unwrap ? 1 : 0).I32(ConstantInt(module, module.Code[ip - 1]));
                EmitCallHelper(s, pipes.BindResult);
                return true;
            }
            default:
                throw new InvalidOperationException("Unknown pipe syscall.");
        }
    }
}
