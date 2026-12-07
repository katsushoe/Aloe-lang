using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        /// <summary>Decision 0084 (step 3a): a lexical lock and the counters needed to release it on early exits.
        /// <paramref name="TargetSlot"/> is the local slot of a plain variable target (0 is this in instance code).</summary>
        private sealed record LockScope(int Slot, int LoopCount, int GuardCount, int? TargetSlot, string TypeKey = "", AloeToken? Token = null);
        private readonly Stack<LockScope> _lockScopes = new();

        /// <summary>Local slots owned by the enclosing own blocks (decision 0083, 19.19).</summary>
        private readonly Stack<IReadOnlyList<int>> _ownScopes = new();

        /// <summary>Package of each declaration's internal name (decision 0058); a missing name is package 0.</summary>
        public IReadOnlyDictionary<string, int>? PackagesValue { get; init; }

        private int PackageOf(string name)
            => PackagesValue != null && PackagesValue.TryGetValue(name, out var package) ? package : 0;

        /// <summary><c>lock (target) { ... }</c>: C# lock semantics (decision 0083). The VM releases the lock when an
        /// exception leaves the block; the compiler emits LockExit on normal and early exits.</summary>
        private bool ParseLockStatement()
        {
            var token = Advance(); // lock
            if (_forWasm)
                throw Error(token, "lock is not supported in direct WASM yet (decision 0083, migration step 6).");
            if (_currentFunction?.DeclaringStruct != null || _constructingStruct != null)
                throw Error(token, "lock is not supported in struct code.");
            Expect(TokenKind.LParen);
            int? targetSlot = null;
            if (Peek(1).Kind == TokenKind.RParen)
            {
                if (Current.Lexeme == "this" && _currentFunction is { DeclaringClass: not null, IsStaticMethod: false })
                    targetSlot = 0;
                else if (Current.Kind == TokenKind.Identifier && TryResolveLocal(Current.Lexeme, out var targetLocal))
                    targetSlot = targetLocal.Slot;
            }
            var targetToken = Current;
            ExprType type;
            if (targetSlot == 0 && Current.Lexeme == "this")
            {
                Advance();
                Emit(EnumOpcode.LoadLocal, 0);
                _lastExpressionClassName = _currentFunction!.DeclaringClass;
                type = _classes[_currentFunction.DeclaringClass!].IsTask ? ExprType.Task : ExprType.Object;
            }
            else type = ParseExpression();
            if (type is not (ExprType.Object or ExprType.Task))
                throw Error(targetToken, $"lock requires a reference type; {FormatType(type)} is a value type.");
            Expect(TokenKind.RParen);
            var typeKey = _lastExpressionClassName ?? FormatType(type);
            WarnLockOrder(targetToken, typeKey);
            if (targetSlot == 0 && _currentFunction is { IsGuarded: true } guardedMethod)
                Warn(targetToken, LockThisInGuardedWarning,
                    $"lock (this) inside guarded method '{guardedMethod.Name}' is redundant: its callers already hold lock (this).");
            var slot = AllocateFinallyTemp(type, _lastExpressionClassName);
            Emit(EnumOpcode.StoreLocal, slot);
            Emit(EnumOpcode.LoadLocal, slot);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.LockEnter);
            _lockScopes.Push(new LockScope(slot, _loops.Count, _finallyGuards.Count, targetSlot, typeKey, targetToken));
            bool canContinue;
            try { canContinue = ParseBlock(); }
            finally { _lockScopes.Pop(); }
            if (canContinue) EmitLockExit(slot);
            return canContinue;
        }

        private void EmitLockExit(int slot)
        {
            Emit(EnumOpcode.LoadLocal, slot);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.LockExit);
        }

        /// <summary>Releases the locks that a return, break or continue leaves before it transfers control.</summary>
        private void EmitLockExitsForTransfer(FinallyTransferKind kind, LoopContext? loop, FinallyGuard? guard)
        {
            if (_lockScopes.Count == 0) return;
            var guardCount = -1;
            if (guard != null)
            {
                var guards = _finallyGuards.ToArray(); // innermost first
                guardCount = guards.Length - Array.IndexOf(guards, guard);
            }
            foreach (var scope in _lockScopes) // innermost first
            {
                var exited = guard != null ? scope.GuardCount >= guardCount
                    : kind == FinallyTransferKind.Return || scope.LoopCount >= _loops.Count;
                if (!exited) break;
                EmitLockExit(scope.Slot);
            }
        }

        private void RequireNoHeldLock(AloeToken token, string operation)
        {
            if (_lockScopes.Count != 0)
                throw Error(token, $"{operation} cannot be called while holding a lock.");
        }

        // ---- declarations: owners and guarded ----

        /// <summary><c>class C owners A, B { ... }</c>: the classes and interfaces outside the package that may own C.</summary>
        private void CollectClassOwners(ClassSignature classInfo, ref int position)
        {
            var ownersToken = TokenAt(position);
            if (ownersToken.Lexeme != "owners" || ownersToken.Kind != TokenKind.Keyword)
                return;
            if (_forWasm)
                throw Error(ownersToken, "owners is not supported in direct WASM yet (decision 0083, migration step 6).");
            position++;
            while (true)
            {
                var name = TokenAt(position++);
                if (name.Kind != TokenKind.Identifier)
                    throw Error(name, "Expected a class or interface name in owners.");
                if (classInfo.Owners.Any(owner => owner.Lexeme == name.Lexeme))
                    throw Error(name, $"'{name.Lexeme}' is listed more than once in owners.");
                classInfo.Owners.Add(name);
                if (TokenAt(position).Kind != TokenKind.Comma)
                    break;
                position++;
            }
        }

        /// <summary>owners may name classes declared later, so the names are checked after all declarations.</summary>
        private void ValidateClassOwners()
        {
            foreach (var classInfo in _classes.Values)
                foreach (var owner in classInfo.Owners)
                {
                    if (owner.Lexeme == classInfo.Name)
                        throw Error(owner, $"Class '{classInfo.Name}' does not need to list itself in owners.");
                    if (!_classes.ContainsKey(owner.Lexeme) && !_interfaces.ContainsKey(owner.Lexeme))
                        throw Error(owner, $"owners entry '{owner.Lexeme}' is not a declared class or interface.");
                    if (_interfaces.ContainsKey(owner.Lexeme) && PackageOf(owner.Lexeme) != PackageOf(classInfo.Name))
                        Warn(owner, ForeignInterfaceOwnerWarning,
                            $"owners of class '{classInfo.Name}' lists interface '{owner.Lexeme}' from another package: every class that implements it, including ones added later, can own '{classInfo.Name}'.");
                }
        }

        private void ValidateGuardedMember(AloeToken guardedToken, string memberKind, bool isStatic, bool isReadonly,
            bool isPublic, bool isAsync, ClassSignature classInfo)
        {
            if (_forWasm)
                throw Error(guardedToken, "guarded is not supported in direct WASM yet (decision 0083, migration step 6).");
            switch (memberKind)
            {
                case "field":
                    if (isStatic)
                        throw Error(guardedToken, "guarded is valid only on instance fields.");
                    if (isReadonly)
                        throw Error(guardedToken, "guarded readonly field is meaningless: a readonly field is written only in the constructor.");
                    return;
                case "method":
                    if (isStatic)
                        throw Error(guardedToken, "guarded is valid only on instance methods.");
                    if (isPublic || isAsync)
                        throw Error(guardedToken, $"guarded public async methods are not available until migration step 5 (decision 0084); declare a private or protected guarded method in class '{classInfo.Name}'.");
                    return;
                default:
                    throw Error(guardedToken, "guarded is valid only on fields and methods.");
            }
        }

        // ---- own blocks and ownership ----

        /// <summary><c>own (a, b) { ... }</c>: compile-time permission to touch the fields of a and b; the short form .name reads them.</summary>
        private bool ParseOwnStatement()
        {
            var token = Advance(); // own
            if (_forWasm)
                throw Error(token, "own is not supported in direct WASM yet (decision 0083, migration step 6).");
            if (_currentFunction?.DeclaringStruct != null || _constructingStruct != null)
                throw Error(token, "own is not supported in struct code.");
            Expect(TokenKind.LParen);
            var contexts = new List<WithContext>();
            var slots = new List<int>();
            while (true)
            {
                if (Current.Lexeme == "this")
                    throw Error(Current, "this needs no own block.");
                var nameToken = Expect(TokenKind.Identifier);
                var local = ResolveLocal(nameToken);
                if (local.Type != ExprType.Object || local.ClassName == null ||
                    !_classes.TryGetValue(local.ClassName, out var classInfo) || classInfo.IsTask)
                    throw Error(nameToken, $"own requires a variable of a class type; '{nameToken.Lexeme}' is {FormatType(local.Type)}.");
                RequireCanOwn(nameToken, classInfo.Name);
                if (slots.Contains(local.Slot))
                    throw Error(nameToken, $"'{nameToken.Lexeme}' is listed more than once in own.");
                contexts.Add(new WithContext(classInfo.Name, local.Slot));
                slots.Add(local.Slot);
                if (!Check(TokenKind.Comma))
                    break;
                Advance();
            }
            Expect(TokenKind.RParen);
            Expect(TokenKind.LBrace);

            EnterScope();
            _typeWithScopes.Push(contexts);
            _ownScopes.Push(slots);
            bool canFallThrough;
            try { canFallThrough = ParseStatementBlockContents("own block"); }
            finally
            {
                _ownScopes.Pop();
                _typeWithScopes.Pop();
            }
            ExitScope();
            Expect(TokenKind.RBrace);
            return canFallThrough;
        }

        /// <summary>A slot is owned inside own(x) and inside lock(x) on the same variable.</summary>
        private bool IsOwnedSlot(int slot)
            => _ownScopes.Any(scope => scope.Contains(slot)) || _lockScopes.Any(scope => scope.TargetSlot == slot);

        private bool CanOwn(string targetClassName)
        {
            var function = _currentFunction;
            var currentClass = function?.DeclaringClass;
            var currentPackage = currentClass != null ? PackageOf(currentClass)
                : function == null || function.IsMain ? 0 : PackageOf(function.Name);
            if (PackageOf(targetClassName) == currentPackage)
                return true;
            if (currentClass == null || !_classes.TryGetValue(targetClassName, out var target))
                return false;
            var candidates = new HashSet<string>(StringComparer.Ordinal);
            var interfaces = new Stack<string>();
            for (var name = currentClass; name != null && _classes.TryGetValue(name, out var classInfo); name = classInfo.BaseClassName)
            {
                candidates.Add(name);
                foreach (var interfaceName in classInfo.Interfaces)
                    interfaces.Push(interfaceName);
            }
            while (interfaces.TryPop(out var interfaceName))
                if (candidates.Add(interfaceName) && _interfaces.TryGetValue(interfaceName, out var interfaceInfo))
                    foreach (var parent in interfaceInfo.Parents)
                        interfaces.Push(parent);
            return target.Owners.Any(owner => candidates.Contains(owner.Lexeme));
        }

        private void RequireCanOwn(AloeToken token, string targetClassName)
        {
            if (CanOwn(targetClassName))
                return;
            var owner = _currentFunction?.DeclaringClass ?? (_currentFunction is { IsMain: false } function ? function.Name : "main");
            throw Error(token, $"'{owner}' cannot own class '{targetClassName}': it is in another package and not listed in its owners.");
        }

        /// <summary>A field of another object reached through an owned variable (decision 0083, 19.20).</summary>
        private FieldSignature ResolveOwnedField(string className, AloeToken member)
        {
            var field = ResolveField(className, member);
            var currentClass = _currentFunction?.DeclaringClass;
            if (currentClass != null && _classes[currentClass].Fields.Any(candidate => ReferenceEquals(candidate, field)))
                return field; // same declaring class: the existing with rule
            if (field.IsPrivate)
                throw Error(member, $"private field '{className}.{member.Lexeme}' can be used only through this.");
            if (field.IsProtected)
                throw Error(member, $"protected field '{className}.{member.Lexeme}' can be used only through this.");
            RequireCanOwn(member, className);
            return field;
        }

        private bool IsOwnedFieldAccess()
            => Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.Dot && Peek(2).Kind == TokenKind.Identifier &&
               TryResolveLocal(Current.Lexeme, out var local) && local.Type == ExprType.Object && local.ClassName != null &&
               _classes.TryGetValue(local.ClassName, out var classInfo) && !classInfo.IsTask &&
               FindProperty(local.ClassName, Peek(2).Lexeme) == null && FindField(local.ClassName, Peek(2).Lexeme) != null;

        private bool IsOwnedFieldAssignment() => IsOwnedFieldAccess() && Peek(3).Kind == TokenKind.Assign;

        /// <summary><c>x.f = v;</c> inside own(x) or lock(x).</summary>
        private void ParseOwnedFieldAssignment()
        {
            var nameToken = Advance();
            var local = ResolveLocal(nameToken);
            Expect(TokenKind.Dot);
            var member = Expect(TokenKind.Identifier);
            if (!IsOwnedSlot(local.Slot))
                throw Error(member, $"Writing field '{member.Lexeme}' of another object requires own ({nameToken.Lexeme}) or lock ({nameToken.Lexeme}).");
            var field = ResolveOwnedField(local.ClassName!, member);
            RequireWritableField(member, field, throughThis: false);
            RequireGuardedWrite(member, field, local.Slot);
            Expect(TokenKind.Assign);
            Emit(EnumOpcode.LoadLocal, local.Slot);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
            EmitIntConstant(field.Index);
            var expressionStart = _code.Count;
            var actualType = ParseExpectedExpression(field.Type, field.ClassName);
            actualType = AdaptByteLiteral(member, field.Type, actualType, expressionStart);
            RequireAssignable(member, field.Type, actualType, field.ClassName, _lastExpressionClassName);
            Expect(TokenKind.Semicolon);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ObjectFieldSet);
        }

        /// <summary><c>x.f</c> read inside own(x) or lock(x); the receiver is already on the stack.</summary>
        private ExprType ParseOwnedFieldRead(LocalInfo target, AloeToken targetToken, AloeToken member)
        {
            if (!IsOwnedSlot(target.Slot))
                throw Error(member, $"Reading field '{member.Lexeme}' of another object requires own ({targetToken.Lexeme}) or lock ({targetToken.Lexeme}); outside them use a public property.");
            var field = ResolveOwnedField(target.ClassName!, member);
            WarnGuardedTornRead(member, field, target.Slot);
            EmitIntConstant(field.Index);
            EmitClassFieldRead(field, throughThis: false);
            _lastExpressionClassName = field.ClassName;
            return field.Type;
        }

        // ---- guarded checks ----

        /// <summary>A guarded field is written only inside lock(x) on the same variable, in a guarded method
        /// (fields of this) or in a constructor (fields of this).</summary>
        private void RequireGuardedWrite(AloeToken member, FieldSignature field, int slot)
        {
            if (!field.IsGuarded)
                return;
            var function = _currentFunction;
            var isThis = slot == 0 && function is { DeclaringClass: not null, IsStaticMethod: false };
            if (isThis && (function!.IsConstructor || function.IsGuarded))
                return;
            if (_lockScopes.Any(scope => scope.TargetSlot == slot))
                return;
            var target = isThis ? "this" : "the same variable";
            throw Error(member, $"guarded field '{field.Name}' can be written only inside lock ({target}), a guarded method or a constructor.");
        }

        /// <summary>this.m() for a guarded method needs lock(this) or a guarded caller.</summary>
        private void RequireGuardedCall(AloeToken member, FunctionSignature method)
        {
            if (!method.IsGuarded)
                return;
            if (_currentFunction is { IsGuarded: true } || _lockScopes.Any(scope => scope.TargetSlot == 0))
                return;
            throw Error(member, $"guarded method '{member.Lexeme}' can be called only inside lock (this) or from another guarded method.");
        }

        // ---- step 3b warnings (decision 0084, language spec 19.24) ----

        private const string LockOrderWarning = "lock-order";
        private const string LockThisInGuardedWarning = "lock-this-in-guarded";
        private const string GuardedTornReadWarning = "guarded-torn-read";
        private const string ForeignInterfaceOwnerWarning = "owners-foreign-interface";

        /// <summary>Nested lock pairs (outer type, inner type) seen so far, with the inner lock's token.</summary>
        private readonly Dictionary<(string Outer, string Inner), AloeToken> _lockOrders = new();

        /// <summary>Lock targets are compared by their static type (user decision 2026-12-07): nesting B inside A in one
        /// place and A inside B in another warns, because two threads taking them in opposite orders can deadlock.</summary>
        private void WarnLockOrder(AloeToken token, string innerType)
        {
            foreach (var outer in _lockScopes)
            {
                if (outer.TypeKey == innerType || outer.TypeKey.Length == 0)
                    continue;
                _lockOrders.TryAdd((outer.TypeKey, innerType), token);
                if (_lockOrders.TryGetValue((innerType, outer.TypeKey), out var reversed))
                    Warn(token, LockOrderWarning,
                        $"lock order: '{innerType}' is locked inside '{outer.TypeKey}' here, but '{outer.TypeKey}' is locked inside '{innerType}' at {reversed.Location}; taking nested locks in opposite orders can deadlock.");
            }
        }

        /// <summary>A guarded decimal or struct field read without its lock can observe a half-written value.</summary>
        private void WarnGuardedTornRead(AloeToken member, FieldSignature field, int slot)
        {
            if (!field.IsGuarded || field.Type is not (ExprType.Decimal or ExprType.Struct))
                return;
            var function = _currentFunction;
            var isThis = slot == 0 && function is { DeclaringClass: not null, IsStaticMethod: false };
            if (isThis && (function!.IsConstructor || function.IsGuarded))
                return;
            if (_lockScopes.Any(scope => scope.TargetSlot == slot))
                return;
            var target = isThis ? "this" : "the same variable";
            Warn(member, GuardedTornReadWarning,
                $"guarded {FormatType(field.Type)} field '{field.Name}' is read outside lock ({target}); another thread can be writing it, so the value may be torn.");
        }

        /// <summary>A locked or owned variable cannot be reassigned inside its block, so the target stays the same object.</summary>
        private void RequireNotLockedTarget(AloeToken name, int slot)
        {
            if (_lockScopes.Any(scope => scope.TargetSlot == slot) || _ownScopes.Any(scope => scope.Contains(slot)))
                throw Error(name, $"'{name.Lexeme}' cannot be reassigned inside lock or own on it.");
        }
    }
}
