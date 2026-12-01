using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    // Decision 0065: a class `on error` or `static on error` handler.
    private sealed record ClassErrorHandler(bool IsStatic, string ExceptionType, FunctionSignature Function, bool HasCallInfo);

    private sealed partial class Parser
    {
        private const string ErrorHandlerTableMarker = "\u0001aloe.error-handlers\n";

        private void RegisterCallInfoStruct()
            => _structs.Add("CallInfo", new StructSignature("CallInfo", new()
            {
                new FieldSignature("Kind", 0, ExprType.String),
                new FieldSignature("TypeName", 1, ExprType.String),
                new FieldSignature("MethodName", 2, ExprType.String)
            }));

        // [static] on error (e: ExceptionType [, call: CallInfo]) { ... }  -- position at "on".
        private void CollectClassErrorHandler(ClassSignature classInfo, ref int position, bool isStatic)
        {
            var onToken = TokenAt(position);
            position += 2; // on error
            ExpectAt(ref position, TokenKind.LParen);
            var exceptionName = TokenAt(position++);
            if (exceptionName.Kind != TokenKind.Identifier)
                throw Error(exceptionName, "Expected the exception parameter name of 'on error'.");
            ExpectAt(ref position, TokenKind.Colon);
            var exceptionType = TokenAt(position++);
            if (!_exceptionTypes.ContainsKey(exceptionType.Lexeme))
                throw Error(exceptionType, "'on error' handles an exception type: a built-in or declared exception.");
            var parameters = new List<ParameterSignature> { new(exceptionName, ExprType.Struct, exceptionType.Lexeme) };
            if (TokenAt(position).Kind == TokenKind.Comma)
            {
                position++;
                var callName = TokenAt(position++);
                ExpectAt(ref position, TokenKind.Colon);
                var callType = TokenAt(position++);
                if (callName.Kind != TokenKind.Identifier || callType.Lexeme != "CallInfo")
                    throw Error(callType, "The optional second 'on error' parameter must be typed CallInfo.");
                parameters.Add(new ParameterSignature(callName, ExprType.Struct, "CallInfo"));
            }
            ExpectAt(ref position, TokenKind.RParen);
            ExpectAt(ref position, TokenKind.LBrace);
            var bodyStart = position;
            var depth = 1;
            while (depth > 0)
            {
                var token = TokenAt(position);
                if (token.Kind == TokenKind.EndOfFile)
                    throw Error(onToken, $"Unexpected end of file in an 'on error' handler of '{classInfo.Name}'.");
                if (token.Kind == TokenKind.LBrace) depth++;
                else if (token.Kind == TokenKind.RBrace) depth--;
                position++;
            }
            var function = new FunctionSignature($"{classInfo.Name}.$onError{classInfo.ErrorHandlers.Count}", _functions.Count,
                parameters, ExprType.Void, bodyStart, position - 1, false, DeclaringClass: classInfo.Name,
                IsStaticMethod: isStatic, IsErrorHandler: true);
            _functions.Add(function);
            classInfo.ErrorHandlers.Add(new ClassErrorHandler(isStatic, exceptionType.Lexeme, function, parameters.Count == 2));
        }

        // Own handlers in source order, then the base class's, for each class and kind.
        private string? BuildErrorHandlerTable()
        {
            var lines = new List<string>();
            foreach (var classInfo in _classes.Values)
            {
                foreach (var isStatic in new[] { false, true })
                {
                    for (var owner = classInfo; owner != null;
                         owner = owner.BaseClassName is string baseName ? _classes[baseName] : null)
                    {
                        foreach (var handler in owner.ErrorHandlers.Where(handler => handler.IsStatic == isStatic))
                        {
                            var descriptor = TryGetDeclaredExceptionCatch(handler.ExceptionType, out _)
                                ? "exception:" + handler.ExceptionType : handler.ExceptionType;
                            var kind = classInfo.IsTask ? "task" : isStatic ? "static" : "instance";
                            lines.Add(string.Join('\t', kind, classInfo.Name, descriptor,
                                handler.Function.Index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                handler.HasCallInfo ? "1" : "0"));
                        }
                    }
                }
            }
            lines.AddRange(FilterErrorHandlerLines());
            return lines.Count == 0 ? null : ErrorHandlerTableMarker + string.Join('\n', lines);
        }

        // A free function shaped like a CallBuffer.onError handler may use bare `throw;` (the VM supplies the caught exception).
        private static bool IsCallBufferHandlerShape(FunctionSignature function)
            => function.DeclaringClass == null && function.DeclaringStruct == null && !function.IsMain &&
               function.ReturnType == ExprType.Void && function.Parameters.Count == 2 &&
               function.Parameters[0] is { Type: ExprType.Struct, ClassName: "Exception" } &&
               function.Parameters[1] is { Type: ExprType.Struct, ClassName: "CallInfo" };

        // CallBuffer.onError = handlerName;  or  CallBuffer.onError = null;
        private void ParseCallBufferOnErrorAssignment()
        {
            var target = Advance(); // CallBuffer
            Expect(TokenKind.Dot);
            var member = Expect(TokenKind.Identifier);
            if (member.Lexeme != "onError")
                throw Error(member, "CallBuffer exposes only the onError property.");
            if (_currentFunction?.DeclaringClass != null || _currentFunction?.DeclaringStruct != null)
                throw Error(target, "CallBuffer.onError can be set only from main or free functions, not from Object code.");
            Expect(TokenKind.Assign);
            var value = Advance();
            long index;
            if (value.Lexeme == "null")
                index = -1;
            else if (value.Kind == TokenKind.Identifier && _functionByName.TryGetValue(value.Lexeme, out var handler) &&
                     IsCallBufferHandlerShape(handler))
                index = handler.Index;
            else
                throw Error(value, "CallBuffer.onError takes the name of a free function (e: Exception, call: CallInfo): void, or null.");
            Expect(TokenKind.Semicolon);
            EmitIntConstant(index);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.CallBufferSetErrorHandler);
        }

        private bool IsExceptionValueType(string? name) => IsExceptionType(name) || name == "ExceptionInfo";

        // Every exception type name a value of `target` type may carry in its TypeName field.
        private string ExceptionAssignableNames(AloeToken token, string target)
        {
            if (!_exceptionTypes.TryGetValue(target, out var targetInfo))
                throw Error(token, "Exception type tests and casts need an exception type target.");
            AloeExceptionTypes.TryResolve(targetInfo.BuiltinRoot, out var targetRoot);
            var names = _exceptionTypes.Values.Where(info => info.IsBuiltin
                    ? !TryGetDeclaredExceptionCatch(target, out _) &&
                      AloeExceptionTypes.TryResolve(info.Name, out var type) && targetRoot.IsAssignableFrom(type)
                    : info.Chain.Contains(target, StringComparer.Ordinal) ||
                      targetInfo.IsBuiltin && AloeExceptionTypes.TryResolve(info.BuiltinRoot, out var root) && targetRoot.IsAssignableFrom(root))
                .Select(info => info.Name);
            return string.Join("|", names);
        }

        private ExprType ParseExceptionTypeTest(AloeToken operatorToken)
        {
            ParseTypeName(out var targetName);
            EmitIntConstant(AddConstant(AloeValue.FromString(ExceptionAssignableNames(operatorToken, targetName ?? string.Empty))));
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ExceptionTypeTest);
            _lastExpressionClassName = null;
            return ExprType.Bool;
        }

        private ExprType ParseExceptionCast(AloeToken token, string sourceName, string? targetName)
        {
            if (sourceName == "ExceptionInfo")
                throw Error(token, "ExceptionInfo carries only Message and TypeName; cast the exception value received by a handler instead.");
            var target = targetName ?? string.Empty;
            EmitIntConstant(AddConstant(AloeValue.FromString(ExceptionAssignableNames(token, target))));
            EmitIntConstant(AddConstant(AloeValue.FromString(target)));
            EmitIntConstant(_structs[target].Fields.Count);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ExceptionCast);
            _lastExpressionClassName = target;
            return ExprType.Struct;
        }
    }
}
