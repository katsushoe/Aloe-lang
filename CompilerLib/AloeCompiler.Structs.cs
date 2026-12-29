using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed record StructSignature(string Name, List<FieldSignature> Fields)
    {
        public FunctionSignature? Constructor { get; set; }
        public List<MethodSignature> Methods { get; } = new();
        public List<PropertySignature> Properties { get; } = new();
    }

    private sealed partial class Parser
    {
        private readonly Dictionary<string, StructSignature> _structs = new(StringComparer.Ordinal);
        private readonly Dictionary<int, int> _structEndPositions = new();
        private StructSignature? _constructingStruct;
        private readonly Dictionary<string, LocalInfo> _constructorFields = new(StringComparer.Ordinal);
        private readonly HashSet<string> _initializedConstructorFields = new(StringComparer.Ordinal);

        private void CollectStructSignatures()
        {
            _structs.Clear();
            _structs.Add("ExceptionInfo", new StructSignature("ExceptionInfo", new()
            {
                new FieldSignature("Message", 0, ExprType.String),
                new FieldSignature("TypeName", 1, ExprType.String)
            }));
            RegisterBuiltinExceptionTypes();
            RegisterErrorStruct();
            _structEndPositions.Clear();
            var starts = new List<(int Start, int Body, string Name)>();
            var position = 0;
            var depth = 0;
            while (TokenAt(position).Kind != TokenKind.EndOfFile)
            {
                var start = position;
                if (depth == 0 && TokenAt(position).Lexeme == "sealed" && TokenAt(position + 1).Lexeme == "struct")
                    position++;
                if (depth == 0 && TokenAt(position).Lexeme == "struct")
                {
                    position++;
                    var name = TokenAt(position++);
                    if (name.Kind != TokenKind.Identifier || TryGetNamedBoxType(name.Lexeme, out _) || _enumMembers.ContainsKey(name.Lexeme) ||
                        !_structs.TryAdd(name.Lexeme, new StructSignature(name.Lexeme, new())))
                        throw Error(name, "Struct name must be a unique type identifier.");
                    ExpectAt(ref position, TokenKind.LBrace);
                    starts.Add((start, position, name.Lexeme));
                    depth++;
                    continue;
                }
                if (depth == 0 && TokenAt(position).Lexeme == "exception")
                {
                    var collected = starts.FindIndex(declaration => declaration.Start == start);
                    if (collected >= 0) position = starts[collected].Body;
                    else CollectExceptionHeader(ref position, starts);
                    depth++;
                    continue;
                }
                if (TokenAt(position).Kind == TokenKind.LBrace) depth++;
                if (TokenAt(position).Kind == TokenKind.RBrace) depth--;
                position++;
            }
            foreach (var declaration in starts)
            {
                position = declaration.Body;
                var signature = _structs[declaration.Name];
                InheritExceptionFields(signature);
                while (TokenAt(position).Kind != TokenKind.RBrace)
                {
                    if (TokenAt(position).Lexeme == "construct")
                    {
                        RejectExceptionMember(signature, TokenAt(position));
                        CollectStructConstructor(signature, ref position);
                        continue;
                    }
                    if (TokenAt(position).Lexeme == "method")
                    {
                        RejectExceptionMember(signature, TokenAt(position));
                        CollectStructMethod(signature, ref position);
                        continue;
                    }
                    if (TokenAt(position).Lexeme == "public" && TokenAt(position + 1).Lexeme == "property")
                    {
                        RejectExceptionMember(signature, TokenAt(position));
                        CollectStructProperty(signature, ref position);
                        continue;
                    }
                    var isReadOnly = TokenAt(position).Lexeme == "readonly";
                    if (isReadOnly)
                    {
                        if (IsExceptionType(signature.Name))
                            throw Error(TokenAt(position), "Exception fields cannot be readonly.");
                        position++;
                    }
                    ExpectLexemeAt(ref position, "field");
                    var name = TokenAt(position++);
                    if (name.Kind != TokenKind.Identifier || signature.Fields.Any(f => f.Name == name.Lexeme))
                        throw Error(name, "Struct field name must be a unique identifier.");
                    ExpectAt(ref position, TokenKind.Colon);
                    var type = ScanType(ref position, allowVoid: false, out var typeName);
                    if (type is not (ExprType.Int or ExprType.Byte or ExprType.Char or ExprType.Float or ExprType.Decimal or ExprType.Bool or ExprType.String or ExprType.Enum or ExprType.Struct))
                        throw Error(name, "Struct fields support primitive values, enums and other structs; references are forbidden.");
                    if (IsExceptionType(typeName))
                        throw Error(name, "Exception types cannot be used as struct or exception fields.");
                    FunctionSignature? initializer = null;
                    if (TokenAt(position).Kind == TokenKind.Assign)
                    {
                        if (IsExceptionType(signature.Name))
                            throw Error(TokenAt(position), "Exception fields do not support initializers.");
                        initializer = CollectFieldInitializer(ref position, $"{signature.Name}.$init.{name.Lexeme}",
                            name, type, typeName, declaringClass: null);
                    }
                    ExpectAt(ref position, TokenKind.Semicolon);
                    signature.Fields.Add(new FieldSignature(name.Lexeme, signature.Fields.Count, type, typeName,
                        isReadOnly, Initializer: initializer, DeclaringStruct: signature.Name));
                }
                var duplicateMember = signature.Fields.Select(field => field.Name)
                    .Concat(signature.Methods.Select(method => method.Name))
                    .Concat(signature.Properties.Select(property => property.Name))
                    .GroupBy(member => member, StringComparer.Ordinal)
                    .FirstOrDefault(group => group.Count() > 1);
                if (duplicateMember != null)
                    throw new AloeCompileException($"Struct '{signature.Name}' has duplicate member '{duplicateMember.Key}'.");
                _structEndPositions.Add(declaration.Start, position + 1);
            }
            foreach (var signature in _structs.Values)
                CheckStructCycle(signature, new HashSet<string>(StringComparer.Ordinal));
        }

        private void CollectStructMethod(StructSignature signature, ref int position)
        {
            position++; // method
            var name = TokenAt(position++);
            if (name.Kind != TokenKind.Identifier || signature.Methods.Any(method => method.Name == name.Lexeme))
                throw Error(name, "Struct method names must be unique identifiers.");
            ExpectAt(ref position, TokenKind.LParen);
            var parameters = new List<ParameterSignature>();
            if (TokenAt(position).Kind != TokenKind.RParen)
            {
                while (true)
                {
                    var parameterName = TokenAt(position++);
                    if (parameterName.Kind != TokenKind.Identifier || parameterName.Lexeme == "this" ||
                        parameters.Any(parameter => parameter.Name.Lexeme == parameterName.Lexeme))
                        throw Error(parameterName, "Struct method parameter names must be unique identifiers.");
                    ExpectAt(ref position, TokenKind.Colon);
                    var parameterType = ScanType(ref position, allowVoid: false, out var parameterClassName);
                    if (parameterType is not (ExprType.Int or ExprType.Byte or ExprType.Char or ExprType.Float or ExprType.Decimal or ExprType.Bool or ExprType.Enum or ExprType.Struct))
                        throw Error(parameterName, "Struct methods support primitive values, enums and structs as parameters.");
                    parameters.Add(new ParameterSignature(parameterName, parameterType, parameterClassName));
                    if (TokenAt(position).Kind != TokenKind.Comma) break;
                    position++;
                }
            }
            ExpectAt(ref position, TokenKind.RParen);
            ExpectAt(ref position, TokenKind.Colon);
            var returnType = ScanType(ref position, allowVoid: true, out var returnClassName);
            if (returnType is not (ExprType.Void or ExprType.Int or ExprType.Byte or ExprType.Char or ExprType.Float or ExprType.Decimal or ExprType.Bool or ExprType.Enum or ExprType.Struct))
                throw Error(name, "Struct methods support void, primitive values, enums and structs as return values.");
            ExpectAt(ref position, TokenKind.LBrace);
            var bodyStart = position;
            var depth = 1;
            while (depth > 0)
            {
                var bodyToken = TokenAt(position++);
                if (bodyToken.Kind == TokenKind.EndOfFile)
                    throw Error(bodyToken, $"Unexpected end of file in struct method '{signature.Name}.{name.Lexeme}'.");
                if (bodyToken.Kind == TokenKind.LBrace) depth++;
                else if (bodyToken.Kind == TokenKind.RBrace) depth--;
            }
            var function = new FunctionSignature($"{signature.Name}.{name.Lexeme}", _functions.Count, parameters,
                returnType, bodyStart, position - 1, false, ReturnClassName: returnClassName, DeclaringStruct: signature.Name);
            signature.Methods.Add(new MethodSignature(name.Lexeme, function));
            _functions.Add(function);
        }

        private void CollectStructProperty(StructSignature signature, ref int position)
        {
            position++; // public
            position++; // property
            var name = TokenAt(position++);
            if (name.Kind != TokenKind.Identifier || signature.Properties.Any(property => property.Name == name.Lexeme) ||
                signature.Methods.Any(method => method.Name == name.Lexeme))
                throw Error(name, "Struct property names must be unique identifiers.");
            ExpectAt(ref position, TokenKind.Colon);
            var propertyType = ScanType(ref position, allowVoid: false, out var propertyClassName);
            if (propertyType is not (ExprType.Int or ExprType.Byte or ExprType.Char or ExprType.Float or ExprType.Decimal or ExprType.Bool or ExprType.Enum or ExprType.Struct))
                throw Error(name, "Struct properties support primitive values, enums and structs as return values.");
            ExpectAt(ref position, TokenKind.LBrace);
            var getToken = TokenAt(position++);
            if (getToken.Lexeme != "get")
                throw Error(getToken, "Struct properties must declare a getter.");
            var (bodyStart, bodyEnd) = ScanStructAccessorBody(signature, name, ref position);
            var getter = new FunctionSignature(
                Name: $"{signature.Name}.get.{name.Lexeme}",
                Index: _functions.Count,
                Parameters: Array.Empty<ParameterSignature>(),
                ReturnType: propertyType,
                BodyStart: bodyStart,
                BodyEnd: bodyEnd,
                IsMain: false,
                ReturnClassName: propertyClassName,
                DeclaringStruct: signature.Name);
            _functions.Add(getter);
            var setter = CollectStructSetter(signature, name, propertyType, propertyClassName, ref position);
            if (TokenAt(position).Kind != TokenKind.RBrace)
                throw Error(TokenAt(position), "A struct property has get { ... } and, after it, an optional set { ... }.");
            position++; // property }
            signature.Properties.Add(new PropertySignature(name.Lexeme, propertyType, propertyClassName, getter, setter));
        }

        private (int Start, int End) ScanStructAccessorBody(StructSignature signature, AloeToken property, ref int position)
        {
            ExpectAt(ref position, TokenKind.LBrace);
            var start = position;
            var depth = 1;
            while (depth > 0)
            {
                var token = TokenAt(position++);
                if (token.Kind == TokenKind.EndOfFile)
                    throw Error(token, $"Unexpected end of file in struct property '{signature.Name}.{property.Lexeme}'.");
                if (token.Kind == TokenKind.LBrace) depth++;
                else if (token.Kind == TokenKind.RBrace) depth--;
            }
            return (start, position - 1);
        }

        private void CollectStructConstructor(StructSignature signature, ref int position)
        {
            var token = TokenAt(position++);
            if (signature.Constructor != null) throw Error(token, "Only one struct constructor is supported.");
            ExpectAt(ref position, TokenKind.LParen);
            var parameters = new List<ParameterSignature>();
            while (TokenAt(position).Kind != TokenKind.RParen)
            {
                var name = TokenAt(position++);
                if (name.Kind != TokenKind.Identifier || parameters.Any(p => p.Name.Lexeme == name.Lexeme))
                    throw Error(name, "Constructor parameter names must be unique identifiers.");
                ExpectAt(ref position, TokenKind.Colon);
                var type = ScanType(ref position, false, out var typeName);
                if (type is not (ExprType.Int or ExprType.Byte or ExprType.Char or ExprType.Float or ExprType.Decimal or ExprType.Bool or ExprType.Enum or ExprType.Struct))
                    throw Error(name, "Struct constructor parameters support primitive values, enums and structs.");
                parameters.Add(new ParameterSignature(name, type, typeName));
                if (TokenAt(position).Kind != TokenKind.Comma) break;
                position++;
                if (TokenAt(position).Kind == TokenKind.RParen) throw Error(TokenAt(position), "Expected constructor parameter after comma.");
            }
            ExpectAt(ref position, TokenKind.RParen);
            ExpectAt(ref position, TokenKind.LBrace);
            var start = position;
            var depth = 1;
            while (depth > 0)
            {
                var current = TokenAt(position++);
                if (current.Kind == TokenKind.EndOfFile) throw Error(current, "Unterminated struct constructor.");
                if (current.Kind == TokenKind.LBrace) depth++;
                if (current.Kind == TokenKind.RBrace) depth--;
            }
            var function = new FunctionSignature($"{signature.Name}.construct", _functions.Count, parameters,
                ExprType.Struct, start, position - 1, false, IsConstructor: true, ReturnClassName: signature.Name);
            signature.Constructor = function;
            _functions.Add(function);
        }

        private bool CompileStructConstructor(FunctionSignature function)
        {
            if (!function.IsConstructor || function.DeclaringClass != null) return false;
            var signature = _structs[function.ReturnClassName!];
            _constructingStruct = signature;
            _constructorFields.Clear();
            _initializedConstructorFields.Clear();
            foreach (var field in signature.Fields)
                _constructorFields.Add(field.Name, DeclareImplicitLocal($"$field${field.Index}", field.Type, field.ClassName));
            foreach (var field in signature.Fields)
            {
                if (field.Initializer == null) continue;
                Emit(EnumOpcode.Call, field.Initializer.Index);
                Emit(EnumOpcode.StoreLocal, _constructorFields[field.Name].Slot);
                _initializedConstructorFields.Add(field.Name);
            }
            var canFallThrough = true;
            while (_position < function.BodyEnd)
            {
                var enclosingFlowReachability = _interfaceFlowReachable;
                var enclosingWriteReachability = _interfaceWriteReachable;
                _interfaceFlowReachable = enclosingFlowReachability && canFallThrough;
                _interfaceWriteReachable = enclosingWriteReachability && canFallThrough;
                AnswerCompletion();
                if (Current.Lexeme == "this" && Peek(1).Kind == TokenKind.Dot)
                {
                    ParseStructConstructorThisAssignment(signature);
                }
                else
                {
                    if (Current.Lexeme is "with")
                        throw Error(Current, "Struct constructors currently reject with blocks.");
                    var statementCanFallThrough = ParseStatement();
                    if (canFallThrough) canFallThrough = statementCanFallThrough;
                }
                _interfaceFlowReachable = enclosingFlowReachability;
                _interfaceWriteReachable = enclosingWriteReachability;
            }
            if (canFallThrough)
            {
                RequireAllConstructorFieldsInitialized(signature, Current);
                EmitStructConstructorValue(signature);
                Emit(EnumOpcode.Return);
            }
            _constructingStruct = null;
            return true;
        }

        private void ParseStructConstructorThisAssignment(StructSignature signature)
        {
            Advance(); // this
            Expect(TokenKind.Dot);
            var rootMember = Expect(TokenKind.Identifier);
            if (FindStructProperty(signature.Name, rootMember) != null)
                throw Error(rootMember, $"A struct constructor cannot assign its own property '{rootMember.Lexeme}'; assign the fields.");
            var rootField = ResolveStructField(signature.Name, rootMember);
            var root = _constructorFields[rootField.Name];
            var path = new List<AloeToken>();
            while (Check(TokenKind.Dot))
            {
                Advance();
                path.Add(Expect(TokenKind.Identifier));
            }

            if (path.Count == 0)
            {
                Expect(TokenKind.Assign);
                var start = _code.Count;
                var type = ParseExpectedExpression(rootField.Type, rootField.ClassName);
                var typeName = _lastExpressionClassName;
                type = AdaptByteLiteral(rootMember, rootField.Type, type, start);
                RequireAssignable(rootMember, rootField.Type, type, rootField.ClassName, typeName);
                Emit(EnumOpcode.StoreLocal, root.Slot);
                _initializedConstructorFields.Add(rootField.Name);
                Expect(TokenKind.Semicolon);
                return;
            }

            if (!_initializedConstructorFields.Contains(rootField.Name))
                throw Error(rootMember, "Nested constructor assignment requires the containing field to be initialized first.");
            ParseStructFieldAssignment(root, path);
        }

        private void ParseStructConstructorReturn(StructSignature signature)
        {
            var token = Advance(); // return
            if (!Check(TokenKind.Semicolon))
                throw Error(token, "Struct constructor return does not accept a value; use 'return;' after initializing every field.");
            RequireAllConstructorFieldsInitialized(signature, token);
            Expect(TokenKind.Semicolon);
            EmitStructConstructorValue(signature);
            Emit(EnumOpcode.Return);
        }

        private void RequireAllConstructorFieldsInitialized(StructSignature signature, AloeToken token)
        {
            if (_initializedConstructorFields.Count != signature.Fields.Count)
                throw Error(token, "Struct constructors must initialize every field before returning.");
        }

        private void EmitStructConstructorValue(StructSignature signature)
        {
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(signature.Name)));
            foreach (var field in signature.Fields) Emit(EnumOpcode.LoadLocal, _constructorFields[field.Name].Slot);
            Emit(EnumOpcode.StructCreate, signature.Fields.Count);
        }

        private HashSet<string> CaptureConstructorInitialization()
            => new(_initializedConstructorFields, StringComparer.Ordinal);

        private void RestoreConstructorInitialization(IEnumerable<string> initialized)
        {
            _initializedConstructorFields.Clear();
            _initializedConstructorFields.UnionWith(initialized);
        }

        private void MergeConstructorInitialization(
            IEnumerable<string> first,
            IEnumerable<string> second,
            bool firstFallsThrough,
            bool secondFallsThrough)
        {
            if (!firstFallsThrough && !secondFallsThrough)
            {
                _initializedConstructorFields.Clear();
                return;
            }
            if (!firstFallsThrough)
            {
                RestoreConstructorInitialization(second);
                return;
            }
            if (!secondFallsThrough)
            {
                RestoreConstructorInitialization(first);
                return;
            }
            var definitelyInitialized = new HashSet<string>(first, StringComparer.Ordinal);
            definitelyInitialized.IntersectWith(second);
            RestoreConstructorInitialization(definitelyInitialized);
        }

        private void MergeConstructorBranch(HashSet<string> before, HashSet<string> thenState, bool thenFallsThrough, bool hasElse)
        {
            if (!TracksConstructorFields) return;
            if (!hasElse)
            {
                MergeConstructorInitialization(thenState, before, thenFallsThrough, secondFallsThrough: true);
                return;
            }
            var elseState = CaptureConstructorInitialization();
            MergeConstructorInitialization(thenState, elseState, thenFallsThrough, secondFallsThrough: true);
        }

        private void MergeConstructorBranch(HashSet<string> thenState, bool thenFallsThrough,
            HashSet<string> elseState, bool elseFallsThrough)
        {
            if (TracksConstructorFields)
                MergeConstructorInitialization(thenState, elseState, thenFallsThrough, elseFallsThrough);
        }

        private void RestoreConstructorLoopEntry(HashSet<string>? entry)
        {
            if (TracksConstructorFields && entry != null) RestoreConstructorInitialization(entry);
        }

        private ExprType ParseStructConstructorFieldRead()
        {
            Advance();
            Expect(TokenKind.Dot);
            var member = Expect(TokenKind.Identifier);
            var field = ResolveStructField(_constructingStruct!.Name, member);
            if (!_initializedConstructorFields.Contains(field.Name))
                throw Error(member, "Struct constructor cannot read an uninitialized field.");
            Emit(EnumOpcode.LoadLocal, _constructorFields[field.Name].Slot);
            _lastExpressionClassName = field.ClassName;
            return field.Type;
        }

        private ExprType ParseNewStruct()
        {
            Advance();
            var name = Expect(TokenKind.Identifier);
            var signature = _structs[name.Lexeme];
            if (IsExceptionType(signature.Name))
                throw Error(name, "Exception values are created with literals such as Name { Message: \"...\" }, not new.");
            var constructor = signature.Constructor;
            Expect(TokenKind.LParen);
            var count = 0;
            while (!Check(TokenKind.RParen))
            {
                if (constructor == null || count >= constructor.Parameters.Count)
                    throw Error(Current, "Struct constructor received too many arguments.");
                var token = Current;
                var start = _code.Count;
                var parameter = constructor.Parameters[count++];
                var actual = ParseExpectedExpression(parameter.Type, parameter.ClassName);
                var actualName = _lastExpressionClassName;
                actual = AdaptByteLiteral(token, parameter.Type, actual, start);
                RequireAssignable(token, parameter.Type, actual, parameter.ClassName, actualName);
                if (!Check(TokenKind.Comma)) break;
                Advance();
                if (Check(TokenKind.RParen)) throw Error(Current, "Expected constructor argument after comma.");
            }
            Expect(TokenKind.RParen);
            if (constructor == null)
            {
                if (signature.Fields.Any(field => field.Initializer == null))
                    throw Error(name, "Struct with fields without initializers requires a constructor for new; use a struct literal instead.");
                EmitStructCreate(signature, field => Emit(EnumOpcode.Call, field.Initializer!.Index));
            }
            else
            {
                if (count != constructor.Parameters.Count) throw Error(name, $"Constructor expects {constructor.Parameters.Count} arguments, found {count}.");
                Emit(EnumOpcode.Call, constructor.Index);
            }
            _lastExpressionClassName = signature.Name;
            return ExprType.Struct;
        }

        // Direct WASM reads the fields of StructCreate from locals, as in a struct literal.
        private void EmitStructCreate(StructSignature signature, Action<FieldSignature> emitValue)
        {
            var slots = new List<int>();
            foreach (var field in signature.Fields)
            {
                emitValue(field);
                var temp = DeclareImplicitLocal($"$struct${_nextLocalSlot}", field.Type, field.ClassName);
                Emit(EnumOpcode.StoreLocal, temp.Slot);
                slots.Add(temp.Slot);
            }
            EmitValue(AloeValue.FromString(signature.Name));
            foreach (var slot in slots) Emit(EnumOpcode.LoadLocal, slot);
            Emit(EnumOpcode.StructCreate, signature.Fields.Count);
        }

        private void CheckStructCycle(StructSignature signature, HashSet<string> path)
        {
            if (!path.Add(signature.Name))
                throw new AloeCompileException($"Struct '{signature.Name}' contains a recursive value layout.");
            foreach (var field in signature.Fields.Where(f => f.Type == ExprType.Struct))
                CheckStructCycle(_structs[field.ClassName!], path);
            path.Remove(signature.Name);
        }

        private FieldSignature ResolveStructField(string? name, AloeToken member)
        {
            RecordMember(name, member);
            if (name == null || !_structs.TryGetValue(name, out var signature))
                throw Error(member, "Field access requires a statically known struct value.");
            return signature.Fields.FirstOrDefault(f => f.Name == member.Lexeme)
                ?? throw Error(member, $"Struct '{name}' has no field '{member.Lexeme}'.");
        }

        private void ParseStructWithMethodStatement(StructSignature structInfo, int slot, AloeToken member)
        {
            Emit(EnumOpcode.LoadLocal, slot);
            var type = ParseStructMethodCall(structInfo, member, requireValue: false);
            if (type != ExprType.Void)
                throw Error(member, "Ignoring a non-void struct method result is not supported.");
            Expect(TokenKind.Semicolon);
        }

        private ExprType ParseStructWithRead(StructSignature structInfo, int slot, AloeToken member)
        {
            Emit(EnumOpcode.LoadLocal, slot);
            ExprType type;
            if (Check(TokenKind.LParen))
                type = ParseStructMethodCall(structInfo, member, requireValue: true);
            else if (structInfo.Properties.Any(property => property.Name == member.Lexeme))
                type = ParseStructPropertyRead(structInfo, member);
            else
            {
                var field = ResolveStructField(structInfo.Name, member);
                EmitStructGet(field);
                type = field.Type;
                _lastExpressionClassName = field.ClassName;
            }
            return ParseStructResultMembers(type, _lastExpressionClassName);
        }

        private ExprType ParseStructPropertyRead(StructSignature structInfo, AloeToken member)
        {
            RecordMember(structInfo.Name, member);
            var property = structInfo.Properties.FirstOrDefault(candidate => candidate.Name == member.Lexeme)
                ?? throw Error(member, $"Struct '{structInfo.Name}' has no property '{member.Lexeme}'.");
            Emit(EnumOpcode.Call, property.Getter.Index);
            _lastExpressionClassName = property.ClassName;
            return property.Type;
        }

        private ExprType ParseStructResultMembers(ExprType type, string? className)
        {
            while (Check(TokenKind.Dot))
            {
                if (type == ExprType.Object && className != null) return type; // ParseMemberSuffixes reads the rest
                var dot = Current;
                Advance();
                var member = Expect(TokenKind.Identifier);
                if (type != ExprType.Struct || className == null || !_structs.TryGetValue(className, out var structInfo))
                    throw Error(dot, "Member access after a struct property requires a struct value.");
                if (Check(TokenKind.LParen))
                {
                    type = ParseStructMethodCall(structInfo, member, requireValue: true);
                    className = _lastExpressionClassName;
                }
                else if (structInfo.Properties.Any(property => property.Name == member.Lexeme))
                {
                    type = ParseStructPropertyRead(structInfo, member);
                    className = _lastExpressionClassName;
                }
                else
                {
                    var field = ResolveStructField(className, member);
                    EmitStructGet(field);
                    type = field.Type;
                    className = field.ClassName;
                    _lastExpressionClassName = className;
                }
            }
            return type;
        }

        private ExprType ParseStructLiteral()
        {
            var token = Advance();
            var signature = _structs[token.Lexeme];
            var isException = IsExceptionType(signature.Name);
            Expect(TokenKind.LBrace);
            var slots = new Dictionary<string, int>(StringComparer.Ordinal);
            while (!Check(TokenKind.RBrace))
            {
                var member = Expect(TokenKind.Identifier);
                var field = ResolveStructField(signature.Name, member);
                if (signature.Name == "Error") RejectVmErrorField(member, field);
                if (isException && field.Name == "TypeName")
                    throw Error(member, "TypeName is set automatically from the exception type and cannot be initialized.");
                if (slots.ContainsKey(field.Name)) throw Error(member, "Duplicate struct field initializer.");
                Expect(TokenKind.Colon);
                var expressionStart = _code.Count;
                var actual = ParseExpectedExpression(field.Type, field.ClassName);
                var actualName = _lastExpressionClassName;
                actual = AdaptByteLiteral(member, field.Type, actual, expressionStart);
                if (signature.Name == "Error" && field.Name == "cause")
                    actualName = ConvertExceptionCause(actual, actualName);
                RequireAssignable(member, field.Type, actual, field.ClassName, actualName);
                var temp = DeclareImplicitLocal($"$struct${_nextLocalSlot}", field.Type, field.ClassName);
                slots.Add(field.Name, temp.Slot);
                Emit(EnumOpcode.StoreLocal, temp.Slot);
                if (!Check(TokenKind.Comma)) break;
                Advance();
            }
            Expect(TokenKind.RBrace);
            if (signature.Name == "Error")
            {
                if (!slots.ContainsKey("code") || !slots.ContainsKey("message"))
                    throw Error(token, "Error literals require code and message.");
                AddErrorLiteralDefaults(slots);
            }
            foreach (var field in signature.Fields)
            {
                if (field.Initializer == null || slots.ContainsKey(field.Name)) continue;
                var temp = DeclareImplicitLocal($"$struct${_nextLocalSlot}", field.Type, field.ClassName);
                Emit(EnumOpcode.Call, field.Initializer.Index);
                Emit(EnumOpcode.StoreLocal, temp.Slot);
                slots.Add(field.Name, temp.Slot);
            }
            if (slots.Count != signature.Fields.Count - (isException ? 1 : 0))
                throw Error(token, isException
                    ? "Exception literals must initialize Message and every declared field exactly once."
                    : "Struct literals must initialize every field exactly once.");
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(signature.Name)));
            foreach (var field in signature.Fields)
            {
                if (isException && field.Name == "TypeName")
                    Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(signature.Name)));
                else
                    Emit(EnumOpcode.LoadLocal, slots[field.Name]);
            }
            Emit(EnumOpcode.StructCreate, signature.Fields.Count);
            _lastExpressionClassName = signature.Name;
            return ExprType.Struct;
        }

        private ExprType ParseStructFieldRead()
        {
            var token = Advance();
            var local = ResolveLocal(token);
            Emit(EnumOpcode.LoadLocal, local.Slot);
            _lastExpressionClassName = local.ClassName;
            return ParseStructResultMembers(local.Type, local.ClassName);
        }

        private bool IsStructFieldAssignment()
        {
            if (!Check(TokenKind.Identifier) || Peek(1).Kind != TokenKind.Dot ||
                !TryResolveLocal(Current.Lexeme, out var local) || local.Type != ExprType.Struct)
                return false;
            var offset = 1;
            while (Peek(offset).Kind == TokenKind.Dot && Peek(offset + 1).Kind == TokenKind.Identifier)
                offset += 2;
            return Peek(offset).Kind == TokenKind.Assign;
        }

        private void ParseStructFieldAssignment()
        {
            var root = ResolveLocal(Advance());
            Expect(TokenKind.Dot);
            ParseStructFieldAssignment(root, Expect(TokenKind.Identifier));
        }

        private void ParseStructFieldAssignment(LocalInfo root, AloeToken firstMember, Action? loadRoot = null)
        {
            var path = new List<AloeToken> { firstMember };
            while (Check(TokenKind.Dot))
            {
                Advance();
                path.Add(Expect(TokenKind.Identifier));
            }
            ParseStructFieldAssignment(root, path, loadRoot);
        }

        /// <summary>Assigns to the last member of the path, a field or a property with a setter, and rebuilds the parents.
        /// With loadRoot, the value is evaluated before loadRoot reads the struct into the root variable.</summary>
        private void ParseStructFieldAssignment(LocalInfo root, List<AloeToken> path, Action? loadRoot = null)
        {
            RequireMutableVariable(path[0], root);
            var parentFields = new List<FieldSignature>();
            var parentName = root.ClassName;
            foreach (var parentMember in path.Take(path.Count - 1))
            {
                var field = ResolveAssignedStructField(parentName, parentMember);
                if (field.Type != ExprType.Struct) throw Error(parentMember, "Nested field assignment requires a struct field.");
                parentFields.Add(field);
                parentName = field.ClassName;
            }
            var member = path[^1];
            RecordMember(parentName, member);
            var property = FindStructProperty(parentName, member);
            if (property is { Setter: null }) throw Error(member, "Cannot assign a getter-only property.");
            var target = property == null ? ResolveAssignedStructField(parentName, member) : null;
            var targetType = property?.Type ?? target!.Type;
            var targetName = property == null ? target!.ClassName : property.ClassName;
            Expect(TokenKind.Assign);
            void ParseValue()
            {
                var expressionStart = _code.Count;
                var actual = ParseExpectedExpression(targetType, targetName);
                var actualName = _lastExpressionClassName;
                actual = AdaptByteLiteral(member, targetType, actual, expressionStart);
                RequireAssignable(member, targetType, actual, targetName, actualName);
            }
            LocalInfo? value = null;
            if (loadRoot != null)
            {
                ParseValue();
                value = DeclareImplicitLocal($"$structValue${_nextLocalSlot}", targetType, targetName);
                Emit(EnumOpcode.StoreLocal, value.Slot);
                loadRoot();
            }
            var parent = root;
            var parents = new List<(LocalInfo Parent, FieldSignature Field, LocalInfo Child)>();
            foreach (var field in parentFields)
            {
                var child = DeclareImplicitLocal($"$struct${_nextLocalSlot}", field.Type, field.ClassName);
                Emit(EnumOpcode.LoadLocal, parent.Slot);
                EmitStructGet(field);
                Emit(EnumOpcode.StoreLocal, child.Slot);
                parents.Add((parent, field, child));
                parent = child;
            }
            Emit(EnumOpcode.LoadLocal, parent.Slot);
            if (value != null) Emit(EnumOpcode.LoadLocal, value.Slot);
            else ParseValue();
            // Both take the struct and the value and leave the changed struct (decision 0107).
            if (property != null) Emit(EnumOpcode.Call, property.Setter!.Index);
            else Emit(EnumOpcode.StructSet, target!.Index);
            for (var i = parents.Count - 1; i >= 0; i--)
            {
                var ancestor = parents[i];
                Emit(EnumOpcode.StoreLocal, ancestor.Child.Slot);
                Emit(EnumOpcode.LoadLocal, ancestor.Parent.Slot);
                Emit(EnumOpcode.LoadLocal, ancestor.Child.Slot);
                Emit(EnumOpcode.StructSet, ancestor.Field.Index);
            }
            Emit(EnumOpcode.StoreLocal, root.Slot);
            Expect(TokenKind.Semicolon);
        }
    }
}
