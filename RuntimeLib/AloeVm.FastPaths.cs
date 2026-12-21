using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.RuntimeLib;

/// <summary>
/// Decision 0102 (CR-2026-12-20-struct-array-field-access-speed): element, struct field and float instructions that the
/// execution loop runs without the command call, one by one or as a fused sequence that still counts as the same
/// number of instructions. Each method either gives exactly the result of the command, or leaves
/// the value stack unchanged and returns false so that the command runs (and reports the error, if any).
/// </summary>
public sealed partial class AloeVm
{
    private static bool TryGetStructField(in AloeValue value, int field, out AloeValue result)
    {
        result = default;
        if (value.Kind != EnumValueKind.Struct) return false;
        var source = value.AsStruct;
        var name = source.TypeName;
        if ((uint)field >= (uint)source.FieldCount || name.Length > 6 && name[6] == '<') return false; // "Result<": decision 0068
        result = source.GetField(field);
        return true;
    }

    internal static bool TrySetStructField(in AloeValue target, int field, in AloeValue value, out AloeValue result)
    {
        result = default;
        if (target.Kind != EnumValueKind.Struct || value.Kind == EnumValueKind.Struct) return false;
        var source = target.AsStruct;
        // A stored field is already a valid struct field kind, so the same kind is valid too.
        if ((uint)field >= (uint)source.FieldCount || source.GetField(field).Kind != value.Kind ||
            value.Kind == EnumValueKind.Int && value.AsInt is < int.MinValue or > int.MaxValue) return false;
        result = AloeValue.FromStruct(source.WithField(field, value));
        return true;
    }

    private static bool TryExecuteStructGet(int field, Stack<AloeValue> values)
    {
        if (!values.TryPeek(out var top) || !TryGetStructField(in top, field, out var result)) return false;
        values.Pop();
        values.Push(result);
        return true;
    }

    private static bool TryExecuteStructSet(int field, Stack<AloeValue> values)
    {
        if (values.Count < 2) return false;
        var value = values.Pop();
        if (TrySetStructField(values.Peek(), field, in value, out var result))
        {
            values.Pop();
            values.Push(result);
            return true;
        }
        values.Push(value);
        return false;
    }

    private bool TryExecuteArrayGet(Stack<AloeValue> values)
    {
        if (values.Count < 2) return false;
        var index = values.Pop();
        if (TryReadElement(values.Peek(), in index, out var element))
        {
            values.Pop();
            values.Push(element);
            return true;
        }
        values.Push(index);
        return false;
    }

    private bool TryExecuteArraySet(VmThreadState state)
    {
        var values = state.ValueStack;
        if (values.Count < 3) return false;
        var value = values.Pop();
        var index = values.Pop();
        if (TryWriteElement(state, values.Peek(), in index, in value))
        {
            values.Pop();
            return true;
        }
        values.Push(index);
        values.Push(value);
        return false;
    }

    private bool TryReadElement(in AloeValue array, in AloeValue index, out AloeValue element)
    {
        if (array.Kind == EnumValueKind.Object && index.Kind == EnumValueKind.Int)
            return Heap.TryReadElement(array.AsObjectId, index.AsInt, out element);
        element = default;
        return false;
    }

    private bool TryWriteElement(VmThreadState state, in AloeValue array, in AloeValue index, in AloeValue value)
        => array.Kind == EnumValueKind.Object && index.Kind == EnumValueKind.Int && state.PropertyQueryDepth == 0 &&
            Heap.TryWriteElement(array.AsObjectId, index.AsInt, in value);

