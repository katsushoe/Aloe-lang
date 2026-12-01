using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private bool IsLogStatement()
            => Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.LParen &&
               (StandardNamesValue.GetValueOrDefault("aloe.log.log") == Current.Lexeme ||
                StandardNamesValue.GetValueOrDefault("aloe.log.log_ex") == Current.Lexeme);

        // Decision 0074: log(level, message);  log_ex(level, message, ex);
        private void ParseLogStatement()
        {
            var nameToken = Advance();
            var withException = StandardNamesValue.GetValueOrDefault("aloe.log.log_ex") == nameToken.Lexeme;
            var displayName = withException ? "log_ex" : "log";
            Expect(TokenKind.LParen);

            var levelToken = Current;
            var levelType = ParseExpression();
            if (levelType != ExprType.Enum || LogLevelTypeNameValue == null || _lastExpressionClassName != LogLevelTypeNameValue)
                throw Error(levelToken, $"The level argument of {displayName} must be an aloe.log.LogLevel value.");
            Expect(TokenKind.Comma);

            var messageToken = Current;
            if (ParseExpression() != ExprType.String)
                throw Error(messageToken, $"The message argument of {displayName} must be a string.");

            if (withException)
            {
                Expect(TokenKind.Comma);
                var exceptionToken = Current;
                if (ParseExpression() != ExprType.Struct || !IsExceptionValueType(_lastExpressionClassName))
                    throw Error(exceptionToken, "The ex argument of log_ex must be an exception value.");
            }
            if (!Check(TokenKind.RParen))
                throw Error(Current, withException
                    ? "log_ex takes (level: LogLevel, message: string, ex: Exception)."
                    : "log takes (level: LogLevel, message: string).");
            Expect(TokenKind.RParen);
            Expect(TokenKind.Semicolon);
            EmitIntConstant(withException ? 1 : 0);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.LogWrite);
        }
    }
}
