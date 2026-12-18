using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

/// <summary>
/// Decision 0094: function types "(T1, T2) -> R", function values (top-level function names and lambdas) and calls of
/// function values. A function value is a heap Object of type "&lt;function&gt;": field 0 holds the function index, the
/// other fields the values the lambda captured. A lambda compiles to a function whose first parameters are its captures.
/// Function types are written in class names as "fn(T1,T2)->R".
/// </summary>
public sealed partial class AloeCompiler
{
    private const string FunctionValueTypeName = "<function>";
    private const string GuardedFunctionValueTypeName = "<guarded-function>";

    private sealed record FunctionTypeInfo(IReadOnlyList<(ExprType Type, string? ClassName)> Parameters, ExprType ReturnType,
        string? ReturnClassName, bool IsGuarded);

    private static bool IsFunctionTypeName(string? className) => className?.StartsWith("fn(", StringComparison.Ordinal) == true;

    private sealed partial class Parser
    {
        private readonly Dictionary<int, FunctionSignature> _lambdas = new();
        private string? _expectedFunctionType;
        /// <summary>Decision 0094 part 2: the class whose field receives the value being parsed (the type of this in a
        /// guarded lambda written there).</summary>
        private string? _expectedGuardedOwner;

        /// <summary>A non-guarded function type may be stored in the guarded function type with the same signature.</summary>
        private static bool IsFunctionTypeAssignable(string expected, string actual)
        {
            if (expected == actual) return true;
            var close = MatchingParen(actual, 2);
            return !actual[(close + 3)..].StartsWith("guarded ", StringComparison.Ordinal) &&
                   expected == actual[..(close + 3)] + "guarded " + actual[(close + 3)..];
        }

        private static string TypeText(ExprType type, string? className)
            => type == ExprType.Void ? "void" : className ?? FormatType(type);

        private static string FunctionTypeName(IEnumerable<(ExprType Type, string? ClassName)> parameters, ExprType returnType,
            string? returnClassName, bool guarded = false)
            => "fn(" + string.Join(",", parameters.Select(p => TypeText(p.Type, p.ClassName))) + ")->" +
               (guarded ? "guarded " : "") + TypeText(returnType, returnClassName);

        private (ExprType Type, string? ClassName) TypeFromText(string text)
        {
            switch (text)
            {
                case "void": return (ExprType.Void, null);
                case "int": return (ExprType.Int, null);
                case "byte": return (ExprType.Byte, null);
                case "char": return (ExprType.Char, null);
                case "float": return (ExprType.Float, null);
                case "decimal": return (ExprType.Decimal, null);
                case "string": return (ExprType.String, null);
                case "bool": return (ExprType.Bool, null);
                case "object": return (ExprType.Object, null);
            }
            if (_structs.ContainsKey(text) || IsResultTypeName(text)) return (ExprType.Struct, text);
            if (_enumMembers.ContainsKey(text)) return (ExprType.Enum, text);
            if (_classes.TryGetValue(text, out var classInfo) && classInfo.IsTask) return (ExprType.Task, text);
            return (ExprType.Object, text);
        }

        private FunctionTypeInfo DecodeFunctionType(string typeName)
        {
            var close = MatchingParen(typeName, 2);
            var parameters = new List<(ExprType, string?)>();
            var inner = typeName[3..close];
            int depth = 0, start = 0;
            for (var i = 0; i <= inner.Length; i++)
            {
                var c = i < inner.Length ? inner[i] : ',';
                if (c is '(' or '<') depth++;
                else if (c is ')' or '>' && !(c == '>' && i > 0 && inner[i - 1] == '-')) depth--;
                else if (c == ',' && depth == 0)
                {
                    if (i > start) parameters.Add(TypeFromText(inner[start..i]));
                    start = i + 1;
                }
            }
            var result = typeName[(close + 3)..];
            var guarded = result.StartsWith("guarded ", StringComparison.Ordinal);
            if (guarded) result = result["guarded ".Length..];
            var (returnType, returnClassName) = TypeFromText(result);
            return new FunctionTypeInfo(parameters, returnType, returnClassName, guarded);
        }

