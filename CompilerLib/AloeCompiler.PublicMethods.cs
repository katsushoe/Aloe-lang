using System.Globalization;
using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        // Decision 0088: public methods run at the call site (like C#) and may return values. A virtual, interface or
        // trait-view call resolves the implementation of the receiver's runtime class with InstanceDispatchCall.

        internal const string AsyncRemovedMessage =
            "async was removed (decision 0088): public methods run at the call site; remove 'async'.";
        internal const string OnErrorRemovedMessage =
            "'on error' handlers of classes and Tasks were removed (decision 0088): exceptions propagate to the caller; catch them with try/catch.";

        private static bool IsPublicInstanceMethod(FunctionSignature function)
            => !function.IsStaticMethod && function.IsPublicSync;

        private (ClassSignature Class, FunctionSignature Method)[] PublicDispatchCandidates(string declaredTypeName, string memberName)
            => _classes.Values
                .Where(candidate => IsClassAssignable(candidate.Name, declaredTypeName))
                .Select(candidate => (Class: candidate, Method: FindMethod(candidate.Name, memberName)?.Function))
                .Where(candidate => candidate.Method != null && IsPublicInstanceMethod(candidate.Method))
                .Select(candidate => (candidate.Class, candidate.Method!))
                .ToArray();

        private string NotPublicInstanceMethodMessage(string declaredTypeName, AloeToken member)
            => $"'{declaredTypeName}.{member.Lexeme}' is not a public instance method.";

        private void EmitResolvedPropertyGetter(FunctionSignature getter, AloeToken token)
        {
            EmitIntConstant(getter.Index);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.InstancePropertyGet);
        }

        /// <summary>The receiver is already on the stack. Parses the argument list and emits the call.</summary>
        private ExprType ParsePublicMethodCall(string declaredTypeName, FunctionSignature function, AloeToken member, bool requireValue)
        {
            if (requireValue && function.ReturnType == ExprType.Void)
                throw Error(member, $"Void method '{function.Name}' cannot be used as a value.");
            if (!function.IsVirtual)
                return ParseResolvedFunctionCall(member, function, requireValue, isInstanceSelfCall: false);

            var argumentCount = ParsePublicMethodArguments(function, member);
            var candidates = PublicDispatchCandidates(declaredTypeName, member.SourceName);
            var descriptor = string.Join(";", candidates.Select(candidate =>
                $"{candidate.Class.Name}={candidate.Method.Index.ToString(CultureInfo.InvariantCulture)}"));
            EmitIntConstant(AddConstant(AloeValue.FromString(descriptor)));
            EmitIntConstant(argumentCount);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.InstanceDispatchCall,
                candidates.Length == 0 ? WasmDispatchResultOperand(function.ReturnType, function.ReturnClassName) : 0);
            _lastExpressionClassName = function.ReturnClassName;
            return function.ReturnType;
        }

        private int ParsePublicMethodArguments(FunctionSignature function, AloeToken member)
        {
            var piped = TakePipeForwardArgument(); // x |> h where h is a virtual method of this class
            var hasParentheses = piped == null || Check(TokenKind.LParen);
            if (hasParentheses)
                Expect(TokenKind.LParen);
            var argumentIndex = 0;
            if (piped is { } pipedArgument)
            {
                if (function.Parameters.Count == 0)
                    throw Error(pipedArgument.Token, $"Function '{function.Name}' takes no arguments, so it cannot be the right side of |>.");
                EmitPipeForwardArgument(pipedArgument, function.Parameters[0].Type, function.Parameters[0].ClassName);
                argumentIndex = 1;
            }
            if (hasParentheses && !Check(TokenKind.RParen))
            {
                while (true)
                {
                    if (argumentIndex >= function.Parameters.Count)
                        throw Error(Current, $"Method '{function.Name}' received too many arguments.");
                    var argumentToken = Current;
                    var expressionStart = _code.Count;
                    var parameter = function.Parameters[argumentIndex];
                    var actualType = ParseExpectedExpression(parameter.Type, parameter.ClassName);
                    var actualClassName = _lastExpressionClassName;
                    actualType = AdaptByteLiteral(argumentToken, parameter.Type, actualType, expressionStart);
                    RequireAssignable(argumentToken, parameter.Type, actualType, parameter.ClassName, actualClassName);
                    argumentIndex++;
                    if (!Check(TokenKind.Comma))
                        break;
                    Advance();
                }
            }
            if (hasParentheses)
                Expect(TokenKind.RParen);
            if (argumentIndex != function.Parameters.Count)
                throw Error(member, $"Method '{function.Name}' expects {function.Parameters.Count} arguments, found {argumentIndex}.");
            return argumentIndex;
        }

        /// <summary>A public method call on a class or interface reference used as a value; the receiver is on the stack.</summary>
        private ExprType ParsePublicMethodValue(string declaredTypeName, AloeToken member)
        {
            RecordMember(declaredTypeName, member);
            var method = _interfaces.TryGetValue(declaredTypeName, out var interfaceInfo) && !_classes.ContainsKey(declaredTypeName)
                ? interfaceInfo.Methods.FirstOrDefault(candidate => candidate.Name == member.Lexeme)
                : FindMethod(declaredTypeName, member.Lexeme);
            if (method == null || !IsPublicInstanceMethod(method.Function))
                throw Error(member, NotPublicInstanceMethodMessage(declaredTypeName, member));
            return ParsePublicMethodCall(declaredTypeName, method.Function, member, requireValue: true);
        }

        /// <summary>A synchronous public method call statement; the receiver is on the stack.</summary>
        private void ParsePublicMethodStatementTail(string declaredTypeName, FunctionSignature function, AloeToken member)
        {
            var type = ParsePublicMethodCall(declaredTypeName, function, member, requireValue: false);
            if (type != ExprType.Void)
                throw Error(member, "Ignoring a non-void method result is not supported by the current compiler subset.");
            Expect(TokenKind.Semicolon);
        }
    }
}
