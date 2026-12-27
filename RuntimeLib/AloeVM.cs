using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;
using Aloe.RuntimeLib.OpCommand;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;


namespace Aloe.RuntimeLib
{
    /// <summary>
    /// Aloe バイトコードを実行する VM 本体。
    /// 
    /// ・Command パターンによるオペコードディスパッチ
    /// ・CallStack / CallFrame による関数呼び出し管理
    /// ・ValueStack によるオペランドスタック
    /// </summary>
    public sealed partial class AloeVm
    {
        /// <summary>実行対象モジュール（バイトコード＋メタ情報）。</summary>
        private Module _module;


        /// <summary>オペコード → コマンド実装 のディスパッチテーブル。</summary>
        // Decision 0092 stage 1: indexed by the opcode value; null means an unknown opcode.
        private readonly IOpcodeCommand?[] _opcodeCommands;

        private readonly HostSyscallRegistry _hostSyscalls;


        /// <summary>評価スタック（オペランドスタック）。</summary>
        private sealed class VmThreadState
        {
            public Stack<AloeValue> ValueStack { get; } = new();
            public CallStack CallStack { get; } = new();
            public VmExecutionContext? RunningContext { get; set; }
            public bool ContextSuspendRequested { get; set; }
            public bool SuspendCurrentInstruction { get; set; }
            public int SynchronousCallDepth { get; set; }
            public int PropertyQueryDepth { get; set; }
            public long? TaskIdentity { get; set; }
            public TaskDeletionState? TaskDeletion { get; set; }
        }

        private readonly VmThreadState _mainThreadState = new();
        private readonly AsyncLocal<VmThreadState?> _threadState = new();
        // Decision 0092 stage 1: reading AsyncLocal on every stack access dominated the instruction cost.
        // While a run loop executes on a thread, that thread keeps a copy of the resolved state here. Only
        // SetThreadState changes the state inside a run loop, and it keeps the copy current. Outside run loops
        // (or for another VM) the AsyncLocal is read as before, so a reused pool thread never sees a stale copy.
        // Stage 3: owner and state share one thread-static slot, so a lookup reads thread-local storage once.
        private sealed class FastStateSlot
        {
            public AloeVm? Owner;
            public VmThreadState? State;
        }

        [ThreadStatic] private static FastStateSlot? t_fastSlot;

        private VmThreadState CurrentThreadState
        {
            get
            {
                var slot = t_fastSlot;
                return slot != null && ReferenceEquals(slot.Owner, this)
                    ? slot.State!
                    : _threadState.Value ?? _mainThreadState;
            }
        }

        private void SetThreadState(VmThreadState? state)
        {
            _threadState.Value = state;
            var slot = t_fastSlot;
            if (slot != null && ReferenceEquals(slot.Owner, this))
                slot.State = state ?? _mainThreadState;
        }

        private FastThreadStateScope EnterFastThreadState()
        {
            var slot = t_fastSlot ??= new FastStateSlot();
            var scope = new FastThreadStateScope(slot, slot.Owner, slot.State);
            slot.Owner = this;
            slot.State = _threadState.Value ?? _mainThreadState;
            return scope;
        }

        private readonly struct FastThreadStateScope : IDisposable
        {
            private readonly FastStateSlot _slot;
            private readonly AloeVm? _previousOwner;
            private readonly VmThreadState? _previousState;

            public FastThreadStateScope(FastStateSlot slot, AloeVm? previousOwner, VmThreadState? previousState)
            {
                _slot = slot;
                _previousOwner = previousOwner;
                _previousState = previousState;
            }

            public void Dispose()
            {
                _slot.Owner = _previousOwner;
                _slot.State = _previousState;
            }
        }
        private Stack<AloeValue> _valueStack => CurrentThreadState.ValueStack;
        private CallStack _callStack => CurrentThreadState.CallStack;


        /// <summary>Prototype instance CallBuffer. Entries are drained synchronously by tick().</summary>
        private readonly object _callBufferGate = new();
        private readonly object _pipeGate = new();
        private readonly object _hostCallGate = new();
        private readonly object _outputGate = new();
        private readonly HashSet<string> _runningStaticTypes = new(StringComparer.Ordinal);
        private bool _tickCoordinatorActive;

        private sealed class FilterBinding
        {
            public FilterBinding(int functionIndex, long outputPipeId, string? stringArgument = null, JsonFilterSchema? jsonSchema = null, SortFilterSchema? sortSchema = null)
            {
                FunctionIndex = functionIndex;
                OutputPipeId = outputPipeId;
                StringArgument = stringArgument;
                JsonSchema = jsonSchema;
                SortSchema = sortSchema;
            }

            public int FunctionIndex { get; }
            public string? StringArgument { get; }
            public JsonFilterSchema? JsonSchema { get; }
            public SortFilterSchema? SortSchema { get; }
            public OptionSortSchema? OptionSortSchema { get; init; }
            public ConditionalStageSchema? ConditionalSchema { get; init; }
            public bool IsBuiltinFilter => FunctionIndex is >= -52 and <= -1;
            /// <summary>Decision 0077: the while condition (-51) or map expression (-52).</summary>
            public ConditionNode? StageExpression { get; init; }
            /// <summary>Decision 0077: set when a while stage met its first false element; later input is drained.</summary>
            public bool StageStopped { get; set; }
            public ResultFilterInfo? Result { get; init; }
            /// <summary>Decision 0061: the AES key copied at bind time; zeroed and cleared after use.</summary>
            public byte[]? Key { get; set; }
            public long OutputPipeId { get; }
            public VmExecutionContext? Task { get; set; }
        }

        private sealed class VmExecutionContext
        {
            private const int StreamingHashInputBufferSize = 4096;

            public VmExecutionContext(long inputPipeId = 0, FilterBinding? binding = null)
            {
                InputPipeId = inputPipeId;
                Binding = binding;
            }

            public long InputPipeId { get; }
            public FilterBinding? Binding { get; }
            public bool IsMain => Binding == null;
            public List<CallFrame> SuspendedFramesTopFirst { get; } = new();
            public List<AloeValue> SuspendedValuesTopFirst { get; } = new();
            public long? WaitingWritePipeId { get; set; }
            public long? WaitingReadPipeId { get; set; }
            public AloeValue? PendingTerminalValue { get; set; }
            public bool Started { get; set; }
            public bool IsCompleted { get; set; }
            public bool IsScheduled { get; set; }
            public Queue<string> PendingLines { get; } = new();
            public StringBuilder LineBuffer { get; } = new();
            public StringBuilder JoinedStrings { get; } = new();
            public bool HasJoinedString { get; set; }
            public bool JoinOutputEmitted { get; set; }
            public List<byte> JoinedBytes { get; } = new();
            public bool ByteAggregateOutputEmitted { get; set; }
            public byte[]? DecodedBytes { get; set; }
            public int DecodedByteIndex { get; set; }
            public string? DecodedText { get; set; }
            public bool Utf8OutputEmitted { get; set; }
            public byte[]? HashResult { get; set; }
            public int HashResultIndex { get; set; }
            public IncrementalHash? StreamingHash { get; set; }
            // Batch updates without retaining the complete pipe contents.
            public byte[] HashInputBuffer { get; } = new byte[StreamingHashInputBufferSize];
            public int HashInputCount { get; set; }
            public Md4HashState? Md4Hash { get; set; }
            public uint? Crc32State { get; set; }
            public MemoryStream? ArchiveInput { get; set; }
            public List<long>? SortValues { get; set; }
            public List<AloeValue>? SortItemValues { get; set; }
            public bool SortReady { get; set; }
            public int SortOutputIndex { get; set; }
            public List<AloeValue>? ShuffleValues { get; set; }
            public bool ShuffleInputClosed { get; set; }
            public int ShufflePermutationIndex { get; set; }
            public int ShuffleOutputIndex { get; set; }
            public int JsonInputIndex { get; set; }
        }

        private sealed class PipeState
        {
            public PipeState(string typeName, int? capacity)
            {
                TypeName = typeName;
                Capacity = capacity;
            }

            public string TypeName { get; }
            public int? Capacity { get; }
            public bool IsFull => Capacity is int capacity && Values.Count >= capacity;
            public Queue<AloeValue> Values { get; } = new();
            public List<FilterBinding> Filters { get; } = new();
            public Queue<VmExecutionContext> WaitingWriters { get; } = new();
            public Queue<VmExecutionContext> WaitingReaders { get; } = new();
            public bool IsClosed { get; set; }
        }

        private readonly Dictionary<long, PipeState> _pipes = new();
        private readonly Queue<VmExecutionContext> _readyContexts = new();
        private readonly List<VmExecutionContext> _allContexts = new();
        private VmExecutionContext? _runningContext
        {
            get => CurrentThreadState.RunningContext;
            set => CurrentThreadState.RunningContext = value;
        }
        private const int InstructionQuantum = 1024;
        private bool _contextSuspendRequested
        {
            get => CurrentThreadState.ContextSuspendRequested;
            set => CurrentThreadState.ContextSuspendRequested = value;
        }
        private bool _suspendCurrentInstruction
        {
            get => CurrentThreadState.SuspendCurrentInstruction;
            set => CurrentThreadState.SuspendCurrentInstruction = value;
        }

        /// <summary>
        /// Depth of host-initiated synchronous calls (property getters, tick() instance calls).
        /// These run to completion inside one SYSCALL and cannot be suspended by the scheduler.
        /// </summary>
        private int _synchronousCallDepth
        {
            get => CurrentThreadState.SynchronousCallDepth;
            set => CurrentThreadState.SynchronousCallDepth = value;
        }

        /// <summary>True while tick() runs Task run() entries (decision 0088).</summary>
        private volatile bool _tickActive;

        /// <summary>Nested synchronous property-query depth. Writes are forbidden while positive (decision 0088: reads see the current state).</summary>
        private int _propertyQueryDepth
        {
            get => CurrentThreadState.PropertyQueryDepth;
            set => CurrentThreadState.PropertyQueryDepth = value;
        }


        /// <summary>停止要求フラグ。</summary>
        private volatile bool _haltRequested;

        /// <summary>Whether GC diagnostics were enabled at any point during the current program run.</summary>
        private volatile bool _diagnosticsRequestedDuringRun;

        /// <summary>C# VM reference heap. ObjectId remains stable across GC movement.</summary>
        public AloeHeap Heap { get; }

        internal AloeTaskPool TaskPool { get; }
        internal AloeTaskScheduler TaskScheduler { get; }
        /// <summary>Most recent unhandled Task entry failure, cleared by runtime reset.</summary>
        public AloeTaskFailure? LastTaskFailure => TaskScheduler.LastFailure;

        /// <summary>Plan -> Sweep/Move -> FreeBlock garbage collector.</summary>
        public AloeGarbageCollector GarbageCollector { get; }

        /// <summary>Dedicated VM logger configured by aloevm.json.</summary>
        public AloeLogger Logger { get; }


        /// <summary>現在のフレーム。コールスタックが空なら null。</summary>
        public CallFrame? CurrentFrame => _callStack.Count > 0 ? _callStack.Peek() : null;


        /// <summary>評価スタック本体。</summary>
        public Stack<AloeValue> ValueStack => _valueStack;


        /// <summary>
        /// 一部のコマンドが OperandStack を参照しているため、
        /// ValueStack の別名として公開する。
        /// </summary>
        public Stack<AloeValue> OperandStack => _valueStack;


        /// <summary>停止要求が出ているかどうか。</summary>
        public bool HaltRequested => _haltRequested;


        /// <summary>
        /// 現在のコールスタックを公開するプロパティ。
        /// ReturnCommand などが深さを確認するために使う。
        /// </summary>
        public CallStack CallStack => _callStack;


        /// <summary>
        /// この VM が現在実行対象としているモジュール。
        /// Command から関数テーブルや定数テーブルにアクセスするために公開する。
        /// </summary>
        public Module Module => _module;


        /// <summary>トレースを有効にするかどうか。</summary>
        public bool TraceEnabled { get; set; }


        /// <summary>
        /// トレース出力先。デフォルトは Console.WriteLine。
        /// null の場合は何もしない。
        /// </summary>
        public Action<string>? TraceWriter { get; set; }


        /// <summary>Program output destination. Defaults to Console.WriteLine.</summary>
        public Action<string>? OutputWriter { get; set; } = Console.WriteLine;

        /// <summary>Host input provider used by readLine().</summary>
        public Func<string?> InputReader { get; set; } = Console.ReadLine;

        /// <summary>Host sleep provider used by sleep(ms). Replaceable for deterministic tests.</summary>
        public Action<int> SleepHandler { get; set; } = Thread.Sleep;

        /// <summary>Capabilities granted to host-facing syscalls.</summary>
        public AloeHostCapability AllowedHostCapabilities { get; }


        /// <summary>
        /// VM インスタンスを生成する。
        /// </summary>
        /// <param name="module">実行するモジュール。</param>
        /// <param name="opcodeCommands">
        /// EnumOpcode ごとの IOpcodeCommand 実装。
        /// 例: new Dictionary&lt;EnumOpcode, IOpcodeCommand&gt; { { EnumOpcode.Add, new AddCommand() }, ... }
        /// </param>
        public AloeVm(Module module)
            : this(module, AloeVmSettings.Load())
        {
        }

        public AloeVm(Module module, AloeVmSettings settings)
            : this(module, settings, null)
        {
        }

        /// <summary>Decision 0085: creates a VM whose extern static methods are implemented by <paramref name="externs"/>.
        /// Every extern static method the module uses must be registered with a matching signature, or the VM is not created.</summary>
        public AloeVm(Module module, AloeVmSettings settings, AloeExternRegistry? externs)
        {
            _module = module ?? throw new ArgumentNullException(nameof(module));
            settings ??= new AloeVmSettings();
            AloeBytecodeVerifier.Verify(_module);
            BindExterns(externs);
            _opcodeCommands = CreateOpcodeCommandTable(CreateDefaultOpcodeCommands());
            _hostSyscalls = HostSyscallRegistry.CreateDefault();
            Heap = new AloeHeap();
            TaskPool = new AloeTaskPool(Heap.ContainsObject);
            TaskScheduler = new AloeTaskScheduler(TaskPool);
            RegisterModuleTaskTypes();
            LoadErrorHandlers();
            GarbageCollector = new AloeGarbageCollector(Heap);
            Logger = new AloeLogger(settings.Logging, settings.ConfigDirectory);
            TraceEnabled = settings.Debug;
            TraceWriter = message => Logger.Debug(message);
            GarbageCollector.DebugEnabled = settings.Debug;
            GarbageCollector.LogWriter = TraceWriter;
            AllowedHostCapabilities = settings.AllowedHostCapabilities;
        }


        private static IOpcodeCommand?[] CreateOpcodeCommandTable(IReadOnlyDictionary<EnumOpcode, IOpcodeCommand> commands)
        {
            var table = new IOpcodeCommand?[commands.Keys.Max(opcode => (int)opcode) + 1];
            foreach (var (opcode, command) in commands)
                table[(int)opcode] = command;
            return table;
        }