        private static int MatchingParen(string text, int open)
        {
            var depth = 0;
            for (var i = open; i < text.Length; i++)
            {
                if (text[i] == '(') depth++;
                else if (text[i] == ')' && --depth == 0) return i;
            }
            throw new AloeCompileException($"Malformed function type '{text}'.");
        }

        /// <summary>The rest of a function type after its "(" (decision 0094).</summary>
        private ExprType ScanFunctionType(ref int position, AloeToken open, out string? className)
        {
            var parameters = new List<(ExprType, string?)>();
            if (TokenAt(position).Kind != TokenKind.RParen)
            {
                while (true)
                {
                    var type = ScanType(ref position, allowVoid: false, out var parameterClassName);
                    parameters.Add((type, parameterClassName));
                    if (TokenAt(position).Kind != TokenKind.Comma) break;
                    position++;
                }
            }
            ExpectAt(ref position, TokenKind.RParen);
            if (TokenAt(position).Kind != TokenKind.Minus || TokenAt(position + 1).Kind != TokenKind.Greater)
                throw Error(TokenAt(position), "Expected '->' and the result type of the function type.");
            position += 2;
            var guarded = TokenAt(position).Lexeme == "guarded";
            if (guarded) position++;
            var returnType = ScanType(ref position, allowVoid: true, out var returnClassName);
            className = FunctionTypeName(parameters, returnType, returnClassName, guarded);
            return ExprType.Object;
        }

        private bool IsLambdaStart()
        {
            if (!Check(TokenKind.LParen)) return false;
            if (Peek(1).Kind == TokenKind.RParen)
                return Peek(2).Kind == TokenKind.Colon || Peek(2).Kind == TokenKind.Assign && Peek(3).Kind == TokenKind.Greater;
            return Peek(1).Kind == TokenKind.Identifier && Peek(2).Kind == TokenKind.Colon;
        }

        private bool IsFunctionReference()
            => Check(TokenKind.Identifier) && Peek(1).Kind is not (TokenKind.LParen or TokenKind.Dot) &&
               !TryResolveLocal(Current.Lexeme, out _) &&
               _functionByName.TryGetValue(Current.Lexeme, out var function) && IsPlainFunction(function);

        private static bool IsPlainFunction(FunctionSignature function)
            => function.DeclaringClass == null && function.DeclaringStruct == null && function.DeclaringTrait == null &&
               !function.IsMain && !function.IsExtern && function.LambdaCaptureCount == 0;

        private ExprType ParseFunctionReference()
        {
            var name = Advance();
            var function = _functionByName[name.Lexeme];
            EmitFunctionValue(function.Index, Array.Empty<LocalInfo>());
            _lastExpressionClassName = FunctionTypeName(function.Parameters.Select(p => (p.Type, p.ClassName)),
                function.ReturnType, function.ReturnClassName);
            return ExprType.Object;
        }

        /// <summary>The value kind of a function value's parameter or result in a direct WASM call signature.</summary>
        private string WasmKindName(ExprType type, string? className)
            => TypeMetadataKind(type, className) is { } kind && kind is not (EnumValueKind.List or EnumValueKind.Set or EnumValueKind.Map)
                ? kind.ToString()
                : throw new AloeCompileException(
                    $"Direct WASM does not support function values with {className ?? FormatType(type)} parameters or results.");

