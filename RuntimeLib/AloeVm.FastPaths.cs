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

    private static bool TrySetStructField(in AloeValue target, int field, in AloeValue value, out AloeValue result)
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

    private struct FusedInstruction
    {
        public FusedKind Kind;
        public byte Length;
        public EnumOpcode Op;
        public int A;
        public int B;
        public int C;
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
        if (IsConstant(ip) && constants[code[ip].Operand0] is { Kind: EnumValueKind.Bool, AsBool: false } &&
            Is(ip + 1, EnumOpcode.CmpEq) && Is(ip + 2, EnumOpcode.BrIf))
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
            if (Is(end, EnumOpcode.StructGet) && code[end].Operand0 >= 0) result.Field = code[end++].Operand0;
        }
        if (Is(end, EnumOpcode.StoreLocal) && code[end].Operand0 >= 0) result.Store = code[end++].Operand0;
        result.Length = (byte)(end - ip);
        return result;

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
        if (fused.Store >= locals.Length) return false;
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
        if (fused.Store >= 0) locals[fused.Store] = result;
        else values.Push(result);
        frame.Ip = ip + fused.Length;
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
