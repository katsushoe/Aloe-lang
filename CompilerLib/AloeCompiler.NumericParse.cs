using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private static EnumSyscall? NumericParse(ExprType primitive) => primitive switch
        {
            ExprType.Int => EnumSyscall.IntegerParse, ExprType.Byte => EnumSyscall.ByteParse,
            ExprType.Float => EnumSyscall.FloatParse, ExprType.Decimal => EnumSyscall.DecimalParse, _ => null
        };

        private bool IsNamedBoxStaticCall()
            => Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.Dot &&
               TryGetNamedBoxType(Current.Lexeme, out _) && !TryResolveLocal(Current.Lexeme, out _);

        /// <summary>Decision 0120: Integer.Parse(s), Byte.Parse(s), Float.Parse(s) and Decimal.Parse(s).</summary>
        private ExprType ParseNamedBoxStaticCall()
        {
            var name = Advance();
            TryGetNamedBoxType(name.Lexeme, out var primitive);
            Expect(TokenKind.Dot);
            var member = Expect(TokenKind.Identifier);
            if (NumericParse(primitive) is not { } syscall)
                throw Error(member, $"{name.Lexeme} has no static members; only Integer, Byte, Float and Decimal have Parse.");
            if (member.Lexeme != "Parse") throw Error(member, $"{name.Lexeme} has no static member '{member.Lexeme}'; its only static member is Parse.");
            Expect(TokenKind.LParen);
            if (Check(TokenKind.RParen)) throw Error(Current, $"{name.Lexeme}.Parse takes exactly one argument.");
            var argument = Current;
            var actual = ParseExpectedExpression(ExprType.String);
            RequireAssignable(argument, ExprType.String, actual, null, _lastExpressionClassName);
            if (!Check(TokenKind.RParen)) throw Error(Current, $"{name.Lexeme}.Parse takes exactly one argument.");
            Expect(TokenKind.RParen);
            Emit(EnumOpcode.Syscall, (int)syscall);
            _lastExpressionClassName = null;
            return primitive;
        }
    }
}