        /// <summary>A lambda: (x: int, y: int): R => expression, or => { statements }.</summary>
        private ExprType ParseLambda(string? expectedType, string? owner = null, bool guarded = false)
        {
            if (guarded)
            {
                var guardedToken = Advance();
                if (expectedType == null || !DecodeFunctionType(expectedType).IsGuarded || owner == null)
                    throw Error(guardedToken, "A guarded lambda can only be assigned to a guarded function field (decision 0094).");
            }
            var open = Expect(TokenKind.LParen);
            var parameters = new List<ParameterSignature>();
            if (!Check(TokenKind.RParen))
            {
                while (true)
                {
                    var parameterName = Expect(TokenKind.Identifier);
                    Expect(TokenKind.Colon);
                    var position = _position;
                    var type = ScanType(ref position, allowVoid: false, out var parameterClassName);
                    _position = position;
                    if (parameters.Any(p => p.Name.Lexeme == parameterName.Lexeme))
                        throw Error(parameterName, $"Lambda parameter '{parameterName.Lexeme}' is declared twice.");
                    parameters.Add(new ParameterSignature(parameterName, type, parameterClassName));
                    if (!Check(TokenKind.Comma)) break;
                    Advance();
                }
            }
            Expect(TokenKind.RParen);
            ExprType returnType;
            string? returnClassName;
            var expected = expectedType != null ? DecodeFunctionType(expectedType) : null;
            if (Check(TokenKind.Colon))
            {
                Advance();
                var position = _position;
                returnType = ScanType(ref position, allowVoid: true, out returnClassName);
                _position = position;
            }
            else if (expected != null)
                (returnType, returnClassName) = (expected.ReturnType, expected.ReturnClassName);
            else
                throw Error(open, "A lambda needs its result type: write (x: int): int => ..., or assign it to a function type.");
            if (!Check(TokenKind.Assign) || Peek(1).Kind != TokenKind.Greater)
                throw Error(Current, "Expected '=>' after the lambda parameters.");
            Advance();
            Advance();

            int bodyStart, bodyEnd;
            var expressionBody = !Check(TokenKind.LBrace);
            if (expressionBody)
            {
                bodyStart = _position;
                var depth = 0;
                var position = _position;
                while (true)
                {
                    var token = TokenAt(position);
                    if (token.Kind == TokenKind.EndOfFile) throw Error(token, "Unexpected end of file in a lambda.");
                    if (token.Kind is TokenKind.LParen or TokenKind.LBracket or TokenKind.LBrace) depth++;
                    else if (token.Kind is TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace)
                    {
                        if (depth == 0) break;
                        depth--;
                    }
                    else if (token.Kind is TokenKind.Semicolon or TokenKind.Comma && depth == 0) break;
                    position++;
                }
                bodyEnd = position;
                if (bodyEnd == bodyStart) throw Error(Current, "A lambda needs a body.");
            }
            else
            {
                Advance();
                bodyStart = _position;
                var depth = 1;
                var position = _position;
                while (true)
                {
                    var token = TokenAt(position);
                    if (token.Kind == TokenKind.EndOfFile) throw Error(token, "Unexpected end of file in a lambda.");
                    if (token.Kind == TokenKind.LBrace) depth++;
                    else if (token.Kind == TokenKind.RBrace && --depth == 0) break;
                    position++;
                }
                bodyEnd = position;
            }

            // captures: the outer locals the body uses, copied when the lambda is made (decision 0094, user answer 2)
            var declaredInside = new HashSet<string>(parameters.Select(p => p.Name.Lexeme), StringComparer.Ordinal);
            for (var i = bodyStart; i < bodyEnd; i++)
            {
                var token = _tokens[i];
                if (token.Lexeme == "this" && token.Kind != TokenKind.StringLiteral && !guarded)
                    throw Error(token, "A lambda cannot use 'this'; write let self = this; before the lambda and use self.");
                if (token.Kind == TokenKind.Identifier && i > bodyStart &&
                    (_tokens[i - 1].Lexeme is "let" or "const" or "var" ||
                     _tokens[i - 1].Kind == TokenKind.LParen && i > bodyStart + 1 && _tokens[i - 2].Lexeme is "foreach" or "catch"))
                    declaredInside.Add(token.Lexeme);
            }
            var captures = new List<(AloeToken Name, LocalInfo Local)>();
            for (var i = bodyStart; i < bodyEnd; i++)
            {
                var token = _tokens[i];
                if (token.Kind != TokenKind.Identifier || declaredInside.Contains(token.Lexeme) ||
                    i > 0 && _tokens[i - 1].Kind == TokenKind.Dot || captures.Any(c => c.Name.Lexeme == token.Lexeme) ||
                    !TryResolveLocal(token.Lexeme, out var local))
                    continue;
                captures.Add((token, local));
            }

            if (!_lambdas.TryGetValue(bodyStart, out var signature))
            {
                var allParameters = captures.Select(c => new ParameterSignature(c.Name, c.Local.Type, c.Local.ClassName))
                    .Concat(parameters).ToList();
                signature = new FunctionSignature(
                    Name: $"<lambda {open.Line}:{open.Column}>",
                    Index: _functions.Count,
                    Parameters: allParameters,
                    ReturnType: returnType,
                    BodyStart: bodyStart,
                    BodyEnd: bodyEnd,
                    IsMain: false,
                    ReturnClassName: returnClassName,
                    DeclaringClass: guarded ? owner : null,
                    IsGuarded: guarded,
                    LambdaCaptureCount: captures.Count,
                    IsExpressionLambda: expressionBody);
                _functions.Add(signature);
                _lambdas.Add(bodyStart, signature);
            }
            _position = expressionBody ? bodyEnd : bodyEnd + 1;
            // direct WASM keeps Lists, Sets and Maps in locals only (decision 0091, 13c-2), so a lambda cannot hold them
            if (_forWasm && captures.FirstOrDefault(c => WasmCollectionName(c.Local.Type, c.Local.ClassName) != null) is { Name: { } captured })
                throw Error(open, $"Direct WASM does not support capturing the List, Set or Map '{captured.Lexeme}' in a lambda.");
            EmitFunctionValue(signature.Index, captures.Select(c => c.Local).ToList(), guarded);
            _lastExpressionClassName = FunctionTypeName(parameters.Select(p => (p.Type, p.ClassName)), returnType, returnClassName, guarded);
            return ExprType.Object;
        }