        private static IReadOnlyDictionary<EnumOpcode, IOpcodeCommand> CreateDefaultOpcodeCommands()
        {
            // プロジェクト内で実装済みのコマンドだけ登録してください。
            // （まだ無いものがあればコメントアウトでOK）
            return new Dictionary<EnumOpcode, IOpcodeCommand>
            {
                { EnumOpcode.Nop,         new NopCommand()         },
                { EnumOpcode.PushConst,   new PushConstCommand()   },
                { EnumOpcode.LoadLocal,   new LoadLocalCommand()   },
                { EnumOpcode.StoreLocal,  new StoreLocalCommand()  },


                { EnumOpcode.Add,         new AddCommand()         },
                { EnumOpcode.Sub,         new SubCommand()         },
                { EnumOpcode.Mul,         new MulCommand()         },
                { EnumOpcode.Div,         new DivCommand()         },


                { EnumOpcode.Mod,         new ModCommand()         },
                { EnumOpcode.BitAnd,      new BitwiseCommand()     },
                { EnumOpcode.BitOr,       new BitwiseCommand()     },
                { EnumOpcode.BitXor,      new BitwiseCommand()     },
                { EnumOpcode.BitNot,      new BitwiseCommand()     },
                { EnumOpcode.BitShiftLeft, new BitwiseCommand()    },
                { EnumOpcode.BitShiftRight, new BitwiseCommand()   },
                { EnumOpcode.StructCreate, new StructCommand()     },
                { EnumOpcode.StructGet,    new StructCommand()     },
                { EnumOpcode.StructSet,    new StructCommand()     },


                { EnumOpcode.CmpEq,       new CmpEqCommand()       },
                { EnumOpcode.CmpNe,       new CmpNeCommand()       },
                { EnumOpcode.CmpLt,       new CmpLtCommand()       },
                { EnumOpcode.CmpLe,       new CmpLeCommand()       },
                { EnumOpcode.CmpGt,       new CmpGtCommand()       },
                { EnumOpcode.CmpGe,       new CmpGeCommand()       },


                { EnumOpcode.Block,       new BlockCommand()       },
                { EnumOpcode.Loop,        new LoopCommand()        },
                { EnumOpcode.If,          new IfCommand()          },
                { EnumOpcode.Else,        new ElseCommand()        },
                { EnumOpcode.End,         new EndCommand()         },
                { EnumOpcode.Br,          new BrCommand()          },
                { EnumOpcode.BrIf,        new BrIfCommand()        },


                { EnumOpcode.Call,        new CallCommand()        },
                { EnumOpcode.Return,      new ReturnCommand()      },

                { EnumOpcode.TryBegin,    new ExceptionCommand()   },
                { EnumOpcode.TryEnd,      new ExceptionCommand()   },
                { EnumOpcode.CatchEnd,    new ExceptionCommand()   },
                { EnumOpcode.Rethrow,     new ExceptionCommand()   },
                { EnumOpcode.TryCatch,    new ExceptionCommand()   },


                { EnumOpcode.Syscall,     new SyscallCommand()     },
                { EnumOpcode.Halt,        new HaltCommand()        },
            };
        }


        // Decision 0092 stage 1: END/ELSE positions of every opener, computed once per module.
        // -1 means "not resolved by the one-pass match"; such openers fall back to the scan, which reports the error.
        private Module? _controlBoundsModule;
        private int[] _controlEndIps = Array.Empty<int>();
        private int[] _controlElseIps = Array.Empty<int>();

        private (int EndIp, int ElseIp) FindControlBounds(int startIp)
        {
            // The module is published after the arrays, so it is read first.
            var boundsKnown = ReferenceEquals(_controlBoundsModule, _module);
            var knownEndIps = _controlEndIps;
            if (boundsKnown && (uint)startIp < (uint)knownEndIps.Length && knownEndIps[startIp] >= 0)
                return (knownEndIps[startIp], _controlElseIps[startIp]);

            var code = _module.Code;
            if ((uint)startIp >= (uint)code.Count)
                throw new VmException($"Control start IP out of range: {startIp}.");

            var startOpcode = code[startIp].Opcode;
            if (startOpcode is not (EnumOpcode.Block or EnumOpcode.Loop or EnumOpcode.If))
                throw new VmException($"Instruction at {startIp} is not a structured-control opener.");

            if (!ReferenceEquals(_controlBoundsModule, _module) || _controlEndIps.Length != code.Count)
                BuildControlBounds();
            var endIp = _controlEndIps[startIp];
            if (endIp >= 0)
                return (endIp, _controlElseIps[startIp]);
            return ScanControlBounds(startIp, startOpcode);
        }

        // One pass with a stack of open openers. For well-formed and malformed code alike it matches what
        // ScanControlBounds finds: an END closes the innermost open opener, an ELSE at depth 0 of an IF is its
        // else (the last one wins), and an END with no open opener is ignored.
        private void BuildControlBounds()
        {
            var code = _module.Code;
            var endIps = new int[code.Count];
            var elseIps = new int[code.Count];
            Array.Fill(endIps, -1);
            Array.Fill(elseIps, -1);
            var open = new Stack<int>();
            for (var ip = 0; ip < code.Count; ip++)
            {
                switch (code[ip].Opcode)
                {
                    case EnumOpcode.Block:
                    case EnumOpcode.Loop:
                    case EnumOpcode.If:
                        open.Push(ip);
                        break;
                    case EnumOpcode.Else:
                        if (open.Count > 0 && code[open.Peek()].Opcode == EnumOpcode.If)
                            elseIps[open.Peek()] = ip;
                        break;
                    case EnumOpcode.End:
                        if (open.Count > 0)
                            endIps[open.Pop()] = ip;
                        break;
                }
            }
            _controlEndIps = endIps;
            _controlElseIps = elseIps;
            _controlBoundsModule = _module;
        }

        private (int EndIp, int ElseIp) ScanControlBounds(int startIp, EnumOpcode startOpcode)
        {
            var code = _module.Code;
            var depth = 0;
            var elseIp = -1;

            for (var ip = startIp + 1; ip < code.Count; ip++)
            {
                switch (code[ip].Opcode)
                {
                    case EnumOpcode.Block:
                    case EnumOpcode.Loop:
                    case EnumOpcode.If:
                        depth++;
                        break;

                    case EnumOpcode.Else:
                        if (depth == 0 && startOpcode == EnumOpcode.If)
                            elseIp = ip;
                        break;

                    case EnumOpcode.End:
                        if (depth == 0)
                            return (ip, elseIp);
                        depth--;
                        break;
                }
            }

            throw new VmException($"Unclosed structured-control instruction at IP {startIp}.");
        }

        public void EnterControl(CallFrame frame, ControlFrameKind kind, int startIp)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            var bounds = FindControlBounds(startIp);
            frame.ControlStack.Push(new ControlFrame(kind, startIp, bounds.EndIp, bounds.ElseIp));
        }

        public void EnterIf(CallFrame frame, int startIp, bool condition)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            var bounds = FindControlBounds(startIp);
            var control = new ControlFrame(ControlFrameKind.If, startIp, bounds.EndIp, bounds.ElseIp);
            frame.ControlStack.Push(control);

