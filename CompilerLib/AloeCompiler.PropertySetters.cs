using Aloe.CompilerLib.Lexer;
using Aloe.CommonLib.Constants;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private FunctionSignature? ScanScalarPropertySetter(ref int position, ClassSignature owner,
            AloeToken property, ExprType type, string? typeName, bool isStatic)
        {
            if (TokenAt(position).Lexeme != "set") return null;
            var token = TokenAt(position++);
            if (!IsScalarSetterType(type))
                throw Error(token, "Property setters currently support the seven scalar types only.");
            ExpectAt(ref position, TokenKind.LBrace);
            var start = position;
            var depth = 1;
            while (depth > 0)
            {
                var current = TokenAt(position++);
                if (current.Kind == TokenKind.EndOfFile) throw Error(current, "Unterminated property setter.");
                if (current.Kind == TokenKind.LBrace) depth++;
                else if (current.Kind == TokenKind.RBrace) depth--;
            }
            var value = new AloeToken(TokenKind.Identifier, "value", token.Position, token.Line, token.Column, token.SourcePath);
            var setter = new FunctionSignature($"{owner.Name}.set.{property.Lexeme}", _functions.Count,
                new[] { new ParameterSignature(value, type, typeName) }, ExprType.Void,
                start, position - 1, false, DeclaringClass: owner.Name, IsStaticMethod: isStatic);
            _functions.Add(setter);
            return setter;
        }

        private static bool IsScalarSetterType(ExprType type)
            => type is ExprType.Int or ExprType.Bool or ExprType.Byte or ExprType.Char or
                ExprType.Float or ExprType.Decimal or ExprType.String;

        private bool IsScalarPropertyAssignment()
        {
            if (Peek(1).Kind != TokenKind.Dot || Peek(2).Kind != TokenKind.Identifier ||
                Peek(3).Kind != TokenKind.Assign) return false;
            if (Current.Lexeme == "this") // a trait method gets the error of a field (decision 0132)
                return _currentFunction is { DeclaringClass: { } owner, DeclaringTrait: null } &&
                    FindField(owner, Peek(2).Lexeme) == null && FindProperty(owner, Peek(2).Lexeme) != null;
            return Current.Kind == TokenKind.Identifier && TryResolveLocal(Current.Lexeme, out var local) &&
                local.Type == ExprType.Object && (FindProperty(local.ClassName, Peek(2).Lexeme) != null ||
                    FindInterfaceProperty(local.ClassName, Peek(2).Lexeme) != null);
        }

        private void ParseScalarPropertyAssignment()
        {
            var receiver = Advance();
            LocalInfo local;
            if (receiver.Lexeme == "this")
            {
                if (_currentFunction?.DeclaringClass is not string owner || _currentFunction.IsStaticMethod)
                    throw Error(receiver, "this property assignment requires class instance code.");
                local = new LocalInfo(0, ExprType.Object, owner);
            }
            else local = ResolveLocal(receiver);
            Expect(TokenKind.Dot);
            ParsePropertyAssignment(local, Expect(TokenKind.Identifier));
        }

        /// <summary>Decision 0132: in a trait method, with (this) reaches the same members as this.Name.</summary>
        private bool IsThisInTrait(WithContext context) => context.IsThis && _currentFunction?.DeclaringTrait != null;

        // Decision 0108: `.Name = value;` in a with block is `(target).Name = value;`. A field that the current code
        // may assign keeps precedence over a property of the same name.
        private bool IsWithPropertyAssignment(WithContext context, AloeToken member)
        {
            if (_interfaces.ContainsKey(context.TypeName))
                return true;
            if (IsThisInTrait(context) || FindProperty(context.TypeName, member.Lexeme) == null)
                return false;
            var field = FindField(context.TypeName, member.Lexeme);
            if (field == null)
                return true;
            if (_currentFunction?.DeclaringClass is string owner &&
                _classes[owner].Fields.Any(candidate => ReferenceEquals(candidate, field)))
                return false;
            return !IsOwnedSlot(context.InstanceSlot!.Value) || field.IsPrivate || field.IsProtected || !CanOwn(context.TypeName);
        }

        // The receiver and the member token are consumed.
        private void ParsePropertyAssignment(LocalInfo local, AloeToken member)
        {
            RecordMember(local.ClassName, member);
            if (FindInterfaceProperty(local.ClassName, member.Lexeme) is { } contract)
            {
                ParseInterfacePropertyAssignment(local, contract, member);
                return;
            }
            var property = FindProperty(local.ClassName, member.Lexeme)
                ?? throw Error(member, $"'{local.ClassName}.{member.Lexeme}' is not a property.");
            var setter = property.Setter ?? throw Error(member, "Cannot assign a getter-only property.");
            Expect(TokenKind.Assign);
            EmitReceiver(local);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
            var expressionStart = _code.Count;
            var actual = ParseExpectedExpression(property.Type, property.ClassName);
            actual = AdaptByteLiteral(member, property.Type, actual, expressionStart);
            RequireAssignable(member, property.Type, actual, property.ClassName, _lastExpressionClassName);
            Expect(TokenKind.Semicolon);
            Emit(EnumOpcode.Call, setter.Index);
        }
    }
}
