using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    /// <summary>
    /// For the REPL, which resumes main after the instructions that already ran (decision 0013): classes declared at or
    /// after DeclarationLine get their static state just before the first statement of main at or after MainLine, so that
    /// a later declaration only adds instructions at the end. In ascending order; empty for the start of main.
    /// </summary>
    internal IReadOnlyList<(int DeclarationLine, int MainLine)> StaticInitializationPlaces { get; init; } = [];

    // Decision 0069: `static [readonly] field name: Type = initializer;`
    private sealed record StaticFieldSignature(AloeToken Token, int Index, ExprType Type, string? ClassName, bool IsReadOnly,
        int InitializerStart, int InitializerEnd, string DeclaringClass)
    {
        public string Name => Token.Lexeme;
    }

    private sealed partial class Parser
    {
        // position at "field" (after the static/readonly modifiers).
        private void CollectStaticField(ClassSignature classInfo, ref int position, bool isReadOnly, bool sawPublic)
        {
            var fieldToken = TokenAt(position++);
            if (sawPublic)
                throw Error(fieldToken, "Static fields cannot be public; expose them through a public static property.");
            if (classInfo.IsTask)
                throw Error(fieldToken, "Tasks cannot declare static fields.");
            var name = TokenAt(position++);
            if (name.Kind != TokenKind.Identifier)
                throw Error(name, "Expected static field name.");
            if (classInfo.StaticFields.Any(field => field.Name == name.Lexeme))
                throw Error(name, $"Static field '{name.Lexeme}' is already declared in class '{classInfo.Name}'.");
            ExpectAt(ref position, TokenKind.Colon);
            var type = ScanType(ref position, allowVoid: false, out var className);
            if (!IsStaticScalarType(type) && type != ExprType.Enum)
                throw Error(name, "Static fields currently support int, bool, byte, char, float, decimal, string and enum values.");
            if (TokenAt(position).Kind != TokenKind.Assign)
                throw Error(TokenAt(position), $"Static field '{name.Lexeme}' needs an initializer: static field {name.Lexeme}: <type> = <value>;");
            position++;
            var start = position;
            var depth = 0;
            while (depth > 0 || TokenAt(position).Kind != TokenKind.Semicolon)
            {
                var token = TokenAt(position);
                if (token.Kind == TokenKind.EndOfFile)
                    throw Error(name, $"Unexpected end of file in the initializer of static field '{name.Lexeme}'.");
                if (token.Kind is TokenKind.LParen or TokenKind.LBrace or TokenKind.LBracket) depth++;
                else if (token.Kind is TokenKind.RParen or TokenKind.RBrace or TokenKind.RBracket) depth--;
                position++;
            }
            if (start == position)
                throw Error(TokenAt(position), $"Static field '{name.Lexeme}' needs an initializer value.");
            classInfo.StaticFields.Add(new StaticFieldSignature(name, classInfo.StaticFields.Count, type, className, isReadOnly,
                start, position, classInfo.Name));
            position++; // ;
        }

        public IReadOnlyList<(int DeclarationLine, int MainLine)> StaticPlacesValue { get; init; } = [];

        private readonly Queue<(int MainLine, List<ClassSignature> Classes)> _pendingStaticClasses = new();

        // Runs before the first statement of main: every type with static fields, in declaration order.
        private void EmitStaticInitialization()
        {
            // A base class may have been collected before an earlier declaration (decision 0129).
            var classes = _classes.Values.Where(classInfo => classInfo.StaticFields.Count > 0)
                .OrderBy(classInfo => classInfo.StaticFields[0].InitializerStart).ToList();
            if (StaticPlacesValue.Count == 0)
            {
                EmitStaticInitialization(classes);
                return;
            }
            // Each declaration stays a group of its own, also when no statement stands between two of them.
            foreach (var group in classes.GroupBy(StaticPlace).OrderBy(group => group.Key.DeclarationLine))
                _pendingStaticClasses.Enqueue((group.Key.MainLine, group.ToList()));
        }

        private (int DeclarationLine, int MainLine) StaticPlace(ClassSignature classInfo)
            => StaticPlacesValue.LastOrDefault(place => place.DeclarationLine <= classInfo.StaticFields[0].Token.Line);

        private void EmitPendingStaticInitialization(int line)
        {
            while (_pendingStaticClasses.TryPeek(out var pending) && pending.MainLine <= line)
            {
                _pendingStaticClasses.Dequeue();
                // The locals of main are not visible to the initializers.
                var scopes = _scopes.Reverse().ToArray();
                _scopes.Clear();
                EnterScope();
                EmitStaticInitialization(pending.Classes);
                ExitScope();
                foreach (var scope in scopes) _scopes.Push(scope);
            }
        }

        private void EmitStaticInitialization(List<ClassSignature> classes)
        {
            foreach (var classInfo in classes)
            {
                EmitIntConstant(StaticTypeConstant(classInfo.Name));
                EmitIntConstant(classInfo.StaticFields.Count);
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.StaticStateInit);
            }
            var resume = _position;
            foreach (var classInfo in classes)
            {
                _staticInitializerClass = classInfo.Name;
                foreach (var field in classInfo.StaticFields)
                {
                    _position = field.InitializerStart;
                    EmitIntConstant(StaticTypeConstant(classInfo.Name));
                    EmitIntConstant(field.Index);
                    var start = _code.Count;
                    var valueToken = Current;
                    var actual = ParseExpectedExpression(field.Type, field.ClassName);
                    actual = AdaptByteLiteral(valueToken, field.Type, actual, start);
                    RequireAssignable(valueToken, field.Type, actual, field.ClassName, _lastExpressionClassName);
                    if (_position != field.InitializerEnd)
                        throw Error(Current, $"Expected ';' after the initializer of static field '{field.Name}'.");
                    EmitStaticFieldSet(start);
                }
            }
            _staticInitializerClass = null;
            _position = resume;
        }

        private int StaticTypeConstant(string className) => AddConstant(AloeValue.FromString(className));

        // Static methods, static property accessors and static `on error` handlers are the type's own static code.
        private bool InStaticCodeOf(string className)
            => _currentFunction is { IsStaticMethod: true } function && function.DeclaringClass == className;

        private StaticFieldSignature? FindOwnStaticField(string name)
            => _currentFunction?.DeclaringClass is string owner && _classes.TryGetValue(owner, out var classInfo)
                ? classInfo.StaticFields.FirstOrDefault(field => field.Name == name)
                : null;

        private StaticFieldSignature? RequireDirectStaticField(AloeToken name)
        {
            if (TryResolveLocal(name.Lexeme, out _) || FindOwnStaticField(name.Lexeme) is not { } field)
                return null;
            RecordMember(field.DeclaringClass, name);
            if (!InStaticCodeOf(field.DeclaringClass))
                throw Error(name, $"Static field '{field.Name}' of '{field.DeclaringClass}' can be used directly only in its static methods and static property accessors.");
            return field;
        }

        private bool IsStaticFieldReference()
            => Current.Kind == TokenKind.Identifier && Peek(1).Kind != TokenKind.LParen && Peek(1).Kind != TokenKind.Dot &&
               !TryResolveLocal(Current.Lexeme, out _) && FindOwnStaticField(Current.Lexeme) != null;

        private ExprType ParseStaticFieldRead()
        {
            var field = RequireDirectStaticField(Advance())!;
            EmitIntConstant(StaticTypeConstant(field.DeclaringClass));
            EmitIntConstant(field.Index);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.StaticFieldGet, WasmKindOperand(field.Type, field.ClassName));
            _lastExpressionClassName = field.ClassName;
            return field.Type;
        }

        private bool IsStaticFieldAssignment()
            => Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.Assign &&
               !TryResolveLocal(Current.Lexeme, out _) && FindOwnStaticField(Current.Lexeme) != null;

        private void ParseStaticFieldAssignment()
        {
            var name = Advance();
            var field = RequireDirectStaticField(name)!;
            if (field.IsReadOnly)
                throw Error(name, $"static readonly field '{field.Name}' is set only by its initializer.");
            Expect(TokenKind.Assign);
            EmitIntConstant(StaticTypeConstant(field.DeclaringClass));
            EmitIntConstant(field.Index);
            var start = _code.Count;
            var valueToken = Current;
            var actual = ParseExpectedExpression(field.Type, field.ClassName);
            actual = AdaptByteLiteral(valueToken, field.Type, actual, start);
            RequireAssignable(valueToken, field.Type, actual, field.ClassName, _lastExpressionClassName);
            Expect(TokenKind.Semicolon);
            EmitStaticFieldSet(start);
        }

        // Direct WASM finds the type and field constants of the value that follows them (decision 0089); the VM ignores the operand.
        private void EmitStaticFieldSet(int valueStart)
            => Emit(EnumOpcode.Syscall, (int)EnumSyscall.StaticFieldSet, _forWasm ? _code.Count - (valueStart - 2) : 0);

        // Type.Member without a call: a public static property, or a rejected direct static field access.
        private bool IsStaticMemberAccess()
            => Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.Dot && Peek(2).Kind == TokenKind.Identifier &&
               Peek(3).Kind != TokenKind.LParen && !TryResolveLocal(Current.Lexeme, out _) &&
               _classes.TryGetValue(Current.Lexeme, out var classInfo) &&
               (classInfo.StaticProperties.Any(property => property.Name == Peek(2).Lexeme) ||
                classInfo.StaticFields.Any(field => field.Name == Peek(2).Lexeme));

        private (ClassSignature Owner, PropertySignature Property) ReadStaticProperty()
        {
            var type = Advance();
            var owner = _classes[type.Lexeme];
            Expect(TokenKind.Dot);
            var member = Expect(TokenKind.Identifier);
            RecordMember(owner.Name, member);
            var property = owner.StaticProperties.FirstOrDefault(candidate => candidate.Name == member.Lexeme);
            if (property == null)
                throw Error(member, $"Static field '{owner.Name}.{member.Lexeme}' is private to its type; read or write it through a public static property.");
            return (owner, property);
        }

        private ExprType ParseStaticPropertyRead()
        {
            var (owner, property) = ReadStaticProperty();
            return EmitStaticPropertyRead(owner, property);
        }

        // .Name in with (Type) (decision 0119)
        private PropertySignature? FindWithStaticProperty(WithContext context, AloeToken member)
        {
            if (context.InstanceSlot != null || !_classes.TryGetValue(context.TypeName, out var owner) ||
                owner.StaticProperties.FirstOrDefault(property => property.Name == member.Lexeme) is not { } property) return null;
            RecordMember(owner.Name, member);
            return property;
        }

        private ExprType EmitStaticPropertyRead(ClassSignature owner, PropertySignature property)
        {
            EmitStaticMemberInvoke(property.Getter, 0, owner.Name);
            _lastExpressionClassName = property.ClassName;
            return property.Type;
        }

        private bool IsStaticPropertyAssignment()
            => IsStaticMemberAccess() && Peek(3).Kind == TokenKind.Assign;

        private void ParseStaticPropertyAssignment()
        {
            var (owner, property) = ReadStaticProperty();
            ParseStaticPropertyAssignment(owner, property);
        }

        private void ParseStaticPropertyAssignment(ClassSignature owner, PropertySignature property)
        {
            var assign = Expect(TokenKind.Assign);
            if (property.Setter == null)
                throw Error(assign, $"Static property '{owner.Name}.{property.Name}' has no setter.");
            var start = _code.Count;
            var valueToken = Current;
            var actual = ParseExpectedExpression(property.Type, property.ClassName);
            actual = AdaptByteLiteral(valueToken, property.Type, actual, start);
            RequireAssignable(valueToken, property.Type, actual, property.ClassName, _lastExpressionClassName);
            Expect(TokenKind.Semicolon);
            EmitStaticMemberInvoke(property.Setter, 1, owner.Name);
        }

        // Synchronous static methods of a type with static state run while owning the type (decision 0069 item 4).
        private void EmitFunctionCall(FunctionSignature function, int argumentCount)
        {
            if (function is { IsStaticMethod: true, IsExtern: false, DeclaringClass: string owner } &&
                _classes.TryGetValue(owner, out var classInfo) && (classInfo.StaticFields.Count > 0 || classInfo.StaticProperties.Count > 0))
            {
                EmitStaticMemberInvoke(function, argumentCount, owner);
                return;
            }
            Emit(EnumOpcode.Call, function.Index);
        }

        private void EmitStaticMemberInvoke(FunctionSignature function, int argumentCount, string owner)
        {
            EmitIntConstant(function.Index);
            EmitIntConstant(argumentCount);
            EmitIntConstant(StaticTypeConstant(owner));
            EmitIntConstant(0); // reserved; it marked getters until decision 0124
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.StaticMemberInvoke);
        }
    }
}
