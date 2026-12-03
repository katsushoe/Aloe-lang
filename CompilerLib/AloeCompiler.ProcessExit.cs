using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private bool IsExitStatement()
            => Current.Kind == TokenKind.Identifier && Current.Lexeme == "exit" &&
               Peek(1).Kind == TokenKind.LParen && !_functionByName.ContainsKey("exit");

        // Decision 0076: exit();  exit(code);
        private void ParseExitStatement()
        {
            var nameToken = Advance();
            if (_forWasm)
                throw Error(nameToken, "exit() is unsupported by direct WASM.");
            if (_currentFunction?.DeclaringClass != null || _currentFunction?.DeclaringStruct != null)
                throw Error(nameToken, "exit() can be called only from main or free functions, not from Object or Task code.");
            Expect(TokenKind.LParen);
            if (Check(TokenKind.RParen))
            {
                EmitIntConstant(0);
            }
            else
            {
                var codeToken = Current;
                if (ParseExpression() != ExprType.Int)
                    throw Error(codeToken, "The code argument of exit must be an int.");
                if (!Check(TokenKind.RParen))
                    throw Error(Current, "exit takes () or (code: int).");
            }
            Expect(TokenKind.RParen);
            Expect(TokenKind.Semicolon);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ProcessExit);
        }
    }
}
