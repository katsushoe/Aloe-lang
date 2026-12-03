using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        /// <summary>
        /// L29 composite operands of the bounded nonthrowing proof: string + string chains whose operands are
        /// themselves nonthrowing string reads (decision 0077 concatenation converts nothing and has no language
        /// exception), and struct literals that name every field with a nonthrowing operand of the field's kind
        /// (StructCreate only builds a value; no initializer, constructor or property code runs), and declared enum member constants.
        /// </summary>
        private ExprType? GetNonthrowingCompositeType(int start, int end, IReadOnlyDictionary<string, ExprType>? localTypes)
        {
            if (TryGetNonthrowingStructLiteral(start, end, localTypes, out _)) return ExprType.Struct;
            // A declared enum member is a constant load, unless a local of the same name shadows the enum.
            if (end - start == 3 && TokenAt(start).Kind == TokenKind.Identifier && TokenAt(start + 1).Kind == TokenKind.Dot &&
                TokenAt(start + 2).Kind == TokenKind.Identifier &&
                _enumMembers.TryGetValue(TokenAt(start).Lexeme, out var members) && members.ContainsKey(TokenAt(start + 2).Lexeme) &&
                localTypes?.ContainsKey(TokenAt(start).Lexeme) != true && !TryResolveLocal(TokenAt(start).Lexeme, out _))
                return ExprType.Enum;
            var segments = SplitTopLevel(start, end, TokenKind.Plus);
            if (segments.Count < 2) return null;
            foreach (var (from, to) in segments)
                if (to <= from || GetNonthrowingDirectReadType(from, to, localTypes) != ExprType.String) return null;
            return ExprType.String;
        }

        /// <summary>A literal <c>Name { field: value, ... }</c> covering every declared field exactly once.</summary>
        private bool TryGetNonthrowingStructLiteral(int start, int end, IReadOnlyDictionary<string, ExprType>? localTypes,
            out string name)
        {
            name = TokenAt(start).Lexeme;
            if (end - start < 3 || TokenAt(start).Kind != TokenKind.Identifier || TokenAt(start + 1).Kind != TokenKind.LBrace ||
                FindInterfaceFlowGroupEnd(start + 1, TokenKind.LBrace, TokenKind.RBrace) != end ||
                !_structs.TryGetValue(name, out var signature))
                return false;
            // Exception, Error and Result literals add VM-defined fields or checks; keep them conservative.
            if (IsExceptionType(name) || name == "Error" || name.StartsWith("Result", StringComparison.Ordinal)) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (end - start == 3) return signature.Fields.Count == 0;
            foreach (var (from, to) in SplitTopLevel(start + 2, end - 1, TokenKind.Comma))
            {
                if (to - from < 3 || TokenAt(from).Kind != TokenKind.Identifier || TokenAt(from + 1).Kind != TokenKind.Colon)
                    return false;
                var field = signature.Fields.FirstOrDefault(f => f.Name == TokenAt(from).Lexeme);
                if (field == null || !seen.Add(field.Name) || !IsNonthrowingFieldValue(field.Type, from + 2, to, localTypes))
                    return false;
            }
            // An omitted field runs its initializer function, which this proof does not inspect.
            return seen.Count == signature.Fields.Count;
        }

        private bool IsNonthrowingFieldValue(ExprType type, int start, int end, IReadOnlyDictionary<string, ExprType>? localTypes)
        {
            var read = GetNonthrowingDirectReadType(start, end, localTypes);
            return type switch
            {
                ExprType.Int => read == ExprType.Int ||
                    GetGuaranteedInt32ArithmeticFailure(start, end) == GuaranteedInt32Failure.None,
                ExprType.Bool => EvaluateNonthrowingBooleanCondition(start, end, localTypes) != null,
                ExprType.Float => read == ExprType.Float ||
                    (TryGetFloatConstantFlow(start, end, out var floatFlow) && floatFlow == ArithmeticTryFlow.FallsThrough),
                ExprType.Decimal => read == ExprType.Decimal ||
                    (TryGetDecimalConstantFlow(start, end, out var decimalFlow) && decimalFlow == ArithmeticTryFlow.FallsThrough),
                // Ordinary parsing still checks nominal enum/struct identity; byte literals need adaptation and stay out.
                ExprType.String or ExprType.Char or ExprType.Byte or ExprType.Enum or ExprType.Struct => read == type,
                _ => false
            };
        }

        /// <summary>Splits [start, end) at <paramref name="separator"/> tokens outside (), [] and {}.</summary>
        private List<(int From, int To)> SplitTopLevel(int start, int end, TokenKind separator)
        {
            var result = new List<(int, int)>();
            var depth = 0;
            var from = start;
            for (var cursor = start; cursor < end; cursor++)
            {
                var kind = TokenAt(cursor).Kind;
                if (kind is TokenKind.LParen or TokenKind.LBracket or TokenKind.LBrace) depth++;
                else if (kind is TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace) depth--;
                else if (depth == 0 && kind == separator)
                {
                    result.Add((from, cursor));
                    from = cursor + 1;
                }
                if (depth < 0) return [];
            }
            result.Add((from, end));
            return result;
        }
    }
}
