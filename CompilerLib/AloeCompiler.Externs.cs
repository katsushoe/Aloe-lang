using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    /// <summary>Resolver key prefix: internal declaration name -> namespace-qualified name ("Neon.Input").</summary>
    internal const string QualifiedTypePrefix = "$type$";

    private sealed partial class Parser
    {
        // Decision 0086: direct WASM accepts such a class as a group of host imports.
        private bool IsExternOnlyClass(ClassSignature c)
            => c.BaseClassName == null && !c.IsTask && c.Constructor == null && c.Fields.Count == 0 && c.Properties.Count == 0 &&
               c.Methods.Count == 0 && c.StaticAsyncMethods.Count == 0 && c.StaticFields.Count == 0 && c.StaticProperties.Count == 0 &&
               c.Interfaces.Count == 0 && c.Traits.Count == 0 && c.ErrorHandlers.Count == 0 && c.Owners.Count == 0 &&
               c.SynchronousStaticMethods.Count > 0 && c.SynchronousStaticMethods.All(m => m.Function.IsExtern) &&
               _functions.Where(f => f.DeclaringClass == c.Name).All(f => f.IsExtern);

        // Decision 0085: `extern static method name(params): Type;` declares a public synchronous static method whose body
        // is implemented by the embedding host and bound by its namespace-qualified name.
        private void ValidateExternModifiers(AloeToken externToken, AloeToken member, bool sawStatic, bool sawAsync,
            bool sawPrivateOrProtected, bool sawVirtualOrOverride, bool sawGuarded)
        {
            if (!string.Equals(member.Lexeme, "method", StringComparison.Ordinal) || !sawStatic)
                throw Error(externToken, "extern can be used only on static methods: extern static method name(...): Type;");
            if (sawAsync)
                throw Error(externToken, "extern static methods are synchronous; async cannot be combined with extern.");
            if (sawPrivateOrProtected || sawVirtualOrOverride || sawGuarded)
                throw Error(externToken, "extern static methods are public; private, protected, virtual, override and guarded cannot be combined with extern.");
        }

        private static bool IsExternValueType(ExprType type)
            => type is ExprType.Int or ExprType.Float or ExprType.Bool or ExprType.String or ExprType.Enum;

        // position at the token after the return type; the declaration ends with ';' instead of a body.
        private void CollectExternMethod(ClassSignature classInfo, AloeToken methodName, List<ParameterSignature> parameters,
            ExprType returnType, string? returnClassName, ref int position)
        {
            if (classInfo.IsTask)
                throw Error(methodName, "Tasks cannot declare extern static methods.");
            foreach (var parameter in parameters)
                if (!IsExternValueType(parameter.Type))
                    throw Error(parameter.Name, $"extern static method parameters support int, float, bool, string and enum values; '{parameter.Name.Lexeme}' is {FormatType(parameter.Type)}.");
            if (returnType != ExprType.Void && !IsExternValueType(returnType))
                throw Error(methodName, $"extern static methods return int, float, bool, string, enum or void, not {FormatType(returnType)}.");
            if (TokenAt(position).Kind == TokenKind.LBrace)
                throw Error(TokenAt(position), $"extern static method '{classInfo.Name}.{methodName.Lexeme}' has no body; end it with ';'.");
            var end = position;
            ExpectAt(ref position, TokenKind.Semicolon);
            var function = new FunctionSignature(
                Name: $"{classInfo.Name}.{methodName.Lexeme}",
                Index: _functions.Count,
                Parameters: parameters,
                ReturnType: returnType,
                BodyStart: end,
                BodyEnd: end,
                IsMain: false,
                DeclaringClass: classInfo.Name,
                ReturnClassName: returnClassName,
                IsStaticMethod: true,
                IsExtern: true);
            _functions.Add(function);
            classInfo.SynchronousStaticMethods.Add(new MethodSignature(methodName.Lexeme, function));
        }

        // The body hands the frame's arguments to the host:
        // PushConst "<qualified name>"; PushConst "<signature>"; Syscall HostCall; Return.
        // The signature lists one code per parameter, ':' and the result code (i int, f float, b bool, s string, e enum, v void).
        private void EmitExternBody(FunctionSignature function)
        {
            var signature = string.Concat(function.Parameters.Select(parameter => ExternTypeCode(parameter.Type))) + ":" +
                ExternTypeCode(function.ReturnType);
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(ExternBindingName(function))));
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(signature)));
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.HostCall);
            Emit(EnumOpcode.Return);
        }

        private static char ExternTypeCode(ExprType type) => type switch
        {
            ExprType.Int => 'i',
            ExprType.Float => 'f',
            ExprType.Bool => 'b',
            ExprType.String => 's',
            ExprType.Enum => 'e',
            _ => 'v',
        };

        private string ExternBindingName(FunctionSignature function)
        {
            var className = function.DeclaringClass!;
            var qualified = StandardNamesValue.GetValueOrDefault(QualifiedTypePrefix + className) ?? className;
            return qualified + function.Name[className.Length..];
        }
    }
}