    // Straight sequences that the compiler emits for `items[i].field`, `items[i].field = v` and `a op b`.
    private enum FusedKind : byte
    {
        None,
        /// <summary>LoadLocal A, [ReferenceRequireLive], LoadLocal B, ArrayGet, [StructGet Field], [StoreLocal Store].</summary>
        Element,
        /// <summary>Two Element reads of A[B] (Field, then C), LoadLocal D or PushConst, Mul, Op (Add or Sub), [StoreLocal Store] (decision 0103).</summary>
        ElementMultiplyAdd,
        /// <summary>Element with Field, LoadLocal D or PushConst, Op, [StoreLocal Store] (decision 0103).</summary>
        ElementBinary,
        /// <summary>LoadLocal A, LoadLocal B, Mul, LoadLocal C, LoadLocal D, Mul, Op (Add or Sub), [StoreLocal Store] (decision 0103).</summary>
        ProductSum,
        /// <summary>The 17 (16 without the check) instructions of `A[B].field = D`: they also leave the array in C, the index in E and the new element in Store (decision 0103).</summary>
        ElementFieldSet,
        /// <summary>LoadLocal A, LoadLocal B, StructSet Field, [StoreLocal Store].</summary>
        StructSet,
        /// <summary>LoadLocal A, LoadLocal B, LoadLocal C, ArraySet.</summary>
        ElementSet,
        /// <summary>LoadLocal A, LoadLocal B or PushConst, Op, [StoreLocal Store].</summary>
        Binary,
        /// <summary>LoadLocal B or PushConst, Op, [StoreLocal Store]; the left operand is on the stack.</summary>
        BinaryTop,
        /// <summary>PushConst false, CmpEq, BrIf A: the exit test of a loop.</summary>
        BranchIfFalse,
    }

    /// <summary>What a fused Binary or BinaryTop does with its result besides storing or pushing it (decision 0103).</summary>
    private enum FusedTail : byte
    {
        None,
        /// <summary>Br E after the StoreLocal: the end of a counting loop.</summary>
        Branch,
        /// <summary>PushConst false, CmpEq, BrIf E after a comparison: the exit test of a loop.</summary>
        BranchIfFalse,
        /// <summary>If after a comparison.</summary>
        If,
    }

    private struct FusedInstruction
    {
        public FusedKind Kind;
        public byte Length;
        public FusedTail Tail;
        public EnumOpcode Op;
        public int A;
        public int B;
        public int C;
        public int D;
        public int E;
        public int Field;
        public int Store;
        public bool HasConstant;
        public AloeValue Constant;
    }

    /// <summary>Array copies of a module's code and constants, with the fused sequence that starts at each instruction.</summary>
    private sealed class DecodedModule
    {
        public required Module Module;
        public required Instruction[] Code;
        public required AloeValue[] Constants;
        public required FusedInstruction[] Fused;
    }

    private DecodedModule? _decodedModule;

    private DecodedModule GetDecodedModule()
    {
        var module = _module;
        var decoded = _decodedModule;
        if (decoded != null && ReferenceEquals(decoded.Module, module) &&
            decoded.Code.Length == module.Code.Count && decoded.Constants.Length == module.Constants.Count)
            return decoded;
        var code = module.Code.ToArray();
        var constants = module.Constants.ToArray();
        var fused = new FusedInstruction[code.Length];
        for (var ip = 0; ip < code.Length; ip++) fused[ip] = FindFusedSequence(code, constants, ip);
        return _decodedModule = new DecodedModule { Module = module, Code = code, Constants = constants, Fused = fused };
    }

