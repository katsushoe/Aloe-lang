using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private readonly record struct BooleanExceptionFlow(ConditionEvaluation Values, ArithmeticTryFlow Failures);

        private ExprType? GetNonthrowingDirectReadType(int start, int end,
            IReadOnlyDictionary<string, ExprType>? localTypes = null)
        {
            while (end - start >= 2 && TokenAt(start).Kind == TokenKind.LParen &&
                   FindInterfaceFlowGroupEnd(start, TokenKind.LParen, TokenKind.RParen) == end)
            {
                start++;
                end--;
            }
            if (end - start != 1)
                return GetNonthrowingStructFieldReadType(start, end, localTypes) ??
                    GetNonthrowingCompositeType(start, end, localTypes);
            // Ordinary parsing validates these literals before emitting a direct constant load.
            // Recognizing their kind does not prove arithmetic, conversions or casts safe.
            var literalType = TokenAt(start).Kind switch
            {
                TokenKind.StringLiteral => ExprType.String,
                TokenKind.CharLiteral => ExprType.Char,
                TokenKind.FloatLiteral => ExprType.Float,
                TokenKind.DecimalLiteral => ExprType.Decimal,
                _ => (ExprType?)null
            };
            if (literalType != null) return literalType;
            if (TokenAt(start).Kind != TokenKind.Identifier) return null;
            var name = TokenAt(start).Lexeme;
            if (localTypes != null && localTypes.TryGetValue(name, out var type)) return type;
            if (!TryResolveLocal(name, out var local)) return null;
            return local.Type == ExprType.Object && IsPipeTypeName(local.ClassName) ? ExprType.Unknown : local.Type;
        }

        private bool IsNonthrowingPrimitiveComparison(int start, int end,
            IReadOnlyDictionary<string, ExprType>? localTypes = null)
        {
            var comparison = -1;
            var depth = 0;
            for (var cursor = start; cursor < end; cursor++)
            {
                var token = TokenAt(cursor);
                if (token.Kind == TokenKind.LParen) depth++;
                else if (token.Kind == TokenKind.RParen) depth--;
                else if (depth == 0 && token.Kind is TokenKind.EqualEqual or TokenKind.BangEqual or
                         TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual)
                {
                    if (comparison >= 0) return false;
                    comparison = cursor;
                }
            }
            if (comparison < 0) return false;
            var left = SafeOperandType(start, comparison);
            var right = SafeOperandType(comparison + 1, end);
            // Heap-reference equality compares handles without looking up an object.
            // Mixed object/scalar operands can unbox; ordered comparisons can execute
            // numeric conversion. Neither belongs to this nonthrowing identity proof.
            if (left == ExprType.Object || right == ExprType.Object)
                // Token-only arithmetic scans do not carry lexical shadow kinds. Only
                // their scope-aware caller can enable this reference comparison proof.
                return localTypes != null && left == right &&
                    (TokenAt(comparison).Kind is TokenKind.EqualEqual or TokenKind.BangEqual);
            if (left == ExprType.String || right == ExprType.String)
                return left == right && (TokenAt(comparison).Kind is TokenKind.EqualEqual or TokenKind.BangEqual);
            // Integer/byte promotion to float or decimal is nonthrowing. A float/decimal
            // pair and char/numeric pairs remain outside the existing VM comparison contract.
            return left != null && right != null && (left == right ||
                ((left is ExprType.Int or ExprType.Byte) &&
                 (right is ExprType.Int or ExprType.Byte or ExprType.Float or ExprType.Decimal)) ||
                ((right is ExprType.Int or ExprType.Byte) &&
                 (left is ExprType.Float or ExprType.Decimal)));

            ExprType? SafeOperandType(int from, int to)
            {
                // The comparison parser emits only ReferenceInvalid (a null constant)
                // for this bare sentinel. It still rejects scalar/pipe operands and
                // unsupported placements during ordinary parsing.
                if (to - from == 1 && TokenAt(from).Lexeme == "invalid") return ExprType.Object;
                var readType = GetNonthrowingDirectReadType(from, to, localTypes);
                if (readType is ExprType.Int or ExprType.Byte or ExprType.Char or ExprType.Float or ExprType.Decimal or ExprType.String or ExprType.Object)
                    return readType;
                if (GetGuaranteedInt32ArithmeticFailure(from, to) == GuaranteedInt32Failure.None)
                    return ExprType.Int;
                if (TryGetDecimalConstantFlow(from, to, out var decimalFlow) &&
                    decimalFlow == ArithmeticTryFlow.FallsThrough)
                    return ExprType.Decimal;
                if (TryGetFloatConstantFlow(from, to, out var floatFlow) &&
                    floatFlow == ArithmeticTryFlow.FallsThrough)
                    return ExprType.Float;
                // Variable arithmetic, calls, indexing, members and casts remain unknown.
                return null;
            }
        }

        private ArithmeticTryFlow GetReturnExpressionFlow(int start, int end,
            IReadOnlyDictionary<string, ExprType>? localTypes = null)
        {
            if (_currentFunction?.ReturnType == ExprType.Decimal &&
                TryGetDecimalConstantFlow(start, end, out var decimalFlow))
                return decimalFlow;
            if (_currentFunction?.ReturnType == ExprType.Float &&
                TryGetFloatConstantFlow(start, end, out var floatFlow))
                return floatFlow;
            return GetPrimitiveExpressionFlow(start, end, localTypes);
        }

        private ArithmeticTryFlow GetPrimitiveExpressionFlow(int start, int end,
            IReadOnlyDictionary<string, ExprType>? localTypes = null)
        {
            var arithmetic = GetGuaranteedInt32ArithmeticFailure(start, end);
            if (arithmetic != GuaranteedInt32Failure.Unknown)
                return arithmetic switch
                {
                    GuaranteedInt32Failure.None => ArithmeticTryFlow.FallsThrough,
                    GuaranteedInt32Failure.ZeroDivision => ArithmeticTryFlow.ZeroDivision,
                    _ => ArithmeticTryFlow.Overflow
                };
            var boolean = EvaluateBooleanExceptionFlow(start, end, localTypes);
            return boolean == null ? ArithmeticTryFlow.Unknown : boolean.Value.Failures |
                (boolean.Value.Values != ConditionEvaluation.None ? ArithmeticTryFlow.FallsThrough : 0);
        }

        private BooleanExceptionFlow? EvaluateBooleanExceptionFlow(int start, int end,
            IReadOnlyDictionary<string, ExprType>? localTypes = null)
        {
            while (end - start >= 2 && TokenAt(start).Kind == TokenKind.LParen &&
                FindInterfaceFlowGroupEnd(start, TokenKind.LParen, TokenKind.RParen) == end)
            {
                start++;
                end--;
            }
            if (start >= end) return null;
            var firstAnd = -1;
            var firstOr = -1;
            var equality = -1;
            var equalities = 0;
            var depth = 0;
            for (var cursor = start; cursor < end; cursor++)
            {
                var token = TokenAt(cursor);
                if (token.Kind == TokenKind.LParen) depth++;
                else if (token.Kind == TokenKind.RParen) depth--;
                else if (depth == 0)
                {
                    if (token.Lexeme == "and" && firstAnd < 0) firstAnd = cursor;
                    if (token.Lexeme == "or" && firstOr < 0) firstOr = cursor;
                    if (token.Kind is TokenKind.EqualEqual or TokenKind.BangEqual)
                    {
                        equality = cursor;
                        equalities++;
                    }
                }
            }

            var logical = firstOr >= 0 ? firstOr : firstAnd;
            if (logical >= 0)
            {
                var left = EvaluateBooleanExceptionFlow(start, logical, localTypes);
                if (left == null) return null;
                var isAnd = TokenAt(logical).Lexeme == "and";
                var skipped = isAnd ? ConditionEvaluation.False : ConditionEvaluation.True;
                var evaluatesRight = isAnd ? ConditionEvaluation.True : ConditionEvaluation.False;
                var values = left.Value.Values & skipped;
                if ((left.Value.Values & evaluatesRight) == 0)
                    return new BooleanExceptionFlow(values, left.Value.Failures);
                var right = EvaluateBooleanExceptionFlow(logical + 1, end, localTypes);
                if (right == null) return null;
                return new BooleanExceptionFlow(values | right.Value.Values,
                    left.Value.Failures | right.Value.Failures);
            }

            var failure = GetGuaranteedInt32ConditionFailure(start, end);
            if (failure != ArithmeticTryFlow.Unknown)
                return new BooleanExceptionFlow(ConditionEvaluation.None, failure);
            var safe = EvaluateNonthrowingBooleanCondition(start, end, localTypes);
            if (safe != null) return new BooleanExceptionFlow(safe.Value, 0);

            if (equalities == 1)
            {
                var left = EvaluateBooleanExceptionFlow(start, equality, localTypes);
                if (left == null) return null;
                // Equality evaluates both sides, but a failing left operand prevents the right.
                if (left.Value.Values == ConditionEvaluation.None) return left;
                var right = EvaluateBooleanExceptionFlow(equality + 1, end, localTypes);
                if (right == null) return null;
                var equal = (left.Value.Values & right.Value.Values) != 0;
                var different = (left.Value.Values & ConditionEvaluation.False) != 0 &&
                                    (right.Value.Values & ConditionEvaluation.True) != 0 ||
                                (left.Value.Values & ConditionEvaluation.True) != 0 &&
                                    (right.Value.Values & ConditionEvaluation.False) != 0;
                var isEquality = TokenAt(equality).Kind == TokenKind.EqualEqual;
                var values = (equal ? isEquality ? ConditionEvaluation.True : ConditionEvaluation.False : 0) |
                    (different ? isEquality ? ConditionEvaluation.False : ConditionEvaluation.True : 0);
                return new BooleanExceptionFlow(values, left.Value.Failures | right.Value.Failures);
            }
            if (equalities > 1) return null;
            if (TokenAt(start).Lexeme == "not")
            {
                var operand = EvaluateBooleanExceptionFlow(start + 1, end, localTypes);
                if (operand == null) return null;
                var values = ConditionEvaluation.None;
                if ((operand.Value.Values & ConditionEvaluation.False) != 0) values |= ConditionEvaluation.True;
                if ((operand.Value.Values & ConditionEvaluation.True) != 0) values |= ConditionEvaluation.False;
                return new BooleanExceptionFlow(values, operand.Value.Failures);
            }
            return null;
        }
    }
}
