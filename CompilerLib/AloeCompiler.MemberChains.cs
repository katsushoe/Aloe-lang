using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

// Decision 0130: a statement that calls or assigns the last member of a chain, such as this.list.Add(x); or
// this.items[0].Name = v;. The receiver, everything before the last member, is one expression that is evaluated once
// and stays on the stack.
public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private const int StackSlot = -1; // the receiver is already on the stack

        private int _chainEnd = int.MaxValue; // the parser sees the end of the source from this token on

        /// <summary>Suffixes holds the position of the dot or bracket of each member access and index.</summary>
        private sealed record MemberChain(List<int> Suffixes, bool IsAssignment, bool HasMembersOnly)
        {
            public int Last => Suffixes[^1];
        }

        private AloeToken ChainEndToken
        {
            get
            {
                var token = TokenAt(_chainEnd);
                return new AloeToken(TokenKind.EndOfFile, token.Lexeme, token.Position, token.Line, token.Column, token.SourcePath);
            }
        }

        private void EmitReceiver(LocalInfo target)
        {
            if (target.Slot != StackSlot) Emit(EnumOpcode.LoadLocal, target.Slot);
        }

        /// <summary>The member accesses, calls and indexes after a value, from left to right.</summary>
        private ExprType ParseMemberSuffixes(ExprType type)
        {
            while (Current.Kind is TokenKind.Dot or TokenKind.LBracket && _arrayStructAssignmentTarget == null)
            {
                var name = _lastExpressionClassName;
                if (type == ExprType.Struct && Check(TokenKind.Dot))
                    type = ParseStructResultMembers(type, name);
                else if (type != ExprType.Object)
                    return type;
                else if (IsMapType(name))
                    type = ParseMapResultRead();
                else if (TryGetNamedBoxType(name, out _) && Check(TokenKind.Dot))
                    type = ParseNamedBoxMember(name!);
                else if (TryGetArrayElementType(name, out var elementType))
                    type = ParseArrayResultRead(elementType);
                else if (name != null && IsClassOrInterface(name) && Check(TokenKind.Dot))
                    type = ParseReferenceGetters(name);
                else
                    return type;
            }
            return type;
        }

        private MemberChain? FindMemberChain()
        {
            var position = _position;
            var startsWithCall = false;
            if (Current.Lexeme == "this" || Check(TokenKind.Identifier))
            {
                position++;
                if (Check(TokenKind.Identifier) && TokenAt(position).Kind == TokenKind.LParen)
                {
                    startsWithCall = true;
                    position = FindInterfaceFlowGroupEnd(position, TokenKind.LParen, TokenKind.RParen);
                    if (position < 0) return null;
                }
            }
            else if (!Check(TokenKind.Dot))
                return null;

            var suffixes = new List<int>();
            var hasMembersOnly = !startsWithCall;
            var endsWithCall = false;
            while (true)
            {
                if (TokenAt(position).Kind == TokenKind.Dot && TokenAt(position + 1).Kind == TokenKind.Identifier)
                {
                    suffixes.Add(position);
                    position += 2;
                    endsWithCall = TokenAt(position).Kind == TokenKind.LParen;
                    if (!endsWithCall) continue;
                    position = FindInterfaceFlowGroupEnd(position, TokenKind.LParen, TokenKind.RParen);
                }
                else if (TokenAt(position).Kind == TokenKind.LBracket)
                {
                    suffixes.Add(position);
                    endsWithCall = false;
                    position = FindInterfaceFlowGroupEnd(position, TokenKind.LBracket, TokenKind.RBracket);
                }
                else
                    break;
                hasMembersOnly = false;
                if (position < 0) return null;
            }
            if (suffixes.Count < (startsWithCall ? 1 : 2) || TokenAt(suffixes[^1]).Kind != TokenKind.Dot ||
                !endsWithCall && TokenAt(position).Kind != TokenKind.Assign)
                return null;
            return new MemberChain(suffixes, !endsWithCall, hasMembersOnly);
        }

        private bool TryParseChainStatement()
        {
            if (FindMemberChain() is not { } chain) return false;
            var isLocal = TryResolveLocal(Current.Lexeme, out var local);
            if (Check(TokenKind.Identifier) && !isLocal && Peek(1).Kind != TokenKind.LParen && !_classes.ContainsKey(Current.Lexeme))
                return false;
            if (!chain.IsAssignment)
            {
                ParseChainCall(ParseChainReceiver(chain.Last));
                return true;
            }

            // A path inside a struct variable has its own assignment, which rebuilds the variable.
            var structName = Current.Lexeme == "this" ? _constructingStruct?.Name ?? _currentFunction?.DeclaringStruct
                : Check(TokenKind.Dot) ? TryResolveTypeWithMember(Peek(1).Lexeme, out var context) && _structs.ContainsKey(context.TypeName) ? context.TypeName : null
                : isLocal && local.Type == ExprType.Struct ? local.ClassName : null;
            if (structName != null && chain.HasMembersOnly)
                return false;
            if (structName == null && TryParseStructAssignmentInField(chain))
                return true;
            ParseChainAssignment(ParseChainReceiver(chain.Last));
            return true;
        }

        private ExprType ParseChainReceiver(int end)
        {
            var previous = _chainEnd;
            _chainEnd = end;
            try { return ParsePrimary(); }
            finally { _chainEnd = previous; }
        }

        /// <summary>The receiver is on the stack, and the current token is the dot of the member to call.</summary>
        private void ParseChainCall(ExprType type)
        {
            var name = _lastExpressionClassName;
            var receiver = Current;
            var target = new LocalInfo(StackSlot, type, name);
            if (type == ExprType.Task)
                ParseTaskCall(target, receiver, throughThis: false);
            else if (type == ExprType.Struct)
            {
                Expect(TokenKind.Dot);
                var member = Expect(TokenKind.Identifier);
                if (ParseStructMethodCall(_structs[name!], member, requireValue: false) != ExprType.Void)
                    throw Error(member, "Ignoring a non-void struct method result is not supported.");
                Expect(TokenKind.Semicolon);
            }
            else if (type == ExprType.Object && IsPipeTypeName(name))
                ParsePipeMember(target, receiver);
            else if (type == ExprType.Object && IsMapType(name))
                ParseMapMutation(target);
            else if (type == ExprType.Object && name != null &&
                     (name.EndsWith("()", StringComparison.Ordinal) || name.EndsWith("{}", StringComparison.Ordinal)))
                ParseListMutation(target, receiver);
            else
            {
                Expect(TokenKind.Dot);
                var member = Expect(TokenKind.Identifier);
                if (type != ExprType.Object || name == null || !IsClassOrInterface(name))
                    throw Error(member, $"'{member.Lexeme}' cannot be called as a statement on {name ?? FormatType(type)}.");
                var method = _classes.ContainsKey(name)
                    ? FindMethod(name, member.Lexeme)
                    : _interfaces[name].Methods.FirstOrDefault(candidate => candidate.Name == member.Lexeme);
                ParseInstanceMethodCallStatement(target, name, method, member);
            }
        }

        /// <summary>The receiver is on the stack, and the current token is the dot of the member to assign.</summary>
        private void ParseChainAssignment(ExprType type)
        {
            var name = _lastExpressionClassName;
            Expect(TokenKind.Dot);
            var member = Expect(TokenKind.Identifier);
            if (type == ExprType.Struct)
            {
                RecordMember(name, member);
                throw Error(member, $"Cannot assign '{member.Lexeme}' of this struct value: a property, method or function returns a copy. Change a variable and assign the whole value.");
            }
            if (type != ExprType.Object || name == null || !IsClassOrInterface(name))
                throw Error(member, $"'{member.Lexeme}' cannot be assigned on {name ?? FormatType(type)}.");
            ParsePropertyAssignment(new LocalInfo(StackSlot, ExprType.Object, name), member);
        }

        /// <summary>this.p.x = v; where p is a struct field: the value is evaluated first, then p is read, changed and written
        /// back, so changes that the value makes to other fields of p are kept.</summary>
        private bool TryParseStructAssignmentInField(MemberChain chain)
        {
            if (!chain.HasMembersOnly) return false;
            var member = TokenAt(chain.Suffixes[0] + 1);
            var throughThis = Current.Lexeme == "this";
            var isWith = Check(TokenKind.Dot);
            LocalInfo owner;
            if (throughThis)
            {
                if (_currentFunction is not { DeclaringClass: { } className, IsStaticMethod: false }) return false;
                owner = new LocalInfo(0, ExprType.Object, className);
            }
            else if (isWith)
            {
                if (!TryResolveTypeWithMember(member.Lexeme, out var context) || context.InstanceSlot is not int slot ||
                    !_classes.ContainsKey(context.TypeName) || IsWithPropertyAssignment(context, member)) return false;
                owner = new LocalInfo(slot, ExprType.Object, context.TypeName);
            }
            else if (IsOwnedFieldAccess())
                owner = ResolveLocal(Current);
            else
                return false;
            if (FindField(owner.ClassName, member.Lexeme) is not { Type: ExprType.Struct }) return false;

            var ownerToken = Current;
            if (!isWith) Advance();
            Expect(TokenKind.Dot);
            Expect(TokenKind.Identifier);
            if (!throughThis && !isWith && !IsOwnedSlot(owner.Slot))
                throw Error(member, $"Writing field '{member.Lexeme}' of another object requires own ({ownerToken.Lexeme}) or lock ({ownerToken.Lexeme}).");
            var field = throughThis ? ResolveField(owner.ClassName!, member)
                : isWith ? ResolveWithField(owner.ClassName!, member, owner.Slot) : ResolveOwnedField(owner.ClassName!, member);
            RequireWritableField(member, field, throughThis);
            RequireGuardedWrite(member, field, owner.Slot);

            void LoadField()
            {
                Emit(EnumOpcode.LoadLocal, owner.Slot);
                if (!throughThis) Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
                EmitIntConstant(field.Index);
            }
            var copy = DeclareImplicitLocal($"$struct${_nextLocalSlot}", field.Type, field.ClassName);
            Expect(TokenKind.Dot);
            ParseStructFieldAssignment(copy, Expect(TokenKind.Identifier), loadRoot: () =>
            {
                LoadField();
                EmitClassFieldRead(field, throughThis);
                Emit(EnumOpcode.StoreLocal, copy.Slot);
            });
            LoadField();
            Emit(EnumOpcode.LoadLocal, copy.Slot);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ObjectFieldSet);
            return true;
        }
    }
}
