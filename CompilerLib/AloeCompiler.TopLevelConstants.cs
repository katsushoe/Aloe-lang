using System.Globalization;
using System.Text.Json.Nodes;
using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    /// <summary>Decision 0121: `const name: Type = expression;` at the top level.</summary>
    private sealed class TopLevelConstant(AloeToken name, ExprType type, int start, int end)
    {
        public AloeToken Name { get; } = name;
        public ExprType Type { get; } = type;
        public int Start { get; } = start; // token positions of the initializer
        public int End { get; } = end;
        public bool IsBeingEvaluated { get; set; }
        public AloeValue? Value { get; set; }
    }

    private sealed partial class Parser
    {
        private readonly Dictionary<string, TopLevelConstant> _topLevelConstants = new(StringComparer.Ordinal);

        // position at "const".
        private void CollectTopLevelConstant(ref int position)
        {
            position++;
            var name = TokenAt(position++);
            if (name.Kind != TokenKind.Identifier)
                throw Error(name, "Expected const name.");
            if (IsReservedStandardName(name.Lexeme))
                throw Error(name, $"'{name.Lexeme}' is reserved for standard constants (decision 0060).");
            if (_topLevelConstants.ContainsKey(name.Lexeme))
                throw Error(name, $"Const '{name.Lexeme}' is already declared.");
            ExpectAt(ref position, TokenKind.Colon);
            var type = ScanType(ref position, allowVoid: false, out _);
            if (!IsStaticScalarType(type))
                throw Error(name, "A top-level const supports int, bool, byte, char, float, decimal and string values.");
            if (TokenAt(position).Kind != TokenKind.Assign)
                throw Error(TokenAt(position), $"Const '{name.Lexeme}' needs an initializer: const {name.Lexeme}: <type> = <value>;");
            var start = ++position;
            while (TokenAt(position).Kind != TokenKind.Semicolon)
            {
                if (TokenAt(position).Kind is TokenKind.EndOfFile or TokenKind.LBrace or TokenKind.RBrace)
                    throw Error(TokenAt(position), $"Expected ';' after the initializer of const '{name.Lexeme}'.");
                position++;
            }
            if (start == position)
                throw Error(TokenAt(position), $"Const '{name.Lexeme}' needs an initializer value.");
            _topLevelConstants.Add(name.Lexeme, new TopLevelConstant(name, type, start, position));
            position++; // ;
        }

        private void EvaluateTopLevelConstants()
        {
            foreach (var constant in _topLevelConstants.Values)
            {
                if (_functionByName.ContainsKey(constant.Name.Lexeme) || _filterByName.ContainsKey(constant.Name.Lexeme) ||
                    _classNames.Contains(constant.Name.Lexeme) || _structs.ContainsKey(constant.Name.Lexeme) ||
                    _enumMembers.ContainsKey(constant.Name.Lexeme) || _interfaceNames.Contains(constant.Name.Lexeme) ||
                    _traits.ContainsKey(constant.Name.Lexeme) || TryGetNamedBoxType(constant.Name.Lexeme, out _))
                    throw Error(constant.Name, $"'{constant.Name.Lexeme}' is already declared.");
                // A search for completions must not end at a constant that is still being typed elsewhere.
                if (CompletionValue is not { } request || constant.Start <= request.Mark && request.Mark < constant.End)
                    EvaluateTopLevelConstant(constant);
            }
        }

        private AloeValue EvaluateTopLevelConstant(TopLevelConstant constant)
        {
            if (constant.Value is { } known) return known;
            if (constant.IsBeingEvaluated)
                throw Error(constant.Name, $"The initializer of const '{constant.Name.Lexeme}' depends on the const itself.");
            for (var index = constant.Start; index < constant.End; index++)
                if (RuntimeConstantNames.Contains(TokenAt(index).Lexeme) && TokenAt(index).Kind == TokenKind.Identifier)
                    throw Error(TokenAt(index), $"'{TokenAt(index).Lexeme}' is known only when the program runs and cannot be used in a top-level const.");

            // The code of the initializer is only read here; one constant takes its place.
            var resume = _position;
            var codeStart = _code.Count;
            var constantStart = _constants.Count;
            constant.IsBeingEvaluated = true;
            _position = constant.Start;
            var valueToken = Current;
            var actual = ParseExpectedExpression(constant.Type);
            if (_position != constant.End)
                throw Error(Current, $"Expected ';' after the initializer of const '{constant.Name.Lexeme}'.");
            AloeValue? value;
            try
            {
                value = EvaluateCode(codeStart);
            }
            catch (Exception exception) when (exception is OverflowException or VmException or ZeroDivisionException)
            {
                throw Error(valueToken, $"The initializer of const '{constant.Name.Lexeme}' fails: {exception.Message}");
            }
            if (value is not { } result)
                throw Error(valueToken, $"The initializer of const '{constant.Name.Lexeme}' must be known at compile time: use literals, other top-level const values and operators.");
            _code.RemoveRange(codeStart, _code.Count - codeStart);
            Emit(EnumOpcode.PushConst, AddConstant(result));
            actual = AdaptByteLiteral(valueToken, constant.Type, actual, codeStart);
            RequireAssignable(valueToken, constant.Type, actual);
            result = _constants[_code[codeStart].Operand0];
            _code.RemoveRange(codeStart, _code.Count - codeStart);
            _constants.RemoveRange(constantStart, _constants.Count - constantStart);
            _position = resume;
            constant.IsBeingEvaluated = false;
            constant.Value = result;
            return result;
        }

        /// <summary>The value that the code leaves; null when it needs more than constants and operators.</summary>
        private AloeValue? EvaluateCode(int start)
        {
            var stack = new Stack<AloeValue>();
            var locals = new Dictionary<int, AloeValue>(); // the results of and / or
            for (var ip = start; ip < _code.Count; ip++)
            {
                var instruction = _code[ip];
                switch (instruction.Opcode)
                {
                    case EnumOpcode.PushConst: stack.Push(_constants[instruction.Operand0]); break;
                    case EnumOpcode.StoreLocal: locals[instruction.Operand0] = stack.Pop(); break;
                    case EnumOpcode.LoadLocal:
                        if (!locals.TryGetValue(instruction.Operand0, out var local)) return null;
                        stack.Push(local);
                        break;
                    case EnumOpcode.If:
                        if (!stack.Pop().AsBool) ip = SkipBranch(ip);
                        break;
                    case EnumOpcode.Else: ip = SkipBranch(ip); break;
                    case EnumOpcode.End: break;
                    case EnumOpcode.BitNot: stack.Push(AloeValue.FromInt(~AloeValue.ToInt32(stack.Pop()))); break;
                    default:
                        if (instruction.Opcode is not (>= EnumOpcode.Add and <= EnumOpcode.CmpGe or >= EnumOpcode.BitAnd and <= EnumOpcode.BitShiftRight))
                            return null;
                        var right = stack.Pop();
                        stack.Push(EvaluateBinary(instruction.Opcode, stack.Pop(), right));
                        break;
                }
            }
            return stack.Count == 1 ? stack.Pop() : null;
        }

        // From an If or an Else to the Else or the End of the same block.
        private int SkipBranch(int ip)
        {
            for (var depth = 0; ;)
            {
                var opcode = _code[++ip].Opcode;
                if (opcode == EnumOpcode.If) depth++;
                else if (opcode == EnumOpcode.End && depth-- == 0 || opcode == EnumOpcode.Else && depth == 0) return ip;
            }
        }

        private static AloeValue EvaluateBinary(EnumOpcode opcode, AloeValue left, AloeValue right)
        {
            if (opcode is EnumOpcode.BitShiftLeft or EnumOpcode.BitShiftRight && right.AsInt is < 0 or > 31)
                throw new VmException("Shift count must be from 0 to 31.");
            return opcode switch
            {
                EnumOpcode.Add when left.IsString => AloeValue.FromString(left.AsString + right.AsString),
                EnumOpcode.Add => left + right,
                EnumOpcode.Sub => left - right,
                EnumOpcode.Mul => left * right,
                EnumOpcode.Div => left / right,
                EnumOpcode.Mod => AloeOperators.Modulo(left, right),
                EnumOpcode.CmpEq => AloeValue.FromBool(AloeOperators.Equal(left, right)),
                EnumOpcode.CmpNe => AloeValue.FromBool(!AloeOperators.Equal(left, right)),
                EnumOpcode.CmpLt => AloeValue.FromBool(AloeOperators.CompareNumber(left, right) < 0),
                EnumOpcode.CmpLe => AloeValue.FromBool(AloeOperators.CompareNumber(left, right) <= 0),
                EnumOpcode.CmpGt => AloeValue.FromBool(AloeOperators.CompareNumber(left, right) > 0),
                EnumOpcode.CmpGe => AloeValue.FromBool(AloeOperators.CompareNumber(left, right) >= 0),
                EnumOpcode.BitAnd => AloeValue.FromInt(AloeValue.ToInt32(left) & AloeValue.ToInt32(right)),
                EnumOpcode.BitOr => AloeValue.FromInt(AloeValue.ToInt32(left) | AloeValue.ToInt32(right)),
                EnumOpcode.BitXor => AloeValue.FromInt(AloeValue.ToInt32(left) ^ AloeValue.ToInt32(right)),
                EnumOpcode.BitShiftLeft => AloeValue.FromInt(AloeValue.ToInt32(left) << AloeValue.ToInt32(right)),
                EnumOpcode.BitShiftRight => AloeValue.FromInt(AloeValue.ToInt32(left) >> AloeValue.ToInt32(right)),
                _ => throw new InvalidOperationException($"{opcode} is not an operator.")
            };
        }

        private bool TryGetTopLevelConstant(AloeToken token, out TopLevelConstant constant)
        {
            constant = null!;
            return token.Kind == TokenKind.Identifier && !TryResolveLocal(token.Lexeme, out _) &&
                _topLevelConstants.TryGetValue(token.Lexeme, out constant!);
        }

        private bool TryParseTopLevelConstant(out ExprType type)
        {
            type = ExprType.Void;
            if (!TryGetTopLevelConstant(Current, out var constant)) return false;
            Advance();
            Emit(EnumOpcode.PushConst, AddConstant(EvaluateTopLevelConstant(constant)));
            _lastExpressionClassName = null;
            type = constant.Type;
            return true;
        }

        /// <summary>A constant in the condition or the expression of a stage, as the literal of its value.</summary>
        private JsonNode? TryParseStageConstant(ref ExprType type)
        {
            if (!TryGetTopLevelConstant(Current, out var constant)) return null;
            Advance();
            var value = EvaluateTopLevelConstant(constant);
            type = constant.Type == ExprType.Byte ? ExprType.Int : constant.Type; // stages have no byte literals
            return type switch
            {
                ExprType.Float => Literal("float", ((float)value.AsFloat).ToString("R", CultureInfo.InvariantCulture)),
                ExprType.Char => Literal("char", ((int)value.AsChar).ToString(CultureInfo.InvariantCulture)),
                _ => Literal(FormatType(type), value.ToString())
            };
        }
    }
}
