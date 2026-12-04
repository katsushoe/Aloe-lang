using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        // Decision 0080: aloe.system numeric conversion functions; a user function of the same name takes precedence.
        private static readonly Dictionary<string, (EnumSyscall Syscall, ExprType Result)> NumericConversions = new(StringComparer.Ordinal)
        {
            ["to_int"] = (EnumSyscall.NumericToInt, ExprType.Int),
            ["to_float"] = (EnumSyscall.NumericToFloat, ExprType.Float),
            ["to_byte"] = (EnumSyscall.NumericToByte, ExprType.Byte),
            ["to_char"] = (EnumSyscall.NumericToChar, ExprType.Char),
            ["to_decimal"] = (EnumSyscall.NumericToDecimal, ExprType.Decimal),
        };

        private bool IsNumericConversionCall()
            => Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.LParen &&
               NumericConversions.ContainsKey(Current.Lexeme) && !_functionByName.ContainsKey(Current.Lexeme) &&
               !TryResolveLocal(Current.Lexeme, out _);

        private ExprType ParseNumericConversion()
        {
            var name = Advance();
            var (syscall, result) = NumericConversions[name.Lexeme];
            if (_forWasm && result == ExprType.Decimal)
                throw Error(name, "Direct WASM does not support decimal values.");
            Expect(TokenKind.LParen);
            if (Check(TokenKind.RParen)) throw Error(name, $"{name.Lexeme} takes exactly one argument.");
            var argumentToken = Current;
            var source = ParseExpression();
            var sourceName = _lastExpressionClassName;
            if (!Check(TokenKind.RParen)) throw Error(Current, $"{name.Lexeme} takes exactly one argument.");
            Expect(TokenKind.RParen);
            var kind = source switch
            {
                ExprType.Int => EnumValueKind.Int,
                ExprType.Byte => EnumValueKind.Byte,
                ExprType.Char => EnumValueKind.Char,
                ExprType.Float => EnumValueKind.Float,
                ExprType.Decimal => EnumValueKind.Decimal,
                _ => EnumValueKind.Null
            };
            if (_forWasm && kind == EnumValueKind.Decimal)
                throw Error(argumentToken, "Direct WASM does not support decimal values.");
            if (!AloeNumericConversion.Accepts(syscall, kind))
                throw Error(argumentToken,
                    $"{name.Lexeme} does not accept a {(source == ExprType.Object && sourceName != null ? sourceName : FormatType(source))} argument; " +
                    "numeric conversions accept only the operand types defined by decision 0080.");
            Emit(EnumOpcode.Syscall, (int)syscall);
            _lastExpressionClassName = null;
            return result;
        }
    }
}
