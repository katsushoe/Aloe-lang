using System.Text.Json.Nodes;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        /// <summary>
        /// Decision 0077: `|: while (condition)` passes elements while the condition is true; the first false element is
        /// dropped and the output is closed. The current token is 'while'.
        /// </summary>
        private FilterSignature ParseWhileStage(string pipelineType)
        {
            if (!TryGetPipeElementType(pipelineType, out var elementType))
                throw Error(Current, $"While stage requires pipe<T>, found {pipelineType}.");
            Advance(); // while
            var conditionToken = Expect(TokenKind.LParen);
            var condition = ParseConditionOr(elementType, pipelineType[5..^1], out var conditionType);
            if (conditionType != ExprType.Bool)
                throw Error(conditionToken, "A while stage condition must be bool.");
            Expect(TokenKind.RParen);
            return new FilterSignature("while", pipelineType, pipelineType, null, -51,
                new JsonObject { ["cond"] = condition }.ToJsonString());
        }

        /// <summary>
        /// Decision 0077: `|: map (expression)` replaces each element `.` with the expression's value. The output pipe
        /// type is the expression type. The current token is 'map'.
        /// </summary>
        private FilterSignature ParseMapStage(string pipelineType)
        {
            if (!TryGetPipeElementType(pipelineType, out var elementType))
                throw Error(Current, $"Map stage requires pipe<T>, found {pipelineType}.");
            Advance(); // map
            var expressionToken = Expect(TokenKind.LParen);
            var expression = ParseConditionOr(elementType, pipelineType[5..^1], out var resultType);
            Expect(TokenKind.RParen);
            var resultName = resultType switch
            {
                ExprType.Int => "int",
                ExprType.Byte => "byte",
                ExprType.Bool => "bool",
                ExprType.String => "string",
                ExprType.Char => "char",
                ExprType.Float => "float",
                ExprType.Decimal => "decimal",
                _ => throw Error(expressionToken, $"A map stage expression of type {FormatType(resultType)} is not supported; use int, byte, bool, string, char, float or decimal.")
            };
            return new FilterSignature("map", pipelineType, $"pipe<{resultName}>", null, -52,
                new JsonObject { ["expr"] = expression }.ToJsonString());
        }

        // Decision 0077: + - (string + string concatenates) over stage expressions.
        private JsonNode ParseStageAdditive(ExprType elementType, string elementName, out ExprType type, out string? className)
        {
            var left = ParseStageMultiplicative(elementType, elementName, out type, out className);
            while (Check(TokenKind.Plus) || Check(TokenKind.Minus))
            {
                var op = Advance();
                var right = ParseStageMultiplicative(elementType, elementName, out var rightType, out _);
                className = null;
                if (op.Kind == TokenKind.Plus && type == ExprType.String && rightType == ExprType.String)
                {
                    left = new JsonObject { ["op"] = "concat", ["l"] = left, ["r"] = right };
                    continue;
                }
                if (op.Kind == TokenKind.Plus && (type == ExprType.String || rightType == ExprType.String))
                    throw Error(op, "Operator '+' concatenates only two string operands; other types are not converted implicitly.");
                RequireNumericBinary(op, type, rightType);
                left = new JsonObject { ["op"] = op.Kind == TokenKind.Plus ? "add" : "sub", ["l"] = left, ["r"] = right };
                type = PromoteNumericType(type, rightType);
            }
            return left;
        }

        private JsonNode ParseStageMultiplicative(ExprType elementType, string elementName, out ExprType type, out string? className)
        {
            var left = ParseStageUnary(elementType, elementName, out type, out className);
            while (Check(TokenKind.Star) || Check(TokenKind.Slash) || Check(TokenKind.Percent))
            {
                var op = Advance();
                var right = ParseStageUnary(elementType, elementName, out var rightType, out _);
                className = null;
                RequireNumericBinary(op, type, rightType);
                left = new JsonObject
                {
                    ["op"] = op.Kind switch { TokenKind.Star => "mul", TokenKind.Slash => "div", _ => "mod" },
                    ["l"] = left,
                    ["r"] = right
                };
                type = PromoteNumericType(type, rightType);
            }
            return left;
        }

        private JsonNode ParseStageUnary(ExprType elementType, string elementName, out ExprType type, out string? className)
        {
            // A minus before a numeric literal stays part of the literal (handled by ParseConditionPrimary).
            if (Check(TokenKind.Plus) || Check(TokenKind.Minus) && Peek(1).Kind is not (TokenKind.IntegerLiteral or TokenKind.FloatLiteral or TokenKind.DecimalLiteral))
            {
                var op = Advance();
                var operand = ParseStageUnary(elementType, elementName, out type, out _);
                className = null;
                if (type is not (ExprType.Int or ExprType.Byte or ExprType.Float or ExprType.Decimal))
                    throw Error(op, $"Unary '{op.Lexeme}' requires a numeric operand, found {FormatType(type)}.");
                if (type == ExprType.Byte)
                    type = ExprType.Int;
                return op.Kind == TokenKind.Minus
                    ? new JsonObject { ["op"] = "neg", ["e"] = operand }
                    : new JsonObject { ["op"] = "add", ["l"] = Literal("int", "0"), ["r"] = operand };
            }
            return ParseConditionPrimary(elementType, elementName, out type, out className);
        }
    }
}
