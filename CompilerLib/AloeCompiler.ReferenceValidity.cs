using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private ExprType? _expectedUnboxPrimitive;
        private string? _referenceTargetArrayName; // the array of the last element read

        private ExprType ParseExpectedExpression(ExprType expected, string? name = null)
        {
            var previous = _expectedUnboxPrimitive;
            var previousResult = (_expectedResultName, _expectedResultPosition);
            _expectedUnboxPrimitive = IsPrimitiveCastType(expected) ? expected : null;
            _expectedFunctionType = IsFunctionTypeName(name) ? name : null; // decision 0094: lambdas take their types from here
            (_expectedResultName, _expectedResultPosition) = expected == ExprType.Struct && IsResultTypeName(name)
                ? (name, _position) : (null, -1);
            try
            {
                var type = ParseExpectedArrayExpression(name);
                return expected == ExprType.Bool
                    ? EmitOperatorUnbox(Previous, type, _lastExpressionClassName, ExprType.Bool)
                    : type;
            }
            finally
            {
                _expectedUnboxPrimitive = previous;
                (_expectedResultName, _expectedResultPosition) = previousResult;
            }
        }

        private sealed record ReferenceTarget(LocalInfo? Local, LocalInfo? Owner, LocalInfo? Index, EnumSyscall Read, EnumSyscall Clear, int ReadOperand = 0);

        private ReferenceTarget ParseReferenceTarget(AloeToken operation)
        {
            AnswerCompletion();
            var start = _code.Count;
            _referenceTargetFieldRead = null;
            _referenceTargetArrayName = null;
            var type = ParsePrimary();
            if (type != ExprType.Object || IsPipeTypeName(_lastExpressionClassName) || _code.Count == start)
                throw Error(operation, "Invalidation requires a heap-reference local, field or array element.");
            var last = _code[^1];
            if (last.Opcode == EnumOpcode.LoadLocal && _code.Count == start + 1)
            {
                if (last.Operand0 == 0 && _currentFunction?.DeclaringClass != null && !_currentFunction.IsStaticMethod)
                    throw Error(operation, "The this receiver cannot be invalidated.");
                _code.RemoveAt(_code.Count - 1);
                var local = new LocalInfo(last.Operand0, type, _lastExpressionClassName);
                RequireMutableVariable(operation, local);
                return new ReferenceTarget(local, null, null, default, default);
            }
            if (last.Opcode != EnumOpcode.Syscall || last.Operand0 is not ((int)EnumSyscall.ArrayGet) and not ((int)EnumSyscall.ReferenceFieldGet))
                throw Error(operation, "Invalidation requires a local, accessible reference field or indexed reference element; properties and temporaries are read-only.");
            if (last.Operand0 == (int)EnumSyscall.ReferenceFieldGet)
            {
                var target = _referenceTargetFieldRead ?? throw Error(operation, "Cannot resolve the reference field target.");
                RequireWritableField(operation, target.Field, target.ThroughThis);
            }
            _code.RemoveAt(_code.Count - 1);
            var index = DeclareImplicitLocal($"$invalidateIndex${_nextLocalSlot}", ExprType.Int);
            var owner = DeclareImplicitLocal($"$invalidateOwner${_nextLocalSlot}", ExprType.Object,
                last.Operand0 == (int)EnumSyscall.ArrayGet ? _referenceTargetArrayName : null);
            Emit(EnumOpcode.StoreLocal, index.Slot);
            Emit(EnumOpcode.StoreLocal, owner.Slot);
            var read = (EnumSyscall)last.Operand0;
            return new ReferenceTarget(null, owner, index, read, read == EnumSyscall.ArrayGet ? EnumSyscall.ReferenceArrayInvalidate : EnumSyscall.ReferenceFieldInvalidate,
                last.Operand1);
        }

        private void EmitReferenceTargetOwner(ReferenceTarget target)
        {
            Emit(EnumOpcode.LoadLocal, target.Owner!.Slot);
            Emit(EnumOpcode.LoadLocal, target.Index!.Slot);
        }

        private void EmitReferenceTargetRead(ReferenceTarget target)
        {
            if (target.Local != null) Emit(EnumOpcode.LoadLocal, target.Local.Slot);
            else { EmitReferenceTargetOwner(target); Emit(EnumOpcode.Syscall, (int)target.Read, target.ReadOperand); }
        }

        private void EmitReferenceTargetClear(ReferenceTarget target)
        {
            if (target.Local != null)
            {
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceInvalid);
                Emit(EnumOpcode.StoreLocal, target.Local.Slot);
                ForgetInterfaceNarrowing(target.Local.Slot);
            }
            else { EmitReferenceTargetOwner(target); Emit(EnumOpcode.Syscall, (int)target.Clear); }
        }

        private void ParseDeleteLocal()
        {
            var token = Advance();
            var target = ParseReferenceTarget(token);
            Expect(TokenKind.Semicolon);
            EmitReferenceTargetClear(target);
        }

        private ExprType ParseConsumingUnbox()
        {
            var token = Advance();
            if (_expectedUnboxPrimitive is not ExprType target)
                throw Error(token, "Consuming unbox requires an expected primitive type; use a typed assignment, argument or return.");
            var destination = ParseReferenceTarget(token);
            EmitReferenceTargetRead(destination);
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(FormatType(target))));
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.PrimitiveUnbox);
            EmitReferenceTargetClear(destination);
            _lastExpressionClassName = null;
            return target;
        }

        private ExprType ParseInvalidReferenceComparison()
        {
            var token = Advance(); // invalid on the left
            var op = Advance();
            if (op.Kind is not (TokenKind.EqualEqual or TokenKind.BangEqual))
                throw Error(token, "invalid is allowed only in reference ==/!= validity checks.");
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceInvalid);
            var type = ParseShift();
            if (type != ExprType.Object || IsPipeTypeName(_lastExpressionClassName))
                throw Error(token, "invalid checks require a heap-reference expression.");
            Emit(op.Kind == TokenKind.EqualEqual ? EnumOpcode.CmpEq : EnumOpcode.CmpNe);
            _lastExpressionClassName = null;
            return ExprType.Bool;
        }
    }
}
