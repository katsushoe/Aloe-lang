using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    /// <summary>The type whose code is compiled, for the lookup of bare names. HasThis is false in static code,
    /// field initializers and lambdas. A lambda of a trait is compiled once for all classes, so it has no class.</summary>
    private sealed record CodeOwner(string? ClassName, string? StructName, string? TraitName, bool HasThis);

    private sealed partial class Parser
    {
        /// <summary>The class whose static field initializer is compiled; that code runs in main.</summary>
        private string? _staticInitializerClass;

        private CodeOwner? CurrentCodeOwner
            => _currentFunction?.LambdaOwner
               ?? (_staticInitializerClass is { } staticClass ? new CodeOwner(staticClass, null, null, HasThis: false)
                   : _currentFunction is { } function && (function.DeclaringClass ?? function.DeclaringStruct) != null
                       ? new CodeOwner(function.DeclaringClass, function.DeclaringStruct, function.DeclaringTrait, HasThis: !function.IsStaticMethod)
                       : null);

        private CodeOwner? LambdaCodeOwner
            => CurrentCodeOwner is { } owner
                ? owner with { HasThis = false, ClassName = owner.TraitName == null ? owner.ClassName : null }
                : null;

        /// <summary>What a bare name(...) calls. MemberOwner is the type of a method, null for a function.</summary>
        private sealed record UnqualifiedCallee(FunctionSignature? Function, string? MemberOwner = null, bool NeedsThis = false);

        /// <summary>
        /// Language spec 4.3.1, decision 0127: the methods of the type that contains the code come before the functions of
        /// the namespace and the imports. Code of a trait sees the members of the trait first; a method that only the class
        /// has comes after the functions, so a class cannot change which function a trait calls.
        /// </summary>
        private UnqualifiedCallee? FindUnqualifiedCallee(AloeToken name)
        {
            var member = name.SourceName; // the module resolver may have replaced the name by that of an imported function
            var owner = CurrentCodeOwner;
            var function = _functionByName.TryGetValue(name.Lexeme, out var found) ? new UnqualifiedCallee(found) : null;
            if (owner == null) return function;
            if (owner.StructName != null)
                return _structs[owner.StructName].Methods.FirstOrDefault(method => method.Name == member) is { } structMethod
                    ? new UnqualifiedCallee(structMethod.Function, owner.StructName, NeedsThis: true)
                    : function;
            if (owner.TraitName is { } trait && !IsTraitMemberVisible(trait, member))
                return function ?? FindClassCallee(owner.ClassName, member);
            if (owner.ClassName == null) return new UnqualifiedCallee(null, owner.TraitName, NeedsThis: true);
            return FindClassCallee(owner.ClassName, member) ?? function;
        }

        private UnqualifiedCallee? FindClassCallee(string? className, string member)
        {
            if (className == null || !_classes.TryGetValue(className, out var classInfo)) return null;
            if (FindMethod(className, member) is { } method) return new UnqualifiedCallee(method.Function, className, NeedsThis: true);
            return classInfo.SynchronousStaticMethods.FirstOrDefault(candidate => candidate.Name == member) is { } staticMethod
                ? new UnqualifiedCallee(staticMethod.Function, className)
                : null;
        }

        /// <summary>True when the program itself defines name(...), so a built-in of that name is not meant.</summary>
        private bool IsProgramCallee(AloeToken name) => FindUnqualifiedCallee(name) != null;

        private UnqualifiedCallee ResolveUnqualifiedCallee(AloeToken name)
        {
            var callee = FindUnqualifiedCallee(name)
                ?? throw Error(name, $"Unknown function or private instance method '{name.Lexeme}'.");
            RecordMember(callee.MemberOwner, name);
            if (callee.NeedsThis && CurrentCodeOwner is not { HasThis: true })
                throw Error(name, $"'{name.SourceName}' is an instance method of '{callee.MemberOwner}'; static code, field initializers and lambdas have no 'this' to call it on.");
            return callee;
        }
    }
}