    private static FusedInstruction FindFusedSequence(Instruction[] code, AloeValue[] constants, int ip)
    {
        bool Is(int at, EnumOpcode opcode) => at < code.Length && code[at].Opcode == opcode;
        bool IsSyscall(int at, EnumSyscall id) => Is(at, EnumOpcode.Syscall) && code[at].Operand0 == (int)id;
        bool IsConstant(int at) => Is(at, EnumOpcode.PushConst) && (uint)code[at].Operand0 < (uint)constants.Length;
        bool IsBinary(int at) => at < code.Length && code[at].Opcode is EnumOpcode.Add or EnumOpcode.Sub or EnumOpcode.Mul or
            EnumOpcode.Div or EnumOpcode.CmpEq or EnumOpcode.CmpNe or EnumOpcode.CmpLt or EnumOpcode.CmpLe or
            EnumOpcode.CmpGt or EnumOpcode.CmpGe;

        var result = new FusedInstruction { Store = -1, Field = -1 };
        int end;
        if (TryFindElementFieldSet(ref result)) return result;
        if (IsFalse(ip) && Is(ip + 1, EnumOpcode.CmpEq) && Is(ip + 2, EnumOpcode.BrIf))
        {
            result.Kind = FusedKind.BranchIfFalse;
            result.A = code[ip + 2].Operand0;
            result.Length = 3;
            return result;
        }
        if ((Is(ip, EnumOpcode.LoadLocal) || IsConstant(ip)) && IsBinary(ip + 1))
        {
            result.Kind = FusedKind.BinaryTop;
            SetRight(ref result, ip);
            result.Op = code[ip + 1].Opcode;
            end = ip + 2;
        }
        else if (!Is(ip, EnumOpcode.LoadLocal))
            return default;
        else if ((Is(ip + 1, EnumOpcode.LoadLocal) || IsConstant(ip + 1)) && IsBinary(ip + 2))
        {
            result.Kind = FusedKind.Binary;
            result.A = code[ip].Operand0;
            SetRight(ref result, ip + 1);
            result.Op = code[ip + 2].Opcode;
            end = ip + 3;
            if (result.Op == EnumOpcode.Mul && !result.HasConstant && Is(end, EnumOpcode.LoadLocal) && Is(end + 1, EnumOpcode.LoadLocal) &&
                Is(end + 2, EnumOpcode.Mul) && (Is(end + 3, EnumOpcode.Add) || Is(end + 3, EnumOpcode.Sub)))
            {
                result.Kind = FusedKind.ProductSum;
                result.C = code[end].Operand0;
                result.D = code[end + 1].Operand0;
                result.Op = code[end + 3].Opcode;
                end += 4;
            }
        }
        else if (Is(ip + 1, EnumOpcode.LoadLocal) && Is(ip + 2, EnumOpcode.StructSet))
        {
            result.Kind = FusedKind.StructSet;
            result.A = code[ip].Operand0;
            result.B = code[ip + 1].Operand0;
            result.Field = code[ip + 2].Operand0;
            end = ip + 3;
        }
        else if (Is(ip + 1, EnumOpcode.LoadLocal) && Is(ip + 2, EnumOpcode.LoadLocal) && IsSyscall(ip + 3, EnumSyscall.ArraySet))
        {
            result.Kind = FusedKind.ElementSet;
            result.A = code[ip].Operand0;
            result.B = code[ip + 1].Operand0;
            result.C = code[ip + 2].Operand0;
            result.Length = 4;
            return result;
        }
        else
        {
            var index = IsSyscall(ip + 1, EnumSyscall.ReferenceRequireLive) ? ip + 2 : ip + 1;
            if (!Is(index, EnumOpcode.LoadLocal) || !IsSyscall(index + 1, EnumSyscall.ArrayGet)) return default;
            result.Kind = FusedKind.Element;
            result.A = code[ip].Operand0;
            result.B = code[index].Operand0;
            end = index + 2;
            if (Is(end, EnumOpcode.StructGet) && code[end].Operand0 >= 0)
            {
                result.Field = code[end++].Operand0;
                TryExtendToMultiplyAdd(ref result, ref end);
                if (result.Kind == FusedKind.Element && (Is(end, EnumOpcode.LoadLocal) || IsConstant(end)) && IsBinary(end + 1))
                {
                    result.Kind = FusedKind.ElementBinary;
                    SetFactor(ref result, end);
                    result.Op = code[end + 1].Opcode;
                    end += 2;
                }
            }
        }
        if (Is(end, EnumOpcode.StoreLocal) && code[end].Operand0 >= 0) result.Store = code[end++].Operand0;
        FindTail(ref result, ref end);
        result.Length = (byte)(end - ip);
        return result;

        // items[i].f = v, where v is a local or a constant. The compiler keeps the array, the index and the element in its own locals.
        bool TryFindElementFieldSet(ref FusedInstruction target)
        {
            if (!Is(ip, EnumOpcode.LoadLocal)) return false;
            var at = IsSyscall(ip + 1, EnumSyscall.ReferenceRequireLive) ? ip + 2 : ip + 1;
            if (!Is(at, EnumOpcode.LoadLocal) || !Is(at + 1, EnumOpcode.StoreLocal) || !Is(at + 2, EnumOpcode.StoreLocal)) return false;
            int a = code[ip].Operand0, b = code[at].Operand0, index = code[at + 1].Operand0, array = code[at + 2].Operand0;
            bool Loads(int position, int slot) => Is(position, EnumOpcode.LoadLocal) && code[position].Operand0 == slot;
            if (!Loads(at + 3, array) || !Loads(at + 4, index) || !IsSyscall(at + 5, EnumSyscall.ArrayGet) || !Is(at + 6, EnumOpcode.StoreLocal)) return false;
            var element = code[at + 6].Operand0;
            if (!Loads(at + 7, element) || !Is(at + 8, EnumOpcode.LoadLocal) && !IsConstant(at + 8) || !Is(at + 9, EnumOpcode.StructSet) ||
                !Is(at + 10, EnumOpcode.StoreLocal) || code[at + 10].Operand0 != element ||
                !Loads(at + 11, array) || !Loads(at + 12, index) || !Loads(at + 13, element) || !IsSyscall(at + 14, EnumSyscall.ArraySet)) return false;
            var constant = code[at + 8].Opcode == EnumOpcode.PushConst;
            var value = constant ? -1 : code[at + 8].Operand0;
            // The three locals must be the compiler's own: the sequence writes them before it reads the value.
            if (element < 0 || array < 0 || index < 0 || element == array || element == index || array == index ||
                a == index || value == element || value == array || value == index) return false;
            target.Kind = FusedKind.ElementFieldSet;
            target.A = a;
            target.B = b;
            target.C = array;
            target.E = index;
            target.Store = element;
            target.Field = code[at + 9].Operand0;
            target.HasConstant = constant;
            if (constant) target.Constant = constants[code[at + 8].Operand0];
            else target.D = value;
            target.Length = (byte)(at + 15 - ip);
            return true;
        }

        // items[i].f + items[i].g * k, with the same items and i in both reads.
        void TryExtendToMultiplyAdd(ref FusedInstruction target, ref int next)
        {
            var at = next;
            if (!Is(at, EnumOpcode.LoadLocal) || code[at].Operand0 != target.A) return;
            at += IsSyscall(at + 1, EnumSyscall.ReferenceRequireLive) ? 2 : 1;
            if (!Is(at, EnumOpcode.LoadLocal) || code[at].Operand0 != target.B || !IsSyscall(at + 1, EnumSyscall.ArrayGet) ||
                !Is(at + 2, EnumOpcode.StructGet) || code[at + 2].Operand0 < 0) return;
            var factor = at + 3;
            if (!Is(factor, EnumOpcode.LoadLocal) && !IsConstant(factor) || !Is(factor + 1, EnumOpcode.Mul) ||
                !Is(factor + 2, EnumOpcode.Add) && !Is(factor + 2, EnumOpcode.Sub)) return;
            target.Kind = FusedKind.ElementMultiplyAdd;
            target.C = code[at + 2].Operand0;
            SetFactor(ref target, factor);
            target.Op = code[factor + 2].Opcode;
            next = factor + 3;
        }

        void SetFactor(ref FusedInstruction target, int at)
        {
            target.HasConstant = code[at].Opcode == EnumOpcode.PushConst;
            if (target.HasConstant) target.Constant = constants[code[at].Operand0];
            else target.D = code[at].Operand0;
        }

        bool IsFalse(int at) => IsConstant(at) && constants[code[at].Operand0] is { Kind: EnumValueKind.Bool, AsBool: false };

        void FindTail(ref FusedInstruction target, ref int next)
        {
            if (target.Kind is not (FusedKind.Binary or FusedKind.BinaryTop)) return;
            if (target.Store >= 0)
            {
                if (!Is(next, EnumOpcode.Br)) return;
                target.Tail = FusedTail.Branch;
                target.E = code[next++].Operand0;
            }
            else if (target.Op is EnumOpcode.Add or EnumOpcode.Sub or EnumOpcode.Mul or EnumOpcode.Div) return;
            else if (Is(next, EnumOpcode.If))
            {
                target.Tail = FusedTail.If;
                next++;
            }
            else if (IsFalse(next) && Is(next + 1, EnumOpcode.CmpEq) && Is(next + 2, EnumOpcode.BrIf))
            {
                target.Tail = FusedTail.BranchIfFalse;
                target.E = code[next + 2].Operand0;
                next += 3;
            }
        }

        void SetRight(ref FusedInstruction target, int at)
        {
            target.HasConstant = code[at].Opcode == EnumOpcode.PushConst;
            if (target.HasConstant) target.Constant = constants[code[at].Operand0];
            else target.B = code[at].Operand0;
        }
    }

