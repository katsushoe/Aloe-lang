using System.Globalization;
using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        // Decision 0088 step 5a: public methods without async run at the call site (like C#) and may return values.
        // Until step 5b removes async, a void interface or trait operation may have async and synchronous
        // implementations; InstanceDispatchCall then enqueues or calls according to the runtime class.

        private static bool IsPublicInstanceMethod(FunctionSignature function)
            => !function.IsStaticMethod && (function.IsPublicAsync || function.IsPublicSync);

        private (ClassSignature Class, FunctionSignature Method)[] PublicDispatchCandidates(string declaredTypeName, string memberName)
            => _classes.Values
                .Where(candidate => IsClassAssignable(candidate.Name, declaredTypeName))
                .Select(candidate => (Class: candidate, Method: FindMethod(candidate.Name, memberName)?.Function))
                .Where(candidate => candidate.Method != null && IsPublicInstanceMethod(candidate.Method))
                .Select(candidate => (candidate.Class, candidate.Method!))
                .ToArray();

        /// <summary>True when a call of this public method needs the synchronous path (a call, or a runtime dispatch).</summary>
        private bool UsesSynchronousCallPath(string declaredTypeName, FunctionSignature function, string memberName)
            => function.IsPublicSync ||
               function is { IsPublicAsync: true, IsVirtual: true } &&
               PublicDispatchCandidates(declaredTypeName, memberName).Any(candidate => candidate.Method.IsPublicSync);

        private string NotPublicInstanceMethodMessage(string declaredTypeName, AloeToken member)
            => $"'{declaredTypeName}.{member.Lexeme}' is not a public async instance method or a public synchronous instance method.";

        /// <summary>The receiver is already on the stack. Parses the argument list and emits the call.</summary>
        private ExprType ParsePublicMethodCall(string declaredTypeName, FunctionSignature function, AloeToken member, bool requireValue)
        {
            if (requireValue && function.IsPublicAsync && !function.IsPublicSync && !UsesSynchronousCallPath(declaredTypeName, function, member.Lexeme))
                throw Error(member, "Public async instance methods are commands and cannot be used as values.");
            if (requireValue && function.ReturnType == ExprType.Void)
                throw Error(member, $"Void method '{function.Name}' cannot be used as a value.");
            if (!function.IsVirtual)
                return ParseResolvedFunctionCall(member, function, requireValue, isInstanceSelfCall: false);

            var argumentCount = ParsePublicMethodArguments(function, member);
            var candidates = PublicDispatchCandidates(declaredTypeName, member.Lexeme);
            var asyncTargets = candidates.Where(candidate => candidate.Method.IsPublicAsync).Select(candidate => candidate.Method.Index).ToHashSet();
            if (asyncTargets.Count > 0)
            {
                if (InTask && _taskProtectedDepth > 0)
                    throw Error(member, "Task try/catch/finally permits synchronous calls only.");
                RecordTaskNotification(TaskNotificationEffect.MayNotify, "notification " + function.Name);
                if (_currentFunction?.IsPublicAsync == true || _currentFunction?.IsPublicStaticAsync == true)
                {
                    if (!_asyncCallEdges.TryGetValue(_currentFunction.Index, out var targets))
                        _asyncCallEdges.Add(_currentFunction.Index, targets = new HashSet<int>());
                    targets.UnionWith(asyncTargets);
                }
            }
            foreach (var target in candidates.Where(candidate => candidate.Method.IsPublicSync).Select(candidate => candidate.Method.Index).Distinct())
                RecordTaskSynchronousCall(target, member);

            var descriptor = string.Join(";", candidates.Select(candidate =>
                $"{candidate.Class.Name}={(candidate.Method.IsPublicAsync ? "@" : "")}{candidate.Method.Index.ToString(CultureInfo.InvariantCulture)}"));
            EmitIntConstant(AddConstant(AloeValue.FromString(descriptor)));
            EmitIntConstant(argumentCount);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.InstanceDispatchCall);
            _lastExpressionClassName = function.ReturnClassName;
            return function.ReturnType;
        }

        private int ParsePublicMethodArguments(FunctionSignature function, AloeToken member)
        {
            Expect(TokenKind.LParen);
            var argumentIndex = 0;
            if (!Check(TokenKind.RParen))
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
            Expect(TokenKind.RParen);
            if (argumentIndex != function.Parameters.Count)
                throw Error(member, $"Method '{function.Name}' expects {function.Parameters.Count} arguments, found {argumentIndex}.");
            return argumentIndex;
        }

        /// <summary>A public method call on a class or interface reference used as a value; the receiver is on the stack.</summary>
        private ExprType ParsePublicMethodValue(string declaredTypeName, AloeToken member)
        {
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
