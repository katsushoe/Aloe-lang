using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private ExprType OperatorPrimitiveType(ExprType type, string? name)
            => type == ExprType.Object && TryGetNamedBoxType(name, out var primitive) ? primitive : type;

        private ExprType EmitOperatorUnbox(AloeToken token, ExprType type, string? name, ExprType expected)
        {
            if (type != ExprType.Object || IsPipeTypeName(name) || !IsPrimitiveCastType(expected)) return type;
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(FormatType(expected))));
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.PrimitiveCast);
            _lastExpressionClassName = null;
            return expected;
        }

        // Decision 0117: -x is 0 - x and +x is 0 + x, so int overflow and numeric promotion follow the binary operators.
        private ExprType ParseSign()
        {
            var op = Advance();
            if (Check(TokenKind.IntegerLiteral) && !Current.Lexeme.StartsWith('-'))
            {
                // "- 2147483648" is the smallest int, although 2147483648 itself is out of range.
                var literal = Advance();
                var signed = op.Kind == TokenKind.Minus
                    ? new AloeToken(literal.Kind, "-" + literal.Lexeme, op.Position, op.Line, op.Column, op.SourcePath)
                    : literal;
                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromInt(ParseInt32Literal(signed))));
                _lastExpressionClassName = null;
                return ExprType.Int;
            }

            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromInt(0)));
            var type = ParseUnary();
            var name = _lastExpressionClassName;
            var primitive = OperatorPrimitiveType(type, name);
            if (primitive == ExprType.Object && _expectedUnboxPrimitive is ExprType expected && IsNumericType(expected))
                primitive = expected;
            type = EmitOperatorUnbox(op, type, name, primitive);
            if (!IsNumericType(type))
                throw Error(op, $"Unary '{op.Lexeme}' requires a numeric operand, found {FormatType(type)}.");
            Emit(op.Kind == TokenKind.Minus ? EnumOpcode.Sub : EnumOpcode.Add);
            _lastExpressionClassName = null;
            return PromoteNumericType(ExprType.Int, type);
        }

        private void UnboxOperatorOperands(AloeToken token, ref ExprType left, string? leftName,
            ref ExprType right, string? rightName, int rightStart, ExprType? fixedType = null)
        {
            var leftPrimitive = OperatorPrimitiveType(left, leftName);
            var rightPrimitive = OperatorPrimitiveType(right, rightName);
            var contextual = fixedType ?? (_expectedUnboxPrimitive is ExprType expected && IsNumericType(expected) ? expected : null);
            var leftTarget = IsPrimitiveCastType(leftPrimitive) ? leftPrimitive :
                IsPrimitiveCastType(rightPrimitive) ? rightPrimitive : contextual;
            var rightTarget = IsPrimitiveCastType(rightPrimitive) ? rightPrimitive :
                IsPrimitiveCastType(leftPrimitive) ? leftPrimitive : contextual;

            if (left == ExprType.Object && !IsPipeTypeName(leftName) && leftTarget is ExprType primitive)
            {
                // Emit the left check before the already parsed right expression to preserve runtime evaluation order.
                var rightCode = _code.GetRange(rightStart, _code.Count - rightStart);
                _code.RemoveRange(rightStart, rightCode.Count);
                left = EmitOperatorUnbox(token, left, leftName, primitive);
                _code.AddRange(rightCode);
                _lastExpressionClassName = rightName;
            }
            if (rightTarget is ExprType target)
                right = EmitOperatorUnbox(token, right, rightName, target);
        }
    }
}