        /// <summary>Allocates a function value: field 0 the function index, then the captured values.</summary>
        private void EmitFunctionValue(int functionIndex, IReadOnlyList<LocalInfo> captures, bool guarded = false)
        {
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(guarded ? GuardedFunctionValueTypeName : FunctionValueTypeName)));
            EmitIntConstant(1 + captures.Count);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ObjectAllocate);
            var slot = _nextLocalSlot++;
            if (_forWasm) DeclareWasmTemp(slot, ExprType.Object, null);
            Emit(EnumOpcode.StoreLocal, slot);
            Emit(EnumOpcode.LoadLocal, slot);
            EmitIntConstant(0);
            EmitIntConstant(functionIndex);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ObjectFieldSet);
            for (var i = 0; i < captures.Count; i++)
            {
                Emit(EnumOpcode.LoadLocal, slot);
                EmitIntConstant(i + 1);
                Emit(EnumOpcode.LoadLocal, captures[i].Slot);
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.ObjectFieldSet);
            }
            Emit(EnumOpcode.LoadLocal, slot);
        }

        /// <summary>Arguments and call of the function value on the stack.</summary>
        /// <param name="ownerSlot">The local holding the owner, already pushed below the function value when the type is
        /// guarded; null for a call without an owner.</param>
        private ExprType ParseFunctionValueCall(AloeToken name, string typeName, bool requireValue, int? ownerSlot = null)
        {
            var type = DecodeFunctionType(typeName);
            if (type.IsGuarded)
            {
                if (ownerSlot is not int slot)
                    throw Error(name, $"guarded function value '{name.Lexeme}' needs its owner: call it as x.{name.Lexeme}() inside lock (x) (spec 19.18).");
                var onThisInGuardedCode = slot == 0 && _currentFunction is { IsGuarded: true, DeclaringClass: not null, IsStaticMethod: false };
                if (!onThisInGuardedCode && !_lockScopes.Any(scope => scope.TargetSlot == slot))
                    throw Error(name, $"guarded function value '{name.Lexeme}' can be called only inside lock on its owner, or on this from guarded code (spec 19.18).");
            }
            if (requireValue && type.ReturnType == ExprType.Void)
                throw Error(name, $"Void function value '{name.Lexeme}' cannot be used as a value.");
            var piped = TakePipeForwardArgument();
            var hasParentheses = piped == null || Check(TokenKind.LParen);
            if (hasParentheses)
                Expect(TokenKind.LParen);
            var argumentIndex = 0;
            if (piped is { } pipedArgument)
            {
                if (type.Parameters.Count == 0)
                    throw Error(pipedArgument.Token, $"Function value '{name.Lexeme}' takes no arguments, so it cannot be the right side of |>.");
                EmitPipeForwardArgument(pipedArgument, type.Parameters[0].Type, type.Parameters[0].ClassName);
                argumentIndex = 1;
            }
            if (hasParentheses && !Check(TokenKind.RParen))
            {
                while (true)
                {
                    if (argumentIndex >= type.Parameters.Count)
                        throw Error(Current, $"Function value '{name.Lexeme}' received too many arguments.");
                    var argumentToken = Current;
                    var expressionStart = _code.Count;
                    var parameter = type.Parameters[argumentIndex];
                    var actualType = ParseExpectedExpression(parameter.Type, parameter.ClassName);
                    var actualClassName = _lastExpressionClassName;
                    actualType = AdaptByteLiteral(argumentToken, parameter.Type, actualType, expressionStart);
                    RequireAssignable(argumentToken, parameter.Type, actualType, parameter.ClassName, actualClassName);
                    argumentIndex++;
                    if (!Check(TokenKind.Comma)) break;
                    Advance();
                }
            }
            if (hasParentheses)
                Expect(TokenKind.RParen);
            if (argumentIndex != type.Parameters.Count)
                throw Error(name, $"Function value '{name.Lexeme}' expects {type.Parameters.Count} arguments, found {argumentIndex}.");
            EmitIntConstant(argumentIndex);
            // direct WASM (decision 0094 part 3): operand 1 names the signature constant ("Int,String->Bool", "->" for void)
            var signature = _forWasm
                ? AddConstant(AloeValue.FromString(string.Join(",", type.Parameters.Select(p => WasmKindName(p.Type, p.ClassName))) + "->" +
                    (type.ReturnType == ExprType.Void ? "" : WasmKindName(type.ReturnType, type.ReturnClassName)))) + 1
                : 0;
            Emit(EnumOpcode.Syscall, (int)(type.IsGuarded ? EnumSyscall.FunctionValueCallWithOwner : EnumSyscall.FunctionValueCall), signature);
            _lastExpressionClassName = type.ReturnClassName;
            return type.ReturnType;
        }

        /// <summary>The body of a lambda whose body is an expression.</summary>
        private void CompileExpressionLambdaBody(FunctionSignature function)
        {
            var token = Current;
            if (function.ReturnType == ExprType.Void)
            {
                if (Current.Lexeme == "print" && Peek(1).Kind == TokenKind.LParen)
                {
                    Advance();
                    Expect(TokenKind.LParen);
                    var type = ParseExpression();
                    var className = _lastExpressionClassName;
                    Expect(TokenKind.RParen);
                    EmitPrint(type, className);
                }
                else if (Peek(1).Kind == TokenKind.LParen && HostIntrinsicCatalog.TryGet(Current.Lexeme, out var host) &&
                         host.ReturnType == AloeHostValueType.Void)
                    ParseHostIntrinsic(host, requireValue: false);
                else if (Check(TokenKind.Identifier) && Peek(1).Kind == TokenKind.LParen)
                {
                    if (ParseFunctionCall(requireValue: false) != ExprType.Void)
                        throw Error(token, "A lambda that returns void cannot return a value.");
                }
                else
                    throw Error(token, "A lambda that returns void needs a call as its body, or a block body: () => { ...; }.");
            }
            else
            {
                var expressionStart = _code.Count;
                var actualType = ParseExpectedExpression(function.ReturnType, function.ReturnClassName);
                var actualClassName = _lastExpressionClassName;
                actualType = AdaptByteLiteral(token, function.ReturnType, actualType, expressionStart);
                RequireAssignable(token, function.ReturnType, actualType, function.ReturnClassName, actualClassName);
            }
            Emit(EnumOpcode.Return);
            if (_position != function.BodyEnd)
                throw Error(Current, "Unexpected token after the lambda body.");
        }
    }
}
