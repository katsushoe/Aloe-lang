using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        // aloe.log.LogLevel.All (Fatal | Error | Warn | Info | Debug | Trace).
        private const long AllLogLevels = 63;

        /// <summary>Internal names of the standard-library symbols this program uses ("aloe.log.LogLevel" -> name).</summary>
        public IReadOnlyDictionary<string, string> StandardNamesValue { get; init; } = new Dictionary<string, string>();

        /// <summary>Internal name of aloe.log.LogLevel in this program, or null when the program does not use it.</summary>
        private string? LogLevelTypeNameValue => StandardNamesValue.GetValueOrDefault("aloe.log.LogLevel");

        private bool IsErrorReportingStatement()
            => Current.Lexeme is "set_error_handler" or "clear_error_handler" &&
               Peek(1).Kind == TokenKind.LParen && !_functionByName.ContainsKey(Current.Lexeme);

        // Decision 0066: set_error_handler(handler[, levels]);  clear_error_handler();
        private void ParseErrorReportingStatement()
        {
            var nameToken = Advance();
            if (_currentFunction?.DeclaringClass != null || _currentFunction?.DeclaringStruct != null)
                throw Error(nameToken, $"{nameToken.Lexeme}() can be called only from main or free functions, not from Object or Task code.");
            Expect(TokenKind.LParen);
            if (nameToken.Lexeme == "clear_error_handler")
            {
                if (!Check(TokenKind.RParen))
                    throw Error(Current, "clear_error_handler() does not accept arguments.");
                Expect(TokenKind.RParen);
                Expect(TokenKind.Semicolon);
                EmitIntConstant(-1);
                EmitIntConstant(0);
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.ErrorHandlerSet);
                return;
            }

            var handlerToken = Advance();
            if (handlerToken.Kind != TokenKind.Identifier || !_functionByName.TryGetValue(handlerToken.Lexeme, out var handler) ||
                !IsReportingHandlerShape(handler))
                throw Error(handlerToken,
                    "set_error_handler takes the name of a free function (level: LogLevel, message: string, ex: ExceptionInfo): void.");
            EmitIntConstant(handler.Index);
            if (Check(TokenKind.Comma))
            {
                Advance();
                var levelsToken = Current;
                var type = ParseExpression();
                if (type != ExprType.Enum || LogLevelTypeNameValue == null || _lastExpressionClassName != LogLevelTypeNameValue)
                    throw Error(levelsToken, "The levels argument of set_error_handler must be an aloe.log.LogLevel value.");
            }
            else
            {
                EmitIntConstant(AllLogLevels);
            }
            Expect(TokenKind.RParen);
            Expect(TokenKind.Semicolon);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ErrorHandlerSet);
        }

        private bool IsReportingHandlerShape(FunctionSignature function)
            => function.DeclaringClass == null && function.DeclaringStruct == null && !function.IsMain &&
               function.ReturnType == ExprType.Void && function.Parameters.Count == 3 && LogLevelTypeNameValue != null &&
               function.Parameters[0] is { Type: ExprType.Enum } level && level.ClassName == LogLevelTypeNameValue &&
               function.Parameters[1].Type == ExprType.String &&
               function.Parameters[2] is { Type: ExprType.Struct, ClassName: "ExceptionInfo" };
    }
}
