using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private (AloeToken Member, MethodSignature Method, string ClassName) ParseThisClassMethodTarget()
        {
            var receiver = Advance();
            Expect(TokenKind.Dot);
            var member = Expect(TokenKind.Identifier);
            var function = _currentFunction;
            if (function?.DeclaringClass is not string className || function.IsStaticMethod)
                throw Error(receiver, "this method calls require class instance code.");
            RecordMember(function.DeclaringTrait ?? className, member);
            var method = FindMethod(className, member.Lexeme);
            if (method == null || method.Function.IsStaticMethod)
                throw Error(member, $"Unknown instance method '{className}.{member.Lexeme}'.");
            if (function.DeclaringTrait is string trait && !IsTraitMemberVisible(trait, member.Lexeme))
                throw Error(member, $"Trait '{trait}' methods may call only its own, included or required methods; '{member.Lexeme}' is not one of them.");
            RequireGuardedCall(member, method.Function);
            return (member, method, className);
        }

        /// <summary>Decision 0094: this.f(...) where f is a field of a function type and not a method.</summary>
        private bool IsThisFunctionFieldCall()
            => _currentFunction is { DeclaringClass: { } className, IsStaticMethod: false } &&
               FindMethod(className, Peek(2).Lexeme) == null && IsFunctionTypeName(FindField(className, Peek(2).Lexeme)?.ClassName);

        private ExprType ParseThisFunctionFieldCall(bool requireValue)
        {
            var guarded = DecodeFunctionType(FindField(_currentFunction!.DeclaringClass!, Peek(2).Lexeme)!.ClassName!).IsGuarded;
            if (guarded) Emit(EnumOpcode.LoadLocal, 0); // the owner
            ParseThisFieldRead();
            return ParseFunctionValueCall(Previous, _lastExpressionClassName!, requireValue, guarded ? 0 : null);
        }

        private ExprType ParseThisClassMethodValue()
        {
            if (IsThisFunctionFieldCall()) return ParseThisFunctionFieldCall(requireValue: true);
            var target = ParseThisClassMethodTarget();
            if (target.Method.Function is { IsPublicSync: true, IsVirtual: true })
            {
                Emit(EnumOpcode.LoadLocal, 0);
                return ParsePublicMethodCall(target.ClassName, target.Method.Function, target.Member, requireValue: true);
            }
            return ParseResolvedFunctionCall(target.Member, target.Method.Function, requireValue: true, isInstanceSelfCall: true);
        }

        private void ParseThisClassMethodStatement()
        {
            if (IsThisFunctionFieldCall())
            {
                var member = Peek(2);
                if (ParseThisFunctionFieldCall(requireValue: false) != ExprType.Void)
                    throw Error(member, "Ignoring a non-void function value result is not supported by the current compiler subset.");
                Expect(TokenKind.Semicolon);
                return;
            }
            var target = ParseThisClassMethodTarget();
            if (target.Method.Function is { IsPublicSync: true, IsVirtual: true })
            {
                Emit(EnumOpcode.LoadLocal, 0);
                ParsePublicMethodStatementTail(target.ClassName, target.Method.Function, target.Member);
                return;
            }
            var type = ParseResolvedFunctionCall(target.Member, target.Method.Function,
                requireValue: false, isInstanceSelfCall: true);
            if (type != ExprType.Void)
                throw Error(target.Member, "Ignoring a non-void method result is not supported by the current compiler subset.");
            Expect(TokenKind.Semicolon);
        }
    }
}