    /// <summary>
    /// Runs one fused sequence and moves the IP past it, or returns false with nothing changed; the instructions then
    /// run one by one, so an error is reported at its own instruction with the stack it expects.
    /// </summary>
    private bool TryExecuteFused(in FusedInstruction fused, VmThreadState state, CallFrame frame, int ip)
    {
        var locals = frame.Locals;
        var values = state.ValueStack;
        if (fused.Kind == FusedKind.BranchIfFalse)
        {
            if ((uint)fused.A >= (uint)frame.ControlStack.Count || !values.TryPeek(out var condition) ||
                condition.Kind != EnumValueKind.Bool) return false;
            values.Pop();
            frame.Ip = ip + fused.Length;
            if (!condition.AsBool) Branch(frame, fused.A);
            return true;
        }
        if (fused.Store >= locals.Length ||
            fused.Tail is FusedTail.Branch or FusedTail.BranchIfFalse && (uint)fused.E >= (uint)frame.ControlStack.Count) return false;
        AloeValue result;
        switch (fused.Kind)
        {
            case FusedKind.Element:
                if ((uint)fused.A >= (uint)locals.Length || (uint)fused.B >= (uint)locals.Length ||
                    !TryReadElement(in locals[fused.A], in locals[fused.B], out result)) return false;
                if (fused.Field >= 0)
                {
                    if (!TryGetStructField(in result, fused.Field, out var field)) return false;
                    result = field;
                }
                break;
            case FusedKind.ElementMultiplyAdd:
                // One read serves both fields: nothing in the sequence writes the element.
                if ((uint)fused.A >= (uint)locals.Length || (uint)fused.B >= (uint)locals.Length ||
                    !fused.HasConstant && (uint)fused.D >= (uint)locals.Length ||
                    !TryReadElement(in locals[fused.A], in locals[fused.B], out var element) ||
                    !TryGetStructField(in element, fused.Field, out var addend) ||
                    !TryGetStructField(in element, fused.C, out var multiplicand) ||
                    !TryNumericBinary(EnumOpcode.Mul, in multiplicand,
                        in fused.HasConstant ? ref fused.Constant : ref locals[fused.D], out var product) ||
                    !TryNumericBinary(fused.Op, in addend, in product, out result)) return false;
                break;
            case FusedKind.ElementBinary:
                if ((uint)fused.A >= (uint)locals.Length || (uint)fused.B >= (uint)locals.Length ||
                    !fused.HasConstant && (uint)fused.D >= (uint)locals.Length ||
                    !TryReadElement(in locals[fused.A], in locals[fused.B], out var source) ||
                    !TryGetStructField(in source, fused.Field, out var operand) ||
                    !TryNumericBinary(fused.Op, in operand,
                        in fused.HasConstant ? ref fused.Constant : ref locals[fused.D], out result)) return false;
                break;
            case FusedKind.ProductSum:
                if ((uint)fused.A >= (uint)locals.Length || (uint)fused.B >= (uint)locals.Length ||
                    (uint)fused.C >= (uint)locals.Length || (uint)fused.D >= (uint)locals.Length ||
                    !TryNumericBinary(EnumOpcode.Mul, in locals[fused.A], in locals[fused.B], out var first) ||
                    !TryNumericBinary(EnumOpcode.Mul, in locals[fused.C], in locals[fused.D], out var second) ||
                    !TryNumericBinary(fused.Op, in first, in second, out result)) return false;
                break;
            case FusedKind.ElementFieldSet:
                if ((uint)fused.A >= (uint)locals.Length || (uint)fused.B >= (uint)locals.Length ||
                    fused.C >= locals.Length || fused.E >= locals.Length ||
                    !fused.HasConstant && (uint)fused.D >= (uint)locals.Length || state.PropertyQueryDepth != 0) return false;
                var array = locals[fused.A];
                var index = locals[fused.B];
                if (array.Kind != EnumValueKind.Object || index.Kind != EnumValueKind.Int ||
                    !Heap.TryReplaceElementField(array.AsObjectId, index.AsInt, fused.Field,
                        in fused.HasConstant ? ref fused.Constant : ref locals[fused.D], out result)) return false;
                locals[fused.C] = array;
                locals[fused.E] = index;
                break;
            case FusedKind.StructSet:
                if ((uint)fused.A >= (uint)locals.Length || (uint)fused.B >= (uint)locals.Length ||
                    !TrySetStructField(in locals[fused.A], fused.Field, in locals[fused.B], out result)) return false;
                break;
            case FusedKind.ElementSet:
                if ((uint)fused.A >= (uint)locals.Length || (uint)fused.B >= (uint)locals.Length || (uint)fused.C >= (uint)locals.Length ||
                    !TryWriteElement(state, in locals[fused.A], in locals[fused.B], in locals[fused.C])) return false;
                frame.Ip = ip + fused.Length;
                return true;
            case FusedKind.Binary:
                if ((uint)fused.A >= (uint)locals.Length || !fused.HasConstant && (uint)fused.B >= (uint)locals.Length ||
                    !TryNumericBinary(fused.Op, in locals[fused.A],
                        in fused.HasConstant ? ref fused.Constant : ref locals[fused.B], out result)) return false;
                break;
            case FusedKind.BinaryTop:
                if (!fused.HasConstant && (uint)fused.B >= (uint)locals.Length || !values.TryPeek(out var left) ||
                    !TryNumericBinary(fused.Op, in left,
                        in fused.HasConstant ? ref fused.Constant : ref locals[fused.B], out result)) return false;
                values.Pop();
                break;
            default:
                return false;
        }
        frame.Ip = ip + fused.Length;
        switch (fused.Tail)
        {
            case FusedTail.BranchIfFalse:
                if (!result.AsBool) Branch(frame, fused.E);
                return true;
            case FusedTail.If:
                EnterIf(frame, ip + fused.Length - 1, result.AsBool);
                return true;
        }
        if (fused.Store >= 0) locals[fused.Store] = result;
        else values.Push(result);
        if (fused.Tail == FusedTail.Branch) Branch(frame, fused.E);
        return true;
    }