            if (!condition)
            {
                // Keep the IF frame active so END can close it normally.
                frame.Ip = control.ElseIp >= 0 ? control.ElseIp + 1 : control.EndIp;
            }
        }

        public void EnterElse(CallFrame frame, int elseIp)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.ControlStack.Count == 0)
                throw new VmException($"ELSE at IP {elseIp} has no active IF frame.");

            var control = frame.ControlStack.Peek();
            if (control.Kind != ControlFrameKind.If || control.ElseIp != elseIp)
                throw new VmException($"ELSE at IP {elseIp} does not match the active IF frame.");

            // The then branch completed, so skip the else body but execute END to pop the IF frame.
            frame.Ip = control.EndIp;
        }

        public void LeaveControl(CallFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.ControlStack.Count == 0)
                throw new VmException($"END at IP {frame.Ip} has no active control frame.");

            var control = frame.ControlStack.Peek();
            if (control.EndIp != frame.Ip)
                throw new VmException(
                    $"END at IP {frame.Ip} does not match active {control.Kind} ending at {control.EndIp}.");

            frame.ControlStack.Pop();
        }

        public void Branch(CallFrame frame, int depth)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (depth < 0 || depth >= frame.ControlStack.Count)
                throw new VmException(
                    $"Invalid branch depth {depth}; active labels={frame.ControlStack.Count}.");

            // Discard the labels nested inside the target; the target is then on top.
            for (var i = 0; i < depth; i++)
                frame.ControlStack.Pop();
            var target = frame.ControlStack.Peek();

            if (target.Kind == ControlFrameKind.Loop)
            {
                // Keep the loop label active.
                frame.Ip = target.StartIp + 1;
                return;
            }

            // Branching to BLOCK/IF exits the target label as well.
            frame.ControlStack.Pop();
            frame.Ip = target.EndIp + 1;
        }

        /// <summary>
        /// VM に停止要求を出す。
        /// Halt 命令（HaltCommand）から呼び出される想定。
        /// </summary>
        public void RequestHalt()
        {
            _haltRequested = true;
        }


        /// <summary>
        /// 新しいコールフレームをプッシュする（関数呼び出し時に使用）。
        /// </summary>
        public void PushFrame(CallFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            _callStack.Push(frame);
        }


        /// <summary>
        /// 現在のコールフレームをポップする（return 時に使用）。
        /// </summary>
        public CallFrame PopFrame()
        {
            return _callStack.Pop();
        }


        /// <summary>
        /// エントリポイント（module.EntryPointIndex）から実行するヘルパー。
        /// </summary>
        public void RunFromEntryPoint()
        {
            var entry = GetEntryFunction();
            RunFromEntryPoint(entry.EntryIp, new AloeValue[entry.LocalCount]);
        }

        /// <summary>
        /// Rebinds a quiescent VM to a verified module while preserving its heap.
        /// This is used by incremental hosts that keep live object handles between submissions.
        /// </summary>
        /// <param name="module">The new module.</param>
        /// <param name="functionIndexMap">The new function index for each function of the current module, or -1 for a
        /// function the new module does not have. Function values on the heap follow it, because recompiling can move the
        /// functions; null when the functions keep their indexes.</param>
        public void ReplaceModule(Module module, IReadOnlyList<int>? functionIndexMap = null)
        {
            ArgumentNullException.ThrowIfNull(module);
            if (_module.TaskTypes.Count != 0 || module.TaskTypes.Count != 0)
                throw new InvalidOperationException("Module replacement with Task bytecode bindings is not implemented yet.");
            if (!_callStack.IsEmpty || _valueStack.Count != 0 || _tickCoordinatorActive)
                throw new InvalidOperationException("A running VM cannot replace its module.");
            if (functionIndexMap != null && functionIndexMap.Count != _module.Functions.Count)
                throw new ArgumentException("The function index map must cover every function of the current module.", nameof(functionIndexMap));
            AloeBytecodeVerifier.Verify(module);
            if (functionIndexMap != null)
                MoveFunctionValues(functionIndexMap);
            _module = module;
            LoadErrorHandlers();
        }

        private void MoveFunctionValues(IReadOnlyList<int> functionIndexMap)
        {
            foreach (var objectId in Heap.ObjectTable.Keys.ToArray())
            {
                if (Heap.GetEntry(objectId).TypeName is not (FunctionValueTypeName or GuardedFunctionValueTypeName))
                    continue;
                var index = Heap.GetField(objectId, 0).AsInt;
                if (index >= 0 && functionIndexMap[(int)index] != index)
                    Heap.SetField(objectId, 0, AloeValue.FromInt(functionIndexMap[(int)index]));
            }
        }

        /// <summary>
        /// Runs the entry function from an instruction boundary with caller-owned locals.
        /// The VM heap is preserved; the supplied local array remains the entry frame's storage.
        /// </summary>
        public void RunFromEntryPoint(int instructionPointer, AloeValue[] locals, bool preserveRuntimeState = false)
        {
            ArgumentNullException.ThrowIfNull(locals);
            var programStarted = Stopwatch.GetTimestamp();
            var managedBytesAtStart = System.GC.GetTotalMemory(false);
            var allocatedBytesAtStart = System.GC.GetTotalAllocatedBytes(false);
            var gen0CollectionsAtStart = System.GC.CollectionCount(0);
            var gen1CollectionsAtStart = System.GC.CollectionCount(1);
            var gen2CollectionsAtStart = System.GC.CollectionCount(2);
            GarbageCollector.ResetMetrics();
            _diagnosticsRequestedDuringRun = GarbageCollector.DebugEnabled;

            // エントリポイントの FunctionInfo を取得
            var entryFunction = GetEntryFunction();
            if (locals.Length != entryFunction.LocalCount)
                throw new ArgumentException($"Entry locals length {locals.Length} does not match function local count {entryFunction.LocalCount}.", nameof(locals));
            if (instructionPointer < entryFunction.EntryIp || instructionPointer >= _module.Code.Count)
                throw new ArgumentOutOfRangeException(nameof(instructionPointer));


            // ★ ここがポイント：returnAddress を追加で渡す（エントリフレームなので -1 などの番兵値）
            if (!preserveRuntimeState) TaskScheduler.Reset();
            var frame = new CallFrame(
                module: _module,
                function: entryFunction,
                ip: instructionPointer,
                returnAddress: -1,   // 「戻り先なし」を意味する値
                locals: locals
            );


            _callStack.Clear();
            _valueStack.Clear();
            if (!preserveRuntimeState)
                ResetSchedulerState();
            _haltRequested = false;
            ExitCode = null;


            _callStack.Push(frame);

            if (preserveRuntimeState)
            {
                if (_allContexts.Any(context => !context.IsCompleted))
                    throw new InvalidOperationException("A persistent REPL submission cannot start while an earlier pipe context is still active.");
                _readyContexts.Clear();
                _allContexts.Clear();
            }


            try
            {
                Run();
            }
            catch (AloeProcessExitSignal signal)
            {
                // Decision 0076: exit() is a normal termination; the error handler is not called.
                CompleteProcessExit(signal.Code);
                return;
            }
            catch (Exception exception)
            {
                ReportFatalToErrorHandler(exception);
                throw;
            }

            if (_diagnosticsRequestedDuringRun)
            {
                var elapsedMs = Stopwatch.GetElapsedTime(programStarted).TotalMilliseconds;
                var managedBytesAtEnd = System.GC.GetTotalMemory(false);
                var allocatedBytesAtEnd = System.GC.GetTotalAllocatedBytes(false);
                var gen0Collections = System.GC.CollectionCount(0) - gen0CollectionsAtStart;
                var gen1Collections = System.GC.CollectionCount(1) - gen1CollectionsAtStart;
                var gen2Collections = System.GC.CollectionCount(2) - gen2CollectionsAtStart;
                TraceWriter?.Invoke(
                    $"[PERF] Program end: elapsedMs={elapsedMs:F3}, gcElapsedMs={GarbageCollector.TotalElapsedMilliseconds:F3}, " +
                    $"heapUsedBytes={Heap.UsedBytes}, heapReservedBytes={Heap.ReservedBytes}, " +
                    $"managedBytes={managedBytesAtEnd}, managedStartBytes={managedBytesAtStart}, " +
                    $"managedDeltaBytes={managedBytesAtEnd - managedBytesAtStart}, allocatedDeltaBytes={allocatedBytesAtEnd - allocatedBytesAtStart}, " +
                    $"hostGcGen0={gen0Collections}, hostGcGen1={gen1Collections}, hostGcGen2={gen2Collections}.");
            }
        }

        /// <summary>Clears Tick bookkeeping, pipes and execution contexts of the previous run.</summary>
        private void ResetSchedulerState()
        {
            lock (_callBufferGate)
            {
                _runningStaticTypes.Clear();
                _tickCoordinatorActive = false;
            }
            _pipes.Clear();
            _readyContexts.Clear();
            _allContexts.Clear();
            _runningContext = null;
            _contextSuspendRequested = false;
            _suspendCurrentInstruction = false;
            _tickActive = false;
            _propertyQueryDepth = 0;
            _synchronousCallDepth = 0;
        }

        private FunctionInfo GetEntryFunction()
        {
            if (_module.EntryPointIndex < 0 || _module.EntryPointIndex >= _module.Functions.Count)
                throw new VmException($"EntryPointIndex is out of range. index={_module.EntryPointIndex}, count={_module.Functions.Count}");
            return _module.Functions[_module.EntryPointIndex];
        }


        /// <summary>
        /// 現在のコールスタック状態から実行を開始 / 継続するメインループ。
        /// 事前に最低 1 つの CallFrame が Push されている必要がある。
        /// </summary>
        public void Run()
        {
            if (_runningContext != null)
                throw new VmException("Nested scheduler execution is not supported.");

            // A fresh entry frame becomes the main context. A second Run() with
            // no frames or ready contexts must be a harmless no-op.
            VmExecutionContext? mainContext = null;
            if (!_callStack.IsEmpty)
            {
                if (_allContexts.Count != 0)
                    throw new VmException("Cannot start a new main context while a scheduler exists.");
                mainContext = new VmExecutionContext { Started = true };
                _allContexts.Add(mainContext);
                SaveContext(mainContext);
                EnqueueContext(mainContext);
            }
            else
            {
                mainContext = _allContexts.FirstOrDefault(context => context.IsMain);
            }

            while (!_haltRequested && _readyContexts.Count > 0)
            {
                var context = _readyContexts.Dequeue();
                context.IsScheduled = false;
                if (!context.IsCompleted)
                    RunContextQuantum(context);
            }

            // A suspended filter is just as important as a suspended main.
            // Otherwise the scheduler silently reports success with unfinished work.
            if (!_haltRequested && _allContexts.Any(context => !context.IsCompleted))
            {
                var waitingReaders = _allContexts.Count(context => !context.IsCompleted && context.WaitingReadPipeId != null);
                var waitingWriters = _allContexts.Count(context => !context.IsCompleted && context.WaitingWritePipeId != null);
                var stalledContexts = _allContexts.Count(context => !context.IsCompleted);
                throw new VmException(
                    $"Pipe scheduler deadlock: no runnable execution context remains " +
                    $"(stalled={stalledContexts}, readers={waitingReaders}, writers={waitingWriters}).");
            }

            if (mainContext != null && mainContext.IsCompleted)
            {
                // Keep the externally observable main return value on ValueStack.
                for (var i = mainContext.SuspendedValuesTopFirst.Count - 1; i >= 0; i--)
                    _valueStack.Push(mainContext.SuspendedValuesTopFirst[i]);
                mainContext.SuspendedValuesTopFirst.Clear();
            }
        }

        private void RunUntilCallDepth(int depth)
        {
            using var fastState = EnterFastThreadState();
            while (!_haltRequested && _callStack.Count > depth)
                ExecuteInstructions(int.MaxValue, depth);
        }

        private void ExecuteOneInstruction() => ExecuteInstructions(1);

        /// <summary>
        /// Executes up to <paramref name="budget"/> instructions of the current frame and returns how many ran (at least
        /// one). Decision 0092 stage 3: consecutive instructions of one frame run in this loop, so the run loop, the
        /// thread-state lookup and the frame lookup are paid once per run instead of once per instruction. The loop
        /// stops whenever the frame, the thread state, halt or a suspension changes, exactly where the caller's loop
        /// would look at them; every instruction is still traced, counted and dispatched as before.
        /// Decision 0102: the loop follows calls and returns while more than <paramref name="stopDepth"/> frames remain,
        /// and runs fused sequences (AloeVm.FastPaths.cs), which count as the instructions they stand for.
        /// </summary>
        private int ExecuteInstructions(int budget, int stopDepth = 0)
        {
            var state = CurrentThreadState;
            var callStack = state.CallStack;
            var frame = callStack.Peek();
            var executed = 0;
            var decoded = GetDecodedModule();
            while (true)
            {
                executed++;
                if (!ReferenceEquals(decoded.Module, _module))
                    decoded = GetDecodedModule();
                var code = decoded.Code;
                var ip = frame.Ip;
                var codeCount = code.Length;

                if (ip < 0)
                    throw new VmException($"Instruction pointer out of range. ip={ip}, codeCount={codeCount}");

                if (ip == codeCount)
                {
                    callStack.Pop();
                    return executed;
                }

                if (ip > codeCount)
                    throw new VmException($"Instruction pointer out of range. ip={ip}, codeCount={codeCount}");

                if (frame.HasExceptionHandlers)
                    ExpireExceptionHandlers(frame, ip);

                var instruction = code[ip];

                // The most frequent instructions run here without the command call and the thread-state lookups of
                // Push/Pop. When an operand is invalid they fall through to the command, which reports the error.
                if (!TraceEnabled)
                {
                    ref readonly var fused = ref decoded.Fused[ip];
                    if (fused.Kind != FusedKind.None && fused.Length <= budget - executed + 1 &&
                        ReferenceEquals(frame.Module, decoded.Module) && TryExecuteFused(in fused, state, frame, ip))
                    {
                        executed += fused.Length - 1;
                        if (_haltRequested || executed >= budget)
                            return executed;
                        continue;
                    }

                    var handled = false;
                    switch (instruction.Opcode)
                    {
                        case EnumOpcode.LoadLocal:
                        {
                            var index = instruction.Operand0;
                            var locals = frame.Locals;
                            if ((uint)index < (uint)locals.Length)
                            {
                                state.ValueStack.Push(locals[index]);
                                handled = true;
                            }
                            break;
                        }
                        case EnumOpcode.StoreLocal:
                        {
                            var index = instruction.Operand0;
                            var locals = frame.Locals;
                            var values = state.ValueStack;
                            if ((uint)index < (uint)locals.Length && values.Count != 0)
                            {
                                locals[index] = values.Pop();
                                handled = true;
                            }
                            break;
                        }
                        case EnumOpcode.PushConst:
                        {
                            var index = instruction.Operand0;
                            var constants = decoded.Constants;
                            if (ReferenceEquals(frame.Module, decoded.Module) && (uint)index < (uint)constants.Length)
                            {
                                state.ValueStack.Push(constants[index]);
                                handled = true;
                            }
                            break;
                        }
                        case EnumOpcode.Add:
                        case EnumOpcode.Sub:
                        case EnumOpcode.Mul:
                        case EnumOpcode.Div:
                        case EnumOpcode.CmpEq:
                        case EnumOpcode.CmpNe:
                        case EnumOpcode.CmpLt:
                        case EnumOpcode.CmpLe:
                        case EnumOpcode.CmpGt:
                        case EnumOpcode.CmpGe:
                            handled = TryExecuteNumericBinary(instruction.Opcode, state.ValueStack);
                            break;
                        case EnumOpcode.StructGet:
                            handled = TryExecuteStructGet(instruction.Operand0, state.ValueStack);
                            break;
                        case EnumOpcode.StructSet:
                            handled = TryExecuteStructSet(instruction.Operand0, state.ValueStack);
                            break;
                        case EnumOpcode.Syscall when instruction.Operand0 == (int)EnumSyscall.ArrayGet:
                            handled = TryExecuteArrayGet(state.ValueStack);
                            break;
                        case EnumOpcode.Syscall when instruction.Operand0 == (int)EnumSyscall.ArraySet:
                            handled = TryExecuteArraySet(state);
                            break;
                        case EnumOpcode.Syscall when instruction.Operand0 == (int)EnumSyscall.ReferenceRequireLive:
                        {
                            // Same check as the syscall, which pops the reference and pushes it back unchanged.
                            var values = state.ValueStack;
                            if (values.Count != 0 && values.Peek() is { IsObject: true } reference &&
                                Heap.ContainsObject(reference.AsObjectId))
                                handled = true;
                            break;
                        }
                    }
                    if (handled)
                    {
                        if (_haltRequested)
                            return executed;
                        frame.Ip = ip + 1;
                        if (executed >= budget)
                            return executed;
                        continue;
                    }

                    // Control instructions call the same VM methods as their commands, inside the same exception
                    // dispatch, and advance the IP by the same rule as the generic path below.
                    if (IsInlineControl(instruction.Opcode))
                    {
                        try
                        {
                            handled = TryExecuteInlineControl(frame, ip, in instruction, state.ValueStack);
                        }
                        catch (Exception exception) when (DispatchException(exception))
                        {
                            return executed;
                        }
                        if (handled)
                        {
                            if (_haltRequested)
                                return executed;
                            if (frame.Ip == ip)
                                frame.Ip = ip + 1;
                            if (executed >= budget)
                                return executed;
                            continue;
                        }
                    }
                }

                state.SuspendCurrentInstruction = false;
                var commands = _opcodeCommands;
                var opcodeIndex = (int)instruction.Opcode;
                var command = (uint)opcodeIndex < (uint)commands.Length ? commands[opcodeIndex] : null;
                if (command == null)
                    throw new VmException($"Unknown opcode: {instruction.Opcode}");

                if (TraceEnabled)
                {
                    lock (_outputGate)
                        TraceWriter?.Invoke(FormatTrace(frame, in instruction));
                }

                try
                {
                    command.Execute(this, frame, in instruction);
                }
                catch (Exception exception) when (DispatchException(exception))
                {
                    return executed;
                }

                if (_haltRequested)
                    return executed;

                // The instruction may have switched the thread state (a task resume), so look it up again.
                var after = CurrentThreadState;
                var afterCalls = after.CallStack;
                if (afterCalls.IsEmpty)
                    return executed;

                var currentTop = afterCalls.Peek();
                var sameFrame = ReferenceEquals(currentTop, frame);
                if (!after.SuspendCurrentInstruction && sameFrame && currentTop.Ip == ip)
                    currentTop.Ip = ip + 1;

                if (!ReferenceEquals(after, state) || after.SuspendCurrentInstruction ||
                    after.ContextSuspendRequested || executed >= budget || !sameFrame && afterCalls.Count <= stopDepth)
                    return executed;
                frame = currentTop;
            }
        }

        private static bool IsInlineControl(EnumOpcode opcode)
            => opcode is EnumOpcode.If or EnumOpcode.End or EnumOpcode.Br or EnumOpcode.BrIf
                or EnumOpcode.Block or EnumOpcode.Loop;

        private bool TryExecuteInlineControl(CallFrame frame, int ip, in Instruction instruction, Stack<AloeValue> values)
        {
            switch (instruction.Opcode)
            {
                case EnumOpcode.If:
                    if (values.Count == 0 || !values.Peek().IsBool)
                        return false;
                    EnterIf(frame, ip, values.Pop().AsBool);
                    return true;
                case EnumOpcode.BrIf:
                    if (values.Count == 0 || !values.Peek().IsBool)
                        return false;
                    if (values.Pop().AsBool)
                        Branch(frame, instruction.Operand0);
                    return true;
                case EnumOpcode.End:
                    LeaveControl(frame);
                    return true;
                case EnumOpcode.Br:
                    Branch(frame, instruction.Operand0);
                    return true;
                case EnumOpcode.Block:
                    EnterControl(frame, ControlFrameKind.Block, ip);
                    return true;
                case EnumOpcode.Loop:
                    EnterControl(frame, ControlFrameKind.Loop, ip);
                    return true;
            }
            return false;
        }

        public void BeginExceptionHandler(CallFrame frame, int catchIp, int exceptionTypeConstantIndex = -1)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (catchIp < 0 || catchIp >= frame.Module.Code.Count)
                throw new VmException("TRY_BEGIN has an invalid catch target.");

            var hasCatchTable = frame.Module.Code[catchIp].Opcode == EnumOpcode.TryCatch;
            Type? exceptionType = null;
            if (!hasCatchTable && exceptionTypeConstantIndex >= 0)
            {
                if ((uint)exceptionTypeConstantIndex >= (uint)frame.Module.Constants.Count ||
                    frame.Module.Constants[exceptionTypeConstantIndex].Kind != EnumValueKind.String ||
                    !AloeExceptionTypes.TryResolve(frame.Module.Constants[exceptionTypeConstantIndex].AsString, out exceptionType))
                    throw new VmException("TRY_BEGIN has an invalid exception type descriptor.");
            }
            frame.ExceptionHandlers.Push(new ExceptionHandlerFrame(
                catchIp,
                exceptionType,
                frame.Ip + 1,
                catchIp,
                frame.ControlStack.Count,
                _valueStack.ToArray(),
                frame.CaughtExceptions.Count) { HeldLockDepth = frame.HeldLocks?.Count ?? 0 });
        }

        public void EndExceptionHandler(CallFrame frame)
        {
            if (frame.ExceptionHandlers.Count == 0)
                throw new VmException("TRY_END has no active exception handler.");
            frame.ExceptionHandlers.Pop();
        }

        public void EndCatch(CallFrame frame)
        {
            if (frame.CaughtExceptions.Count == 0)
                throw new VmException("CATCH_END is outside a catch block.");
            PopCaughtContext(frame);
        }

        public void Rethrow(CallFrame frame)
        {
            if (frame.CaughtExceptions.Count == 0)
                throw new VmException("Rethrow is outside a catch block.");
            // An inner try can handle this rethrow and resume inside the same catch.
            // Dispatch removes only contexts exited on the way to its selected handler.
            var exception = frame.CaughtExceptions.Peek();
            if (exception.SourceException is TaskDeletionSignal)
            {
                DispatchException(exception.SourceException);
                return;
            }
            exception.Throw();
        }

        private void ExpireExceptionHandlers(CallFrame frame, int instructionPointer)
        {
            while (frame.ExceptionHandlers.TryPeek(out var handler) &&
                   (instructionPointer < handler.TryStartIp || instructionPointer >= handler.TryEndIp))
            {
                frame.ExceptionHandlers.Pop();
            }
        }

        private bool DispatchException(Exception exception)
        {
            // Decision 0076: exit() is not catchable and runs no finally.
            if (exception is AloeProcessExitSignal)
                return false;
            var frames = _callStack.EnumerateFrames().ToArray();
            var framesToUnwind = 0;
            CallFrame? targetFrame = null;
            ExceptionHandlerFrame? targetHandler = null;
            var selectedCatchIp = -1;
            var deletion = CurrentThreadState.TaskDeletion;
            var barrierIndex = deletion?.CleanupFrame is CallFrame barrier ? Array.IndexOf(frames, barrier) : -1;
            var targetInsideCleanup = false;

            for (var frameIndex = 0; frameIndex < frames.Length; frameIndex++)
            {
                var candidate = frames[frameIndex];
                ExpireExceptionHandlers(candidate, candidate.Ip);
                while (candidate.ExceptionHandlers.TryPeek(out var handler))
                {
                    var insideCleanup = deletion != null && barrierIndex >= 0 &&
                        (frameIndex < barrierIndex || frameIndex == barrierIndex && handler.CaughtExceptionDepth >= deletion.CleanupDepth);
                    var cleanupOnly = exception is TaskDeletionSignal || deletion != null && !insideCleanup;
                    if (!TryFindMatchingCatchTarget(candidate, handler, exception, out var catchIp, cleanupOnly))
                    {
                        candidate.ExceptionHandlers.Pop();
                        continue;
                    }
                    targetFrame = candidate;
                    targetHandler = handler;
                    selectedCatchIp = catchIp;
                    targetInsideCleanup = insideCleanup;
                    break;
                }
                if (targetHandler != null) break;
                framesToUnwind++;
            }

            if (targetFrame == null || targetHandler == null)
            {
                foreach (var unwound in frames) ReleaseFrameLocks(unwound);
                if (deletion != null)
                {
                    if (exception is not TaskDeletionSignal) deletion.Failure = ExceptionDispatchInfo.Capture(exception);
                    _callStack.Clear();
                    _valueStack.Clear();
                    deletion.CleanupFrame = null;
                    return true;
                }
                return false;
            }

            while (framesToUnwind-- > 0)
                ReleaseFrameLocks(_callStack.Pop());
            ReleaseFrameLocks(targetFrame, targetHandler.HeldLockDepth);
            targetFrame.ExceptionHandlers.Pop();
            while (targetFrame.ControlStack.Count > targetHandler.ControlDepth)
                targetFrame.ControlStack.Pop();
            while (_valueStack.Count > 0)
                _valueStack.Pop();
            for (var i = targetHandler.ValueStackTopFirst.Count - 1; i >= 0; i--)
                _valueStack.Push(targetHandler.ValueStackTopFirst[i]);

            while (targetFrame.CaughtExceptions.Count > targetHandler.CaughtExceptionDepth)
                PopCaughtContext(targetFrame);
            var isCleanup = targetFrame.Module.Code[targetHandler.CatchIp].Opcode == EnumOpcode.TryCatch &&
                targetFrame.Module.Code[targetHandler.CatchIp].Operand1 == AloeCatchDescriptor.Cleanup;
            PushCaughtContext(targetFrame, exception, isCleanup);
            if (deletion != null && !targetInsideCleanup)
            {
                if (exception is not TaskDeletionSignal) deletion.Failure = ExceptionDispatchInfo.Capture(exception);
                deletion.CleanupFrame = targetFrame;
                deletion.CleanupDepth = targetFrame.CaughtExceptions.Count;
            }
            targetFrame.Ip = selectedCatchIp;
            return true;
        }

        private static bool TryFindMatchingCatchTarget(
            CallFrame frame,
            ExceptionHandlerFrame handler,
            Exception exception,
            out int catchIp, bool cleanupOnly = false)
        {
            catchIp = -1;
            var code = frame.Module.Code;
            if ((uint)handler.CatchIp < (uint)code.Count &&
                code[handler.CatchIp].Opcode == EnumOpcode.TryCatch)
            {
                for (var index = handler.CatchIp; index < code.Count; index++)
                {
                    var descriptor = code[index];
                    if (descriptor.Opcode != EnumOpcode.TryCatch) break;

                    if (descriptor.Operand1 == AloeCatchDescriptor.Cleanup)
                    {
                        catchIp = descriptor.Operand0;
                        return true;
                    }
                    if (cleanupOnly) continue;
                    Type? exceptionType = null;
                    if (descriptor.Operand1 != 0)
                    {
                        var constantIndex = descriptor.Operand1 - 1;
                        if ((uint)constantIndex >= (uint)frame.Module.Constants.Count ||
                            frame.Module.Constants[constantIndex].Kind != EnumValueKind.String)
                            throw new VmException("TRY_CATCH has an invalid exception type descriptor.");
                        var typeDescriptor = frame.Module.Constants[constantIndex].AsString;
                        if (IsThrownExceptionCatchDescriptor(typeDescriptor, out var declaredTypeName))
                        {
                            if (exception is AloeThrownException thrown && thrown.TypeChain.Contains(declaredTypeName))
                            {
                                catchIp = descriptor.Operand0;
                                return true;
                            }
                            continue;
                        }
                        if (!AloeExceptionTypes.TryResolve(typeDescriptor, out exceptionType))
                            throw new VmException("TRY_CATCH has an invalid exception type descriptor.");
                    }

                    if (exceptionType == null || AloeExceptionTypes.Matches(exceptionType, exception))
                    {
                        catchIp = descriptor.Operand0;
                        return true;
                    }
                }
                return false;
            }

            if (cleanupOnly || handler.ExceptionType != null && !AloeExceptionTypes.Matches(handler.ExceptionType, exception))
                return false;
            catchIp = handler.CatchIp;
            return true;
        }

        private string FormatTrace(CallFrame frame, in Instruction instruction)
        {
            // スタック上位 5 個くらいだけ見る（上が一番右）
            var stackPreview = _valueStack
                .Reverse()         // bottom ... top にする
                .Take(5)
                .Select(v => v.ToString())
                .ToArray();


            var stackText = stackPreview.Length == 0
                ? "(empty)"
                : string.Join(", ", stackPreview);


            return
                $"IP={frame.Ip:0000} " +
                $"OP={instruction.Opcode} " +
                $"O0={instruction.Operand0} " +
                $"O1={instruction.Operand1} " +
                $"| STACK=[{stackText}]";
        }


        /// <summary>
        /// 評価スタックに値をプッシュするヘルパー。
        /// </summary>
        public void Push(AloeValue value)
        {
            _valueStack.Push(value);
        }


        /// <summary>
        /// 評価スタックから 1 つポップするヘルパー。
        /// </summary>
        public AloeValue Pop()
        {
            return _valueStack.Pop();
        }


        /// <summary>
        /// 評価スタックの先頭をポップせず参照するヘルパー。
        /// </summary>
        public AloeValue Peek()
        {
            return _valueStack.Peek();
        }


        // システムコール ID -> 実装
        private readonly Dictionary<EnumSyscall, Action<AloeVm>> _syscalls
            = new Dictionary<EnumSyscall, Action<AloeVm>>();


        /// <summary>
        /// システムコールを登録する。
        /// 例えば id=0 を print、id=1 を readLine など。
        /// </summary>
        public void RegisterSyscall(EnumSyscall id, Action<AloeVm> impl)
        {
            if (impl == null) throw new ArgumentNullException(nameof(impl));
            _syscalls[id] = impl;
        }


        /// <summary>
        /// SyscallCommand から呼び出される内部 API。
        /// </summary>
        public void InvokeSyscall(EnumSyscall syscallId)
        {
            if (syscallId is EnumSyscall.PipeCreate or EnumSyscall.PipeWrite or EnumSyscall.PipeClose or
                EnumSyscall.PipeTryRead or EnumSyscall.PipeBindFilter or EnumSyscall.PipeBindResultFilter)
            {
                lock (_pipeGate)
                    InvokeSyscallCore(syscallId);
                return;
            }

            InvokeSyscallCore(syscallId);
        }

        private void InvokeSyscallCore(EnumSyscall syscallId)
        {
            switch (syscallId)
            {
                case EnumSyscall.TaskAllocate:
                case EnumSyscall.TaskFieldGet:
                case EnumSyscall.TaskFieldSet:
                case EnumSyscall.TaskStart:
                case EnumSyscall.TaskStop:
                case EnumSyscall.TaskDelete:
                case EnumSyscall.TaskRequireLive:
                case EnumSyscall.TaskConstruct:
                case EnumSyscall.TaskInvoke:
                case EnumSyscall.TaskDeleteAndUnwind:
                    lock (_callBufferGate)
                        InvokeTaskSyscall(syscallId);
                    break;
                case EnumSyscall.CaughtExceptionInfo:
                {
                    var frame = CurrentFrame;
                    if (frame == null || frame.CaughtExceptions.Count == 0)
                        throw new VmException("Caught exception information requires an active catch in the current frame.");
                    var exception = frame.CaughtExceptions.Peek().SourceException;
                    var thrown = exception as AloeThrownException;
                    Push(AloeValue.FromStruct(new AloeStructValue("ExceptionInfo", new[]
                    {
                        AloeValue.FromString(thrown?.UserMessage ?? exception.Message),
                        AloeValue.FromString(thrown?.TypeName ?? exception.GetType().Name)
                    })));
                    break;
                }
                case EnumSyscall.ExceptionThrow:
                    ThrowExceptionValue();
                    break;
                case EnumSyscall.StaticStateInit:
                    InitializeStaticState();
                    break;
                case EnumSyscall.StaticFieldGet:
                    GetStaticField();
                    break;
                case EnumSyscall.StaticFieldSet:
                    SetStaticField();
                    break;
                case EnumSyscall.StaticMemberInvoke:
                    InvokeStaticMember();
                    break;
                case EnumSyscall.LogWrite:
                    WriteSourceLog();
                    break;
                case EnumSyscall.ProcessExit:
                    RequestProcessExit();
                    break;
                case EnumSyscall.NumericToInt:
                case EnumSyscall.NumericToFloat:
                case EnumSyscall.NumericToByte:
                case EnumSyscall.NumericToChar:
                case EnumSyscall.NumericToDecimal:
                    Push(AloeNumericConversion.Convert(syscallId, Pop()));
                    break;
                case EnumSyscall.IntegerParse:
                case EnumSyscall.ByteParse:
                case EnumSyscall.FloatParse:
                case EnumSyscall.DecimalParse:
                    Push(AloeNumericParse.Parse(syscallId, Pop())); // decision 0120
                    break;
                case EnumSyscall.LockEnter:
                    EnterLock(_callStack.Peek());
                    break;
                case EnumSyscall.LockExit:
                    ExitLock(_callStack.Peek());
                    break;
                case EnumSyscall.HostCall:
                    InvokeExtern();
                    break;
                case EnumSyscall.InstanceDispatchCall:
                    DispatchInstanceCall();
                    break;
                case EnumSyscall.FunctionValueCall:
                    CallFunctionValue(withOwner: false);
                    break;
                case EnumSyscall.FunctionValueCallWithOwner:
                    CallFunctionValue(withOwner: true);
                    break;
                case EnumSyscall.ErrorHandlerSet:
                    SetReportingErrorHandler();
                    break;
                case EnumSyscall.ExceptionTypeTest:
                    ExceptionTypeTest();
                    break;
                case EnumSyscall.ExceptionCast:
                    ExceptionCast();
                    break;
                case EnumSyscall.ErrorHandlerRethrow:
                {
                    var frame = CurrentFrame;
                    if (frame == null || frame.CaughtExceptions.Count == 0)
                        throw new VmException("Bare throw in an error handler requires the exception passed by the VM.");
                    frame.CaughtExceptions.Peek().Throw();
                    break;
                }
                case EnumSyscall.CaughtExceptionValue:
                    PushCaughtExceptionValue();
                    break;
                case EnumSyscall.ArrayCreate:
                case EnumSyscall.ArrayGet:
                case EnumSyscall.ArraySet:
                case EnumSyscall.ArrayLength:
                    InvokeArraySyscall(syscallId);
                    break;
                case EnumSyscall.ArrayNew:
                    InvokeArrayNew(); // decision 0123
                    break;
                case EnumSyscall.ArrayFill:
                    InvokeArrayFill();
                    break;
                case EnumSyscall.ListAdd:
                case EnumSyscall.ListRemoveAt:
                    InvokeListMutation(syscallId);
                    break;
                case EnumSyscall.SetAdd:
                case EnumSyscall.SetRemove:
                    InvokeSetMutation(syscallId);
                    break;
                case EnumSyscall.SetClear:
                    InvokeSetClear();
                    break;
                case EnumSyscall.SetUnionWith:
                case EnumSyscall.SetIntersectWith:
                case EnumSyscall.SetExceptWith:
                    InvokeSetAlgebra(syscallId);
                    break;
                case EnumSyscall.MapCreate:
                case EnumSyscall.MapGet:
                case EnumSyscall.MapSet:
                case EnumSyscall.MapRemove:
                case EnumSyscall.MapContainsKey:
                case EnumSyscall.MapCount:
                case EnumSyscall.MapKeyAt:
                    InvokeMapSyscall(syscallId);
                    break;
                case EnumSyscall.SetContains:
                    InvokeSetContains();
                    break;
                case EnumSyscall.ObjectCast:
                case EnumSyscall.ObjectTryCast:
                    InvokeObjectCast(syscallId);
                    break;
                  case EnumSyscall.PrimitiveCast:
                  case EnumSyscall.PrimitiveTryCast:
                      InvokePrimitiveCast(syscallId);
                      break;
                  case EnumSyscall.PrimitiveBox:
                      InvokePrimitiveBox();
                      break;
                  case EnumSyscall.PrimitiveUnbox:
                      InvokeConsumingUnbox();
                      break;
                  case EnumSyscall.ReferenceRequireLive:
                      {
                          var reference = Pop();
                          RequireLiveReference(reference);
                          Push(reference);
                          break;
                      }
                  case EnumSyscall.ReferenceInvalid:
                      Push(AloeValue.Null);
                      break;
                  case EnumSyscall.ReferenceArrayInvalidate:
                  case EnumSyscall.ReferenceFieldInvalidate:
                  case EnumSyscall.ReferenceFieldGet:
                      InvokeReferenceSlot(syscallId);
                      break;
                case EnumSyscall.TypeNameText:
                    PushTypeNameText();
                    break;
                case EnumSyscall.ArrayToObject: // decision 0104: the array reference already is an object here
                    Pop();
                    break;

                case EnumSyscall.Print:
                    {
                        // スタックトップを取り出して、そのまま ToString() して出力
                        var v = Pop();
                        lock (_outputGate)
                            OutputWriter?.Invoke(v.ToString());
                        break;
                    }

                case EnumSyscall.GCRequire:
                    RequireGc();
                    break;

                case EnumSyscall.GCFinish:
                    FinishGc();
                    break;

                case EnumSyscall.Tick:
                    Tick();
                    break;

                case EnumSyscall.GCSetDebug:
                    {
                        var value = Pop();
                        if (!value.IsBool)
                            throw new VmException($"GC.debug expects bool; found {value.Kind}.");
                        SetGcDebug(value.AsBool);
                        break;
                    }

                case EnumSyscall.InterfacePropertyDispatch:
                    InvokeInterfacePropertyDispatch();
                    break;
                case EnumSyscall.RuntimeConstant:
                    {
                        var nameValue = Pop();
                        if (!nameValue.IsString)
                            throw new VmException("RuntimeConstant expects a constant name string.");
                        Push(GetRuntimeConstant(nameValue.AsString));
                        break;
                    }

                case EnumSyscall.GCGetDebug:
                    Push(AloeValue.FromBool(GarbageCollector.DebugEnabled));
                    break;

                case EnumSyscall.ObjectAllocate:
                    {
                        var fieldCountValue = Pop();
                        var typeNameValue = Pop();
                        if (!fieldCountValue.IsInt || fieldCountValue.AsInt < 0 || fieldCountValue.AsInt > int.MaxValue)
                            throw new VmException("Object allocation expects a non-negative int field count.");
                        if (!typeNameValue.IsString)
                            throw new VmException($"Object allocation expects a class type name string; found {typeNameValue.Kind}.");

                        var fieldCount = (int)fieldCountValue.AsInt;
                        var typeName = typeNameValue.AsString;
                        var objectId = Heap.Allocate(ReadOnlySpan<byte>.Empty, fieldCount: fieldCount, typeName: typeName);
                        Push(AloeValue.FromObject(objectId));
                        if (GarbageCollector.DebugEnabled)
                            TraceWriter?.Invoke($"[GC] Allocate: object={objectId}, type={typeName}, fields={fieldCount}, bytes={Heap.GetEntry(objectId).AllocatedBytes}.");
                        break;
                    }

                case EnumSyscall.ObjectFieldGet:
                    {
                        var fieldIndexValue = Pop();
                        var objectValue = Pop();
                        if (!fieldIndexValue.IsInt || fieldIndexValue.AsInt < 0 || fieldIndexValue.AsInt > int.MaxValue)
                            throw new VmException("Object field read expects a non-negative int field index.");
                        if (!objectValue.IsObject)
                            throw new VmException($"Object field read expects an object; found {objectValue.Kind}.");

                        var fieldIndex = (int)fieldIndexValue.AsInt;
                        var fieldValue = Heap.GetField(objectValue.AsObjectId, fieldIndex);
                        Push(fieldValue);
                        break;
                    }

                case EnumSyscall.ObjectFieldSet:
                    {
                        var value = Pop();
                        var fieldIndexValue = Pop();
                        var objectValue = Pop();
                        if (!fieldIndexValue.IsInt || fieldIndexValue.AsInt < 0 || fieldIndexValue.AsInt > int.MaxValue)
                            throw new VmException("Object field write expects a non-negative int field index.");
                        if (!objectValue.IsObject)
                            throw new VmException($"Object field write expects an object; found {objectValue.Kind}.");

                        var fieldIndex = (int)fieldIndexValue.AsInt;
                        Heap.SetField(objectValue.AsObjectId, fieldIndex, value);
                        break;
                    }

                case EnumSyscall.InstancePropertyGet:
                    {
                        var functionIndexValue = Pop();
                        var target = Pop();
                        if (!functionIndexValue.IsInt || functionIndexValue.AsInt < 0 || functionIndexValue.AsInt >= _module.Functions.Count)
                            throw new VmException("Property getter expects a valid function index.");
                        if (!target.IsObject)
                            throw new VmException($"Property getter expects an object target; found {target.Kind}.");

                        InvokeInstanceFunctionSynchronously(
                            target.AsObjectId,
                            (int)functionIndexValue.AsInt,
                            Array.Empty<AloeValue>(),
                            committedQuery: true);
                        break;
                    }

                case EnumSyscall.PipeCreate:
                    {
                        var capacityValue = Pop();
                        var typeNameValue = Pop();
                        if (!typeNameValue.IsString)
                            throw new VmException($"PipeCreate expects a pipe type name string; found {typeNameValue.Kind}.");
                        if (!capacityValue.IsInt)
                            throw new VmException($"PipeCreate expects an int capacity; found {capacityValue.Kind}.");
                        var typeName = typeNameValue.AsString;
                        if (!IsSupportedPipeTypeName(typeName))
                            throw new VmException($"Unsupported pipe type '{typeName}'.");

                        int? capacity;
                        if (capacityValue.AsInt == -1)
                        {
                            capacity = null;
                        }
                        else
                        {
                            if (capacityValue.AsInt <= 0 || capacityValue.AsInt > int.MaxValue)
                                throw new VmException("Pipe capacity must be a positive int.");
                            capacity = (int)capacityValue.AsInt;
                        }

                        var objectId = Heap.Allocate(ReadOnlySpan<byte>.Empty, fieldCount: 0, typeName: typeName);
                        _pipes[objectId] = new PipeState(typeName, capacity);
                        Push(AloeValue.FromObject(objectId));
                        break;
                    }

                case EnumSyscall.PipeWrite:
                    {
                        var value = Pop();
                        var pipeValue = Peek();
                        var pipe = GetPipe(pipeValue);
                        value = StampResultFailure(value, pipeValue.AsObjectId);
                        if (pipe.IsClosed)
                            throw new VmException("Cannot write to a closed pipe.");
                        if (!MatchesPipeElement(pipe.TypeName, value))
                            throw new VmException($"Value {value.Kind} does not match {pipe.TypeName}.");

                        if (pipe.IsFull)
                        {
                            if (_synchronousCallDepth > 0 || !ReferenceEquals(CurrentThreadState, _mainThreadState))
                                throw new VmException(
                                    "Pipe write would block inside a synchronous instance call or VMThread Pool worker " +
                                    "(property getter or tick()); blocking pipe operations are not allowed there.");

                            Push(value); // preserve [pipe, value] so the same syscall can retry after resume
                            if (_runningContext == null)
                                throw new VmException("Pipe write cannot suspend outside scheduler execution.");

                            WaitForPipeWrite(pipeValue.AsObjectId, pipe, _runningContext);
                            _contextSuspendRequested = true;
                            _suspendCurrentInstruction = true;
                            break;
                        }

                        Pop(); // pipe handle
                        pipe.Values.Enqueue(value);
                        SchedulePipeFilters(pipeValue.AsObjectId, pipe);
                        WakeOnePipeReader(pipeValue.AsObjectId, pipe);
                        break;
                    }

                case EnumSyscall.PipeClose:
                    {
                        var pipeValue = Pop();
                        var pipeId = pipeValue.AsObjectId;
                        var pipe = GetPipe(pipeValue);
                        if (!pipe.IsClosed)
                            pipe.IsClosed = true;
                        WakeAllPipeWriters(pipeId, pipe);
                        WakeAllPipeReaders(pipeId, pipe);
                        SchedulePipeFilters(pipeId, pipe);
                        break;
                    }

                case EnumSyscall.PipeTryRead:
                    {
                        var pipeValue = Peek();
                        var pipe = GetPipe(pipeValue);
                        var unwrap = IsResultUnwrapRead(pipeValue.AsObjectId);
                        if (unwrap && !ForwardResultFailures(pipeValue.AsObjectId, pipe))
                            break; // suspended until the filter output has room
                        if (pipe.Values.Count > 0)
                        {
                            Pop();
                            var read = pipe.Values.Dequeue();
                            Push(unwrap ? read.AsStruct.GetField(1) : read);
                            Push(AloeValue.FromBool(true));
                            WakeOnePipeWriter(pipeValue.AsObjectId, pipe);
                        }
                        else if (!pipe.IsClosed && _synchronousCallDepth > 0)
                        {
                            throw new VmException(
                                "Pipe read would block inside a synchronous instance call (property getter or tick()); " +
                                "blocking pipe operations are not allowed there.");
                        }
                        else if (!pipe.IsClosed && !ReferenceEquals(CurrentThreadState, _mainThreadState))
                        {
                            throw new VmException(
                                "Pipe read would block inside a synchronous instance call or VMThread Pool worker " +
                                "(property getter or tick()); blocking pipe operations are not allowed there.");
                        }
                        else if (!pipe.IsClosed && _runningContext != null)
                        {
                            WaitForPipeRead(pipeValue.AsObjectId, pipe, _runningContext);
                            _contextSuspendRequested = true;
                            _suspendCurrentInstruction = true;
                        }
                        else
                        {
                            Pop();
                            Push(AloeValue.Null);
                            Push(AloeValue.FromBool(false));
                        }
                        break;
                    }

                case EnumSyscall.PipeBindResultFilter:
                    BindResultFilter();
                    break;

                case EnumSyscall.PipeBindFilter:
                    {
                        var functionIndexValue = Pop();
                        if (!functionIndexValue.IsInt || functionIndexValue.AsInt < -52 || functionIndexValue.AsInt >= _module.Functions.Count)
                            throw new VmException("PipeBindFilter expects a valid filter function index.");
                        string? stringArgument = null;
                        byte[]? aesKey = null;
                        if (IsAesFilter((int)functionIndexValue.AsInt))
                            aesKey = ReadAesKey(Pop(), (int)functionIndexValue.AsInt);
                        if (functionIndexValue.AsInt is -7 or -8 or -9 or -10 or -30 or -34 or -35 or -43 or -44 or -51 or -52)
                        {
                            var argumentValue = Pop();
                            if (!argumentValue.IsString)
                                throw new VmException("Parameterized string filters require a string argument.");
                            stringArgument = argumentValue.AsString;
                        }
                        var outputValue = Pop();
                        var inputValue = Pop();
                        var input = GetPipe(inputValue);
                        var output = GetPipe(outputValue);
                        JsonFilterSchema? jsonSchema = null;
                        SortFilterSchema? sortSchema = null;
                        OptionSortSchema? optionSortSchema = null;
                        ConditionalStageSchema? conditionalSchema = null;
                        ConditionNode? stageExpression = null;
                        if (functionIndexValue.AsInt is -15 or -16)
                        {
                            if (input.TypeName != "pipe<byte>" || output.TypeName != "pipe<string>")
                                throw new VmException("The bin2hex/base64encode standard filters require pipe<byte> input and pipe<string> output.");
                        }
                        else if (functionIndexValue.AsInt == -17)
                        {
                            if (input.TypeName != "pipe<string>" || output.TypeName != "pipe<byte>")
                                throw new VmException("The base64decode standard filter requires pipe<string> input and pipe<byte> output.");
                        }
                        else if (functionIndexValue.AsInt == -18)
                        {
                            if (input.TypeName != "pipe<byte>" || output.TypeName != "pipe<string>")
                                throw new VmException("The utf8 standard filter requires pipe<byte> input and pipe<string> output.");
                        }
                        else if (functionIndexValue.AsInt == -21)
                        {
                            if (input.TypeName != "pipe<byte>" || output.TypeName != "pipe<byte>")
                                throw new VmException("The sha256 standard filter requires pipe<byte> input and output.");
                        }
                        else if (functionIndexValue.AsInt == -24)
                        {
                            if (input.TypeName != "pipe<byte>" || output.TypeName != "pipe<byte>")
                                throw new VmException("The sha1 standard filter requires pipe<byte> input and output.");
                        }
                        else if (functionIndexValue.AsInt == -27)
                        {
                            if (input.TypeName != "pipe<string[]>" || output.TypeName != "pipe<string>")
                                throw new VmException("The csvenode standard filter requires pipe<string[]> input and pipe<string> output.");
                        }
                        else if (functionIndexValue.AsInt == -28)
                        {
                            if (input.TypeName != "pipe<string>" || output.TypeName != "pipe<string[]>")
                                throw new VmException("The csvdecode standard filter requires pipe<string> input and pipe<string[]> output.");
                        }
                        else if (functionIndexValue.AsInt == -29)
                        {
                            if (input.TypeName != "pipe<string>" || output.TypeName != "pipe<map<string/string>>")
                                throw new VmException("The parse_str standard filter requires pipe<string> input and pipe<map<string/string>> output.");
                        }
                        else if (functionIndexValue.AsInt == -30)
                        {
                            if (input.TypeName != "pipe<decimal>" || output.TypeName != "pipe<string>")
                                throw new VmException("The number_format standard filter requires pipe<decimal> input and pipe<string> output.");
                        }
                        else if (functionIndexValue.AsInt == -32)
                        {
                            if (stringArgument != null || input.TypeName != "pipe<int>" || output.TypeName != "pipe<int>")
                                throw new VmException("The sort standard filter requires pipe<int> input and output and accepts no argument.");
                        }
                        else if (functionIndexValue.AsInt == -35)
                        {
                            if (stringArgument == null)
                                throw new VmException("The keyed sort standard filter requires a field schema.");
                            sortSchema = ParseSortFilterSchema(stringArgument);
                            var expectedPipe = $"pipe<{sortSchema.TypeName}>";
                            if (input.TypeName != expectedPipe || output.TypeName != expectedPipe)
                                throw new VmException("The keyed sort standard filter requires matching struct pipes.");
                        }
                        else if (functionIndexValue.AsInt == -44)
                        {
                            if (stringArgument == null || input.TypeName != output.TypeName)
                                throw new VmException("The conditional stage requires a schema and matching input/output pipes.");
                            conditionalSchema = ParseConditionalStageSchema(stringArgument);
                        }
                        else if (functionIndexValue.AsInt is -51 or -52)
                        {
                            if (stringArgument == null || functionIndexValue.AsInt == -51 && input.TypeName != output.TypeName)
                                throw new VmException(functionIndexValue.AsInt == -51
                                    ? "The while stage requires a schema and matching input/output pipes."
                                    : "The map stage requires a schema.");
                            stageExpression = ParsePipelineStageSchema(stringArgument, functionIndexValue.AsInt == -51 ? "cond" : "expr");
                        }
                        else if (functionIndexValue.AsInt == -43)
                        {
                            if (stringArgument == null)
                                throw new VmException("The option sort standard filter requires an element/order schema.");
                            optionSortSchema = ParseOptionSortSchema(stringArgument);
                            var expectedPipe = $"pipe<{optionSortSchema.Element}>";
                            if (input.TypeName != expectedPipe || output.TypeName != expectedPipe)
                                throw new VmException($"The {optionSortSchema.Element} sort standard filter requires {expectedPipe} input and output.");
                        }
                        else if (functionIndexValue.AsInt == -36)
                        {
                            if (stringArgument != null || input.TypeName != "pipe<string>" || output.TypeName != "pipe<string>")
                                throw new VmException("The string sort standard filter requires pipe<string> input and output and accepts no argument.");
                        }
                        else if (functionIndexValue.AsInt == -37)
                        {
                            if (stringArgument != null || input.TypeName != "pipe<string>" || output.TypeName != "pipe<string>")
                                throw new VmException("The string shuffle standard filter requires pipe<string> input and output and accepts no argument.");
                        }
                        else if (functionIndexValue.AsInt == -38)
                        {
                            if (stringArgument != null || input.TypeName != "pipe<byte>" || output.TypeName != "pipe<byte>")
                                throw new VmException("The byte sort standard filter requires pipe<byte> input and output and accepts no argument.");
                        }
                        else if (functionIndexValue.AsInt == -40)
                        {
                            if (stringArgument != null || input.TypeName != "pipe<bool>" || output.TypeName != "pipe<bool>")
                                throw new VmException("The bool sort standard filter requires pipe<bool> input and output and accepts no argument.");
                        }
                        else if (functionIndexValue.AsInt == -41)
                        {
                            if (stringArgument != null || input.TypeName != "pipe<bool>" || output.TypeName != "pipe<bool>")
                                throw new VmException("The bool shuffle standard filter requires pipe<bool> input and output and accepts no argument.");
                        }
                        else if (functionIndexValue.AsInt == -39)
                        {
                            if (stringArgument != null || input.TypeName != "pipe<byte>" || output.TypeName != "pipe<byte>")
                                throw new VmException("The byte shuffle standard filter requires pipe<byte> input and output and accepts no argument.");
                        }
                        else if (functionIndexValue.AsInt == -33)
                        {
                            if (input.TypeName != "pipe<int>" || output.TypeName != "pipe<int>")
                                throw new VmException("The shuffle standard filter requires pipe<int> input and output.");
                        }
                        else if (functionIndexValue.AsInt == -34)
                        {
                            if (stringArgument == null || input.TypeName != "pipe<string>")
                                throw new VmException("The json standard filter requires a valid struct schema, pipe<string> input and matching struct output.");
                            jsonSchema = ParseJsonFilterSchema(stringArgument);
                            if (output.TypeName != $"pipe<{jsonSchema.TypeName}>")
                                throw new VmException("The json standard filter requires a valid struct schema, pipe<string> input and matching struct output.");
                        }
                        else if (functionIndexValue.AsInt == -31)
                        {
                            if (input.TypeName != "pipe<byte>" || output.TypeName != "pipe<byte>")
                                throw new VmException("The md4 standard filter requires pipe<byte> input and output.");
                        }
                        else if (IsArchiveFilter((int)functionIndexValue.AsInt))
                        {
                            if (input.TypeName != "pipe<byte>" || output.TypeName != "pipe<byte>")
                                throw new VmException($"The {ArchiveFilterName((int)functionIndexValue.AsInt)} standard filter requires pipe<byte> input and output.");
                        }
                        else if (IsAesFilter((int)functionIndexValue.AsInt))
                        {
                            if (input.TypeName != "pipe<byte>" || output.TypeName != "pipe<byte>")
                            {
                                System.Security.Cryptography.CryptographicOperations.ZeroMemory(aesKey);
                                throw new VmException($"The {AesFilterName((int)functionIndexValue.AsInt)} standard filter requires pipe<byte> input and output.");
                            }
                        }
                        else if (functionIndexValue.AsInt == -42)
                        {
                            if (input.TypeName != "pipe<byte>" || output.TypeName != "pipe<byte>")
                                throw new VmException("The crc32 standard filter requires pipe<byte> input and output.");
                        }
                        else if ((functionIndexValue.AsInt is >= -20 and <= -1 or -22 or -23 or -25 or -26) &&
                            (input.TypeName != "pipe<string>" || output.TypeName != "pipe<string>"))
                            throw new VmException("Standard string filters require pipe<string> input and output.");
                        input.Filters.Add(new FilterBinding((int)functionIndexValue.AsInt, outputValue.AsObjectId, stringArgument, jsonSchema, sortSchema) { OptionSortSchema = optionSortSchema, ConditionalSchema = conditionalSchema, StageExpression = stageExpression, Key = aesKey });
                        if (input.IsClosed || input.Values.Count > 0)
                            SchedulePipeFilters(inputValue.AsObjectId, input);
                        break;
                    }


                // 将来拡張:
                // case EnumSyscall.WriteStderr:
                //     ...
                //     break;


                default:
                    lock (_hostCallGate)
                    {
                        if (_syscalls.TryGetValue(syscallId, out var registered))
                        {
                            registered(this);
                            break;
                        }
                        if (_hostSyscalls.TryInvoke(syscallId, this, AllowedHostCapabilities))
                            break;
                    }
                    throw new VmException($"Unknown syscall id: {syscallId}");
            }
        }




        private void WaitForPipeWrite(long pipeId, PipeState pipe, VmExecutionContext context)
        {
            if (context.WaitingWritePipeId == pipeId) return;
            context.WaitingWritePipeId = pipeId;
            pipe.WaitingWriters.Enqueue(context);
        }

        private void WaitForPipeRead(long pipeId, PipeState pipe, VmExecutionContext context)
        {
            if (context.WaitingReadPipeId == pipeId) return;
            context.WaitingReadPipeId = pipeId;
            pipe.WaitingReaders.Enqueue(context);
        }

        private void WakeOnePipeWriter(long pipeId, PipeState pipe)
        {
            while (pipe.WaitingWriters.Count > 0)
            {
                var context = pipe.WaitingWriters.Dequeue();
                if (context.IsCompleted || context.WaitingWritePipeId != pipeId) continue;
                context.WaitingWritePipeId = null;
                EnqueueContext(context);
                break;
            }
        }

        private void WakeAllPipeWriters(long pipeId, PipeState pipe)
        {
            while (pipe.WaitingWriters.Count > 0)
                WakeOnePipeWriter(pipeId, pipe);
        }

        private void WakeOnePipeReader(long pipeId, PipeState pipe)
        {
            while (pipe.WaitingReaders.Count > 0)
            {
                var context = pipe.WaitingReaders.Dequeue();
                if (context.IsCompleted || context.WaitingReadPipeId != pipeId) continue;
                context.WaitingReadPipeId = null;
                EnqueueContext(context);
                break;
            }
        }

        private void WakeAllPipeReaders(long pipeId, PipeState pipe)
        {
            while (pipe.WaitingReaders.Count > 0)
                WakeOnePipeReader(pipeId, pipe);
        }

        private void EnqueueContext(VmExecutionContext context)
        {
            if (context.IsCompleted || context.IsScheduled || ReferenceEquals(context, _runningContext)) return;
            context.IsScheduled = true;
            _readyContexts.Enqueue(context);
        }

        private void SchedulePipeFilters(long inputPipeId, PipeState input)
        {
            foreach (var binding in input.Filters)
            {
                var context = binding.Task;
                if (context == null)
                {
                    context = new VmExecutionContext(inputPipeId, binding);
                    binding.Task = context;
                    _allContexts.Add(context);
                }
                // A filter blocked on a different pipe must not run until woken.
                if (context.WaitingWritePipeId == null && context.WaitingReadPipeId == null)
                    EnqueueContext(context);
            }
        }

        private void RunContextQuantum(VmExecutionContext context)
        {
            if (!_callStack.IsEmpty || _valueStack.Count != 0)
                throw new VmException("Scheduler encountered a nonempty shared VM stack.");
            if (context.Binding?.IsBuiltinFilter == true)
            {
                _runningContext = context;
                _contextSuspendRequested = false;
                try
                {
                    RunStringTransformFilterQuantum(context);
                }
                finally
                {
                    _runningContext = null;
                }
                if (!context.IsCompleted && !_contextSuspendRequested)
                    EnqueueContext(context);
                _contextSuspendRequested = false;
                return;
            }
            if (context.PendingTerminalValue != null)
            {
                CompleteResultFilterFailure(context);
                return;
            }
            if (!context.Started)
            {
                StartFilterContextFrame(context);
                context.Started = true;
            }
            else RestoreContext(context);

            _runningContext = context;
            _contextSuspendRequested = false;
            Exception? resultFailure = null;
            try
            {
                int remaining = InstructionQuantum;
                try
                {
                    using var fastState = EnterFastThreadState();
                    while (!_haltRequested && !_contextSuspendRequested && !_callStack.IsEmpty && remaining > 0)
                        remaining -= ExecuteInstructions(remaining);
                }
                catch (Exception exception) when (context.Binding?.Result != null && exception is not TaskDeletionSignal)
                {
                    // Decision 0068: an exception leaving a Result filter's bound becomes one Err on its output.
                    resultFailure = exception;
                    _callStack.Clear();
                    _valueStack.Clear();
                }

                if (_callStack.IsEmpty || _haltRequested)
                {
                    context.IsCompleted = true;
                    if (context.IsMain)
                    {
                        context.SuspendedValuesTopFirst.Clear();
                        while (_valueStack.Count > 0) context.SuspendedValuesTopFirst.Add(_valueStack.Pop());
                    }
                    else _valueStack.Clear();
                }
                else
                {
                    SaveContext(context);
                }
            }
            finally
            {
                _runningContext = null;
                _suspendCurrentInstruction = false;
            }
            if (resultFailure != null)
            {
                _contextSuspendRequested = false;
                context.IsCompleted = false;
                BeginResultFilterFailure(context, resultFailure);
                return;
            }
            if (!context.IsCompleted && !_contextSuspendRequested)
                EnqueueContext(context);
            _contextSuspendRequested = false;
        }

        private void RunStringTransformFilterQuantum(VmExecutionContext context)
        {
            if (context.Binding!.FunctionIndex == -34)
            {
                RunJsonFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex is -33 or -37 or -39 or -41)
            {
                RunShuffleFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex is -32 or -35 or -36 or -38 or -40 or -43)
            {
                RunSortFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -30)
            {
                RunNumberFormatFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -6)
            {
                RunLineSplitFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -10)
            {
                RunJoinFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -27)
            {
                RunCsvEncodeFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -28)
            {
                RunCsvDecodeFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -29)
            {
                RunParseStrFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex is -15 or -16)
            {
                RunByteAggregateToStringFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -17)
            {
                RunBase64DecodeFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -18)
            {
                RunUtf8DecodeFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -21)
            {
                RunSha256FilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -24)
            {
                RunSha1FilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -31)
            {
                RunMd4FilterQuantum(context);
                return;
            }
            if (IsArchiveFilter(context.Binding!.FunctionIndex))
            {
                RunArchiveFilterQuantum(context);
                return;
            }
            if (IsAesFilter(context.Binding!.FunctionIndex))
            {
                RunAesFilterQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -44)
            {
                RunConditionalStageQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex is -51 or -52)
            {
                RunPipelineStageQuantum(context);
                return;
            }
            if (context.Binding!.FunctionIndex == -42)
            {
                RunCrc32FilterQuantum(context);
                return;
            }

            var input = _pipes[context.InputPipeId];
            var outputId = context.Binding!.OutputPipeId;
            var output = _pipes[outputId];

            if (input.Values.Count == 0)
            {
                if (!input.IsClosed)
                {
                    WaitForPipeRead(context.InputPipeId, input, context);
                    _contextSuspendRequested = true;
                    return;
                }

                output.IsClosed = true;
                WakeAllPipeWriters(outputId, output);
                WakeAllPipeReaders(outputId, output);
                SchedulePipeFilters(outputId, output);
                context.IsCompleted = true;
                return;
            }

            if (output.IsClosed)
                throw new VmException("Cannot write to a closed pipe.");
            if (output.IsFull)
            {
                WaitForPipeWrite(outputId, output, context);
                _contextSuspendRequested = true;
                return;
            }

            var value = input.Values.Dequeue();
            if (!value.IsString)
                throw new VmException("The standard string filter expects string values.");
            if (context.Binding!.FunctionIndex is -7 or -8 or -9)
            {
                var argument = context.Binding!.StringArgument ?? throw new VmException("Missing string-filter argument.");
                var index = value.AsString.IndexOf(argument, StringComparison.Ordinal);
                var matches = context.Binding!.FunctionIndex switch
                {
                    -7 => value.AsString.StartsWith(argument, StringComparison.Ordinal),
                    -8 => index >= 0,
                    -9 => index >= 0,
                    _ => false
                };
                if (matches)
                {
                    var result = context.Binding!.FunctionIndex == -9
                        ? value.AsString[index..]
                        : value.AsString;
                    output.Values.Enqueue(AloeValue.FromString(result));
                    WakeOnePipeReader(outputId, output);
                }
                WakeOnePipeWriter(context.InputPipeId, input);
                SchedulePipeFilters(outputId, output);
                return;
            }
            var converted = ApplyStringFilter(context.Binding!.FunctionIndex, value.AsString);
            output.Values.Enqueue(AloeValue.FromString(converted));
            WakeOnePipeWriter(context.InputPipeId, input);
            WakeOnePipeReader(outputId, output);
            SchedulePipeFilters(outputId, output);
        }

        private static string ApplyStringFilter(int functionIndex, string value)
            => functionIndex switch
            {
                -1 => value.ToLowerInvariant(),
                -2 => value.ToUpperInvariant(),
                -3 => value.TrimStart(),
                -4 => value.TrimEnd(),
                -5 => value.Trim(),
                -11 or -12 or -13 => ConvertCaseStyle(value, functionIndex),
                -14 => Regex.Escape(value),
                -19 => UrlEncodeComponent(value),
                -20 => UrlDecodeComponent(value),
                -22 => HtmlEscapeText(value),
                -23 => HtmlUnescapeCanonicalText(value),
                -25 => WebUtility.HtmlDecode(value),
                -26 => StripHtmlTags(value),
                _ => throw new VmException("Unknown standard string filter.")
            };

        private void RunCsvEncodeFilterQuantum(VmExecutionContext context)
        {
            var input = _pipes[context.InputPipeId];
            var outputId = context.Binding!.OutputPipeId;
            var output = _pipes[outputId];
            if (input.Values.Count == 0)
            {
                if (!input.IsClosed)
                {
                    WaitForPipeRead(context.InputPipeId, input, context);
                    _contextSuspendRequested = true;
                    return;
                }
                output.IsClosed = true;
                WakeAllPipeWriters(outputId, output);
                WakeAllPipeReaders(outputId, output);
                SchedulePipeFilters(outputId, output);
                context.IsCompleted = true;
                return;
            }
            if (output.IsClosed) throw new VmException("Cannot write to a closed pipe.");
            if (output.IsFull)
            {
                WaitForPipeWrite(outputId, output, context);
                _contextSuspendRequested = true;
                return;
            }

            var row = input.Values.Dequeue();
            if (!row.IsObject || !Heap.ContainsObject(row.AsObjectId) ||
                Heap.GetEntry(row.AsObjectId).TypeName != "string[]")
                throw new VmException("The csvenode standard filter expects a string[] value.");
            var entry = Heap.GetEntry(row.AsObjectId);
            var fields = new string[entry.FieldCount];
            for (var i = 0; i < fields.Length; i++)
            {
                var field = entry.GetCurrentField(i);
                if (!field.IsString) throw new VmException("The csvenode standard filter expects string[] elements.");
                fields[i] = field.AsString;
            }
            output.Values.Enqueue(AloeValue.FromString(EncodeCsvRecord(fields)));
            WakeOnePipeWriter(context.InputPipeId, input);
            WakeOnePipeReader(outputId, output);
            SchedulePipeFilters(outputId, output);
        }

        private static string EncodeCsvRecord(IReadOnlyList<string> fields)
        {
            if (fields.Count == 0) return string.Empty;
            var output = new StringBuilder();
            for (var i = 0; i < fields.Count; i++)
            {
                if (i > 0) output.Append(',');
                var field = fields[i];
                if (fields.Count == 1 && field.Length == 0)
                {
                    output.Append("\"\"");
                    continue;
                }
                if (field.IndexOfAny([',', '"', '\r', '\n']) < 0)
                {
                    output.Append(field);
                    continue;
                }
                output.Append('"');
                foreach (var character in field)
                {
                    if (character == '"') output.Append("\"\"");
                    else output.Append(character);
                }
                output.Append('"');
            }
            return output.ToString();
        }

        private void RunCsvDecodeFilterQuantum(VmExecutionContext context)
        {
            var input = _pipes[context.InputPipeId];
            var outputId = context.Binding!.OutputPipeId;
            var output = _pipes[outputId];
            if (input.Values.Count == 0)
            {
                if (!input.IsClosed)
                {
                    WaitForPipeRead(context.InputPipeId, input, context);
                    _contextSuspendRequested = true;
                    return;
                }
                output.IsClosed = true;
                WakeAllPipeWriters(outputId, output);
                WakeAllPipeReaders(outputId, output);
                SchedulePipeFilters(outputId, output);
                context.IsCompleted = true;
                return;
            }
            if (output.IsClosed) throw new VmException("Cannot write to a closed pipe.");
            if (output.IsFull)
            {
                WaitForPipeWrite(outputId, output, context);
                _contextSuspendRequested = true;
                return;
            }

            var value = input.Values.Peek();
            if (!value.IsString) throw new VmException("The csvdecode standard filter expects string values.");
            var fields = DecodeCsvRecord(value.AsString);
            var handle = Heap.Allocate(ReadOnlySpan<byte>.Empty, fieldCount: fields.Count, typeName: "string[]");
            for (var i = 0; i < fields.Count; i++) Heap.SetField(handle, i, AloeValue.FromString(fields[i]));
            input.Values.Dequeue();
            output.Values.Enqueue(AloeValue.FromObject(handle));
            WakeOnePipeWriter(context.InputPipeId, input);
            WakeOnePipeReader(outputId, output);
            SchedulePipeFilters(outputId, output);
        }

        private static List<string> DecodeCsvRecord(string record)
        {
            var fields = new List<string>();
            if (record.Length == 0) return fields;
            var field = new StringBuilder();
            var position = 0;
            while (true)
            {
                if (position < record.Length && record[position] == '"')
                {
                    position++;
                    var closed = false;
                    while (position < record.Length)
                    {
                        var character = record[position++];
                        if (character != '"')
                        {
                            field.Append(character);
                            continue;
                        }
                        if (position < record.Length && record[position] == '"')
                        {
                            field.Append('"');
                            position++;
                            continue;
                        }
                        closed = true;
                        break;
                    }
                    if (!closed) throw new VmException("The csvdecode standard filter received an unterminated quoted field.");
                    if (position < record.Length && record[position] != ',')
                        throw new VmException("The csvdecode standard filter received characters after a quoted field.");
                }
                else
                {
                    while (position < record.Length && record[position] != ',')
                    {
                        var character = record[position++];
                        if (character is '"' or '\r' or '\n')
                            throw new VmException("The csvdecode standard filter received an invalid unquoted field.");
                        field.Append(character);
                    }
                }
                fields.Add(field.ToString());
                field.Clear();
                if (position == record.Length) break;
                position++; // comma
                if (position == record.Length)
                {
                    fields.Add(string.Empty);
                    break;
                }
            }
            return fields;
        }

        private void RunJoinFilterQuantum(VmExecutionContext context)
        {
            var input = _pipes[context.InputPipeId];
            var outputId = context.Binding!.OutputPipeId;
            var output = _pipes[outputId];

            if (input.Values.Count > 0)
            {
                var value = input.Values.Dequeue();
                if (!value.IsString)
                    throw new VmException("The join standard filter expects string values.");
                if (context.HasJoinedString)
                    context.JoinedStrings.Append(context.Binding!.StringArgument ?? throw new VmException("Missing join separator."));
                context.JoinedStrings.Append(value.AsString);
                context.HasJoinedString = true;
                WakeOnePipeWriter(context.InputPipeId, input);
                return;
            }

            if (!input.IsClosed)
            {
                WaitForPipeRead(context.InputPipeId, input, context);
                _contextSuspendRequested = true;
                return;
            }

            if (!context.JoinOutputEmitted)
            {
                if (output.IsClosed)
                    throw new VmException("Cannot write to a closed pipe.");
                if (output.IsFull)
                {
                    WaitForPipeWrite(outputId, output, context);
                    _contextSuspendRequested = true;
                    return;
                }
                output.Values.Enqueue(AloeValue.FromString(context.JoinedStrings.ToString()));
                context.JoinOutputEmitted = true;
                WakeOnePipeReader(outputId, output);
                SchedulePipeFilters(outputId, output);
                return;
            }

            output.IsClosed = true;
            WakeAllPipeWriters(outputId, output);
            WakeAllPipeReaders(outputId, output);
            SchedulePipeFilters(outputId, output);
            context.IsCompleted = true;
        }

        private void RunByteAggregateToStringFilterQuantum(VmExecutionContext context)
        {
            var input = _pipes[context.InputPipeId];
            var outputId = context.Binding!.OutputPipeId;
            var output = _pipes[outputId];
            if (input.Values.Count > 0)
            {
                var value = input.Values.Dequeue();
                if (!value.IsByte)
                throw new VmException("The bin2hex/base64encode standard filters expect byte values.");
                context.JoinedBytes.Add(value.AsByte);
                WakeOnePipeWriter(context.InputPipeId, input);
                return;
            }

            if (!input.IsClosed)
            {
                WaitForPipeRead(context.InputPipeId, input, context);
                _contextSuspendRequested = true;
                return;
            }

            if (!context.ByteAggregateOutputEmitted)
            {
                if (output.IsClosed)
                    throw new VmException("Cannot write to a closed pipe.");
                if (output.IsFull)
                {
                    WaitForPipeWrite(outputId, output, context);
                    _contextSuspendRequested = true;
                    return;
                }
                var bytes = context.JoinedBytes.ToArray();
                var result = context.Binding!.FunctionIndex == -15
                    ? Convert.ToHexString(bytes)
                    : Convert.ToBase64String(bytes);
                output.Values.Enqueue(AloeValue.FromString(result));
                context.ByteAggregateOutputEmitted = true;
                WakeOnePipeReader(outputId, output);
                SchedulePipeFilters(outputId, output);
                return;
            }

            output.IsClosed = true;
            WakeAllPipeWriters(outputId, output);
            WakeAllPipeReaders(outputId, output);
            SchedulePipeFilters(outputId, output);
            context.IsCompleted = true;
        }

        private void RunBase64DecodeFilterQuantum(VmExecutionContext context)
        {
            var input = _pipes[context.InputPipeId];
            var outputId = context.Binding!.OutputPipeId;
            var output = _pipes[outputId];

            if (context.DecodedBytes == null)
            {
                if (input.Values.Count > 0)
                {
                    var value = input.Values.Dequeue();
                    if (!value.IsString)
                        throw new VmException("The base64decode standard filter expects string values.");
                    context.JoinedStrings.Append(value.AsString);
                    WakeOnePipeWriter(context.InputPipeId, input);
                    return;
                }

                if (!input.IsClosed)
                {
                    WaitForPipeRead(context.InputPipeId, input, context);
                    _contextSuspendRequested = true;
                    return;
                }

                try
                {
                    context.DecodedBytes = Convert.FromBase64String(context.JoinedStrings.ToString());
                }
                catch (FormatException ex)
                {
                    throw new VmException("The base64decode standard filter received invalid Base64 data.", ex);
                }
            }

            if (context.DecodedByteIndex < context.DecodedBytes.Length)
            {
                if (output.IsClosed)
                    throw new VmException("Cannot write to a closed pipe.");
                if (output.IsFull)
                {
                    WaitForPipeWrite(outputId, output, context);
                    _contextSuspendRequested = true;
                    return;
                }
                output.Values.Enqueue(AloeValue.FromByte(context.DecodedBytes[context.DecodedByteIndex++]));
                WakeOnePipeReader(outputId, output);
                SchedulePipeFilters(outputId, output);
                return;
            }

            output.IsClosed = true;
            WakeAllPipeWriters(outputId, output);
            WakeAllPipeReaders(outputId, output);
            SchedulePipeFilters(outputId, output);
            context.IsCompleted = true;
        }

        private void RunUtf8DecodeFilterQuantum(VmExecutionContext context)
        {
            var input = _pipes[context.InputPipeId];
            var outputId = context.Binding!.OutputPipeId;
            var output = _pipes[outputId];

            if (context.DecodedText == null)
            {
                if (input.Values.Count > 0)
                {
                    var value = input.Values.Dequeue();
                    if (!value.IsByte)
                        throw new VmException("The utf8 standard filter expects byte values.");
                    context.JoinedBytes.Add(value.AsByte);
                    WakeOnePipeWriter(context.InputPipeId, input);
                    return;
                }

                if (!input.IsClosed)
                {
                    WaitForPipeRead(context.InputPipeId, input, context);
                    _contextSuspendRequested = true;
                    return;
                }

                try
                {
                    context.DecodedText = new UTF8Encoding(false, true).GetString(context.JoinedBytes.ToArray());
                }
                catch (DecoderFallbackException ex)
                {
                    throw new VmException("The utf8 standard filter received invalid UTF-8 data.", ex);
                }
            }

            if (!context.Utf8OutputEmitted)
            {
                if (output.IsClosed)
                    throw new VmException("Cannot write to a closed pipe.");
                if (output.IsFull)
                {
                    WaitForPipeWrite(outputId, output, context);
                    _contextSuspendRequested = true;
                    return;
                }
                output.Values.Enqueue(AloeValue.FromString(context.DecodedText));
                context.Utf8OutputEmitted = true;
                WakeOnePipeReader(outputId, output);
                SchedulePipeFilters(outputId, output);
                return;
            }

            output.IsClosed = true;
            WakeAllPipeWriters(outputId, output);
            WakeAllPipeReaders(outputId, output);
            SchedulePipeFilters(outputId, output);
            context.IsCompleted = true;
        }

        private void RunSha256FilterQuantum(VmExecutionContext context)
        {
            RunStreamingHashFilterQuantum(context, HashAlgorithmName.SHA256, "sha256");
        }

        private void RunSha1FilterQuantum(VmExecutionContext context)
        {
            RunStreamingHashFilterQuantum(context, HashAlgorithmName.SHA1, "sha1");
        }

        private void RunStreamingHashFilterQuantum(VmExecutionContext context, HashAlgorithmName algorithm, string filterName)
        {
            var input = _pipes[context.InputPipeId];
            var outputId = context.Binding!.OutputPipeId;
            var output = _pipes[outputId];

            if (context.HashResult == null)
            {
                while (context.HashInputCount < context.HashInputBuffer.Length && input.Values.Count > 0)
                {
                    var value = input.Values.Dequeue();
                    if (!value.IsByte)
                        throw new VmException($"The {filterName} standard filter expects byte values.");
                    context.StreamingHash ??= IncrementalHash.CreateHash(algorithm);
                    context.HashInputBuffer[context.HashInputCount++] = value.AsByte;
                    WakeOnePipeWriter(context.InputPipeId, input);
                }

                if (context.HashInputCount == context.HashInputBuffer.Length)
                {
                    context.StreamingHash!.AppendData(context.HashInputBuffer, 0, context.HashInputCount);
                    context.HashInputCount = 0;
                    return;
                }

                if (!input.IsClosed)
                {
                    WaitForPipeRead(context.InputPipeId, input, context);
                    _contextSuspendRequested = true;
                    return;
                }

                context.StreamingHash ??= IncrementalHash.CreateHash(algorithm);
                if (context.HashInputCount > 0)
                {
                    context.StreamingHash.AppendData(context.HashInputBuffer, 0, context.HashInputCount);
                    context.HashInputCount = 0;
                }
                context.HashResult = context.StreamingHash.GetHashAndReset();
                context.StreamingHash.Dispose();
                context.StreamingHash = null;
            }

            if (context.HashResultIndex < context.HashResult.Length)
            {
                if (output.IsClosed)
                    throw new VmException("Cannot write to a closed pipe.");
                if (output.IsFull)
                {
                    WaitForPipeWrite(outputId, output, context);
                    _contextSuspendRequested = true;
                    return;
                }
                output.Values.Enqueue(AloeValue.FromByte(context.HashResult[context.HashResultIndex++]));
                WakeOnePipeReader(outputId, output);
                SchedulePipeFilters(outputId, output);
                return;
            }

            output.IsClosed = true;
            WakeAllPipeWriters(outputId, output);
            WakeAllPipeReaders(outputId, output);
            SchedulePipeFilters(outputId, output);
            context.IsCompleted = true;
        }

        private static string UrlEncodeComponent(string value)
        {
            byte[] bytes;
            try
            {
                bytes = new UTF8Encoding(false, true).GetBytes(value);
            }
            catch (EncoderFallbackException ex)
            {
                throw new VmException("The urlencode standard filter received invalid UTF-16 text.", ex);
            }

            const string hex = "0123456789ABCDEF";
            var encoded = new StringBuilder(bytes.Length);
            foreach (var b in bytes)
            {
                if (b >= (byte)'A' && b <= (byte)'Z' || b >= (byte)'a' && b <= (byte)'z' ||
                    b >= (byte)'0' && b <= (byte)'9' || b == (byte)'-' || b == (byte)'.' ||
                    b == (byte)'_' || b == (byte)'~')
                {
                    encoded.Append((char)b);
                }
                else
                {
                    encoded.Append('%').Append(hex[b >> 4]).Append(hex[b & 0x0F]);
                }
            }
            return encoded.ToString();
        }

        private static string UrlDecodeComponent(string value)
        {
            byte[] source;
            try
            {
                source = new UTF8Encoding(false, true).GetBytes(value);
            }
            catch (EncoderFallbackException ex)
            {
                throw new VmException("The urldecode standard filter received invalid UTF-16 text.", ex);
            }

            var decoded = new List<byte>(source.Length);
            for (var i = 0; i < source.Length; i++)
            {
                if (source[i] != (byte)'%')
                {
                    decoded.Add(source[i]);
                    continue;
                }

                if (i + 2 >= source.Length || !TryHex(source[i + 1], out var high) || !TryHex(source[i + 2], out var low))
                    throw new VmException("The urldecode standard filter received a malformed percent escape.");
                decoded.Add((byte)((high << 4) | low));
                i += 2;
            }

            try
            {
                return new UTF8Encoding(false, true).GetString(decoded.ToArray());
            }
            catch (DecoderFallbackException ex)
            {
                throw new VmException("The urldecode standard filter decoded invalid UTF-8 data.", ex);
            }

            static bool TryHex(byte value, out int digit)
            {
                if (value is >= (byte)'0' and <= (byte)'9') digit = value - (byte)'0';
                else if (value is >= (byte)'A' and <= (byte)'F') digit = value - (byte)'A' + 10;
                else if (value is >= (byte)'a' and <= (byte)'f') digit = value - (byte)'a' + 10;
                else { digit = 0; return false; }
                return true;
            }
        }

        private static string HtmlEscapeText(string value)
        {
            var escaped = new StringBuilder(value.Length);
            foreach (var ch in value)
                escaped.Append(ch switch
                {
                    '&' => "&amp;",
                    '<' => "&lt;",
                    '>' => "&gt;",
                    '"' => "&quot;",
                    '\'' => "&#39;",
                    _ => ch.ToString()
                });
            return escaped.ToString();
        }

        private static string StripHtmlTags(string value)
        {
            var output = new StringBuilder(value.Length);
            for (var position = 0; position < value.Length; position++)
            {
                if (value[position] != '<' || !TryFindHtmlMarkupEnd(value, position, out var end))
                {
                    output.Append(value[position]);
                    continue;
                }
                position = end;
            }
            return output.ToString();
        }

        private static bool TryFindHtmlMarkupEnd(string value, int start, out int end)
        {
            end = start;
            if (value.AsSpan(start).StartsWith("<!--", StringComparison.Ordinal))
            {
                var commentEnd = value.IndexOf("-->", start + 4, StringComparison.Ordinal);
                if (commentEnd < 0) return false;
                end = commentEnd + 2;
                return true;
            }

            var position = start + 1;
            if (position >= value.Length) return false;
            if (value[position] == '/') position++;
            else if (value[position] is '!' or '?')
            {
                position++;
                if (position >= value.Length || char.IsWhiteSpace(value[position]) || value[position] == '>') return false;
                return TryFindMarkupDelimiter(value, position, out end);
            }
            else if (!IsHtmlTagNameStart(value[position])) return false;

            if (position >= value.Length || !IsHtmlTagNameStart(value[position])) return false;
            position++;
            while (position < value.Length && IsHtmlTagNamePart(value[position])) position++;
            if (position < value.Length && !char.IsWhiteSpace(value[position]) && value[position] is not ('/' or '>'))
                return false;

            char quote = '\0';
            for (; position < value.Length; position++)
            {
                var current = value[position];
                if (quote != '\0')
                {
                    if (current == quote) quote = '\0';
                }
                else if (current is '\'' or '"') quote = current;
                else if (current == '>')
                {
                    end = position;
                    return true;
                }
            }
            return false;
        }

        private static bool TryFindMarkupDelimiter(string value, int position, out int end)
        {
            char quote = '\0';
            for (; position < value.Length; position++)
            {
                var current = value[position];
                if (quote != '\0')
                {
                    if (current == quote) quote = '\0';
                }
                else if (current is '\'' or '"') quote = current;
                else if (current == '>')
                {
                    end = position;
                    return true;
                }
            }
            end = 0;
            return false;
        }

        private static bool IsHtmlTagNameStart(char value)
            => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

        private static bool IsHtmlTagNamePart(char value)
            => IsHtmlTagNameStart(value) || value is >= '0' and <= '9' or '-' or '_' or ':' or '.';

        private static string HtmlUnescapeCanonicalText(string value)
            => value.Replace("&quot;", "\"", StringComparison.Ordinal)
                .Replace("&#39;", "'", StringComparison.Ordinal)
                .Replace("&gt;", ">", StringComparison.Ordinal)
                .Replace("&lt;", "<", StringComparison.Ordinal)
                .Replace("&amp;", "&", StringComparison.Ordinal);

        private static string ConvertCaseStyle(string value, int functionIndex)
        {
            var words = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return string.Empty;
            if (functionIndex == -13)
                return string.Join("_", words.Select(word => word.ToLowerInvariant()));
            if (functionIndex == -11)
                return words[0].ToLowerInvariant() + string.Concat(words.Skip(1).Select(ToTitleWord));
            if (functionIndex == -12)
                return string.Concat(words.Select(ToTitleWord));
            throw new VmException("Unknown case-style standard filter.");

            static string ToTitleWord(string word)
            {
                var lower = word.ToLowerInvariant();
                return lower[..1].ToUpperInvariant() + lower[1..];
            }
        }

        private void RunLineSplitFilterQuantum(VmExecutionContext context)
        {
            var input = _pipes[context.InputPipeId];
            var outputId = context.Binding!.OutputPipeId;
            var output = _pipes[outputId];

            if (context.PendingLines.Count == 0)
            {
                if (input.Values.Count > 0)
                {
                    var chunk = input.Values.Dequeue();
                    if (!chunk.IsString)
                        throw new VmException("The lineSplit standard filter expects string values.");
                    foreach (var character in chunk.AsString)
                    {
                        if (character == '\n')
                        {
                            var line = context.LineBuffer.ToString();
                            if (line.EndsWith('\r')) line = line[..^1];
                            context.PendingLines.Enqueue(line);
                            context.LineBuffer.Clear();
                        }
                        else context.LineBuffer.Append(character);
                    }
                    WakeOnePipeWriter(context.InputPipeId, input);
                }
                else if (input.IsClosed)
                {
                    if (context.LineBuffer.Length > 0)
                    {
                        context.PendingLines.Enqueue(context.LineBuffer.ToString());
                        context.LineBuffer.Clear();
                    }
                    else
                    {
                        output.IsClosed = true;
                        WakeAllPipeWriters(outputId, output);
                        WakeAllPipeReaders(outputId, output);
                        SchedulePipeFilters(outputId, output);
                        context.IsCompleted = true;
                        return;
                    }
                }
                else
                {
                    WaitForPipeRead(context.InputPipeId, input, context);
                    _contextSuspendRequested = true;
                    return;
                }
            }

            if (context.PendingLines.Count == 0)
            {
                if (input.Values.Count == 0 && !input.IsClosed)
                {
                    WaitForPipeRead(context.InputPipeId, input, context);
                    _contextSuspendRequested = true;
                }
                return;
            }
            if (output.IsClosed)
                throw new VmException("Cannot write to a closed pipe.");
            if (output.IsFull)
            {
                WaitForPipeWrite(outputId, output, context);
                _contextSuspendRequested = true;
                return;
            }

            output.Values.Enqueue(AloeValue.FromString(context.PendingLines.Dequeue()));
            WakeOnePipeReader(outputId, output);
            SchedulePipeFilters(outputId, output);
        }

        private void StartFilterContextFrame(VmExecutionContext context)
        {
            var binding = context.Binding ?? throw new VmException("Missing filter binding.");
            var functionIndex = binding.FunctionIndex;
            if ((uint)functionIndex >= (uint)_module.Functions.Count)
                throw new VmException($"Filter function index is out of range: {functionIndex}.");
            var function = _module.Functions[functionIndex];
            if (function.ParameterCount != 2)
                throw new VmException($"Filter function '{function.Name}' must have exactly two parameters.");
            var locals = new AloeValue[Math.Max(function.LocalCount, function.ParameterCount)];
            locals[0] = AloeValue.FromObject(context.InputPipeId);
            locals[1] = AloeValue.FromObject(binding.OutputPipeId);
            _callStack.Push(new CallFrame(module: _module, function: function, ip: function.EntryIp, locals: locals));
        }

        private void SaveContext(VmExecutionContext context)
        {
            context.SuspendedFramesTopFirst.Clear();
            while (!_callStack.IsEmpty) context.SuspendedFramesTopFirst.Add(_callStack.Pop());
            context.SuspendedValuesTopFirst.Clear();
            while (_valueStack.Count > 0) context.SuspendedValuesTopFirst.Add(_valueStack.Pop());
        }

        private void RestoreContext(VmExecutionContext context)
        {
            for (int i = context.SuspendedValuesTopFirst.Count - 1; i >= 0; i--)
                _valueStack.Push(context.SuspendedValuesTopFirst[i]);
            for (int i = context.SuspendedFramesTopFirst.Count - 1; i >= 0; i--)
                _callStack.Push(context.SuspendedFramesTopFirst[i]);
            context.SuspendedValuesTopFirst.Clear();
            context.SuspendedFramesTopFirst.Clear();
        }

        private PipeState GetPipe(AloeValue value)
        {
            if (!value.IsObject)
                throw new VmException($"Pipe operation expects a pipe handle; found {value.Kind}.");
            if (!_pipes.TryGetValue(value.AsObjectId, out var pipe))
                throw new VmException($"Object {value.AsObjectId} is not an active pipe.");
            return pipe;
        }

        private static bool IsSupportedPipeTypeName(string typeName)
            => typeName is "pipe<int>" or "pipe<decimal>" or "pipe<char>" or "pipe<float>" or "pipe<byte>" or "pipe<string>" or "pipe<bool>" or "pipe<string[]>" or "pipe<map<string/string>>" ||
                typeName.StartsWith("pipe<", StringComparison.Ordinal) && typeName.EndsWith('>') && typeName.Length > 6;

        private bool MatchesPipeElement(string typeName, AloeValue value)
            => typeName switch
            {
                "pipe<int>" => value.IsInt,
                "pipe<decimal>" => value.IsDecimal,
                "pipe<char>" => value.IsChar,
                "pipe<float>" => value.IsFloat && double.IsFinite(value.AsFloat),
                "pipe<byte>" => value.IsByte,
                "pipe<string>" => value.IsString,
                "pipe<bool>" => value.IsBool,
                "pipe<string[]>" => value.IsObject && Heap.ContainsObject(value.AsObjectId) &&
                    Heap.GetEntry(value.AsObjectId).TypeName == "string[]",
                "pipe<map<string/string>>" => value.IsObject && Heap.ContainsObject(value.AsObjectId) &&
                    Heap.GetEntry(value.AsObjectId).TypeName == "map:string[]|string[]",
                _ when typeName.StartsWith("pipe<", StringComparison.Ordinal) && typeName.EndsWith('>') && typeName.Length > 6 =>
                    value.Kind == Aloe.CommonLib.Constants.EnumValueKind.Struct && value.AsStruct.TypeName == typeName[5..^1],
                _ => false
            };


        /// <summary>
        /// Runs one budgeted GC work step, separate from Aloe tick(). VM stack, frame-local
        /// Object handles, and pending Instance CallBuffer Object handles are refreshed as
        /// Runtime Temporary References before the three GC phases run.
        /// </summary>
        public AloeGcTickResult RunGcTick()
        {
            return RequireGc();
        }

        /// <summary>
        /// Implements Aloe GC.require(): refresh roots and perform one normal budgeted
        /// Plan -> Sweep/Move -> FreeBlock GC work step.
        /// </summary>
        public AloeGcTickResult RequireGc()
        {
            EnsureGcAllowedDuringTick();
            RefreshRuntimeTemporaryRoots();
            GarbageCollector.LogWriter = TraceWriter;
            return GarbageCollector.RunTick();
        }


        /// <summary>Current value of the built-in GC.debug public static property.</summary>
        public bool GcDebugEnabled => GarbageCollector.DebugEnabled;

        /// <summary>Enable or disable GC diagnostic logging without changing VM instruction tracing.</summary>
        public void SetGcDebug(bool enabled)
        {
            if (enabled)
                _diagnosticsRequestedDuringRun = true;

            lock (_hostCallGate)
                GarbageCollector.DebugEnabled = enabled;
            GarbageCollector.LogWriter = TraceWriter;
            lock (_outputGate)
                TraceWriter?.Invoke(enabled ? "[GC] Debug enabled." : "[GC] Debug disabled.");
        }

        private void EnsureGcAllowedDuringTick()
        {
            lock (_callBufferGate)
            {
                if (_tickCoordinatorActive)
                    throw new VmException("GC cannot run while tick() is draining the VMThread Pool.");
            }
        }

        /// <summary>
        /// Implements Aloe tick() (decision 0088): call run() of each running Task once in source order,
        /// refresh reference state, and free unreachable objects at this safepoint (decision 0087). Field writes
        /// are visible at once; a failed Tick keeps what was written (decision 0088, item 5).
        /// </summary>
        public AloeReferenceGraphUpdateResult Tick()
        {
            lock (_callBufferGate)
            {
                if (_tickCoordinatorActive)
                    throw new VmException("Nested or concurrent tick() execution is not supported.");
                _tickCoordinatorActive = true;
            }

            var wasTickActive = _tickActive;
            _tickActive = true;
            try
            {
                TaskScheduler.Tick();
            }
            catch
            {
                // An exception from run() fails the Tick and propagates to the caller; nothing is rolled back.
                TaskScheduler.RecoverAfterFailure();
                throw;
            }
            finally
            {
                lock (_callBufferGate)
                {
                    _tickActive = wasTickActive;
                    _tickCoordinatorActive = false;
                    Monitor.PulseAll(_callBufferGate);
                }
            }
            var rootCount = RefreshRuntimeTemporaryRoots();
            // Decision 0087: tick() is a safepoint; no other VMThread runs here, so unreachable objects are freed now.
            GarbageCollector.LogWriter = TraceWriter;
            GarbageCollector.ReclaimUnreachable();
            var update = GarbageCollector.ReferenceGraph.Update();

            if (TraceEnabled)
            {
                TraceWriter?.Invoke(
                    $"[TICK] Reference state refreshed: roots={rootCount}, groups={update.GroupCount}, " +
                    $"rebuilt={update.GroupsRebuilt}, fullRebuild={update.FullRebuild}, " +
                    $"analyzedObjects={update.AnalyzedObjectCount}.");
            }

            return update;
        }

        /// <summary>
        /// Decision 0088: resolve a public method by the target's runtime class and enter it like a CALL instruction
        /// (no nested run loop).
        /// </summary>
        private void DispatchInstanceCall()
        {
            var argumentCountValue = Pop();
            var dispatchIndexValue = Pop();
            if (!argumentCountValue.IsInt || argumentCountValue.AsInt < 0 || argumentCountValue.AsInt > int.MaxValue)
                throw new VmException("Instance dispatch expects a non-negative argument count.");
            if (!dispatchIndexValue.IsInt || dispatchIndexValue.AsInt < 0 || dispatchIndexValue.AsInt >= _module.Constants.Count ||
                !_module.Constants[(int)dispatchIndexValue.AsInt].IsString)
                throw new VmException("Instance dispatch expects a dispatch descriptor string constant.");
            var descriptor = _module.Constants[(int)dispatchIndexValue.AsInt].AsString;

            var argumentCount = (int)argumentCountValue.AsInt;
            var arguments = new AloeValue[argumentCount];
            for (var i = argumentCount - 1; i >= 0; i--)
                arguments[i] = Pop();
            var target = Pop();
            if (!target.IsObject)
                throw new VmException($"Instance dispatch expects an object target; found {target.Kind}.");

            var typeName = Heap.GetEntry(target.AsObjectId).TypeName
                ?? throw new VmException("Instance dispatch target has no runtime class type name.");
            var functionIndex = -1;
            foreach (var entry in descriptor.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = entry.LastIndexOf('=');
                if (separator <= 0)
                    throw new VmException("Instance dispatch descriptor is malformed.");
                if (!int.TryParse(entry[(separator + 1)..], out var candidateIndex))
                    throw new VmException("Instance dispatch descriptor is malformed.");
                if (string.Equals(entry[..separator], typeName, StringComparison.Ordinal))
                {
                    functionIndex = candidateIndex;
                    break;
                }
            }
            if ((uint)functionIndex >= (uint)_module.Functions.Count)
                throw new VmException($"No method implementation is registered for runtime type '{typeName}'.");

            var caller = CurrentFrame ?? throw new VmException("Instance dispatch requires an active caller frame.");
            Push(target);
            foreach (var argument in arguments)
                Push(argument);
            var instruction = new Instruction(EnumOpcode.Call, functionIndex);
            new CallCommand().Execute(this, caller, in instruction);
        }

        /// <summary>Decision 0094: the type name of function values on the heap.</summary>
        public const string FunctionValueTypeName = "<function>";
        /// <summary>Decision 0094 part 2: the type name of guarded function values, which take their owner as this.</summary>
        public const string GuardedFunctionValueTypeName = "<guarded-function>";

        private void CallFunctionValue(bool withOwner)
        {
            var argumentCountValue = Pop();
            if (!argumentCountValue.IsInt || argumentCountValue.AsInt < 0 || argumentCountValue.AsInt > int.MaxValue)
                throw new VmException("Function value call expects a non-negative argument count.");
            var argumentCount = (int)argumentCountValue.AsInt;
            var arguments = new AloeValue[argumentCount];
            for (var i = argumentCount - 1; i >= 0; i--)
                arguments[i] = Pop();
            var target = Pop();
            var owner = withOwner ? Pop() : default;
            if (!target.IsObject)
                throw new VmException("Cannot call a null function value.");
            var entry = Heap.GetEntry(target.AsObjectId);
            var guarded = entry.TypeName == GuardedFunctionValueTypeName;
            if (!guarded && entry.TypeName != FunctionValueTypeName || entry.FieldCount < 1)
                throw new VmException("Function value call expects a function value.");
            if (guarded && !withOwner)
                throw new VmException("A guarded function value needs its owner.");
            var ownerCount = guarded ? 1 : 0;
            var indexValue = Heap.GetField(target.AsObjectId, 0);
            if (!indexValue.IsInt || (ulong)indexValue.AsInt >= (ulong)_module.Functions.Count)
                throw new VmException("Function value has an invalid function index.");
            var functionIndex = (int)indexValue.AsInt;
            if (_module.Functions[functionIndex].ParameterCount != ownerCount + entry.FieldCount - 1 + argumentCount)
                throw new VmException("Function value call has the wrong number of arguments.");

            var caller = CurrentFrame ?? throw new VmException("Function value call requires an active caller frame.");
            if (guarded)
                Push(owner);
            // Decision 0099: a captured invalid reference reaches the lambda as an invalid reference, so using it fails
            // with InvalidReferenceException like a direct read (every capture field is written when the value is made).
            for (var field = 1; field < entry.FieldCount; field++)
                Push(Heap.GetField(target.AsObjectId, field, allowUninitialized: true));
            foreach (var argument in arguments)
                Push(argument);
            var instruction = new Instruction(EnumOpcode.Call, functionIndex);
            new CallCommand().Execute(this, caller, in instruction);
        }

        private void InvokeInstanceFunctionSynchronously(
            long targetObjectId,
            int functionIndex,
            IReadOnlyList<AloeValue> arguments,
            bool committedQuery)
        {
            if (!Heap.ObjectTable.ContainsKey(targetObjectId))
                throw new VmException($"Instance call target Object {targetObjectId} no longer exists.");
            if ((uint)functionIndex >= (uint)_module.Functions.Count)
                throw new VmException($"Instance call function index is out of range: {functionIndex}.");

            var caller = CurrentFrame ?? throw new VmException("Synchronous instance call requires an active caller frame.");
            var depthBeforeCall = _callStack.Count;
            // CallCommand advances the caller IP as if a CALL instruction had executed.
            // A host-initiated synchronous call happens inside the caller's current
            // SYSCALL, so the caller IP must be restored; otherwise tick() with N
            // pending calls would skip N instructions.
            var callerIp = caller.Ip;

            Push(AloeValue.FromObject(targetObjectId));
            foreach (var argument in arguments)
                Push(argument);

            if (committedQuery)
                _propertyQueryDepth++;
            _synchronousCallDepth++;

            try
            {
                var instruction = new Instruction(EnumOpcode.Call, functionIndex);
                new CallCommand().Execute(this, caller, in instruction);
                RunUntilCallDepth(depthBeforeCall);
                // Restore only after a normal return. When an accessor exception was dispatched
                // to a catch in the caller (or a lower frame), that frame's IP already points at
                // the handler and must not be overwritten.
                if (_callStack.Count == depthBeforeCall && ReferenceEquals(CurrentFrame, caller) && caller.Ip == callerIp + 1)
                    caller.Ip = callerIp;
            }
            finally
            {
                _synchronousCallDepth--;
                if (committedQuery)
                    _propertyQueryDepth--;
            }
        }


        private int RefreshRuntimeTemporaryRoots()
        {
            var roots = new List<long>();
            roots.AddRange(TaskPool.GetObjectRoots());
            roots.AddRange(TaskScheduler.GetObjectRoots());
            AddTaskParentRoots(roots);

            foreach (var value in _valueStack)
            {
                if (value.IsObject)
                    roots.Add(value.AsObjectId);
            }

            foreach (var frame in _callStack.EnumerateFrames())
            {
                foreach (var value in frame.Locals)
                {
                    if (value.IsObject)
                        roots.Add(value.AsObjectId);
                }
                foreach (var handler in frame.ExceptionHandlers)
                {
                    foreach (var value in handler.ValueStackTopFirst)
                    {
                        if (value.IsObject)
                            roots.Add(value.AsObjectId);
                    }
                }
            }

            foreach (var pipeId in _pipes.Keys)
                roots.Add(pipeId);

            foreach (var pipe in _pipes.Values)
            {
                foreach (var value in pipe.Values)
                {
                    if (value.IsObject)
                        roots.Add(value.AsObjectId);
                }

                foreach (var binding in pipe.Filters)
                    roots.Add(binding.OutputPipeId);
            }

            // Suspended contexts remain GC roots. Main's return value is also
            // retained after main completes, until Run() publishes it externally.
            foreach (var context in _allContexts)
            {
                if (context.IsCompleted && !context.IsMain) continue;
                if (!context.IsMain)
                {
                    roots.Add(context.InputPipeId);
                    if (context.Binding != null) roots.Add(context.Binding.OutputPipeId);
                }
                foreach (var value in context.SuspendedValuesTopFirst)
                    if (value.IsObject) roots.Add(value.AsObjectId);
                foreach (var frame in context.SuspendedFramesTopFirst)
                {
                    foreach (var value in frame.Locals)
                        if (value.IsObject) roots.Add(value.AsObjectId);
                    foreach (var handler in frame.ExceptionHandlers)
                        foreach (var value in handler.ValueStackTopFirst)
                            if (value.IsObject) roots.Add(value.AsObjectId);
                }
            }

            Heap.SetRuntimeTemporaryRoots(roots);
            if (TraceEnabled)
                TraceWriter?.Invoke($"[GC] Runtime roots refreshed: {roots.Count} reference(s).");
            return roots.Count;
        }

        /// <summary>
        /// Implements Aloe GC.finish(): synchronously finish one requested GC cycle.
        /// The normal movement budget is temporarily lifted for this explicit blocking
        /// operation; object liveness rules are unchanged.
        /// </summary>
        public AloeGcTickResult FinishGc()
        {
            EnsureGcAllowedDuringTick();
            // GC.finish() only completes an already requested, unfinished cycle.
            // If GC.require() already completed (or no cycle was requested), this is a no-op.
            if (!GarbageCollector.HasActivePlan)
            {
                if (GarbageCollector.DebugEnabled)
                    TraceWriter?.Invoke("[GC] Finish: no active plan; no-op.");
                return new AloeGcTickResult(0, 0, 0, 0, true);
            }

            var settings = GarbageCollector.Settings;
            var savedObjects = settings.MaxMovedObjectsPerTick;
            var savedBytes = settings.MaxMovedBytesPerTick;

            var swept = 0;
            var moved = 0;
            long movedBytes = 0;
            var freedBanks = 0;

            try
            {
                settings.MaxMovedObjectsPerTick = int.MaxValue;
                settings.MaxMovedBytesPerTick = long.MaxValue;

                AloeGcTickResult result;
                do
                {
                    result = RequireGc();
                    swept += result.SweptObjects;
                    moved += result.MovedObjects;
                    movedBytes += result.MovedBytes;
                    freedBanks += result.FreedBanks;
                }
                while (!result.PlanCompleted);

                return new AloeGcTickResult(swept, moved, movedBytes, freedBanks, true);
            }
            finally
            {
                settings.MaxMovedObjectsPerTick = savedObjects;
                settings.MaxMovedBytesPerTick = savedBytes;
            }
        }

        /// <summary>
        /// バイトコードオペランド（int）から呼びたいとき用のブリッジ。
        /// </summary>
        internal void InvokeSyscall(int id)
        {
            var enumId = (EnumSyscall)id;
            InvokeSyscall(enumId);
        }
    }
}
