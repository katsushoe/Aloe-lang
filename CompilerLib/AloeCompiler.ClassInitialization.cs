using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private readonly HashSet<int> _thisWithSlots = new();
        private ClassSignature? _constructingClass;

        private bool TracksConstructorFields => _constructingStruct != null || _constructingClass != null;

        // Decision 0115: class constructors use the definite-assignment tracking of struct constructors.
        private void BeginClassConstructor(FunctionSignature function)
        {
            _thisWithSlots.Clear();
            _constructingClass = function is { IsConstructor: true, DeclaringClass: { } name } ? _classes[name] : null;
            if (_constructingClass != null)
                RestoreConstructorInitialization(_constructingClass.Fields
                    .Where(field => !RequiresConstructorAssignment(field)).Select(field => field.Name));
        }

        // An unassigned heap reference is an invalid reference, which programs can test and set later.
        private static bool RequiresConstructorAssignment(FieldSignature field)
            => field.Initializer == null && (field.Type != ExprType.Object || IsPipeTypeName(field.ClassName) || IsFunctionTypeName(field.ClassName));

        private void MarkClassFieldInitialized(string fieldName)
        {
            if (_constructingClass != null && _constructingClass.Fields.Any(field => field.Name == fieldName))
                _initializedConstructorFields.Add(fieldName);
        }

        private void RequireClassFieldsInitialized(AloeToken token)
        {
            var missing = _constructingClass?.Fields.FirstOrDefault(field =>
                !_initializedConstructorFields.Contains(field.Name) && !IsAssignedByConstructorHelper(field));
            if (missing != null)
                throw Error(token, $"The constructor of '{_constructingClass!.Name}' must assign field '{missing.Name}' on every path before it returns, or the field needs an initializer.");
        }

        // The constructor may delegate to a method or property setter of its class. Which paths
        // of the helper run is not analyzed; a read of a field it left out still fails at run time.
        private bool IsAssignedByConstructorHelper(FieldSignature field)
        {
            var reached = new List<FunctionSignature> { _constructingClass!.Constructor! };
            for (var index = 0; index < reached.Count; index++)
            {
                var caller = reached[index];
                if (index > 0 && AssignsMember(caller, field.Name)) return true;
                reached.AddRange(_constructingClass.Methods
                    .Where(method => ContainsTokens(caller, position => TokenAt(position).Lexeme == method.Name &&
                        TokenAt(position + 1).Kind == TokenKind.LParen))
                    .Select(method => method.Function)
                    .Concat(_constructingClass.Properties
                        .Where(property => property.Setter != null && AssignsMember(caller, property.Name))
                        .Select(property => property.Setter!))
                    .Where(helper => !reached.Contains(helper)).ToList());
            }
            return false;
        }

        private bool AssignsMember(FunctionSignature function, string member)
            => ContainsTokens(function, position => TokenAt(position).Lexeme == member &&
                TokenAt(position - 1).Kind == TokenKind.Dot && TokenAt(position + 1).Kind == TokenKind.Assign);

        private bool ContainsTokens(FunctionSignature function, Func<int, bool> matches)
        {
            for (var position = function.BodyStart; position < function.BodyEnd; position++)
                if (TokenAt(position).Kind == TokenKind.Identifier && matches(position)) return true;
            return false;
        }
    }
}