    private static bool TryExecuteNumericBinary(EnumOpcode opcode, Stack<AloeValue> values)
    {
        if (values.Count < 2) return false;
        var right = values.Pop();
        if (TryNumericBinary(opcode, values.Peek(), in right, out var result))
        {
            values.Pop();
            values.Push(result);
            return true;
        }
        values.Push(right);
        return false;
    }

    // Decision 0092 stage 3 (int) and 0102 (float, int * int). Results match the commands: checked 32-bit int
    // arithmetic and ComparisonSupport.
    private static bool TryNumericBinary(EnumOpcode opcode, in AloeValue left, in AloeValue right, out AloeValue result)
    {
        if (left.Kind != EnumValueKind.Int || right.Kind != EnumValueKind.Int)
            return TryFloatBinary(opcode, in left, in right, out result);
        var a = left.AsInt;
        var b = right.AsInt;
        long value;
        result = default;
        switch (opcode)
        {
            case EnumOpcode.CmpEq: result = AloeValue.FromBool(a == b); return true;
            case EnumOpcode.CmpNe: result = AloeValue.FromBool(a != b); return true;
            case EnumOpcode.CmpLt: result = AloeValue.FromBool(a < b); return true;
            case EnumOpcode.CmpLe: result = AloeValue.FromBool(a <= b); return true;
            case EnumOpcode.CmpGt: result = AloeValue.FromBool(a > b); return true;
            case EnumOpcode.CmpGe: result = AloeValue.FromBool(a >= b); return true;
        }
        if (a is < int.MinValue or > int.MaxValue || b is < int.MinValue or > int.MaxValue) return false;
        switch (opcode)
        {
            case EnumOpcode.Add: value = a + b; break;
            case EnumOpcode.Sub: value = a - b; break;
            case EnumOpcode.Mul: value = a * b; break;
            default: return false;
        }
        if (value is < int.MinValue or > int.MaxValue) return false;
        result = AloeValue.FromInt(value);
        return true;
    }

