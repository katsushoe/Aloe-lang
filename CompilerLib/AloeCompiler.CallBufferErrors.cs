using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private const string ErrorHandlerTableMarker = "\u0001aloe.error-handlers\n";

        // Decision 0068 filter `on error` handlers; class and Task handlers were removed by decision 0088.
        private string? BuildErrorHandlerTable()
        {
            var lines = FilterErrorHandlerLines().ToList();
            return lines.Count == 0 ? null : ErrorHandlerTableMarker + string.Join('\n', lines);
        }

        // CallBuffer.onError = handlerName;  or  CallBuffer.onError = null;
        private void ParseCallBufferOnErrorAssignment()
        {
            var target = Advance(); // CallBuffer
            throw Error(target, "CallBuffer.onError was removed with the CallBuffer (decision 0088); catch exceptions with try/catch at the call.");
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
