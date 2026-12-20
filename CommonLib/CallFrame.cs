using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace Aloe.CommonLib
{
    public enum ControlFrameKind
    {
        Block,
        Loop,
        If,
    }

    /// <summary>Runtime state for one active structured-control label.</summary>
    // Decision 0092 stage 3: a value type, so entering IF/BLOCK/LOOP does not allocate.
    public readonly struct ControlFrame
    {
        public ControlFrame(ControlFrameKind kind, int startIp, int endIp, int elseIp = -1)
        {
            Kind = kind;
            StartIp = startIp;
            EndIp = endIp;
            ElseIp = elseIp;
        }

        public ControlFrameKind Kind { get; }
        public int StartIp { get; }
        public int EndIp { get; }
        public int ElseIp { get; }
    }

    /// <summary>Handler dispatch state for a synchronous exception region.</summary>
    public sealed class ExceptionHandlerFrame
    {
        public ExceptionHandlerFrame(
            int catchIp,
            Type? exceptionType,
            int tryStartIp,
            int tryEndIp,
            int controlDepth,
            IReadOnlyList<AloeValue> valueStackTopFirst,
            int caughtExceptionDepth = 0)
        {
            CatchIp = catchIp;
            ExceptionType = exceptionType;
            TryStartIp = tryStartIp;
            TryEndIp = tryEndIp;
            ControlDepth = controlDepth;
            ValueStackTopFirst = valueStackTopFirst;
            CaughtExceptionDepth = caughtExceptionDepth;
        }

        public int CatchIp { get; }
        public Type? ExceptionType { get; }
        public int TryStartIp { get; }
        public int TryEndIp { get; }
        public int ControlDepth { get; }
        public IReadOnlyList<AloeValue> ValueStackTopFirst { get; }
        /// <summary>Catch contexts enclosing the try when its handler was installed.</summary>
        public int CaughtExceptionDepth { get; }

        /// <summary>Decision 0084: number of locks the frame held when the handler was installed.</summary>
        public int HeldLockDepth { get; init; }
    }

    /// <summary>
    /// 単一関数呼び出しの実行コンテキスト。
    /// - Module       : 実行中モジュール
    /// - Function     : このフレームが対象としている関数
    /// - Ip           : 関数内の現在の命令インデックス
    /// - Locals       : ローカル変数スロット
    /// - ReturnAddress: 呼び出し元に戻る際の再開 IP
    /// </summary>
    public sealed class CallFrame
    {
        /// <summary>このフレームが属するモジュール。</summary>
        public Module Module { get; }

        /// <summary>このフレームが表す関数情報。</summary>
        public FunctionInfo Function { get; }

        /// <summary>
        /// 現在の命令インデックス（Instruction[] の添字）。
        /// 実行ループ側でインクリメント／ジャンプ書き換えを行う。
        /// </summary>
        public int Ip { get; set; }

        /// <summary>ローカル変数スロット。</summary>
        public AloeValue[] Locals { get; }

        /// <summary>Structured control flow のアクティブなラベルスタック。</summary>
        public Stack<ControlFrame> ControlStack { get; } = new();

        // Decision 0102: most calls have no handler, so these stacks are created on first use. GC root enumeration may
        // read a frame from another thread, so the first stack wins.
        /// <summary>Active catch-all handlers in this call frame.</summary>
        public Stack<ExceptionHandlerFrame> ExceptionHandlers => _exceptionHandlers ??
            Interlocked.CompareExchange(ref _exceptionHandlers, new(), null) ?? _exceptionHandlers;
        private Stack<ExceptionHandlerFrame>? _exceptionHandlers;

        /// <summary>Whether a handler is installed; does not create the stack (decision 0102).</summary>
        public bool HasExceptionHandlers => _exceptionHandlers is { Count: > 0 };

        /// <summary>Exceptions currently handled by catch blocks, including outer catches.</summary>
        public Stack<ExceptionDispatchInfo> CaughtExceptions => _caughtExceptions ??
            Interlocked.CompareExchange(ref _caughtExceptions, new(), null) ?? _caughtExceptions;
        private Stack<ExceptionDispatchInfo>? _caughtExceptions;

        /// <summary>Decision 0084: locks acquired by lock statements in this frame, innermost last.</summary>
        public List<AloeValue>? HeldLocks { get; set; }

        /// <summary>ローカル変数の数。</summary>
        public int LocalCount => Locals.Length;

        /// <summary>
        /// 呼び出し元に戻る際に再開する命令インデックス。
        /// -1 は「戻り先なし（エントリポイント）」を意味する。
        /// </summary>
        public int ReturnAddress { get; }

        public CallFrame(
            Module module,
            FunctionInfo function,
            int ip,
            AloeValue[] locals,
            int returnAddress = -1)
        {
            Module = module ?? throw new ArgumentNullException(nameof(module));
            Function = function ?? throw new ArgumentNullException(nameof(function));
            Ip = ip;
            Locals = locals ?? Array.Empty<AloeValue>();
            ReturnAddress = returnAddress;
        }

        /// <summary>ローカル変数の取得。</summary>
        public AloeValue GetLocal(int index)
        {
            if ((uint)index >= (uint)Locals.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(index),
                    $"Local index out of range. index={index}, count={Locals.Length}");
            }

            return Locals[index];
        }

        /// <summary>ローカル変数の設定。</summary>
        public void SetLocal(int index, AloeValue value)
        {
            if ((uint)index >= (uint)Locals.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(index),
                    $"Local index out of range. index={index}, count={Locals.Length}");
            }

            Locals[index] = value;
        }
    }
}