    /// <summary>float op float and float op int, as AloeValue.NumericBinary and ComparisonSupport compute them.</summary>
    private static bool TryFloatBinary(EnumOpcode opcode, in AloeValue left, in AloeValue right, out AloeValue result)
    {
        result = default;
        if (!(left.Kind == EnumValueKind.Float && right.Kind is EnumValueKind.Float or EnumValueKind.Int ||
              left.Kind == EnumValueKind.Int && right.Kind == EnumValueKind.Float)) return false;
        var l = left.AsFloat;
        var r = right.AsFloat;
        switch (opcode)
        {
            case EnumOpcode.CmpEq: result = AloeValue.FromBool(l.Equals(r)); return true;
            case EnumOpcode.CmpNe: result = AloeValue.FromBool(!l.Equals(r)); return true;
            case EnumOpcode.CmpLt: result = AloeValue.FromBool(l.CompareTo(r) < 0); return true;
            case EnumOpcode.CmpLe: result = AloeValue.FromBool(l.CompareTo(r) <= 0); return true;
            case EnumOpcode.CmpGt: result = AloeValue.FromBool(l.CompareTo(r) > 0); return true;
            case EnumOpcode.CmpGe: result = AloeValue.FromBool(l.CompareTo(r) >= 0); return true;
        }
        l = (float)l;
        r = (float)r;
        float value;
        switch (opcode)
        {
            case EnumOpcode.Add: value = (float)(l + r); break;
            case EnumOpcode.Sub: value = (float)(l - r); break;
            case EnumOpcode.Mul:
                value = (float)(l * r);
                if (value == 0 && l != 0 && r != 0) return false; // underflow: the command throws
                break;
            case EnumOpcode.Div:
                if (r == 0) return false;
                value = (float)(l / r);
                if (value == 0 && l != 0) return false;
                break;
            default: return false;
        }
        if (!float.IsFinite(value)) return false; // overflow: the command throws
        result = AloeValue.FromFloat(value);
        return true;
    }
}

/// <summary>What the elements of a collection may be, kept on the heap entry after the first access (decision 0102).</summary>
internal abstract class HeapElementType
{
    /// <summary>True when the value read is valid as it is; false sends the read to the full path.</summary>
    internal abstract bool AllowsDirectRead(in AloeValue value);

    /// <summary>True when the value can replace an element and neither is an Object; false sends the write to the full path.</summary>
    internal abstract bool AllowsDirectWrite(in AloeValue value);
}
