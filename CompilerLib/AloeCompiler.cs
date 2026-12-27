using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;
using Aloe.CompilerLib.Lexer;
using System.Globalization;
using System.Text;


namespace Aloe.CompilerLib
{
    public sealed class AloeCompileException : Exception
    {
        public AloeCompileException(string message) : base(message) => Description = message;

        internal AloeCompileException(string message, AloeToken token) : base($"{message} ({token.Location})")
        {
            Description = message;
            Token = token;
        }

        /// <summary>The message without the location.</summary>
        public string Description { get; }

        /// <summary>Where the error was found; null when the compiler does not know it (decision 0111).</summary>
        internal AloeToken? Token { get; }
    }


    /// <summary>
    /// Minimal Aloe source compiler.
    ///
    /// Supported subset:
    ///   function name(a: int, b: string): int|bool|string|void { ... }
    ///   function main(args: string[]): int { ... }
    ///   var name = expr;
    ///   let name: int|string|bool = expr;
    ///   name = expr;
    ///   if (boolExpr) { ... } else if (...) { ... } else { ... }
    ///   while (boolExpr) { ... }
    ///   break; / continue;
    ///   print(expr);
    ///   GC.require(); / GC.finish(); in main
    ///   readLine(): string / sleep(ms: int) host intrinsics
    ///   class fields, synchronous constructors, new Type(args), getter-only public properties
    ///   synchronous private/protected instance methods (self calls)
    ///   public instance and static methods run at the call site (decision 0088)
    ///   synchronous user-function calls and recursion
    ///   return expr; / return; for void functions, including nested early return
    ///   int/float/string/bool literals and local reads
    ///   + - * / %
    ///   == != < <= > >=
    ///   not / and / or (short-circuit)
    /// </summary>
    public sealed partial class AloeCompiler
    {
        public Module Compile(string source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var tokens = AloeModuleResolver.Resolve(AloeLexer.Parse(source), out var standardNames);
            return new Parser(tokens) { SourcePathValue = SourcePath, DebugBuildValue = DebugBuild, StandardNamesValue = standardNames, WarningSink = StartWarnings() }.CompileProgram();
        }

        /// <summary>
        /// Compile the synchronous Int/Bool/Char/enum subset with WASM type metadata.
        /// The required main string-array declaration remains syntax-only.
        /// </summary>
        public Module CompileForWasm(string source)
        {
            ArgumentNullException.ThrowIfNull(source);
            var tokens = AloeModuleResolver.Resolve(AloeLexer.Parse(source), out var standardNames);
            return new Parser(tokens, forWasm: true) { SourcePathValue = SourcePath, DebugBuildValue = DebugBuild, StandardNamesValue = standardNames, WarningSink = StartWarnings() }.CompileProgram();
        }


        private enum ExprType
        {
            Int,
            Byte,
            Char,
            Enum,
            Float,
            Decimal,
            String,
            Bool,
            Object,
            Struct,
            Task,
            Void,
            Unknown, // Speculative shadow only; never emitted as a runtime type.
        }


        private sealed record LocalInfo(int Slot, ExprType Type, string? ClassName = null);
        private sealed record WithContext(string TypeName, int? InstanceSlot = null);


        private sealed record ParameterSignature(AloeToken Name, ExprType Type, string? ClassName = null);


        private sealed record FunctionSignature(
            string Name,
            int Index,
            IReadOnlyList<ParameterSignature> Parameters,
            ExprType ReturnType,
            int BodyStart,
            int BodyEnd,
            bool IsMain,
            string? DeclaringClass = null,
            bool IsConstructor = false,
            string? ReturnClassName = null,
            bool IsStaticMethod = false,
            bool IsPropertyGetter = false,
            bool IsVirtual = false,
            string? DeclaringStruct = null,
            string? DeclaringTrait = null,
            bool IsErrorHandler = false,
            bool IsFieldInitializer = false,
            bool IsGuarded = false,
            bool IsExtern = false,
            bool IsPublicSync = false,
            int LambdaCaptureCount = 0,
            bool IsExpressionLambda = false,
            bool IsStructSetter = false,
            bool IsStructEquality = false);


        private sealed record FieldSignature(string Name, int Index, ExprType Type, string? ClassName = null,
            bool IsReadOnly = false, string? DeclaringClass = null, FunctionSignature? Initializer = null,
            string? DeclaringStruct = null, bool IsPrivate = false, bool IsProtected = false, bool IsGuarded = false);


        private sealed record PropertySignature(
            string Name,
            ExprType Type,
            string? ClassName,
            FunctionSignature Getter,
            FunctionSignature? Setter = null);


        private sealed record MethodSignature(
            string Name,
            FunctionSignature Function);


        private sealed class InterfaceSignature
        {
            public InterfaceSignature(string name) => Name = name;
            public string Name { get; }
            public List<string> Parents { get; } = new();
            public List<MethodSignature> Methods { get; } = new();
            public List<InterfacePropertySignature> Properties { get; } = new();
        }


        private sealed record FilterSignature(
            string Name,
            string InputPipeType,
            string OutputPipeType,
            FunctionSignature? Function,
            int FunctionIndex,
            string? StringArgument = null,
            IReadOnlyList<FilterErrorHandler>? ErrorHandlers = null,
            int? KeySlot = null);


        private sealed class ClassSignature
        {
            public ClassSignature(string name, string? baseClassName, bool isSealed)
            {
                Name = name;
                BaseClassName = baseClassName;
                IsSealed = isSealed;
            }
            public string Name { get; }
            public string? BaseClassName { get; }
            public bool IsSealed { get; }
            public bool IsTask { get; init; }
            public List<FieldSignature> Fields { get; } = new();
            public List<PropertySignature> Properties { get; } = new();
            public List<MethodSignature> Methods { get; } = new();
            public List<MethodSignature> SynchronousStaticMethods { get; } = new();
            public List<StaticFieldSignature> StaticFields { get; } = new();
            public List<PropertySignature> StaticProperties { get; } = new();
            public List<string> Interfaces { get; } = new();
            public List<string> Traits { get; } = new();
            public FunctionSignature? Constructor { get; set; }
            /// <summary>Decision 0084: classes and interfaces listed in <c>owners</c> (validated after collection).</summary>
            public List<AloeToken> Owners { get; } = new();
        }


        private sealed class LoopContext
        {
            public LoopContext(int blockLevel, int loopLevel, int catchDepth)
            {
                BlockLevel = blockLevel;
                LoopLevel = loopLevel;
                CatchDepth = catchDepth;
            }

            // Structured-control nesting levels at the BLOCK / LOOP labels.
            public int BlockLevel { get; }
            public int LoopLevel { get; }
            public int CatchDepth { get; }
            public List<Dictionary<int, LocalInfo>> BreakInterfaceStates { get; } = new();
            public bool HasReachableContinue { get; set; }
        }


        private sealed partial class Parser
        {
            private readonly IReadOnlyList<AloeToken> _tokens;
            private readonly List<AloeValue> _constants = new();
            private readonly List<Instruction> _code = new();
            private readonly Stack<Dictionary<string, LocalInfo>> _scopes = new();
            private readonly Dictionary<int, LocalInfo> _declaredLocals = new();
            private readonly Stack<LoopContext> _loops = new();
            private readonly Stack<IReadOnlyList<WithContext>> _typeWithScopes = new();
            private readonly HashSet<string> _bitfieldEnums = new(StringComparer.Ordinal);
            private readonly List<FunctionSignature> _functions = new();
            private readonly Dictionary<string, FunctionSignature> _functionByName =
                new(StringComparer.Ordinal);
            private readonly HashSet<string> _classNames = new(StringComparer.Ordinal);
            private readonly Dictionary<string, ClassSignature> _classes = new(StringComparer.Ordinal);
            private readonly HashSet<string> _interfaceNames = new(StringComparer.Ordinal);
            private readonly Dictionary<string, InterfaceSignature> _interfaces = new(StringComparer.Ordinal);
            private readonly Dictionary<string, Dictionary<string, int>> _enumMembers = new(StringComparer.Ordinal);
            private readonly Dictionary<int, int> _enumEndPositions = new();
            private readonly Dictionary<string, FilterSignature> _filterByName =
                new(StringComparer.Ordinal);


            private int _position;
            private int _nextLocalSlot;
            private readonly Dictionary<int, ExprType> _localTypes = new();
            private readonly bool _forWasm;
            private int _controlDepth;
            private int _catchDepth;
            private bool _interfaceFlowReachable = true;
            private bool _interfaceWriteReachable = true;
            private FunctionSignature? _currentFunction;
            private string? _lastExpressionClassName;


            public Parser(IReadOnlyList<AloeToken> tokens, bool forWasm = false)
            {
                _tokens = tokens;
                _forWasm = forWasm;
            }


            public Module CompileProgram() => CompileProgramOrCheck()!;

            private Module? CompileProgramOrCheck()
            {
                // Decision 0098: a character outside ASCII may appear only in comments, strings and chars.
                if (_tokens.FirstOrDefault(token => token.Kind == TokenKind.Identifier && token.Lexeme.Any(ch => ch > 0x7F)) is { } invalid)
                    throw Error(invalid, $"Identifiers may use only ASCII letters, digits and '_'; '{invalid.Lexeme}' is not allowed outside comments, strings and chars.");
                if (_tokens.Any(token => token.Kind == TokenKind.Keyword && token.Lexeme == "task"))
                {
                    _taskDeclarations = TaskDeclarationReader.Read(_tokens);
                }
                CollectFunctionSignatures();
                CollectTaskFunctions();
                EvaluateTopLevelConstants();
                // Decision 0086: a class that only declares extern static methods is a group of host imports.
                // Decision 0089 (13a): classes and interfaces compile to WasmGC records; structs follow in 13c-1 (decision 0091).


                var main = _functions.SingleOrDefault(f => f.IsMain);
                if (main == null && !CheckOnlyValue)
                    throw new AloeCompileException(
                        "Program must declare exactly one function main(args: string[]): int.");


                var functionInfos = new FunctionInfo[_functions.Count];


                // decision 0094: lambdas found while compiling are appended to _functions and compiled in this loop too
                for (var functionNumber = 0; functionNumber < _functions.Count; functionNumber++)
                {
                    var function = _functions[functionNumber];
                    if (SkippedBodiesValue?.Contains(function.BodyStart) == true)
                        continue; // decision 0111
                    if (IsOutsideCompletion(function))
                        continue; // decision 0113
                    if (functionInfos.Length < _functions.Count)
                        Array.Resize(ref functionInfos, _functions.Count);
                    _position = function.BodyStart;
                    _nextLocalSlot = 0;
                    _localTypes.Clear();
                    _declaredLocals.Clear();
                    _immutableLocalSlots.Clear();
                    _finallyGuards.Clear();
                    _finallyBodies.Clear();
                    _controlDepth = 0;
                    _currentFunction = function;
                    BeginClassConstructor(function);
                    _catchDepth = function.IsErrorHandler ? 1 : 0;
                    _scopes.Clear();
                    _symbolScopes.Clear();
                    _loops.Clear();
                    _typeWithScopes.Clear();
                    _interfaceFlowReachable = true;
                    _interfaceWriteReachable = true;


                    var entryIp = _code.Count;


                    EnterScope();
                    if (function.DeclaringClass != null && !function.IsStaticMethod)
                        DeclareImplicitLocal("this", _classes[function.DeclaringClass].IsTask ? ExprType.Task : ExprType.Object, function.DeclaringClass);
                    else if (function.DeclaringStruct != null)
                        DeclareImplicitLocal("this", ExprType.Struct, function.DeclaringStruct);
                    for (var parameterNumber = 0; parameterNumber < function.Parameters.Count; parameterNumber++)
                    {
                        var parameter = function.Parameters[parameterNumber];
                        var parameterLocal = DeclareLocal(parameter.Name, parameter.Type, parameter.ClassName,
                            isCapture: parameterNumber < function.LambdaCaptureCount);
                        if (parameterNumber < function.LambdaCaptureCount)
                            _immutableLocalSlots.Add(parameterLocal.Slot); // decision 0094: captures are read-only
                    }
                    if (function.IsMain)
                        EmitStaticInitialization();


                    var isExtern = function.IsExtern;
                    if (isExtern)
                        EmitExternBody(function);
                    var isStructConstructor = !isExtern && (CompileStructConstructor(function) || CompileFieldInitializer(function) ||
                        CompileStructEquality(function));
                    var bodyCanFallThrough = !isStructConstructor && !isExtern;
                    if (function.IsExpressionLambda)
                    {
                        CompileExpressionLambdaBody(function);
                        bodyCanFallThrough = false;
                    }
                    while (!isExtern && !function.IsExpressionLambda && _position < function.BodyEnd)
                    {
                        if (Check(TokenKind.EndOfFile))
                            throw Error(Current, $"Unexpected end of file in function '{function.Name}'.");

                        var enclosingFlowReachability = _interfaceFlowReachable;
                        var enclosingWriteReachability = _interfaceWriteReachable;
                        _interfaceFlowReachable = enclosingFlowReachability && bodyCanFallThrough;
                        _interfaceWriteReachable = enclosingWriteReachability && bodyCanFallThrough;
                        var statementCanFallThrough = ParseStatement();
                        _interfaceFlowReachable = enclosingFlowReachability;
                        _interfaceWriteReachable = enclosingWriteReachability;
                        if (bodyCanFallThrough)
                            bodyCanFallThrough = statementCanFallThrough;
                    }


                    if (!isExtern && !function.IsFieldInitializer && !function.IsExpressionLambda && !function.IsStructEquality &&
                        (_position != function.BodyEnd || !Check(TokenKind.RBrace)))
                        throw Error(Current, $"Function '{function.Name}' body did not end as expected.");


                    ExitScope();


                    if (function.ReturnType == ExprType.Void)
                    {
                        if (bodyCanFallThrough)
                        {
                            RequireClassFieldsInitialized(_tokens[function.BodyEnd]);
                            Emit(EnumOpcode.Return);
                        }
                    }
                    else if (function.IsStructSetter)
                    {
                        if (bodyCanFallThrough)
                            EmitStructSetterReturn();
                    }
                    else if (bodyCanFallThrough)
                    {
                        throw Error(
                            _tokens[function.BodyEnd],
                            $"Not all code paths in function '{function.Name}' return {FormatType(function.ReturnType)}.");
                    }


                    var parameterCount = function.Parameters.Count +
                        (function.DeclaringClass != null && !function.IsStaticMethod || function.DeclaringStruct != null ? 1 : 0);
                    var locals = Enumerable.Range(0, _nextLocalSlot)
                        .Select(slot => _localTypes.TryGetValue(slot, out var localType)
                            ? TypeMetadataKind(localType, _declaredLocals.GetValueOrDefault(slot)?.ClassName) : null).ToArray();
                    var returnKind = TypeMetadataKind(function.ReturnType, function.ReturnClassName);
                    var canEmitTypes = (function.DeclaringClass == null || _forWasm) &&
                        (function.ReturnType == ExprType.Void || returnKind != null) && locals.All(kind => kind != null);
                    if (_forWasm && !canEmitTypes)
                        throw new AloeCompileException($"Direct WASM source compilation requires Int/Float/Bool/Byte/Char/enum/string/class/interface parameters, locals and returns, or arrays of the scalar and string types, in '{function.Name}'.");
                    if (canEmitTypes)
                    {
                        var kinds = locals.Select(kind => kind!.Value).ToArray();
                        functionInfos[function.Index] = new FunctionInfo(function.Name, entryIp,
                            kinds.Take(parameterCount).ToArray(), kinds, returnKind);
                        var localNames = Enumerable.Range(0, _nextLocalSlot) // decision 0091 (13c-2): element types of collections
                            .Select(slot => _localTypes.TryGetValue(slot, out var localType)
                                ? WasmCollectionName(localType, _declaredLocals.GetValueOrDefault(slot)?.ClassName) : null).ToArray();
                        var returnName = WasmCollectionName(function.ReturnType, function.ReturnClassName);
                        if (returnName != null || localNames.Any(name => name != null))
                            functionInfos[function.Index] = functionInfos[function.Index].WithTypeNames(localNames, returnName);
                    }
                    else
                        functionInfos[function.Index] = new FunctionInfo(function.Name, entryIp, parameterCount, _nextLocalSlot);
                }


                _currentFunction = null;
                if (CheckOnlyValue || main == null)
                    return null; // decision 0111: a check needs no module
                if (_forWasm && _code.Any(i => i.Opcode == EnumOpcode.Call && i.Operand0 == main.Index))
                    throw new AloeCompileException("Direct WASM source compilation does not support calls to main.");


                if (BuildErrorHandlerTable() is string handlerTable)
                    AddConstant(AloeValue.FromString(handlerTable));
                return new Module(
                    _constants,
                    _code,
                    functionInfos,
                    entryPointIndex: main.Index, taskTypes: EmitTaskTypes());
            }


            private void CollectFunctionSignatures()
            {
                _functions.Clear();
                _functionByName.Clear();
                _classNames.Clear();
                _classes.Clear();
                _interfaceNames.Clear();
                _interfaces.Clear();
                _traits.Clear();
                _traitHeaderPositions.Clear();
                _traitApplications.Clear();
                _appliedClasses.Clear();
                _enumMembers.Clear();
                _bitfieldEnums.Clear();
                _enumEndPositions.Clear();
                _filterByName.Clear();

                // Standard filters use negative syscall payloads understood by the VM.
                _filterByName.Add("tolower", new FilterSignature("tolower", "pipe<string>", "pipe<string>", null, -1));
                _filterByName.Add("toupper", new FilterSignature("toupper", "pipe<string>", "pipe<string>", null, -2));
                _filterByName.Add("ltrim", new FilterSignature("ltrim", "pipe<string>", "pipe<string>", null, -3));
                _filterByName.Add("rtrim", new FilterSignature("rtrim", "pipe<string>", "pipe<string>", null, -4));
                _filterByName.Add("trim", new FilterSignature("trim", "pipe<string>", "pipe<string>", null, -5));
                _filterByName.Add("lineSplit", new FilterSignature("lineSplit", "pipe<string>", "pipe<string>", null, -6));
                _filterByName.Add("startswith", new FilterSignature("startswith", "pipe<string>", "pipe<string>", null, -7));
                _filterByName.Add("contains", new FilterSignature("contains", "pipe<string>", "pipe<string>", null, -8));
                _filterByName.Add("strstr", new FilterSignature("strstr", "pipe<string>", "pipe<string>", null, -9));
                _filterByName.Add("join", new FilterSignature("join", "pipe<string>", "pipe<string>", null, -10));
                _filterByName.Add("camelcase", new FilterSignature("camelcase", "pipe<string>", "pipe<string>", null, -11));
                _filterByName.Add("pascalcase", new FilterSignature("pascalcase", "pipe<string>", "pipe<string>", null, -12));
                _filterByName.Add("snakecase", new FilterSignature("snakecase", "pipe<string>", "pipe<string>", null, -13));
                _filterByName.Add("quote_meta", new FilterSignature("quote_meta", "pipe<string>", "pipe<string>", null, -14));
                _filterByName.Add("bin2hex", new FilterSignature("bin2hex", "pipe<byte>", "pipe<string>", null, -15));
                _filterByName.Add("base64encode", new FilterSignature("base64encode", "pipe<byte>", "pipe<string>", null, -16));
                _filterByName.Add("base64decode", new FilterSignature("base64decode", "pipe<string>", "pipe<byte>", null, -17));
                _filterByName.Add("utf8", new FilterSignature("utf8", "pipe<byte>", "pipe<string>", null, -18));
                _filterByName.Add("urlencode", new FilterSignature("urlencode", "pipe<string>", "pipe<string>", null, -19));
                _filterByName.Add("urldecode", new FilterSignature("urldecode", "pipe<string>", "pipe<string>", null, -20));
                _filterByName.Add("sha256", new FilterSignature("sha256", "pipe<byte>", "pipe<byte>", null, -21));
                _filterByName.Add("htmlspecialchars", new FilterSignature("htmlspecialchars", "pipe<string>", "pipe<string>", null, -22));
                _filterByName.Add("htmlspecialchars_decode", new FilterSignature("htmlspecialchars_decode", "pipe<string>", "pipe<string>", null, -23));
                _filterByName.Add("sha1", new FilterSignature("sha1", "pipe<byte>", "pipe<byte>", null, -24));
                _filterByName.Add("html_entity_decode", new FilterSignature("html_entity_decode", "pipe<string>", "pipe<string>", null, -25));
                _filterByName.Add("strip_tags", new FilterSignature("strip_tags", "pipe<string>", "pipe<string>", null, -26));
                _filterByName.Add("csvenode", new FilterSignature("csvenode", "pipe<string[]>", "pipe<string>", null, -27));
                _filterByName.Add("csvdecode", new FilterSignature("csvdecode", "pipe<string>", "pipe<string[]>", null, -28));
                _filterByName.Add("parse_str", new FilterSignature("parse_str", "pipe<string>", "pipe<map<string/string>>", null, -29));
                _filterByName.Add("number_format", new FilterSignature("number_format", "pipe<decimal>", "pipe<string>", null, -30));
                _filterByName.Add("md4", new FilterSignature("md4", "pipe<byte>", "pipe<byte>", null, -31));
                _filterByName.Add("sort", new FilterSignature("sort", "pipe<int>", "pipe<int>", null, -32));
                _filterByName.Add("shuffle", new FilterSignature("shuffle", "pipe<int>", "pipe<int>", null, -33));
                _filterByName.Add("json", new FilterSignature("json", "pipe<string>", "", null, -34));
                _filterByName.Add("crc32", new FilterSignature("crc32", "pipe<byte>", "pipe<byte>", null, -42));
                _filterByName.Add("zip", new FilterSignature("zip", "pipe<byte>", "pipe<byte>", null, -45));
                _filterByName.Add("unzip", new FilterSignature("unzip", "pipe<byte>", "pipe<byte>", null, -46));
                _filterByName.Add("tar", new FilterSignature("tar", "pipe<byte>", "pipe<byte>", null, -47));
                _filterByName.Add("untar", new FilterSignature("untar", "pipe<byte>", "pipe<byte>", null, -48));
                // Decision 0061: AES-256-GCM; the key is a byte[] variable given as the shorthand argument.
                _filterByName.Add("AESencrypt", new FilterSignature("AESencrypt", "pipe<byte>", "pipe<byte>", null, -49));
                _filterByName.Add("AESdecrypt", new FilterSignature("AESdecrypt", "pipe<byte>", "pipe<byte>", null, -50));

                CollectEnumSignatures();
                CollectStructSignatures();


                var position = 0;
                var mainCount = 0;


                while (TokenAt(position).Kind != TokenKind.EndOfFile)
                {
                    var topLevelToken = TokenAt(position);
                    if (topLevelToken.Lexeme == "task")
                    {
                        position += 2;
                        ExpectAt(ref position, TokenKind.LBrace);
                        var taskDepth = 1;
                        while (taskDepth > 0)
                        {
                            var taskToken = TokenAt(position++);
                            if (taskToken.Kind == TokenKind.LBrace) taskDepth++;
                            else if (taskToken.Kind == TokenKind.RBrace) taskDepth--;
                        }
                        continue;
                    }

                    if (_structEndPositions.TryGetValue(position, out var structEnd))
                    {
                        position = structEnd;
                        continue;
                    }

                    if (string.Equals(topLevelToken.Lexeme, "enum", StringComparison.Ordinal) ||
                        (topLevelToken.Lexeme == "bitfield" && TokenAt(position + 1).Lexeme == "enum"))
                    {
                        if (!_enumEndPositions.TryGetValue(position, out var enumEnd))
                            throw Error(topLevelToken, "Invalid enum declaration.");
                        position = enumEnd;
                        continue;
                    }

                    if (string.Equals(topLevelToken.Lexeme, "filter", StringComparison.Ordinal))
                    {
                        CollectFilterSignature(ref position);
                        continue;
                    }

                    if (string.Equals(topLevelToken.Lexeme, "interface", StringComparison.Ordinal))
                    {
                        CollectInterfaceSignature(ref position);
                        continue;
                    }

                    if (string.Equals(topLevelToken.Lexeme, "trait", StringComparison.Ordinal))
                    {
                        CollectTraitSignature(ref position);
                        continue;
                    }

                    if (string.Equals(topLevelToken.Lexeme, "class", StringComparison.Ordinal))
                    {
                        CollectClassSignature(ref position, isSealed: false);
                        continue;
                    }

                    if (string.Equals(topLevelToken.Lexeme, "sealed", StringComparison.Ordinal) &&
                        string.Equals(TokenAt(position + 1).Lexeme, "class", StringComparison.Ordinal))
                    {
                        position++; // sealed
                        CollectClassSignature(ref position, isSealed: true);
                        continue;
                    }

                    if (topLevelToken is { Kind: TokenKind.Keyword, Lexeme: "const" })
                    {
                        CollectTopLevelConstant(ref position);
                        continue;
                    }

                    var functionToken = topLevelToken;
                    if (!string.Equals(functionToken.Lexeme, "function", StringComparison.Ordinal))
                        throw Error(functionToken, "Only top-level class, filter, function, and const declarations are supported by the current compiler subset.");
                    position++;


                    var nameToken = TokenAt(position++);
                    var isMain = string.Equals(nameToken.Lexeme, "main", StringComparison.Ordinal);


                    if (!isMain && nameToken.Kind != TokenKind.Identifier)
                        throw Error(nameToken, $"Expected function name, found '{nameToken.Lexeme}'.");


                    if (_functionByName.ContainsKey(nameToken.Lexeme) || _filterByName.ContainsKey(nameToken.Lexeme))
                        throw Error(nameToken, $"Function '{nameToken.Lexeme}' is already declared.");


                    ExpectAt(ref position, TokenKind.LParen);


                    var parameters = new List<ParameterSignature>();


                    if (isMain)
                    {
                        mainCount++;
                        ExpectLexemeAt(ref position, "args");
                        ExpectAt(ref position, TokenKind.Colon);
                        ExpectLexemeAt(ref position, "string");
                        ExpectAt(ref position, TokenKind.LBracket);
                        ExpectAt(ref position, TokenKind.RBracket);
                    }
                    else if (TokenAt(position).Kind != TokenKind.RParen)
                    {
                        while (true)
                        {
                            var parameterName = TokenAt(position++);
                            if (parameterName.Kind != TokenKind.Identifier)
                                throw Error(parameterName, "Expected parameter name.");


                            ExpectAt(ref position, TokenKind.Colon);
                            var parameterType = ScanType(ref position, allowVoid: false, out var parameterClassName);
                            parameters.Add(new ParameterSignature(parameterName, parameterType, parameterClassName));


                            if (TokenAt(position).Kind != TokenKind.Comma)
                                break;
                            position++;
                        }
                    }


                    ExpectAt(ref position, TokenKind.RParen);
                    ExpectAt(ref position, TokenKind.Colon);
                    var returnType = ScanType(ref position, allowVoid: true, out var returnClassName);


                    if (isMain && returnType != ExprType.Int)
                        throw Error(nameToken, "main must return int.");


                    ExpectAt(ref position, TokenKind.LBrace);
                    var bodyStart = position;
                    var depth = 1;


                    while (depth > 0)
                    {
                        var token = TokenAt(position);
                        if (token.Kind == TokenKind.EndOfFile)
                            throw Error(token, $"Unexpected end of file in function '{nameToken.Lexeme}'.");


                        if (token.Kind == TokenKind.LBrace) depth++;
                        else if (token.Kind == TokenKind.RBrace) depth--;
                        position++;
                    }


                    var bodyEnd = position - 1;
                    var signature = new FunctionSignature(
                        Name: nameToken.Lexeme,
                        Index: _functions.Count,
                        Parameters: parameters,
                        ReturnType: returnType,
                        BodyStart: bodyStart,
                        BodyEnd: bodyEnd,
                        IsMain: isMain,
                        ReturnClassName: returnClassName);


                    _functions.Add(signature);
                    _functionByName.Add(signature.Name, signature);
                }


                CollectTraitApplications();
                ValidateClassOwners();
                if (mainCount != 1 && !(CheckOnlyValue && mainCount == 0))
                    throw new AloeCompileException(
                        $"Program must declare exactly one main function; found {mainCount}.");
            }


            private void CollectEnumSignatures()
            {
                var position = 0;
                while (TokenAt(position).Kind != TokenKind.EndOfFile)
                {
                    var isBitfield = TokenAt(position).Lexeme == "bitfield" && TokenAt(position + 1).Lexeme == "enum";
                    if (!isBitfield && !string.Equals(TokenAt(position).Lexeme, "enum", StringComparison.Ordinal))
                    {
                        position++;
                        continue;
                    }

                    var start = position++;
                    if (isBitfield)
                        position++; // enum
                    var nameToken = TokenAt(position++);
                    if (nameToken.Kind != TokenKind.Identifier)
                        throw Error(nameToken, "Expected enum name.");
                    if (TryGetNamedBoxType(nameToken.Lexeme, out _) || nameToken.Lexeme == "ExceptionInfo")
                        throw Error(nameToken, "Built-in type names are reserved.");
                    if (_enumMembers.ContainsKey(nameToken.Lexeme))
                        throw Error(nameToken, $"Enum '{nameToken.Lexeme}' is already declared.");

                    ExpectAt(ref position, TokenKind.LBrace);
                    var members = new Dictionary<string, int>(StringComparer.Ordinal);
                    long nextValue = isBitfield ? 1 : 0;
                    while (TokenAt(position).Kind != TokenKind.RBrace)
                    {
                        var member = TokenAt(position++);
                        if (member.Kind != TokenKind.Identifier)
                            throw Error(member, "Expected enum member name.");
                        long value;
                        if (TokenAt(position).Kind == TokenKind.Assign)
                        {
                            position++;
                            value = ParseEnumConstant(ref position, nameToken.Lexeme, members, isBitfield);
                        }
                        else
                        {
                            value = nextValue;
                            if (value > (isBitfield ? uint.MaxValue : int.MaxValue))
                                throw Error(member, "Implicit enum member value exceeds int32; specify an explicit value.");
                        }
                        if (!members.TryAdd(member.Lexeme, unchecked((int)value)))
                            throw Error(member, $"Enum member '{member.Lexeme}' is already declared.");
                        if (isBitfield)
                        {
                            var mask = unchecked((uint)value);
                            var bitCount = 0;
                            while (mask != 0) { bitCount++; mask >>= 1; }
                            nextValue = 1L << bitCount;
                        }
                        else
                            nextValue = value + 1;

                        if (TokenAt(position).Kind == TokenKind.Comma)
                        {
                            position++;
                            continue;
                        }
                        if (TokenAt(position).Kind != TokenKind.RBrace)
                            throw Error(TokenAt(position), "Expected ',' or '}' in enum declaration.");
                    }

                    if (members.Count == 0)
                        throw Error(nameToken, $"Enum '{nameToken.Lexeme}' must declare at least one member.");

                    ExpectAt(ref position, TokenKind.RBrace);
                    _enumMembers.Add(nameToken.Lexeme, members);
                    if (isBitfield)
                        _bitfieldEnums.Add(nameToken.Lexeme);
                    _enumEndPositions.Add(start, position);
                }
            }


            private int ParseEnumConstant(ref int position, string enumName, Dictionary<string, int> members, bool bitfield, int level = 0)
            {
                if (level == 6)
                    return ParseEnumConstantUnary(ref position, enumName, members, bitfield);
                var left = ParseEnumConstant(ref position, enumName, members, bitfield, level + 1);
                while (EnumConstantLevel(TokenAt(position).Kind) == level)
                {
                    var op = TokenAt(position++);
                    if (level <= 3 && !bitfield)
                        throw Error(op, "Bitwise constant operators require a bitfield enum.");
                    var right = ParseEnumConstant(ref position, enumName, members, bitfield, level + 1);
                    left = ApplyEnumConstant(op, left, right);
                }
                return left;
            }

            private static int EnumConstantLevel(TokenKind kind) => kind switch
            {
                TokenKind.Pipe => 0,
                TokenKind.Caret => 1,
                TokenKind.Ampersand => 2,
                TokenKind.ShiftLeft or TokenKind.ShiftRight => 3,
                TokenKind.Plus or TokenKind.Minus => 4,
                TokenKind.Star or TokenKind.Slash or TokenKind.Percent => 5,
                _ => -1
            };

            private int ParseEnumConstantUnary(ref int position, string enumName, Dictionary<string, int> members, bool bitfield)
            {
                var token = TokenAt(position);
                if (token.Kind == TokenKind.IntegerLiteral ||
                    (token.Kind is TokenKind.Plus or TokenKind.Minus && TokenAt(position + 1).Kind == TokenKind.IntegerLiteral))
                    return ParseEnumMemberValue(ref position);
                if (token.Kind is TokenKind.Plus or TokenKind.Minus or TokenKind.Tilde)
                {
                    position++;
                    if (token.Kind == TokenKind.Tilde && !bitfield)
                        throw Error(token, "Bitwise constant operators require a bitfield enum.");
                    var operand = ParseEnumConstantUnary(ref position, enumName, members, bitfield);
                    return token.Kind switch
                    {
                        TokenKind.Minus => CheckEnumConstant(-(long)operand, token),
                        TokenKind.Tilde => ~operand,
                        _ => operand
                    };
                }
                if (token.Kind == TokenKind.LParen)
                {
                    position++;
                    var value = ParseEnumConstant(ref position, enumName, members, bitfield);
                    ExpectAt(ref position, TokenKind.RParen);
                    return value;
                }
                if (token.Kind != TokenKind.Identifier)
                    throw Error(token, "Expected an integer constant or earlier enum member.");
                position++;
                var member = token;
                if (TokenAt(position).Kind == TokenKind.Dot)
                {
                    if (!string.Equals(token.Lexeme, enumName, StringComparison.Ordinal))
                        throw Error(token, "Enum initializer cannot reference another enum type.");
                    position++;
                    member = TokenAt(position++);
                }
                RecordMember(enumName, member);
                if (member.Kind != TokenKind.Identifier || !members.TryGetValue(member.Lexeme, out var result))
                    throw Error(member, "Enum initializer must reference an earlier member of the same enum.");
                return result;
            }

            private int ApplyEnumConstant(AloeToken op, int left, int right)
            {
                if (op.Kind is TokenKind.Slash or TokenKind.Percent && right == 0)
                    throw Error(op, "Enum initializer divides by zero.");
                if (op.Kind is TokenKind.ShiftLeft or TokenKind.ShiftRight && (right < 0 || right > 31))
                    throw Error(op, "Enum initializer shift count must be from 0 to 31.");
                long result = op.Kind switch
                {
                    TokenKind.Plus => (long)left + right,
                    TokenKind.Minus => (long)left - right,
                    TokenKind.Star => (long)left * right,
                    TokenKind.Slash => (long)left / right,
                    TokenKind.Percent => (long)left % right,
                    TokenKind.Pipe => left | right,
                    TokenKind.Ampersand => left & right,
                    TokenKind.Caret => left ^ right,
                    TokenKind.ShiftLeft => unchecked(left << right),
                    TokenKind.ShiftRight => left >> right,
                    _ => throw Error(op, "Unsupported enum constant operator.")
                };
                return CheckEnumConstant(result, op);
            }

            private int CheckEnumConstant(long value, AloeToken token)
            {
                if (value < int.MinValue || value > int.MaxValue)
                    throw Error(token, "Enum initializer is outside the int32 range.");
                return (int)value;
            }

            private int ParseEnumMemberValue(ref int position)
            {
                var signToken = TokenAt(position);
                var hasSign = signToken.Kind is TokenKind.Plus or TokenKind.Minus;
                var negative = signToken.Kind == TokenKind.Minus;
                if (hasSign)
                    position++;
                var literal = TokenAt(position++);
                if (literal.Kind != TokenKind.IntegerLiteral)
                    throw Error(literal, "Enum member value must be an int32 integer literal.");
                var text = literal.Lexeme;
                if (text.StartsWith("-", StringComparison.Ordinal))
                {
                    if (hasSign)
                        throw Error(literal, "Enum member value accepts only one sign.");
                    negative = true;
                    text = text[1..];
                }

                ulong magnitude;
                try
                {
                    if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        magnitude = Convert.ToUInt64(text[2..], 16);
                    else if (text.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
                        magnitude = Convert.ToUInt64(text[2..], 2);
                    else
                        magnitude = ulong.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
                }
                catch (Exception exception) when (exception is FormatException or OverflowException)
                {
                    throw Error(literal, "Enum member value must be an int32 integer literal.");
                }
                var limit = negative ? 2147483648UL : 2147483647UL;
                if (magnitude > limit)
                    throw Error(literal, "Enum member value is outside the int32 range.");
                return negative ? (int)-(long)magnitude : (int)magnitude;
            }

            private void CollectFilterSignature(ref int position)
            {
                position++; // filter
                var nameToken = TokenAt(position++);
                if (nameToken.Kind != TokenKind.Identifier)
                    throw Error(nameToken, "Expected filter name.");
                if (_filterByName.ContainsKey(nameToken.Lexeme) || _functionByName.ContainsKey(nameToken.Lexeme))
                    throw Error(nameToken, $"Filter '{nameToken.Lexeme}' is already declared.");

                ExpectAt(ref position, TokenKind.LBrace);
                ExpectLexemeAt(ref position, "in");
                ExpectAt(ref position, TokenKind.Colon);
                var inputType = ScanType(ref position, allowVoid: false, out var inputPipeType);
                if (inputType != ExprType.Object || !IsPipeTypeName(inputPipeType))
                    throw Error(TokenAt(position - 1), "Filter in type must be pipe<T>.");
                ExpectAt(ref position, TokenKind.Semicolon);

                ExpectLexemeAt(ref position, "out");
                ExpectAt(ref position, TokenKind.Colon);
                var outputType = ScanType(ref position, allowVoid: false, out var outputPipeType);
                if (outputType != ExprType.Object || !IsPipeTypeName(outputPipeType))
                    throw Error(TokenAt(position - 1), "Filter out type must be pipe<T>.");
                ExpectAt(ref position, TokenKind.Semicolon);

                ExpectLexemeAt(ref position, "bound");
                ExpectAt(ref position, TokenKind.LParen);
                var inputName = TokenAt(position++);
                if (inputName.Kind != TokenKind.Identifier)
                    throw Error(inputName, "Expected bound input parameter name.");
                ExpectAt(ref position, TokenKind.Comma);
                var outputName = TokenAt(position++);
                if (outputName.Kind != TokenKind.Identifier)
                    throw Error(outputName, "Expected bound output parameter name.");
                ExpectAt(ref position, TokenKind.RParen);
                ExpectAt(ref position, TokenKind.LBrace);
                var bodyStart = position;
                var depth = 1;
                while (depth > 0)
                {
                    var token = TokenAt(position);
                    if (token.Kind == TokenKind.EndOfFile)
                        throw Error(token, $"Unexpected end of file in filter '{nameToken.Lexeme}'.");
                    if (token.Kind == TokenKind.LBrace) depth++;
                    else if (token.Kind == TokenKind.RBrace) depth--;
                    position++;
                }
                var bodyEnd = position - 1;

                var parameters = new[]
                {
                    new ParameterSignature(inputName, ExprType.Object, inputPipeType),
                    new ParameterSignature(outputName, ExprType.Object, outputPipeType),
                };
                var function = new FunctionSignature(
                    Name: $"$filter${nameToken.Lexeme}",
                    Index: _functions.Count,
                    Parameters: parameters,
                    ReturnType: ExprType.Void,
                    BodyStart: bodyStart,
                    BodyEnd: bodyEnd,
                    IsMain: false);
                _functions.Add(function);

                // Decision 0068: on error (e: ExceptionType): Error { ... } after the bound, for a pipe<Result<T>> output.
                List<FilterErrorHandler>? errorHandlers = null;
                while (TokenAt(position).Lexeme == "on" && TokenAt(position + 1).Lexeme == "error")
                {
                    if (!IsResultPipeName(outputPipeType))
                        throw Error(TokenAt(position), "A filter 'on error' handler requires an out of pipe<Result<T>>.");
                    errorHandlers ??= new();
                    errorHandlers.Add(CollectFilterErrorHandler(nameToken, ref position, errorHandlers.Count));
                }
                ExpectAt(ref position, TokenKind.RBrace); // filter }
                _filterByName.Add(nameToken.Lexeme, new FilterSignature(
                    nameToken.Lexeme, inputPipeType!, outputPipeType!, function, function.Index, ErrorHandlers: errorHandlers));
            }

            private void CollectInterfaceSignature(ref int position)
            {
                position++; // interface
                var nameToken = TokenAt(position++);
                if (nameToken.Kind != TokenKind.Identifier)
                    throw Error(nameToken, "Expected interface name.");
                if (_interfaceNames.Contains(nameToken.Lexeme) || _classNames.Contains(nameToken.Lexeme) ||
                    _structs.ContainsKey(nameToken.Lexeme) || _enumMembers.ContainsKey(nameToken.Lexeme) ||
                    TryGetNamedBoxType(nameToken.Lexeme, out _))
                    throw Error(nameToken, $"Type '{nameToken.Lexeme}' is already declared.");

                var interfaceInfo = new InterfaceSignature(nameToken.Lexeme);
                _interfaces.Add(interfaceInfo.Name, interfaceInfo);
                _interfaceNames.Add(interfaceInfo.Name);
                CollectInterfaceParents(interfaceInfo, ref position);
                ExpectAt(ref position, TokenKind.LBrace);
                while (TokenAt(position).Kind != TokenKind.RBrace)
                {
                    var methodToken = TokenAt(position++);
                    if (methodToken.Kind == TokenKind.EndOfFile)
                        throw Error(methodToken, $"Unexpected end of file in interface '{interfaceInfo.Name}'.");
                    if (methodToken.Lexeme == "property")
                    {
                        CollectInterfacePropertyContract(interfaceInfo, ref position);
                        continue;
                    }
                    if (methodToken.Lexeme == "async")
                        throw Error(methodToken, AsyncRemovedMessage);
                    if (methodToken.Lexeme != "method")
                        throw Error(methodToken, "Interfaces may declare only method and property contracts.");

                    var name = TokenAt(position++);
                    if (name.Kind != TokenKind.Identifier)
                        throw Error(name, "Expected interface method name.");
                    if (HasInterfaceMember(interfaceInfo, name.Lexeme))
                        throw Error(name, $"Interface member '{name.Lexeme}' is already declared or inherited in '{interfaceInfo.Name}'.");

                    ExpectAt(ref position, TokenKind.LParen);
                    var parameters = new List<ParameterSignature>();
                    if (TokenAt(position).Kind != TokenKind.RParen)
                    {
                        while (true)
                        {
                            var parameterName = TokenAt(position++);
                            if (parameterName.Kind != TokenKind.Identifier)
                                throw Error(parameterName, "Expected interface parameter name.");
                            if (parameters.Any(x => x.Name.Lexeme == parameterName.Lexeme))
                                throw Error(parameterName, $"Parameter '{parameterName.Lexeme}' is already declared.");
                            ExpectAt(ref position, TokenKind.Colon);
                            var parameterType = ScanType(ref position, allowVoid: false, out var parameterClassName);
                            parameters.Add(new ParameterSignature(parameterName, parameterType, parameterClassName));
                            if (TokenAt(position).Kind != TokenKind.Comma)
                                break;
                            position++;
                        }
                    }
                    ExpectAt(ref position, TokenKind.RParen);
                    ExpectAt(ref position, TokenKind.Colon);
                    var returnType = ScanType(ref position, allowVoid: true, out var returnClassName);
                    ExpectAt(ref position, TokenKind.Semicolon);

                    var contract = new FunctionSignature(
                        Name: $"{interfaceInfo.Name}.{name.Lexeme}",
                        Index: -1,
                        Parameters: parameters,
                        ReturnType: returnType,
                        BodyStart: -1,
                        BodyEnd: -1,
                        IsMain: false,
                        DeclaringClass: interfaceInfo.Name,
                        ReturnClassName: returnClassName,
                        // Decision 0088: public implementations run at the call site, dispatched by the runtime class.
                        IsVirtual: true,
                        IsPublicSync: true);
                    interfaceInfo.Methods.Add(new MethodSignature(name.Lexeme, contract));
                }
                position++; // interface }
            }

            private void CollectClassSignature(ref int position, bool isSealed)
            {
                position++; // class
                var classNameToken = TokenAt(position++);
                if (classNameToken.Kind != TokenKind.Identifier)
                    throw Error(classNameToken, "Expected class name.");
                if (TryGetNamedBoxType(classNameToken.Lexeme, out _))
                    throw Error(classNameToken, "Named box type names are reserved.");
                if (_interfaceNames.Contains(classNameToken.Lexeme))
                    throw Error(classNameToken, $"Type '{classNameToken.Lexeme}' is already declared as an interface.");
                if (_enumMembers.ContainsKey(classNameToken.Lexeme))
                    throw Error(classNameToken, $"Type '{classNameToken.Lexeme}' is already declared as an enum.");
                if (_structs.ContainsKey(classNameToken.Lexeme))
                    throw Error(classNameToken, $"Type '{classNameToken.Lexeme}' is already declared as a struct.");
                if (!_classNames.Add(classNameToken.Lexeme))
                    throw Error(classNameToken, $"Class '{classNameToken.Lexeme}' is already declared.");

                string? baseClassName = null;
                if (string.Equals(TokenAt(position).Lexeme, "extends", StringComparison.Ordinal))
                {
                    position++;
                    var baseClassToken = TokenAt(position++);
                    if (baseClassToken.Kind != TokenKind.Identifier || !_classes.TryGetValue(baseClassToken.Lexeme, out var baseClass))
                        throw Error(baseClassToken, "Base class must be a previously declared class.");
                    if (baseClass.IsSealed)
                        throw Error(baseClassToken, $"Sealed class '{baseClass.Name}' cannot be extended.");
                    baseClassName = baseClass.Name;
                }

                var classInfo = new ClassSignature(classNameToken.Lexeme, baseClassName, isSealed);
                if (string.Equals(TokenAt(position).Lexeme, "implements", StringComparison.Ordinal))
                {
                    position++;
                    while (true)
                    {
                        var interfaceName = TokenAt(position++);
                        if (_traits.ContainsKey(interfaceName.Lexeme))
                            throw Error(interfaceName, $"Trait '{interfaceName.Lexeme}' is applied with 'with', not 'implements'.");
                        if (interfaceName.Kind != TokenKind.Identifier || !_interfaces.ContainsKey(interfaceName.Lexeme))
                            throw Error(interfaceName, "Implemented interfaces must be declared before the class.");
                        if (classInfo.Interfaces.Contains(interfaceName.Lexeme, StringComparer.Ordinal))
                            throw Error(interfaceName, $"Interface '{interfaceName.Lexeme}' is listed more than once.");
                        classInfo.Interfaces.Add(interfaceName.Lexeme);
                        if (TokenAt(position).Kind != TokenKind.Comma)
                            break;
                        position++;
                    }
                }
                CollectClassTraits(classInfo, ref position);
                CollectClassOwners(classInfo, ref position);
                _classes.Add(classInfo.Name, classInfo);
                ExpectAt(ref position, TokenKind.LBrace);

                while (TokenAt(position).Kind != TokenKind.RBrace)
                {
                    var token = TokenAt(position);
                    if (token.Kind == TokenKind.EndOfFile)
                        throw Error(token, $"Unexpected end of file in class '{classInfo.Name}'.");

                    var sawPublic = false;
                    var sawStatic = false;
                    var sawVirtual = false;
                    var sawOverride = false;
                    var sawReadonly = false;
                    var sawPrivate = false;
                    var sawProtected = false;
                    AloeToken? guardedToken = null;
                    AloeToken? externToken = null;
                    while (token.Lexeme is "private" or "protected" or "readonly" or "public" or "async" or "static" or "virtual" or "override" or "guarded" or "extern")
                    {
                        if (token.Lexeme == "extern")
                            externToken = token;
                        if (token.Lexeme == "guarded")
                            guardedToken = token;
                        if (token.Lexeme == "private")
                            sawPrivate = true;
                        if (token.Lexeme == "protected")
                            sawProtected = true;
                        if (token.Lexeme == "readonly")
                            sawReadonly = true;
                        if (token.Lexeme == "public")
                            sawPublic = true;
                        if (token.Lexeme == "async")
                            throw Error(token, AsyncRemovedMessage);
                        if (token.Lexeme == "static")
                            sawStatic = true;
                        if (token.Lexeme == "virtual")
                            sawVirtual = true;
                        if (token.Lexeme == "override")
                            sawOverride = true;
                        position++;
                        token = TokenAt(position);
                    }

                    if (externToken != null)
                        ValidateExternModifiers(externToken, token, sawStatic, sawPrivate || sawProtected,
                            sawVirtual || sawOverride, guardedToken != null);
                    if (token.Lexeme == "on" && TokenAt(position + 1).Lexeme == "error")
                        throw Error(token, OnErrorRemovedMessage);

                    if (sawReadonly && token.Lexeme != "field")
                        throw Error(token, "readonly is supported only on class fields.");
                    if (guardedToken != null)
                        ValidateGuardedMember(guardedToken, token.Lexeme, sawStatic, sawReadonly, sawPublic, classInfo);

                    if (sawStatic && string.Equals(token.Lexeme, "field", StringComparison.Ordinal))
                    {
                        if (sawVirtual || sawOverride)
                            throw Error(token, "virtual and override are not valid on static fields.");
                        CollectStaticField(classInfo, ref position, sawReadonly, sawPublic);
                        continue;
                    }

                    if (string.Equals(token.Lexeme, "field", StringComparison.Ordinal))
                    {
                        if (sawVirtual || sawOverride)
                            throw Error(token, "virtual and override are valid only on methods.");
                        if (sawPublic)
                            throw Error(token, "Class fields cannot be public; expose state through a public property.");
                        position++;
                        var fieldName = TokenAt(position++);
                        if (fieldName.Kind != TokenKind.Identifier)
                            throw Error(fieldName, "Expected field name.");
                        if (FindField(classInfo.BaseClassName, fieldName.Lexeme) != null || classInfo.Fields.Any(x => x.Name == fieldName.Lexeme))
                            throw Error(fieldName, $"Field '{fieldName.Lexeme}' is already declared in class '{classInfo.Name}'.");

                        ExpectAt(ref position, TokenKind.Colon);
                        var fieldType = ScanType(ref position, allowVoid: false, out var fieldClassName);
                        if (sawReadonly && IsPipeTypeName(fieldClassName))
                            throw Error(fieldName, "readonly class fields do not support pipe values.");
                        if (classInfo.IsTask && IsFunctionTypeName(fieldClassName))
                            throw Error(fieldName, "Task fields do not support function types (decision 0094).");
                        FunctionSignature? fieldInitializer = null;
                        if (TokenAt(position).Kind == TokenKind.Assign)
                        {
                            if (classInfo.IsTask)
                                throw Error(TokenAt(position), "Task fields do not support initializers.");
                            if (IsPipeTypeName(fieldClassName))
                                throw Error(TokenAt(position), "Field initializers do not support pipe values; initialize the field in construct(...).");
                            fieldInitializer = CollectFieldInitializer(ref position, $"{classInfo.Name}.$init.{fieldName.Lexeme}",
                                fieldName, fieldType, fieldClassName, classInfo.Name);
                        }
                        ExpectAt(ref position, TokenKind.Semicolon);
                        classInfo.Fields.Add(new FieldSignature(fieldName.Lexeme, GetFieldCount(classInfo.BaseClassName) + classInfo.Fields.Count, fieldType, fieldClassName, sawReadonly, classInfo.Name, fieldInitializer,
                            IsPrivate: sawPrivate, IsProtected: sawProtected, IsGuarded: guardedToken != null));
                        continue;
                    }

                    if (string.Equals(token.Lexeme, "construct", StringComparison.Ordinal))
                    {
                        if (sawVirtual || sawOverride)
                            throw Error(token, "virtual and override are valid only on methods.");
                        if (classInfo.Constructor != null)
                            throw Error(token, $"Class '{classInfo.Name}' already declares a constructor.");
                        position++;
                        ExpectAt(ref position, TokenKind.LParen);
                        var parameters = new List<ParameterSignature>();
                        if (TokenAt(position).Kind != TokenKind.RParen)
                        {
                            while (true)
                            {
                                var parameterName = TokenAt(position++);
                                if (parameterName.Kind != TokenKind.Identifier)
                                    throw Error(parameterName, "Expected constructor parameter name.");
                                ExpectAt(ref position, TokenKind.Colon);
                                var parameterType = ScanType(ref position, allowVoid: false, out var parameterClassName);
                                parameters.Add(new ParameterSignature(parameterName, parameterType, parameterClassName));
                                if (TokenAt(position).Kind != TokenKind.Comma)
                                    break;
                                position++;
                            }
                        }
                        ExpectAt(ref position, TokenKind.RParen);
                        ExpectAt(ref position, TokenKind.LBrace);
                        var bodyStart = position;
                        var depth = 1;
                        while (depth > 0)
                        {
                            var bodyToken = TokenAt(position);
                            if (bodyToken.Kind == TokenKind.EndOfFile)
                                throw Error(bodyToken, $"Unexpected end of file in constructor for '{classInfo.Name}'.");
                            if (bodyToken.Kind == TokenKind.LBrace) depth++;
                            else if (bodyToken.Kind == TokenKind.RBrace) depth--;
                            position++;
                        }
                        var constructor = new FunctionSignature(
                            Name: $"{classInfo.Name}.construct",
                            Index: _functions.Count,
                            Parameters: parameters,
                            ReturnType: ExprType.Void,
                            BodyStart: bodyStart,
                            BodyEnd: position - 1,
                            IsMain: false,
                            DeclaringClass: classInfo.Name,
                            IsConstructor: true);
                        _functions.Add(constructor);
                        classInfo.Constructor = constructor;
                        continue;
                    }

                    if (string.Equals(token.Lexeme, "property", StringComparison.Ordinal))
                    {
                        if (sawVirtual || sawOverride)
                            throw Error(token, "virtual and override are valid only on methods.");
                        if (!sawPublic)
                            throw Error(token, "Only public instance properties are supported by the current class subset.");
                        position++;
                        var propertyName = TokenAt(position++);
                        if (propertyName.Kind != TokenKind.Identifier)
                            throw Error(propertyName, "Expected property name.");
                        if (FindProperty(classInfo.BaseClassName, propertyName.Lexeme) != null || classInfo.Properties.Any(x => x.Name == propertyName.Lexeme) ||
                            classInfo.StaticProperties.Any(x => x.Name == propertyName.Lexeme))
                            throw Error(propertyName, $"Property '{propertyName.Lexeme}' is already declared in class '{classInfo.Name}'.");
                        if (sawStatic && classInfo.IsTask)
                            throw Error(propertyName, "Tasks cannot declare static properties.");

                        ExpectAt(ref position, TokenKind.Colon);
                        var propertyType = ScanType(ref position, allowVoid: false, out var propertyClassName);
                        ExpectAt(ref position, TokenKind.LBrace);
                        var getToken = TokenAt(position++);
                        if (!string.Equals(getToken.Lexeme, "get", StringComparison.Ordinal))
                            throw Error(getToken, "Public instance property must declare a getter.");
                        ExpectAt(ref position, TokenKind.LBrace);
                        var bodyStart = position;
                        var depth = 1;
                        while (depth > 0)
                        {
                            var bodyToken = TokenAt(position);
                            if (bodyToken.Kind == TokenKind.EndOfFile)
                                throw Error(bodyToken, $"Unexpected end of file in property '{classInfo.Name}.{propertyName.Lexeme}'.");
                            if (bodyToken.Kind == TokenKind.LBrace) depth++;
                            else if (bodyToken.Kind == TokenKind.RBrace) depth--;
                            position++;
                        }
                        var getterBodyEnd = position - 1;
                        var setter = ScanScalarPropertySetter(ref position, classInfo, propertyName,
                            propertyType, propertyClassName, sawStatic);
                        if (TokenAt(position).Kind != TokenKind.RBrace)
                            throw Error(TokenAt(position), "Close the property after its getter and optional scalar setter.");
                        position++; // property }

                        var getter = new FunctionSignature(
                            Name: $"{classInfo.Name}.get.{propertyName.Lexeme}",
                            Index: _functions.Count,
                            Parameters: Array.Empty<ParameterSignature>(),
                            ReturnType: propertyType,
                            BodyStart: bodyStart,
                            BodyEnd: getterBodyEnd,
                            IsMain: false,
                            DeclaringClass: classInfo.Name,
                            ReturnClassName: propertyClassName,
                            IsStaticMethod: sawStatic,
                            IsPropertyGetter: true);
                        _functions.Add(getter);
                        (sawStatic ? classInfo.StaticProperties : classInfo.Properties).Add(new PropertySignature(
                            propertyName.Lexeme, propertyType, propertyClassName, getter, setter));
                        continue;
                    }

                    if (string.Equals(token.Lexeme, "method", StringComparison.Ordinal))
                    {
                        if (externToken != null)
                            sawPublic = true; // decision 0085: an extern static method is public and synchronous
                        if (sawStatic && !sawPublic)
                            throw Error(token, "Only public static methods are supported by the current static method subset.");
                        position++;
                        var methodName = TokenAt(position++);
                        if (methodName.Kind != TokenKind.Identifier)
                            throw Error(methodName, "Expected method name.");
                        var inheritedMethod = FindMethod(classInfo.BaseClassName, methodName.Lexeme);
                        if (classInfo.Methods.Concat(classInfo.SynchronousStaticMethods)
                            .Any(x => x.Name == methodName.Lexeme))
                            throw Error(methodName, $"Method '{methodName.Lexeme}' is already declared in class '{classInfo.Name}'.");
                        if (sawOverride && (inheritedMethod == null || !inheritedMethod.Function.IsVirtual))
                            throw Error(methodName, $"Method '{methodName.Lexeme}' does not override an inherited virtual method.");
                        if (!sawOverride && inheritedMethod != null)
                            throw Error(methodName, $"Method '{methodName.Lexeme}' already exists in a base class; declare override for a virtual method.");
                        if ((sawVirtual || sawOverride) && (sawStatic || !sawPublic))
                            throw Error(methodName, "virtual and override are supported only on public instance methods.");

                        ExpectAt(ref position, TokenKind.LParen);
                        var parameters = new List<ParameterSignature>();
                        if (TokenAt(position).Kind != TokenKind.RParen)
                        {
                            while (true)
                            {
                                var parameterName = TokenAt(position++);
                                if (parameterName.Kind != TokenKind.Identifier)
                                    throw Error(parameterName, "Expected method parameter name.");
                                ExpectAt(ref position, TokenKind.Colon);
                                var parameterType = ScanType(ref position, allowVoid: false, out var parameterClassName);
                                parameters.Add(new ParameterSignature(parameterName, parameterType, parameterClassName));
                                if (TokenAt(position).Kind != TokenKind.Comma)
                                    break;
                                position++;
                            }
                        }
                        ExpectAt(ref position, TokenKind.RParen);
                        ExpectAt(ref position, TokenKind.Colon);
                        var returnType = ScanType(ref position, allowVoid: true, out var returnClassName);
                        if (sawOverride && !HasMatchingMethodSignature(inheritedMethod!.Function, parameters, returnType, returnClassName))
                            throw Error(methodName, $"Override '{classInfo.Name}.{methodName.Lexeme}' must match the inherited method signature.");
                        if (externToken != null)
                        {
                            CollectExternMethod(classInfo, methodName, parameters, returnType, returnClassName, ref position);
                            continue;
                        }
                        ExpectAt(ref position, TokenKind.LBrace);
                        var bodyStart = position;
                        var depth = 1;
                        while (depth > 0)
                        {
                            var bodyToken = TokenAt(position);
                            if (bodyToken.Kind == TokenKind.EndOfFile)
                                throw Error(bodyToken, $"Unexpected end of file in method '{classInfo.Name}.{methodName.Lexeme}'.");
                            if (bodyToken.Kind == TokenKind.LBrace) depth++;
                            else if (bodyToken.Kind == TokenKind.RBrace) depth--;
                            position++;
                        }

                        var methodFunction = new FunctionSignature(
                            Name: $"{classInfo.Name}.{methodName.Lexeme}",
                            Index: _functions.Count,
                            Parameters: parameters,
                            ReturnType: returnType,
                            BodyStart: bodyStart,
                            BodyEnd: position - 1,
                            IsMain: false,
                            DeclaringClass: classInfo.Name,
                            ReturnClassName: returnClassName,
                            IsStaticMethod: sawStatic,
                            IsPublicSync: sawPublic && !sawStatic);
                        methodFunction = methodFunction with { IsVirtual = sawVirtual || sawOverride, IsGuarded = guardedToken != null };
                        _functions.Add(methodFunction);
                        if (sawStatic)
                            classInfo.SynchronousStaticMethods.Add(new MethodSignature(methodName.Lexeme, methodFunction));
                        else
                            classInfo.Methods.Add(new MethodSignature(methodName.Lexeme, methodFunction));
                        continue;
                    }

                    // Keep accepting declaration forms not compiled by this milestone.
                    // Skip one class member without treating its nested braces as class end.
                    while (TokenAt(position).Kind != TokenKind.EndOfFile &&
                           TokenAt(position).Kind != TokenKind.Semicolon &&
                           TokenAt(position).Kind != TokenKind.LBrace &&
                           TokenAt(position).Kind != TokenKind.RBrace)
                        position++;
                    if (TokenAt(position).Kind == TokenKind.Semicolon)
                    {
                        position++;
                        continue;
                    }
                    if (TokenAt(position).Kind == TokenKind.LBrace)
                    {
                        var depth = 1;
                        position++;
                        while (depth > 0)
                        {
                            var memberToken = TokenAt(position);
                            if (memberToken.Kind == TokenKind.EndOfFile)
                                throw Error(memberToken, $"Unexpected end of file in class '{classInfo.Name}'.");
                            if (memberToken.Kind == TokenKind.LBrace) depth++;
                            else if (memberToken.Kind == TokenKind.RBrace) depth--;
                            position++;
                        }
                        continue;
                    }
                    throw Error(TokenAt(position), $"Unsupported class member in '{classInfo.Name}'.");
                }

                position++; // class }
                ApplyTraits(classInfo, classNameToken);
                ValidateInterfaceImplementations(classInfo, classNameToken);
            }

            private void ValidateInterfaceImplementations(ClassSignature classInfo, AloeToken classToken)
            {
                foreach (var interfaceName in classInfo.Interfaces)
                {
                    foreach (var required in _interfaces[interfaceName].Methods)
                    {
                        var implementation = FindMethod(classInfo.Name, required.Name);
                        if (implementation == null || !IsPublicInstanceMethod(implementation.Function) ||
                            required.Function.IsPublicSync && !implementation.Function.IsPublicSync ||
                            !HasMatchingMethodSignature(required.Function, implementation.Function.Parameters,
                                implementation.Function.ReturnType, implementation.Function.ReturnClassName))
                            throw Error(classToken,
                                $"Class '{classInfo.Name}' must provide public method '{required.Name}' matching interface '{interfaceName}'.");
                    }
                    ValidateInterfacePropertyImplementations(classInfo, classToken, interfaceName);
                }
            }


            private ExprType ScanType(ref int position, bool allowVoid)
                => ScanType(ref position, allowVoid, out _);


            private bool IsSetTypeSuffixAt(int position)
                => TokenAt(position).Kind == TokenKind.LBrace && TokenAt(position + 1).Kind == TokenKind.RBrace &&
                   TokenAt(position + 2).Kind is TokenKind.Assign or TokenKind.Semicolon or TokenKind.Comma or TokenKind.RParen or TokenKind.LBrace;

            private ExprType ScanType(ref int position, bool allowVoid, out string? className)
            {
                var type = ScanSingleType(ref position, allowVoid, out className);
                if (TokenAt(position).Kind != TokenKind.LBracket && !IsSetTypeSuffixAt(position) &&
                    !(TokenAt(position).Kind == TokenKind.LParen && TokenAt(position + 1).Kind == TokenKind.RParen)) return type;
                if (type == ExprType.Object && (className?.StartsWith("pipe<", StringComparison.Ordinal) == true || IsMapType(className)))
                    throw Error(TokenAt(position), "Pipe values are not heap-object array elements.");
                if (type is not (ExprType.Int or ExprType.Bool or ExprType.Byte or ExprType.Char or ExprType.Float or ExprType.Decimal or ExprType.String or ExprType.Enum or ExprType.Struct or ExprType.Object))
                    throw Error(TokenAt(position), "Array base elements currently support primitive value, string, enum, struct and class/object types.");
                className = type is ExprType.Enum or ExprType.Struct || type == ExprType.Object && className != null ? className : FormatType(type);
                while (TokenAt(position).Kind == TokenKind.LBracket || IsSetTypeSuffixAt(position) ||
                       TokenAt(position).Kind == TokenKind.LParen && TokenAt(position + 1).Kind == TokenKind.RParen)
                {
                    var list = TokenAt(position).Kind == TokenKind.LParen;
                    var set = IsSetTypeSuffixAt(position);
                    if (set && (type == ExprType.Struct || type == ExprType.Object &&
                        !IsClassOrInterface(className)))
                        throw Error(TokenAt(position), "Set currently supports primitive, string, enum and class/interface-reference values only.");
                    position++;
                    ExpectAt(ref position, list ? TokenKind.RParen : set ? TokenKind.RBrace : TokenKind.RBracket);
                    className += list ? "()" : set ? "{}" : "[]";
                }
                return ExprType.Object;
            }

            private ExprType ScanSingleType(ref int position, bool allowVoid, out string? className)
            {
                var token = TokenAt(position++);
                className = null;
                if (token.Kind == TokenKind.LParen) return ScanFunctionType(ref position, token, out className);
                switch (token.Lexeme)
                {
                    case "int": return ExprType.Int;
                    case "byte": return ExprType.Byte;
                    case "char": return ExprType.Char;
                    case "float": return ExprType.Float;
                    case "decimal": return ExprType.Decimal;
                    case "string": return ExprType.String;
                    case "bool":
                    case "boolean": return ExprType.Bool;
                    case "object": return ExprType.Object;
                    case "map": return ScanMapType(ref position, token, out className);
                    case "pipe":
                        ExpectAt(ref position, TokenKind.Less);
                        var elementToken = TokenAt(position++);
                        if (elementToken.Lexeme == "Result" && TokenAt(position).Kind == TokenKind.Less && !_structs.ContainsKey("Result"))
                        {
                            var resultName = ScanResultType(ref position, out var resultGreaterConsumed);
                            if (!resultGreaterConsumed) ExpectAt(ref position, TokenKind.Greater);
                            className = $"pipe<{resultName}>";
                            return ExprType.Object;
                        }
                        if (elementToken.Lexeme == "map")
                        {
                            ScanMapType(ref position, elementToken, out var mapName, out var outerGreaterConsumed);
                            if (!TryGetMapTypes(mapName, out var mapKeyType, out var mapKeyName, out var mapValueType, out var mapValueName) ||
                                mapKeyType != ExprType.String || mapValueType != ExprType.String)
                                throw Error(elementToken, "pipe<map<...>> currently supports map<string/string> elements only.");
                            if (!outerGreaterConsumed) ExpectAt(ref position, TokenKind.Greater);
                            className = $"pipe<{mapName}>";
                            return ExprType.Object;
                        }
                        var elementType = elementToken.Lexeme switch
                        {
                            "int" => ExprType.Int,
                            "decimal" => ExprType.Decimal,
                            "char" => ExprType.Char,
                            "float" => ExprType.Float,
                            "byte" => ExprType.Byte,
                            "string" => ExprType.String,
                            "bool" or "boolean" => ExprType.Bool,
                            _ when _structs.ContainsKey(elementToken.Lexeme) => ExprType.Struct,
                            _ => throw Error(elementToken, "pipe<T> currently supports int, decimal, char, float, byte, string, string[], bool, and declared struct elements.")
                        };
                        var elementName = elementType == ExprType.Bool ? "bool" : elementType == ExprType.Struct ? elementToken.Lexeme : FormatType(elementType);
                        if (elementType == ExprType.String && TokenAt(position).Kind == TokenKind.LBracket &&
                            TokenAt(position + 1).Kind == TokenKind.RBracket)
                        {
                            position += 2;
                            elementType = ExprType.Object;
                            elementName = "string[]";
                        }
                        ExpectAt(ref position, TokenKind.Greater);
                        className = $"pipe<{elementName}>";
                        return ExprType.Object;
                    case "void" when allowVoid: return ExprType.Void;
                    default:
                        if (token.Lexeme == "Result" && TokenAt(position).Kind == TokenKind.Less && !_structs.ContainsKey("Result"))
                        {
                            className = ScanResultType(ref position, out var resultGreaterConsumed);
                            if (resultGreaterConsumed)
                                throw Error(token, "Result<T> is supported as a value type and as a pipe<Result<T>> element.");
                            return ExprType.Struct;
                        }
                        if (_structs.ContainsKey(token.Lexeme))
                        {
                            className = token.Lexeme;
                            return ExprType.Struct;
                        }
                        if (_enumMembers.ContainsKey(token.Lexeme))
                        {
                            className = token.Lexeme;
                            return ExprType.Enum;
                        }
                        if ((_classNames.Contains(token.Lexeme) || _interfaceNames.Contains(token.Lexeme) || TryGetNamedBoxType(token.Lexeme, out _)))
                        {
                            className = token.Lexeme;
                            return ExprType.Object;
                        }
                        throw Error(token, $"Type '{token.Lexeme}' is not supported by the current compiler subset.");
                }
            }


            private AloeToken TokenAt(int position)
                => _tokens[Math.Min(position, _tokens.Count - 1)];


            private AloeToken ExpectAt(ref int position, TokenKind kind)
            {
                var token = TokenAt(position);
                if (token.Kind != kind)
                    throw Error(
                        token,
                        $"Expected {kind}, found '{token.Lexeme}' ({token.Kind}).");
                position++;
                return token;
            }


            private AloeToken ExpectLexemeAt(ref int position, string lexeme)
            {
                var token = TokenAt(position);
                if (!string.Equals(token.Lexeme, lexeme, StringComparison.Ordinal))
                    throw Error(token, $"Expected '{lexeme}', found '{token.Lexeme}'.");
                position++;
                return token;
            }


            private bool ParseStatement()
            {
                AnswerCompletion();
                if (TryParseTaskStatement()) return true;
                if (Current.Lexeme == "swap")
                {
                    ParseSwap();
                    return true;
                }
                if (Current.Lexeme == "delete")
                {
                    ParseDeleteLocal();
                    return true;
                }
                if (IsArrayAssignmentStatement())
                {
                    ParseArrayAssignment();
                    return true;
                }
                if (IsStructFieldAssignment())
                {
                    ParseStructFieldAssignment();
                    return true;
                }
                if (IsScalarPropertyAssignment())
                {
                    ParseScalarPropertyAssignment();
                    return true;
                }
                if (IsOwnedFieldAssignment())
                {
                    ParseOwnedFieldAssignment();
                    return true;
                }
                if (Current.Lexeme == "with")
                    return ParseTypeWith();
                if (Check(TokenKind.LBrace))
                    return ParseBlock(); // decision 0119

                if (Current.Lexeme == "this" && Peek(1).Kind == TokenKind.Dot &&
                    Peek(2).Kind == TokenKind.Identifier && Peek(3).Kind == TokenKind.LParen &&
                    _currentFunction?.DeclaringStruct == null)
                {
                    ParseThisClassMethodStatement();
                    return true;
                }

                if (Current.Lexeme == "this" && Peek(1).Kind == TokenKind.Dot)
                {
                    if (Peek(2).Kind == TokenKind.Identifier && Peek(3).Kind == TokenKind.LParen &&
                        _currentFunction?.DeclaringStruct is string structName)
                    {
                        Emit(EnumOpcode.LoadLocal, 0);
                        Advance();
                        Expect(TokenKind.Dot);
                        var methodName = Expect(TokenKind.Identifier);
                        var methodType = ParseStructMethodCall(_structs[structName], methodName, requireValue: false);
                        if (methodType != ExprType.Void)
                            throw Error(methodName, "Ignoring a non-void struct method result is not supported.");
                        Expect(TokenKind.Semicolon);
                        return true;
                    }
                    if (_constructingStruct != null)
                    {
                        ParseStructConstructorThisAssignment(_constructingStruct);
                        return true;
                    }
                    if (_currentFunction is { IsStructSetter: true })
                    {
                        ParseStructSetterThisAssignment();
                        return true;
                    }
                    if (_currentFunction?.DeclaringStruct != null)
                        throw Error(Current, "Struct methods are read-only; assigning to this or its fields is not supported.");
                    ParseThisFieldAssignment();
                    return true;
                }

                if (Current.Lexeme == "var")
                {
                    ParseVarDeclaration();
                    return true;
                }


                if (Current.Lexeme is "let" or "const")
                {
                    ParseLetDeclaration(Current.Lexeme == "const");
                    return true;
                }


                if (Current.Lexeme == "if")
                    return ParseIf();

                if (Current.Lexeme == "try")
                    return ParseTryCatch();

                if (Current.Lexeme == "lock" && Current.Kind == TokenKind.Keyword)
                    return ParseLockStatement();

                if (Current.Lexeme == "own" && Current.Kind == TokenKind.Keyword)
                    return ParseOwnStatement();

                if (Current.Lexeme == "CallBuffer" && Peek(1).Kind == TokenKind.Dot)
                {
                    ParseCallBufferOnErrorAssignment();
                    return true;
                }

                if (Current.Lexeme == "throw")
                {
                    var throwToken = Advance();
                    if (!Check(TokenKind.Semicolon))
                    {
                        ParseThrowValue(throwToken);
                        return false;
                    }
                    ValidateFinallyThrow(throwToken);
                    if (_catchDepth == 0)
                        throw Error(throwToken, "Bare throw is supported only inside a catch block.");
                    Expect(TokenKind.Semicolon);
                    if (_catchDepth == 1 && _currentFunction is { } handlerFunction &&
                        handlerFunction.IsErrorHandler)
                        Emit(EnumOpcode.Syscall, (int)EnumSyscall.ErrorHandlerRethrow);
                    else
                        Emit(EnumOpcode.Rethrow);
                    return false;
                }


                if (Current.Lexeme == "foreach")
                {
                    ParseForeach();
                    return true;
                }


                if (Current.Lexeme == "while")
                {
                    return ParseWhile();
                }


                if (Current.Lexeme == "break")
                {
                    ParseBreak();
                    return false;
                }


                if (Current.Lexeme == "continue")
                {
                    ParseContinue();
                    return false;
                }


                if (Current.Lexeme == "print")
                {
                    ParsePrint();
                    return true;
                }


                if (Current.Lexeme == "return")
                {
                    if (_constructingStruct != null)
                    {
                        ParseStructConstructorReturn(_constructingStruct);
                        return false;
                    }
                    if (_currentFunction is { IsStructSetter: true })
                    {
                        ParseStructSetterReturn();
                        return false;
                    }
                    if (_interfaceFlowReachable) RequireClassFieldsInitialized(Current);
                    ParseReturn();
                    return false;
                }

                // Dot-prefixed assignments write through the active with target.
                if (IsWithMemberAssignment())
                {
                    Advance();
                    var member = Expect(TokenKind.Identifier);
                    if (!TryResolveTypeWithMember(member.Lexeme, out var context))
                        throw Error(member, "Field assignment requires an instance with context.");
                    if (context.InstanceSlot == null)
                    {
                        if (FindWithStaticProperty(context, member) is not { } staticProperty)
                            throw Error(member, "Field assignment requires an instance with context.");
                        ParseStaticPropertyAssignment(_classes[context.TypeName], staticProperty);
                        return true;
                    }
                    if (_structs.ContainsKey(context.TypeName))
                    {
                        ParseStructFieldAssignment(new LocalInfo(context.InstanceSlot.Value, ExprType.Struct, context.TypeName), member);
                        return true;
                    }
                    if (Check(TokenKind.Dot))
                        throw Error(Current, "Nested with field assignment is supported only for struct values.");
                    if (IsWithPropertyAssignment(context, member))
                    {
                        ParsePropertyAssignment(new LocalInfo(context.InstanceSlot.Value, ExprType.Object, context.TypeName), member);
                        return true;
                    }
                    var field = ResolveWithField(context.TypeName, member, context.InstanceSlot);
                    RequireWritableField(member, field, throughThis: false);
                    RequireGuardedWrite(member, field, context.InstanceSlot.Value);
                    Expect(TokenKind.Assign);
                    Emit(EnumOpcode.LoadLocal, context.InstanceSlot.Value);
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
                    EmitIntConstant(field.Index);
                    var expressionStart = _code.Count;
                    _expectedGuardedOwner = context.TypeName;
                    var actualType = ParseExpectedExpression(field.Type, field.ClassName);
                    actualType = AdaptByteLiteral(member, field.Type, actualType, expressionStart);
                    RequireAssignable(member, field.Type, actualType, field.ClassName, _lastExpressionClassName);
                    Expect(TokenKind.Semicolon);
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.ObjectFieldSet);
                    if (_thisWithSlots.Contains(context.InstanceSlot.Value)) MarkClassFieldInitialized(field.Name);
                    return true;
                }

                if (_typeWithScopes.Count > 0 &&
                    Current.Kind == TokenKind.Identifier &&
                    Peek(1).Kind == TokenKind.Semicolon &&
                    !TryResolveLocal(Current.Lexeme, out _) &&
                    TryResolveEnumWithMember(Current.Lexeme, out var statementEnum, out _))
                {
                    RecordMember(statementEnum, Advance());
                    Advance();
                    return true;
                }

                if (_typeWithScopes.Count > 0 &&
                    Check(TokenKind.Dot) &&
                    Peek(1).Kind == TokenKind.Identifier &&
                    Peek(2).Kind == TokenKind.Semicolon &&
                    TryResolveTypeWithMember(Peek(1).Lexeme, out var literalType) &&
                    literalType.InstanceSlot == null && _enumMembers.ContainsKey(literalType.TypeName))
                {
                    Advance();
                    RecordMember(literalType.TypeName, Advance());
                    Advance();
                    return true;
                }

                if (_typeWithScopes.Count > 0 &&
                    Check(TokenKind.Dot) &&
                    Peek(1).Kind == TokenKind.Identifier &&
                    Peek(2).Kind == TokenKind.LParen)
                {
                    Advance(); // .
                    var member = Expect(TokenKind.Identifier);
                    if (!TryResolveTypeWithMember(member.Lexeme, out var targetType))
                        throw Error(member, $"Unknown type-based with member '{member.Lexeme}'.");
                    if (targetType.InstanceSlot is int structSlot && _structs.TryGetValue(targetType.TypeName, out var structInfo))
                    {
                        ParseStructWithMethodStatement(structInfo, structSlot, member);
                        return true;
                    }
                    if (targetType.InstanceSlot is int interfaceSlot && _interfaces.TryGetValue(targetType.TypeName, out var interfaceInfo))
                    {
                        ParseInstanceMethodCallStatement(new LocalInfo(interfaceSlot, ExprType.Object, interfaceInfo.Name),
                            interfaceInfo.Name, interfaceInfo.Methods.FirstOrDefault(x => x.Name == member.Lexeme), member);
                        return true;
                    }
                    if (!_classes.TryGetValue(targetType.TypeName, out var classInfo))
                        throw Error(member, $"Enum member '{targetType.TypeName}.{member.Lexeme}' cannot be called.");
                    if (targetType.InstanceSlot is int slot)
                        ParseInstanceMethodCallStatement(new LocalInfo(slot, ExprType.Object, targetType.TypeName),
                            classInfo.Name, FindMethod(classInfo.Name, member.Lexeme), member);
                    else if (classInfo.SynchronousStaticMethods.FirstOrDefault(x => x.Name == member.Lexeme) is { } staticMethod)
                    {
                        RecordMember(classInfo.Name, member);
                        var staticResult = ParseResolvedFunctionCall(member, staticMethod.Function, requireValue: false, isInstanceSelfCall: false);
                        if (staticResult != ExprType.Void)
                            throw Error(member, "Ignoring a non-void static method result is not supported.");
                        Expect(TokenKind.Semicolon);
                    }
                    else
                        ParseStaticMethodCallStatement(classInfo, member);
                    return true;
                }


                if (Current.Lexeme == "GC" && Peek(1).Kind == TokenKind.Dot)
                {
                    ParseGcStaticMemberStatement();
                    return true;
                }


                if (IsNamedBoxStaticCall())
                {
                    var box = Current;
                    ParseNamedBoxStaticCall();
                    throw Error(box, $"Ignoring the result of {box.Lexeme}.Parse is not supported.");
                }


                if (Peek(1).Kind == TokenKind.LParen &&
                    HostIntrinsicCatalog.TryGet(Current.Lexeme, out var hostStatement) &&
                    hostStatement.ReturnType == AloeHostValueType.Void)
                {
                    ParseHostIntrinsic(hostStatement, requireValue: false);
                    Expect(TokenKind.Semicolon);
                    return true;
                }


                if (IsStaticFieldAssignment())
                {
                    ParseStaticFieldAssignment();
                    return true;
                }

                if (IsStaticPropertyAssignment())
                {
                    ParseStaticPropertyAssignment();
                    return true;
                }

                if (IsLogStatement())
                {
                    ParseLogStatement();
                    return true;
                }

                if (IsErrorReportingStatement())
                {
                    ParseErrorReportingStatement();
                    return true;
                }

                if (IsExitStatement())
                {
                    ParseExitStatement();
                    return true;
                }


                if (Current.Lexeme == "tick" && Peek(1).Kind == TokenKind.LParen)
                {
                    ParseTickIntrinsic();
                    return true;
                }


                if (Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.Pipe)
                {
                    ParsePipelineStatement();
                    return true;
                }


                if (Current.Kind == TokenKind.Identifier &&
                    Peek(1).Kind == TokenKind.Dot &&
                    Peek(2).Kind == TokenKind.Identifier &&
                    Peek(3).Kind == TokenKind.LParen &&
                    TryResolveLocal(Current.Lexeme, out var memberTarget) &&
                    IsPipeTypeName(memberTarget.ClassName))
                {
                    ParsePipeMemberStatement();
                    return true;
                }


                if (Current.Kind == TokenKind.Identifier &&
                    Peek(1).Kind == TokenKind.Dot &&
                    Peek(2).Kind == TokenKind.Identifier &&
                    Peek(3).Kind == TokenKind.LParen)
                {
                    if (TryResolveLocal(Current.Lexeme, out var structMethodTarget) &&
                        structMethodTarget.Type == ExprType.Struct && structMethodTarget.ClassName is string structTypeName)
                    {
                        var targetToken = Advance();
                        Emit(EnumOpcode.LoadLocal, structMethodTarget.Slot);
                        Expect(TokenKind.Dot);
                        var methodName = Expect(TokenKind.Identifier);
                        var methodType = ParseStructMethodCall(_structs[structTypeName], methodName, requireValue: false);
                        if (methodType != ExprType.Void)
                            throw Error(targetToken, "Ignoring a non-void struct method result is not supported.");
                        Expect(TokenKind.Semicolon);
                        return true;
                    }
                    if (TryResolveLocal(Current.Lexeme, out var mapTarget) && IsMapType(mapTarget.ClassName))
                    {
                        ParseMapMutationStatement(mapTarget);
                        return true;
                    }
                    if (TryResolveLocal(Current.Lexeme, out var listTarget) &&
                        listTarget.Type == ExprType.Object &&
                        (listTarget.ClassName?.EndsWith("()", StringComparison.Ordinal) == true || listTarget.ClassName?.EndsWith("{}", StringComparison.Ordinal) == true))
                    {
                        ParseListMutationStatement(listTarget);
                        return true;
                    }
                    if (!TryResolveLocal(Current.Lexeme, out _) && _classes.TryGetValue(Current.Lexeme, out _))
                    {
                        ParseClassStaticMethodCallStatement();
                        return true;
                    }
                    ParseInstanceMethodCallStatement();
                    return true;
                }


                if (Current.Kind == TokenKind.Identifier &&
                    Peek(1).Kind == TokenKind.LParen)
                {
                    ParseFunctionCallStatement();
                    return true;
                }


                if (Current.Kind == TokenKind.Identifier &&
                    Peek(1).Kind == TokenKind.Assign)
                {
                    ParseAssignment();
                    return true;
                }


                throw Error(
                    Current,
                    $"Unsupported statement '{Current.Lexeme}' in the current compiler subset.");
            }


            private bool ParseTypeWith()
            {
                Advance(); // with
                Expect(TokenKind.LParen);
                var contexts = new List<WithContext>();
                while (true)
                {
                    var targetsThis = Current.Lexeme == "this" && IsWithTargetDelimiter(1);
                    contexts.Add(ParseWithTarget());
                    if (targetsThis && contexts[^1].InstanceSlot is int thisSlot)
                        _thisWithSlots.Add(thisSlot);
                    if (!Check(TokenKind.Comma))
                        break;
                    Advance();
                }
                Expect(TokenKind.RParen);
                Expect(TokenKind.LBrace);

                EnterScope();
                _typeWithScopes.Push(contexts);
                var canFallThrough = ParseStatementBlockContents("with block");

                _typeWithScopes.Pop();
                ExitScope();
                Expect(TokenKind.RBrace);
                return canFallThrough;
            }

            private bool IsWithTargetDelimiter(int offset)
                => Peek(offset).Kind is TokenKind.RParen or TokenKind.Comma;

            private bool IsWithMemberAssignment()
            {
                if (!Check(TokenKind.Dot) || Peek(1).Kind != TokenKind.Identifier)
                    return false;
                var offset = 1;
                while (Peek(offset).Kind == TokenKind.Identifier)
                {
                    offset++;
                    if (Peek(offset).Kind != TokenKind.Dot)
                        break;
                    offset++;
                }
                return Peek(offset).Kind == TokenKind.Assign;
            }

            private WithContext ParseWithTarget()
            {
                var typeToken = Current;
                WithContext context;
                if (Check(TokenKind.Identifier) && IsWithTargetDelimiter(1) &&
                    (_enumMembers.ContainsKey(typeToken.Lexeme) || _classes.ContainsKey(typeToken.Lexeme) || _structs.ContainsKey(typeToken.Lexeme)))
                {
                    Advance();
                    if (TryResolveLocal(typeToken.Lexeme, out _))
                        throw Error(typeToken, $"Ambiguous with target '{typeToken.Lexeme}': both a type and a local value are in scope.");
                    context = new WithContext(typeToken.Lexeme);
                }
                else if (Check(TokenKind.Identifier) && IsWithTargetDelimiter(1) &&
                         TryResolveLocal(typeToken.Lexeme, out var structLocal) && structLocal.Type == ExprType.Struct &&
                         structLocal.ClassName != null && _structs.ContainsKey(structLocal.ClassName))
                {
                    Advance();
                    context = new WithContext(structLocal.ClassName, structLocal.Slot);
                }
                else
                {
                    ExprType type;
                    string? className;
                    if (Current.Lexeme == "this" && IsWithTargetDelimiter(1))
                    {
                        Advance();
                        className = _currentFunction?.IsStaticMethod == false ? _currentFunction.DeclaringClass : null;
                        if (className == null)
                            throw Error(typeToken, "'this' requires class instance code.");
                        Emit(EnumOpcode.LoadLocal, 0);
                        type = ExprType.Object;
                    }
                    else
                    {
                        type = ParseExpression();
                        className = _lastExpressionClassName;
                    }
                    if (type != ExprType.Object || className == null ||
                        (!IsClassOrInterface(className) && !TryGetNamedBoxType(className, out _)))
                        throw Error(typeToken, "Instance with requires a statically known class, interface, trait or named box instance.");
                    var slot = _nextLocalSlot++;
                    if (_forWasm) DeclareWasmTemp(slot, ExprType.Object, className); // decision 0106
                    Emit(EnumOpcode.StoreLocal, slot);
                    context = new WithContext(className, slot);
                }
                return context;
            }


            private void ParseVarDeclaration()
            {
                Advance(); // var
                var name = Expect(TokenKind.Identifier);
                if (Check(TokenKind.Colon))
                {
                    Advance();
                    var referenceType = ParseTypeName(out var referenceName);
                    if (referenceType != ExprType.Object || IsPipeTypeName(referenceName))
                        throw Error(name, "Uninitialized typed var declarations support heap references only.");
                    Expect(TokenKind.Semicolon);
                    var reference = DeclareLocal(name, referenceType, referenceName);
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceInvalid);
                    Emit(EnumOpcode.StoreLocal, reference.Slot);
                    return;
                }
                Expect(TokenKind.Assign);
                var type = ParseExpression();
                var className = _lastExpressionClassName;
                Expect(TokenKind.Semicolon);


                var local = DeclareLocal(name, type, className);
                Emit(EnumOpcode.StoreLocal, local.Slot);
            }


            private void ParseLetDeclaration(bool immutable = false)
            {
                Advance(); // let / const
                var name = Expect(TokenKind.Identifier);
                Expect(TokenKind.Colon);
                var declaredType = ParseTypeName(out var declaredClassName);
                if (immutable && declaredType is not (ExprType.Int or ExprType.Bool or ExprType.Byte or
                    ExprType.Char or ExprType.Float or ExprType.Decimal or ExprType.String))
                    throw Error(name, "const supports local scalar types only.");
                Expect(TokenKind.Assign);
                var expressionStart = _code.Count;
                var actualType = ParseExpectedExpression(declaredType, declaredClassName);
                actualType = AdaptByteLiteral(name, declaredType, actualType, expressionStart);
                var actualClassName = _lastExpressionClassName;
                RequireAssignable(name, declaredType, actualType, declaredClassName, actualClassName);
                Expect(TokenKind.Semicolon);


                var local = DeclareLocal(name, declaredType, declaredClassName);
                if (immutable) _immutableLocalSlots.Add(local.Slot);
                Emit(EnumOpcode.StoreLocal, local.Slot);
            }


            private void ParseAssignment()
            {
                var name = Expect(TokenKind.Identifier);
                var local = _declaredLocals[ResolveLocal(name).Slot];
                RequireMutableLocal(name, local);
                RequireNotLockedTarget(name, local.Slot);
                Expect(TokenKind.Assign);
                var expressionStart = _code.Count;
                var actualType = ParseExpectedExpression(local.Type, local.ClassName);
                actualType = AdaptByteLiteral(name, local.Type, actualType, expressionStart);
                var actualClassName = _lastExpressionClassName;
                RequireAssignable(name, local.Type, actualType, local.ClassName, actualClassName);
                Expect(TokenKind.Semicolon);
                Emit(EnumOpcode.StoreLocal, local.Slot);
                ForgetInterfaceNarrowing(local.Slot);
            }


            private void ParseThisFieldAssignment()
            {
                var thisToken = Advance(); // this
                var function = _currentFunction;
                if (function?.DeclaringClass == null || function.IsStaticMethod)
                    throw Error(thisToken, "'this' is only available in class instance code.");

                Expect(TokenKind.Dot);
                var fieldToken = Expect(TokenKind.Identifier);
                var field = ResolveField(function.DeclaringClass, fieldToken);
                RequireWritableField(fieldToken, field, throughThis: true);
                RequireGuardedWrite(fieldToken, field, 0);
                Expect(TokenKind.Assign);

                Emit(EnumOpcode.LoadLocal, 0);
                EmitIntConstant(field.Index);
                var expressionStart = _code.Count;
                _expectedGuardedOwner = function.DeclaringClass;
                var actualType = ParseExpectedExpression(field.Type, field.ClassName);
                actualType = AdaptByteLiteral(fieldToken, field.Type, actualType, expressionStart);
                var actualClassName = _lastExpressionClassName;
                RequireAssignable(fieldToken, field.Type, actualType, field.ClassName, actualClassName);
                Expect(TokenKind.Semicolon);
                Emit(EnumOpcode.Syscall, (int)(_classes[function.DeclaringClass].IsTask ? EnumSyscall.TaskFieldSet : EnumSyscall.ObjectFieldSet));
                MarkClassFieldInitialized(field.Name);
            }


            private FieldSignature ResolveField(string className, AloeToken fieldToken)
            {
                RecordMember(className, fieldToken);
                if (_currentFunction?.DeclaringTrait is string trait)
                    throw Error(fieldToken, $"Trait '{trait}' methods cannot access class fields; call a required method instead.");
                if (!_classes.TryGetValue(className, out var classInfo))
                    throw Error(fieldToken, $"Unknown class '{className}'.");
                var field = classInfo.Fields.FirstOrDefault(x => x.Name == fieldToken.Lexeme)
                            ?? FindField(classInfo.BaseClassName, fieldToken.Lexeme);
                return field ?? throw Error(fieldToken, $"Unknown field '{fieldToken.Lexeme}' in class '{className}'.");
            }

            private FieldSignature? FindField(string? className, string memberName)
                => className != null && _classes.TryGetValue(className, out var classInfo)
                    ? classInfo.Fields.FirstOrDefault(x => x.Name == memberName) ?? FindField(classInfo.BaseClassName, memberName)
                    : null;

            private PropertySignature? FindProperty(string? className, string memberName)
                => className != null && _classes.TryGetValue(className, out var classInfo)
                    ? classInfo.Properties.FirstOrDefault(x => x.Name == memberName) ?? FindProperty(classInfo.BaseClassName, memberName)
                    : null;

            private MethodSignature? FindMethod(string? className, string memberName)
                => className != null && _classes.TryGetValue(className, out var classInfo)
                    ? classInfo.Methods.FirstOrDefault(x => x.Name == memberName) ?? FindMethod(classInfo.BaseClassName, memberName)
                    : null;

            private static bool HasMatchingMethodSignature(
                FunctionSignature inherited,
                IReadOnlyList<ParameterSignature> parameters,
                ExprType returnType,
                string? returnClassName)
                => inherited.ReturnType == returnType && inherited.ReturnClassName == returnClassName &&
                   inherited.Parameters.Count == parameters.Count &&
                   inherited.Parameters.Zip(parameters).All(pair =>
                       pair.First.Type == pair.Second.Type && pair.First.ClassName == pair.Second.ClassName);

            private int GetFieldCount(string? className)
                => className != null && _classes.TryGetValue(className, out var classInfo)
                    ? classInfo.Fields.Count + GetFieldCount(classInfo.BaseClassName)
                    : 0;

            private IReadOnlyList<ClassSignature> GetBaseClassesRootFirst(ClassSignature classInfo)
            {
                var bases = new List<ClassSignature>();
                var baseName = classInfo.BaseClassName;
                while (baseName != null && _classes.TryGetValue(baseName, out var baseClass))
                {
                    bases.Add(baseClass);
                    baseName = baseClass.BaseClassName;
                }
                bases.Reverse();
                return bases;
            }

            private void EmitBaseConstructors(ClassSignature classInfo, int objectSlot, AloeToken allocationToken)
            {
                foreach (var baseClass in GetBaseClassesRootFirst(classInfo))
                {
                    EmitClassFieldInitializers(baseClass, objectSlot);
                    if (baseClass.Constructor == null)
                        continue;
                    if (baseClass.Constructor.Parameters.Count != 0)
                        throw Error(allocationToken, $"Base constructor '{baseClass.Name}.construct' requires arguments; explicit base-constructor calls are not supported yet.");
                    Emit(EnumOpcode.LoadLocal, objectSlot);
                    Emit(EnumOpcode.Call, baseClass.Constructor.Index);
                }
            }

            private bool IsClassAssignable(string? actualClassName, string expectedClassName)
            {
                if (actualClassName != null && _interfaces.ContainsKey(actualClassName))
                    return IsInterfaceAssignable(actualClassName, expectedClassName);
                while (actualClassName != null && _classes.TryGetValue(actualClassName, out var classInfo))
                {
                    if (string.Equals(actualClassName, expectedClassName, StringComparison.Ordinal))
                        return true;
                    if (classInfo.Interfaces.Any(name => IsInterfaceAssignable(name, expectedClassName)))
                        return true;
                    actualClassName = classInfo.BaseClassName;
                }
                return false;
            }


            private bool ParseIf()
            {
                Advance(); // if
                Expect(TokenKind.LParen);

                var conditionStart = _position;

                var conditionWrites = new HashSet<int>();
                _interfaceWriteScopes.Push(conditionWrites);
                var conditionType = ParseExpectedExpression(ExprType.Bool);
                _interfaceWriteScopes.Pop();
                if (conditionType != ExprType.Bool)
                    throw Error(Previous, "if condition must be bool.");

                var conditionEnd = _position;
                var conditionOutcomes = EvaluateGuaranteedZeroDivisionConditionExpression(conditionStart, conditionEnd);
                var conditionCanBeTrue = (conditionOutcomes & ConditionEvaluation.True) != 0;
                var conditionCanBeFalse = (conditionOutcomes & ConditionEvaluation.False) != 0;
                Expect(TokenKind.RParen);
                var constructorEntry = !TracksConstructorFields ? null : CaptureConstructorInitialization();

                var interfaceEntry = CaptureInterfaceFlowState();
                var interfaceNarrowings = GetConditionInterfaceNarrowings(conditionStart, conditionEnd, conditionWrites);
                foreach (var narrowing in interfaceNarrowings)
                    narrowing.Scope[narrowing.Name] = narrowing.Narrowed;

                Emit(EnumOpcode.If);
                _controlDepth++;
                var enclosingReachability = _interfaceFlowReachable;
                var enclosingWriteReachability = _interfaceWriteReachable;
                var thenReachable = enclosingReachability && conditionCanBeTrue;
                _interfaceFlowReachable = thenReachable;
                _interfaceWriteReachable = enclosingWriteReachability && conditionCanBeTrue;
                var thenCanFallThrough = ParseBlock();
                _interfaceFlowReachable = enclosingReachability;
                _interfaceWriteReachable = enclosingWriteReachability;
                var thenContinuationState = CaptureInterfaceFlowState();
                RestoreConditionInterfaceNarrowings(interfaceNarrowings);
                var thenInterfaceState = CaptureInterfaceFlowState();
                var thenInitialization = constructorEntry == null ? null : CaptureConstructorInitialization();

                if (Current.Lexeme != "else")
                {
                    var thenCanContinue = thenReachable && thenCanFallThrough;
                    var implicitElseCanContinue = enclosingReachability && conditionCanBeFalse;
                    MergeInterfaceFlowState(interfaceEntry, thenInterfaceState,
                        thenCanContinue, interfaceEntry, implicitElseCanContinue);
                    if (!thenCanContinue && implicitElseCanContinue)
                        foreach (var narrowing in GetConditionInterfaceNarrowings(conditionStart, conditionEnd, conditionWrites, whenTrue: false))
                            narrowing.Scope[narrowing.Name] = narrowing.Narrowed;
                    Emit(EnumOpcode.End);
                    _controlDepth--;
                    if (constructorEntry != null && thenInitialization != null)
                        MergeConstructorInitialization(thenInitialization, constructorEntry,
                            thenCanContinue, implicitElseCanContinue);
                    return thenCanContinue || implicitElseCanContinue;
                }

                Emit(EnumOpcode.Else);
                Advance(); // else

                RestoreInterfaceFlowState(interfaceEntry);
                if (constructorEntry != null) RestoreConstructorInitialization(constructorEntry);
                var elseNarrowings = GetConditionInterfaceNarrowings(conditionStart, conditionEnd, conditionWrites, whenTrue: false);
                foreach (var narrowing in elseNarrowings)
                    narrowing.Scope[narrowing.Name] = narrowing.Narrowed;
                var elseReachable = enclosingReachability && conditionCanBeFalse;
                _interfaceFlowReachable = elseReachable;
                _interfaceWriteReachable = enclosingWriteReachability && conditionCanBeFalse;
                var elseCanFallThrough = Current.Lexeme == "if"
                    ? ParseIf()
                    : ParseBlock();
                _interfaceFlowReachable = enclosingReachability;
                _interfaceWriteReachable = enclosingWriteReachability;
                var elseContinuationState = CaptureInterfaceFlowState();
                RestoreConditionInterfaceNarrowings(elseNarrowings);
                var thenCanContinueWithElse = thenReachable && thenCanFallThrough;
                var elseCanContinueWithElse = elseReachable && elseCanFallThrough;
                MergeInterfaceFlowState(interfaceEntry, thenInterfaceState, thenCanContinueWithElse,
                    CaptureInterfaceFlowState(), elseCanContinueWithElse);
                if (thenCanContinueWithElse != elseCanContinueWithElse)
                    RestoreInterfaceFlowState(thenCanContinueWithElse ? thenContinuationState : elseContinuationState);
                else if (thenCanContinueWithElse)
                    JoinInterfaceFlowStates(new[] { thenContinuationState, elseContinuationState });
                var elseInitialization = constructorEntry == null ? null : CaptureConstructorInitialization();

                Emit(EnumOpcode.End);
                _controlDepth--;
                if (constructorEntry != null && thenInitialization != null && elseInitialization != null)
                    MergeConstructorBranch(thenInitialization, thenCanContinueWithElse,
                        elseInitialization, elseCanContinueWithElse);
                return thenCanContinueWithElse || elseCanContinueWithElse;
            }

            private bool ParseTryCatchCore()
            {
                Advance(); // try
                Emit(EnumOpcode.Block);
                _controlDepth++;
                var tryInstruction = EmitPlaceholder(EnumOpcode.TryBegin);
                var interfaceEntry = CaptureInterfaceFlowState();
                var constructorEntry = !TracksConstructorFields ? null : CaptureConstructorInitialization();
                var tryBodyOpen = _position;
                var tryBodyClose = FindInterfaceFlowGroupEnd(tryBodyOpen, TokenKind.LBrace, TokenKind.RBrace);
                var tryMayThrow = !CanProveTryRangeHasNoExceptionalEdges(tryBodyOpen + 1, tryBodyClose - 1);
                var possibleArithmeticExceptions = GetPossibleArithmeticExceptions(
                    tryBodyOpen + 1, tryBodyClose - 1);
                var enclosingFlowReachability = _interfaceFlowReachable;
                var enclosingWriteReachability = _interfaceWriteReachable;
                var tryWrites = new HashSet<int>();
                _interfaceWriteScopes.Push(tryWrites);
                var tryCanFallThrough = ParseBlock();
                _interfaceWriteScopes.Pop();
                var tryInterfaceState = CaptureInterfaceFlowState();
                var tryConstructorState = constructorEntry == null ? null : CaptureConstructorInitialization();
                Emit(EnumOpcode.TryEnd);

                if (Current.Lexeme != "catch")
                    throw Error(Current, "The synchronous exception subset requires a catch block after try.");
                var tryExitBranch = EmitPlaceholder(EnumOpcode.Br);
                var catchDescriptors = new List<(int Target, int TypeOperand)>();
                var catchExitBranches = new List<int>();
                var continuingCatchStates = new List<Dictionary<int, LocalInfo>>();
                var continuingConstructorStates = new List<HashSet<string>>();
                var handledExceptionTypes = new List<Type>();
                var handledDeclaredTypes = new HashSet<string>(StringComparer.Ordinal);
                var catchesCanFallThrough = false;
                var catchAllSeen = false;

                while (Current.Lexeme == "catch")
                {
                    var catchToken = Advance();
                    if (catchAllSeen)
                        throw Error(catchToken, "A catch-all clause must be the final catch clause.");

                    AloeToken? catchBinding = null;
                    var exceptionTypeOperand = 0;
                    var exceptionType = typeof(Exception);
                    ExceptionTypeInfo? declaredCatch = null;
                    if (Check(TokenKind.LParen))
                    {
                        Advance();
                        var typeToken = Expect(TokenKind.Identifier);
                        var typeName = typeToken.Lexeme;
                        if (Check(TokenKind.RParen) && IsCatchBindingName(typeName))
                        {
                            // catch (e) is catch (e: Exception) (decision 0119)
                            catchBinding = typeToken;
                            typeName = "Exception";
                        }
                        else if (Check(TokenKind.Colon))
                        {
                            catchBinding = typeToken;
                            Advance();
                            typeToken = Expect(TokenKind.Identifier);
                            typeName = typeToken.Lexeme;
                        }
                        if (catchBinding?.Lexeme == "this") throw Error(catchBinding, "Catch binding cannot be named this.");
                        if (TryGetDeclaredExceptionCatch(typeName, out var declared))
                        {
                            declaredCatch = declared;
                            AloeExceptionTypes.TryResolve(declared.BuiltinRoot, out exceptionType);
                        }
                        else if (!AloeExceptionTypes.TryResolve(typeName, out exceptionType))
                            throw Error(typeToken, $"Unknown or unsupported exception type '{typeName}'." + (catchBinding != null ? "" :
                                " A name that starts with an uppercase letter or names a type is read as a type; to name the caught exception, write catch (e) or catch (e: Exception)."));
                        if (Check(TokenKind.RParen)) Advance();
                        else throw Error(Current, "Expected ')' after exception type.");
                        exceptionTypeOperand = AddConstant(AloeValue.FromString(
                            declaredCatch == null ? typeName : "exception:" + typeName)) + 1;
                    }
                    else
                    {
                        catchAllSeen = true;
                    }

                    // A declared exception can only come from throw, which the arithmetic analysis reports as unknown.
                    var catchIsReachable = declaredCatch != null
                        ? tryMayThrow && possibleArithmeticExceptions == null &&
                          !handledExceptionTypes.Any(handled => handled.IsAssignableFrom(exceptionType)) &&
                          !handledDeclaredTypes.Overlaps(declaredCatch.Chain)
                        : tryMayThrow &&
                        (possibleArithmeticExceptions == null || possibleArithmeticExceptions.Any(possible =>
                            exceptionType.IsAssignableFrom(possible) &&
                            !handledExceptionTypes.Any(handled => handled.IsAssignableFrom(possible)))) &&
                        !IsCatchTypeShadowed(exceptionType, handledExceptionTypes);
                    var rethrowContext = GetArithmeticRethrowContext(exceptionType,
                        possibleArithmeticExceptions, handledExceptionTypes);
                    if (declaredCatch != null) handledDeclaredTypes.Add(declaredCatch.Name);
                    else handledExceptionTypes.Add(exceptionType);
                    var catchStart = _code.Count;
                    _interfaceFlowReachable = enclosingFlowReachability && catchIsReachable;
                    _interfaceWriteReachable = enclosingWriteReachability && catchIsReachable;
                    RestoreInterfaceFlowState(interfaceEntry);
                    if (constructorEntry != null) RestoreConstructorInitialization(constructorEntry);
                    foreach (var slot in tryWrites)
                    {
                        var entryType = interfaceEntry.GetValueOrDefault(slot);
                        var isSafeInterfaceWrite = entryType is { Type: ExprType.Object, ClassName: not null } &&
                            _interfaces.ContainsKey(entryType.ClassName) && tryBodyClose > tryBodyOpen &&
                            AreTryBlockWritesAssignableToInterface(slot, entryType.ClassName,
                                tryBodyOpen + 1, tryBodyClose - 1);
                        if (!isSafeInterfaceWrite) ForgetInterfaceNarrowing(slot);
                    }
                    _catchDepth++;
                    _arithmeticRethrowContexts.Push(rethrowContext);
                    bool catchCanFallThrough;
                    try
                    {
                        catchCanFallThrough = ParseBlock(() =>
                        {
                            if (catchBinding is not { } binding) return;
                            var local = DeclareLocal(binding, ExprType.Struct, declaredCatch?.Name ?? "ExceptionInfo");
                            if (declaredCatch != null) EmitCaughtExceptionValue(declaredCatch.Name);
                            else Emit(EnumOpcode.Syscall, (int)EnumSyscall.CaughtExceptionInfo);
                            Emit(EnumOpcode.StoreLocal, local.Slot);
                        });
                    }
                    finally
                    {
                        _arithmeticRethrowContexts.Pop();
                        _catchDepth--;
                    }
                    var catchInterfaceState = CaptureInterfaceFlowState();
                    _interfaceFlowReachable = enclosingFlowReachability;
                    _interfaceWriteReachable = enclosingWriteReachability;
                    catchDescriptors.Add((catchStart, exceptionTypeOperand));
                    Emit(EnumOpcode.CatchEnd);
                    catchExitBranches.Add(EmitPlaceholder(EnumOpcode.Br));
                    if (catchIsReachable && catchCanFallThrough)
                    {
                        catchesCanFallThrough = true;
                        continuingCatchStates.Add(catchInterfaceState);
                        if (constructorEntry != null)
                            continuingConstructorStates.Add(CaptureConstructorInitialization());
                    }
                }

                if (catchDescriptors.Count == 0)
                    throw Error(Current, "The synchronous exception subset requires a catch block after try.");

                var catchTableStart = _code.Count;
                foreach (var descriptor in catchDescriptors)
                    _code.Add(new Instruction(EnumOpcode.TryCatch, descriptor.Target, descriptor.TypeOperand));
                _code[tryInstruction] = new Instruction(EnumOpcode.TryBegin, catchTableStart, 0);
                _code[tryExitBranch] = new Instruction(EnumOpcode.Br, 0);
                foreach (var branch in catchExitBranches)
                    _code[branch] = new Instruction(EnumOpcode.Br, 0);

                var continuingStates = new List<Dictionary<int, LocalInfo>>();
                if (tryCanFallThrough) continuingStates.Add(tryInterfaceState);
                continuingStates.AddRange(continuingCatchStates);
                if (tryConstructorState != null && tryCanFallThrough)
                    continuingConstructorStates.Add(tryConstructorState);
                if (constructorEntry != null)
                {
                    if (continuingConstructorStates.Count == 0)
                        RestoreConstructorInitialization(constructorEntry);
                    else
                    {
                        var initialized = new HashSet<string>(continuingConstructorStates[0], StringComparer.Ordinal);
                        foreach (var state in continuingConstructorStates.Skip(1)) initialized.IntersectWith(state);
                        RestoreConstructorInitialization(initialized);
                    }
                }
                RestoreInterfaceFlowState(interfaceEntry);
                if (continuingStates.Count > 0)
                {
                    if (continuingStates.Count == 1)
                        RestoreInterfaceFlowState(continuingStates[0]);
                    else
                        JoinInterfaceFlowStates(continuingStates);
                }
                Emit(EnumOpcode.End);
                _controlDepth--;

                return tryCanFallThrough || catchesCanFallThrough;
            }


            private void ParseForeach()
            {
                var preLoopInterfaceState = CaptureInterfaceFlowState();
                var headerEnd = FindInterfaceFlowGroupEnd(_position + 1, TokenKind.LParen, TokenKind.RParen);
                var bodyEnd = headerEnd < 0 ? -1 : FindInterfaceFlowGroupEnd(headerEnd, TokenKind.LBrace, TokenKind.RBrace);
                var preserveFirstIterationFacts = headerEnd > 0 && bodyEnd > headerEnd &&
                    !ContainsFinally(headerEnd, bodyEnd) && CanProveLoopBodyHasNoBackEdge(headerEnd, bodyEnd);
                var interfaceEntry = CaptureLoopInterfaceFlowState();
                if (preserveFirstIterationFacts)
                    RestoreInterfaceFlowState(preLoopInterfaceState);
                var breaks = new List<Dictionary<int, LocalInfo>>();
                _foreachInterfaceFlows.Push((_loops.Count + 1, breaks));
                Dictionary<int, LocalInfo> sourceInterfaceState;
                try
                {
                    sourceInterfaceState = ParseForeachCore();
                }
                finally
                {
                    _foreachInterfaceFlows.Pop();
                }
                var exhaustionState = preserveFirstIterationFacts ? sourceInterfaceState : interfaceEntry;
                RestoreInterfaceFlowState(exhaustionState);
                if (breaks.Count > 0)
                {
                    // Exhaustion (including zero iterations) and breaks are distinct exits.
                    breaks.Add(exhaustionState);
                    JoinInterfaceFlowStates(breaks);
                }
            }

            private Dictionary<int, LocalInfo> ParseForeachCore()
            {
                var constructorEntry = !TracksConstructorFields ? null : CaptureConstructorInitialization();
                Advance(); // foreach
                Expect(TokenKind.LParen);
                var itemName = Expect(TokenKind.Identifier);
                AloeToken? valueItemName = null;
                if (Check(TokenKind.Comma))
                {
                    Advance();
                    valueItemName = Expect(TokenKind.Identifier);
                }
                ExpectLexeme("in");
                if (!Check(TokenKind.Identifier) || Peek(1).Kind != TokenKind.RParen ||
                    !TryResolveLocal(Current.Lexeme, out var pipeSource) || !TryGetPipeElementType(pipeSource.ClassName, out _))
                {
                    var sourceToken = Current;
                    var sourceType = ParseExpression();
                    var arrayName = _lastExpressionClassName;
                    var sourceInterfaceState = CaptureInterfaceFlowState();
                    if (sourceType == ExprType.Object && IsMapType(arrayName) &&
                        TryGetMapTypes(arrayName, out var mapKeyType, out var mapKeyName, out var mapValueType, out var mapValueName))
                    {
                        ParseMapForeach(itemName, valueItemName, arrayName!, mapKeyType, mapKeyName, mapValueType, mapValueName);
                        RestoreConstructorLoopEntry(constructorEntry);
                        return sourceInterfaceState;
                    }
                    if (valueItemName != null)
                        throw Error(valueItemName, "Key/value foreach requires a Map source.");
                    if (sourceType != ExprType.Object || !TryGetArrayElementType(arrayName, out var arrayElementType))
                        throw Error(sourceToken, "foreach requires a supported array expression or a pipe<T> local.");
                    ParseArrayForeach(itemName, arrayName!, arrayElementType);
                    RestoreConstructorLoopEntry(constructorEntry);
                    return sourceInterfaceState;
                }
                var sourceName = Expect(TokenKind.Identifier);
                var source = ResolveLocal(sourceName);
                if (!TryGetPipeElementType(source.ClassName, out var elementType))
                    throw Error(sourceName, $"foreach source '{sourceName.Lexeme}' must be pipe<T>.");
                Expect(TokenKind.RParen);

                var pipeSourceInterfaceState = CaptureInterfaceFlowState();

                Emit(EnumOpcode.Block);
                _controlDepth++;
                var blockLevel = _controlDepth;

                Emit(EnumOpcode.Loop);
                _controlDepth++;
                var loopLevel = _controlDepth;

                Expect(TokenKind.LBrace);
                EnterScope();
                var itemLocal = DeclareLocal(itemName, elementType, GetPipeElementClassName(source.ClassName));
                var hasValueSlot = _nextLocalSlot++;
                _localTypes[hasValueSlot] = ExprType.Bool; // typed for direct WASM (decision 0093)

                Emit(EnumOpcode.LoadLocal, source.Slot);
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.PipeTryRead);
                Emit(EnumOpcode.StoreLocal, hasValueSlot);
                Emit(EnumOpcode.StoreLocal, itemLocal.Slot);
                Emit(EnumOpcode.LoadLocal, hasValueSlot);
                EmitBoolConstant(false);
                Emit(EnumOpcode.CmpEq);
                Emit(EnumOpcode.BrIf, _controlDepth - blockLevel);

                var loop = new LoopContext(blockLevel, loopLevel, _catchDepth);
                _loops.Push(loop);
                ParseStatementBlockContents("foreach");
                _loops.Pop();
                Expect(TokenKind.RBrace);
                ExitScope();

                Emit(EnumOpcode.Br, _controlDepth - loopLevel);
                Emit(EnumOpcode.End); // LOOP
                _controlDepth--;
                Emit(EnumOpcode.End); // BLOCK
                _controlDepth--;
                RestoreConstructorLoopEntry(constructorEntry);
                return pipeSourceInterfaceState;
            }


            private void ParsePipelineStatement()
            {
                var sourceToken = Expect(TokenKind.Identifier);
                var source = ResolveLocal(sourceToken);
                if (!IsPipeTypeName(source.ClassName))
                    throw Error(sourceToken, $"Pipeline source '{sourceToken.Lexeme}' must be pipe<T>.");

                var filters = new List<FilterSignature>();
                while (Check(TokenKind.Pipe))
                {
                    Advance(); // |
                    if (Check(TokenKind.Colon))
                    {
                        Advance(); // pipeline-only shorthand marker
                        if (Current.Lexeme == "switch" && Peek(1).Kind == TokenKind.LParen)
                        {
                            // Decision 0056: switch stage.
                            filters.Add(ParseSwitchStage(filters.Count == 0 ? source.ClassName! : filters[^1].OutputPipeType));
                            continue;
                        }
                        if (Current.Lexeme is "while" or "map" && Peek(1).Kind == TokenKind.LParen)
                        {
                            // Decision 0077: while / map stages.
                            var stageInput = filters.Count == 0 ? source.ClassName! : filters[^1].OutputPipeType;
                            filters.Add(Current.Lexeme == "while" ? ParseWhileStage(stageInput) : ParseMapStage(stageInput));
                            continue;
                        }
                        if (Check(TokenKind.LParen))
                        {
                            // Decision 0055: conditional stage.
                            filters.Add(ParseConditionalStage(filters.Count == 0 ? source.ClassName! : filters[^1].OutputPipeType));
                            continue;
                        }
                        var filterName = Expect(TokenKind.Identifier);
                        if (!_filterByName.TryGetValue(filterName.Lexeme, out var shorthandFilter))
                            throw Error(filterName, $"Unknown user-defined filter '{filterName.Lexeme}'.");
                        if (Check(TokenKind.Colon))
                        {
                            Advance();
                            if (shorthandFilter.FunctionIndex == -34)
                            {
                                var typeToken = Expect(TokenKind.Identifier);
                                if (!_structs.TryGetValue(typeToken.Lexeme, out var structSignature))
                                    throw Error(typeToken, $"json requires a declared struct type, found '{typeToken.Lexeme}'.");
                                if (structSignature.Fields.Any(field => field.Type is not (ExprType.Int or ExprType.Bool or ExprType.String)))
                                    throw Error(typeToken, "json structs may contain only int, bool, and string fields.");
                                shorthandFilter = shorthandFilter with
                                {
                                    OutputPipeType = $"pipe<{structSignature.Name}>",
                                    StringArgument = System.Text.Json.JsonSerializer.Serialize(new
                                    {
                                        typeName = structSignature.Name,
                                        fields = structSignature.Fields.Select(field => new
                                        {
                                            name = field.Name,
                                            type = field.Type switch
                                            {
                                                ExprType.Int => "int",
                                                ExprType.Bool => "bool",
                                                ExprType.String => "string",
                                                _ => throw new InvalidOperationException("Unsupported JSON struct field type.")
                                            }
                                        })
                                    })
                                };
                            }
                            else if (shorthandFilter.FunctionIndex is -7 or -8 or -9 or -10 or -30)
                            {
                                var argument = Expect(TokenKind.StringLiteral);
                                shorthandFilter = shorthandFilter with { StringArgument = ParseString(argument) };
                            }
                            else if (shorthandFilter.FunctionIndex == -32 && Check(TokenKind.Identifier) &&
                                string.Equals(Current.Lexeme, "desc", StringComparison.Ordinal))
                            {
                                // Decision 0054: "sort: desc" sorts scalar elements in descending order.
                                Advance();
                                shorthandFilter = shorthandFilter with { StringArgument = "desc" };
                            }
                            else if (shorthandFilter.FunctionIndex == -32)
                            {
                                var pipelineType = filters.Count == 0 ? source.ClassName : filters[^1].OutputPipeType;
                                var elementName = GetPipeElementClassName(pipelineType);
                                if (elementName == null || !_structs.TryGetValue(elementName, out var structSignature))
                                    throw Error(filterName, "Keyed sort requires a pipe of a declared struct type.");
                                Expect(TokenKind.Dot);
                                var keyToken = Expect(TokenKind.Identifier);
                                RecordMember(elementName, keyToken);
                                var fieldIndex = structSignature.Fields.FindIndex(field => field.Name == keyToken.Lexeme);
                                if (fieldIndex < 0)
                                    throw Error(keyToken, $"Struct '{elementName}' has no field '{keyToken.Lexeme}'.");
                                var keyField = structSignature.Fields[fieldIndex];
                                if (keyField.Type is not (ExprType.Int or ExprType.Byte or ExprType.Bool or ExprType.String or
                                    ExprType.Char or ExprType.Float or ExprType.Decimal))
                                    throw Error(keyToken, $"Sort key '{elementName}.{keyToken.Lexeme}' must have type int, byte, bool, string, char, float or decimal.");
                                if (Check(TokenKind.Dot))
                                    throw Error(Current, "Keyed sort accepts only one direct field name.");
                                var keyDescending = false;
                                if (Check(TokenKind.Identifier) && string.Equals(Current.Lexeme, "desc", StringComparison.Ordinal))
                                {
                                    Advance();
                                    keyDescending = true;
                                }
                                var keySchema = new Dictionary<string, object>
                                {
                                    ["typeName"] = elementName,
                                    ["fieldName"] = keyField.Name,
                                    ["fieldIndex"] = fieldIndex
                                };
                                if (keyField.Type == ExprType.String) keySchema["fieldType"] = "string";
                                if (keyField.Type == ExprType.Byte) keySchema["fieldType"] = "byte";
                                if (keyField.Type == ExprType.Bool) keySchema["fieldType"] = "bool";
                                if (keyField.Type == ExprType.Char) keySchema["fieldType"] = "char";
                                if (keyField.Type == ExprType.Float) keySchema["fieldType"] = "float";
                                if (keyField.Type == ExprType.Decimal) keySchema["fieldType"] = "decimal";
                                if (keyDescending) keySchema["descending"] = true;
                                shorthandFilter = shorthandFilter with
                                {
                                    FunctionIndex = -35,
                                    InputPipeType = pipelineType!,
                                    OutputPipeType = pipelineType!,
                                    StringArgument = System.Text.Json.JsonSerializer.Serialize(keySchema)
                                };
                            }
                            else if (shorthandFilter.FunctionIndex is -49 or -50)
                            {
                                var keyToken = Current;
                                if (keyToken.Kind != TokenKind.Identifier || !TryResolveLocal(keyToken.Lexeme, out var keyLocal) ||
                                    keyLocal.Type != ExprType.Object || keyLocal.ClassName != "byte[]")
                                    throw Error(keyToken, $"Filter '{shorthandFilter.Name}' requires a byte[] variable as its key (|: {shorthandFilter.Name}: key).");
                                Advance();
                                shorthandFilter = shorthandFilter with { KeySlot = keyLocal.Slot };
                            }
                            else
                                throw Error(filterName, $"Filter '{shorthandFilter.Name}' does not accept an argument.");
                        }
                        else if (shorthandFilter.FunctionIndex is -7 or -8 or -9 or -10 or -30 or -34)
                        {
                            throw Error(filterName, $"Filter '{shorthandFilter.Name}' requires a string argument.");
                        }
                        else if (shorthandFilter.FunctionIndex is -49 or -50)
                        {
                            throw Error(filterName, $"Filter '{shorthandFilter.Name}' requires a byte[] variable as its key (|: {shorthandFilter.Name}: key).");
                        }
                        filters.Add(shorthandFilter);
                        continue;
                    }
                    if (string.Equals(Current.Lexeme, "filter", StringComparison.Ordinal))
                    {
                        Advance();
                        Expect(TokenKind.LParen);
                        var filterName = Expect(TokenKind.Identifier);
                        Expect(TokenKind.RParen);
                        if (!_filterByName.TryGetValue(filterName.Lexeme, out var filter))
                            throw Error(filterName, $"Unknown filter '{filterName.Lexeme}'.");
                        filters.Add(filter);
                        continue;
                    }

                    var destinationToken = Expect(TokenKind.Identifier);
                    var destination = ResolveLocal(destinationToken);
                    if (!IsPipeTypeName(destination.ClassName))
                        throw Error(destinationToken, $"Pipeline destination '{destinationToken.Lexeme}' must be pipe<T>.");
                    Expect(TokenKind.Semicolon);
                    if (filters.Count == 0)
                        throw Error(destinationToken, "Pipeline currently requires at least one filter stage.");

                    var currentType = source.ClassName!;
                    var currentSlot = source.Slot;
                    for (var i = 0; i < filters.Count; i++)
                    {
                        var filter = filters[i];
                        if (filter.FunctionIndex == -32 && TryGetPipeElementType(currentType, out var sortElementType) &&
                            (filter.StringArgument == "desc" || sortElementType is ExprType.Decimal or ExprType.Char or ExprType.Float))
                        {
                            // Decision 0054: decimal/char/float element sorts and every descending scalar sort
                            // use the argument-carrying index -43; existing ascending int/string/byte/bool
                            // sorts keep their original indices and bytecode.
                            var sortElement = currentType[5..^1];
                            if (sortElement is not ("int" or "string" or "byte" or "bool" or "decimal" or "char" or "float"))
                                throw Error(sourceToken, $"Filter 'sort' does not support {currentType}.");
                            filter = filter with
                            {
                                FunctionIndex = -43,
                                InputPipeType = currentType,
                                OutputPipeType = currentType,
                                StringArgument = System.Text.Json.JsonSerializer.Serialize(new
                                {
                                    element = sortElement,
                                    descending = filter.StringArgument == "desc"
                                })
                            };
                        }
                        if (filter.FunctionIndex == -32 && currentType == "pipe<string>")
                            filter = filter with
                            {
                                FunctionIndex = -36,
                                InputPipeType = "pipe<string>",
                                OutputPipeType = "pipe<string>"
                            };
                        if (filter.FunctionIndex == -32 && currentType == "pipe<byte>")
                            filter = filter with
                            {
                                FunctionIndex = -38,
                                InputPipeType = "pipe<byte>",
                                OutputPipeType = "pipe<byte>"
                            };
                        if (filter.FunctionIndex == -32 && currentType == "pipe<bool>")
                            filter = filter with
                            {
                                FunctionIndex = -40,
                                InputPipeType = "pipe<bool>",
                                OutputPipeType = "pipe<bool>"
                            };
                        if (filter.FunctionIndex == -33 && currentType == "pipe<string>")
                            filter = filter with
                            {
                                FunctionIndex = -37,
                                InputPipeType = "pipe<string>",
                                OutputPipeType = "pipe<string>"
                            };
                        if (filter.FunctionIndex == -33 && currentType == "pipe<byte>")
                            filter = filter with
                            {
                                FunctionIndex = -39,
                                InputPipeType = "pipe<byte>",
                                OutputPipeType = "pipe<byte>"
                            };
                        if (filter.FunctionIndex == -33 && currentType == "pipe<bool>")
                            filter = filter with
                            {
                                FunctionIndex = -41,
                                InputPipeType = "pipe<bool>",
                                OutputPipeType = "pipe<bool>"
                            };
                        // Decision 0068: a user filter with in pipe<T> accepts pipe<Result<T>>; failures bypass its bound.
                        var unwrap = filter.FunctionIndex >= 0 && filter.Function != null && IsResultPipeName(currentType) &&
                            string.Equals(filter.InputPipeType, "pipe<" + currentType[12..^2] + ">", StringComparison.Ordinal);
                        if (unwrap && !IsResultPipeName(filter.OutputPipeType))
                            throw Error(sourceToken, $"Filter '{filter.Name}' receives {currentType}; its out must be pipe<Result<U>> so failures can pass through.");
                        if (!unwrap && !string.Equals(currentType, filter.InputPipeType, StringComparison.Ordinal))
                            throw Error(sourceToken, $"Filter '{filter.Name}' expects {filter.InputPipeType}, found {currentType}.");

                        int outputSlot;
                        if (i == filters.Count - 1)
                        {
                            if (!string.Equals(destination.ClassName, filter.OutputPipeType, StringComparison.Ordinal))
                                throw Error(destinationToken, $"Pipeline destination expects {filter.OutputPipeType}, found {destination.ClassName}.");
                            outputSlot = destination.Slot;
                        }
                        else
                        {
                            outputSlot = _nextLocalSlot++;
                            _localTypes[outputSlot] = ExprType.Object; // typed for direct WASM (decision 0093)
                            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(filter.OutputPipeType)));
                            EmitIntConstant(-1); // unbounded intermediate pipe
                            Emit(EnumOpcode.Syscall, (int)EnumSyscall.PipeCreate);
                            Emit(EnumOpcode.StoreLocal, outputSlot);
                        }

                        if (filter.FunctionIndex >= 0 && filter.Function != null && (unwrap || IsResultPipeName(filter.OutputPipeType)))
                            EmitResultFilterBinding(filter, currentSlot, outputSlot, i + 1, unwrap);
                        else
                        {
                            Emit(EnumOpcode.LoadLocal, currentSlot);
                            Emit(EnumOpcode.LoadLocal, outputSlot);
                            if (filter.FunctionIndex is -7 or -8 or -9 or -10 or -30 or -34 or -35 or -43 or -44 or -51 or -52)
                                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(filter.StringArgument!)));
                            if (filter.FunctionIndex is -49 or -50)
                                Emit(EnumOpcode.LoadLocal, filter.KeySlot ?? throw Error(sourceToken,
                                    $"Filter '{filter.Name}' requires a byte[] variable as its key (|: {filter.Name}: key)."));
                            EmitIntConstant(filter.FunctionIndex);
                            Emit(EnumOpcode.Syscall, (int)EnumSyscall.PipeBindFilter);
                        }
                        currentSlot = outputSlot;
                        currentType = filter.OutputPipeType;
                    }
                    return;
                }

                throw Error(Current, "Pipeline must end with '| destination;'.");
            }

            private void ParsePipeMemberStatement()
            {
                var targetToken = Expect(TokenKind.Identifier);
                var target = ResolveLocal(targetToken);
                if (!TryGetPipeElementType(target.ClassName, out var elementType))
                    throw Error(targetToken, $"'{targetToken.Lexeme}' is not pipe<T>.");

                Expect(TokenKind.Dot);
                var member = Expect(TokenKind.Identifier);
                Expect(TokenKind.LParen);
                Emit(EnumOpcode.LoadLocal, target.Slot);
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);

                if (string.Equals(member.Lexeme, "write", StringComparison.Ordinal) && IsResultPipeName(target.ClassName))
                {
                    ParseResultPipeWrite(member, target.ClassName![5..^1]);
                    Expect(TokenKind.RParen);
                    Expect(TokenKind.Semicolon);
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.PipeWrite);
                    return;
                }

                if (string.Equals(member.Lexeme, "write", StringComparison.Ordinal))
                {
                    var actualType = ParseExpression();
                    if (actualType != elementType || elementType == ExprType.Object &&
                        _lastExpressionClassName != GetPipeElementClassName(target.ClassName))
                        throw Error(member, $"pipe<{FormatType(elementType)}>.write expects {FormatType(elementType)}, found {FormatType(actualType)}.");
                    Expect(TokenKind.RParen);
                    Expect(TokenKind.Semicolon);
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.PipeWrite);
                    return;
                }

                if (string.Equals(member.Lexeme, "close", StringComparison.Ordinal))
                {
                    if (!Check(TokenKind.RParen))
                        throw Error(Current, "pipe.close() does not accept arguments.");
                    Expect(TokenKind.RParen);
                    Expect(TokenKind.Semicolon);
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.PipeClose);
                    return;
                }

                throw Error(member, $"Unknown pipe member '{member.Lexeme}'. Expected write or close.");
            }


            private bool ParseWhile()
            {
                var preLoopInterfaceState = CaptureInterfaceFlowState();
                var loopHeaderEnd = FindInterfaceFlowGroupEnd(_position + 1, TokenKind.LParen, TokenKind.RParen);
                var loopBodyEnd = loopHeaderEnd < 0 ? -1 : FindInterfaceFlowGroupEnd(loopHeaderEnd, TokenKind.LBrace, TokenKind.RBrace);
                var preserveFirstIterationFacts = loopHeaderEnd > 0 && loopBodyEnd > loopHeaderEnd &&
                    !ContainsFinally(loopHeaderEnd, loopBodyEnd) && CanProveLoopBodyHasNoBackEdge(loopHeaderEnd, loopBodyEnd);
                var interfaceEntry = CaptureLoopInterfaceFlowState();
                if (preserveFirstIterationFacts)
                    RestoreInterfaceFlowState(preLoopInterfaceState);
                var constructorEntry = !TracksConstructorFields ? null : CaptureConstructorInitialization();
                Advance(); // while
                Expect(TokenKind.LParen);
                var conditionStart = _position;

                // while (cond) body
                //   => BLOCK; LOOP; cond; false == cond; BR_IF break; body; BR continue; END; END
                Emit(EnumOpcode.Block);
                _controlDepth++;
                var blockLevel = _controlDepth;

                Emit(EnumOpcode.Loop);
                _controlDepth++;
                var loopLevel = _controlDepth;

                // Separate header consumers from body writes so the zero-iteration edge can
                // replay only the condition's observed effects.
                var conditionWrites = new HashSet<int>();
                _interfaceWriteScopes.Push(conditionWrites);
                var conditionType = ParseExpectedExpression(ExprType.Bool);
                _interfaceWriteScopes.Pop();
                if (conditionType != ExprType.Bool)
                    throw Error(Previous, "while condition must be bool.");

                var conditionEnd = _position;
                var conditionOutcomes = EvaluateGuaranteedZeroDivisionConditionExpression(conditionStart, conditionEnd);
                var conditionCanBeTrue = (conditionOutcomes & ConditionEvaluation.True) != 0;
                var conditionCanBeFalse = (conditionOutcomes & ConditionEvaluation.False) != 0;
                Expect(TokenKind.RParen);
                var conditionEvaluationState = CaptureLoopConditionEvaluationState(preLoopInterfaceState,
                    CaptureInterfaceFlowState(), conditionWrites);
                var interfaceNarrowings = GetConditionInterfaceNarrowings(conditionStart, conditionEnd, conditionWrites);

                // BR_IF branches on true. Invert the while condition using bool equality.
                EmitBoolConstant(false);
                Emit(EnumOpcode.CmpEq);
                Emit(EnumOpcode.BrIf, _controlDepth - blockLevel);

                var loop = new LoopContext(blockLevel, loopLevel, _catchDepth);
                _loops.Push(loop);
                foreach (var narrowing in interfaceNarrowings)
                    narrowing.Scope[narrowing.Name] = narrowing.Narrowed;
                var enclosingReachability = _interfaceFlowReachable;
                var enclosingWriteReachability = _interfaceWriteReachable;
                _interfaceFlowReachable = enclosingReachability && conditionCanBeTrue;
                _interfaceWriteReachable = enclosingWriteReachability && conditionCanBeTrue;
                var bodyCanFallThrough = ParseBlock();
                var hasLoopBackEdge = conditionCanBeTrue && (bodyCanFallThrough || loop.HasReachableContinue);
                var hasReachableBreak = loop.BreakInterfaceStates.Count > 0;
                _interfaceFlowReachable = enclosingReachability;
                _interfaceWriteReachable = enclosingWriteReachability;
                RestoreInterfaceFlowState(interfaceEntry);
                _loops.Pop();

                Emit(EnumOpcode.Br, _controlDepth - loopLevel);

                Emit(EnumOpcode.End); // LOOP
                _controlDepth--;
                Emit(EnumOpcode.End); // BLOCK
                _controlDepth--;
                var exitStates = new List<Dictionary<int, LocalInfo>>();
                if (conditionCanBeFalse)
                {
                    // If every entered path exits the loop immediately, the false-condition
                    // edge is only the zero-iteration path and must retain its original facts.
                    RestoreInterfaceFlowState(hasLoopBackEdge ? interfaceEntry : conditionEvaluationState);
                    foreach (var narrowing in GetConditionInterfaceNarrowings(conditionStart, conditionEnd, conditionWrites, whenTrue: false))
                        narrowing.Scope[narrowing.Name] = narrowing.Narrowed;
                    exitStates.Add(CaptureInterfaceFlowState());
                }
                exitStates.AddRange(loop.BreakInterfaceStates);
                RestoreInterfaceFlowState(interfaceEntry);
                if (exitStates.Count == 1)
                    RestoreInterfaceFlowState(exitStates[0]);
                else if (exitStates.Count > 1)
                    JoinInterfaceFlowStates(exitStates);
                RestoreConstructorLoopEntry(constructorEntry);
                return conditionCanBeFalse || hasReachableBreak;
            }


            private void ParseBreak()
            {
                var token = Advance(); // break
                if (_loops.Count == 0)
                    throw Error(token, "break can be used only inside while.");

                Expect(TokenKind.Semicolon);
                var loop = _loops.Peek();
                ValidateFinallyLoopTransfer(token);
                if (_interfaceFlowReachable)
                {
                    var state = CaptureInterfaceFlowState();
                    if (FindExitedFinally(FinallyTransferKind.Break, loop) != null)
                        foreach (var slot in state.Keys.ToArray()) state[slot] = _declaredLocals[slot];
                    loop.BreakInterfaceStates.Add(state);
                    if (_foreachInterfaceFlows.TryPeek(out var foreachFlow) && foreachFlow.LoopDepth == _loops.Count)
                        foreachFlow.BreakStates.Add(state);
                }
                EmitFinallyTransfer(FinallyTransferKind.Break, loop);
            }


            private void ParseContinue()
            {
                var token = Advance(); // continue
                if (_loops.Count == 0)
                    throw Error(token, "continue can be used only inside while.");

                Expect(TokenKind.Semicolon);
                var loop = _loops.Peek();
                ValidateFinallyLoopTransfer(token);
                if (_interfaceFlowReachable)
                    loop.HasReachableContinue = true;
                EmitFinallyTransfer(FinallyTransferKind.Continue, loop);
            }


            private bool ParseBlock(Action? initializeScope = null)
            {
                Expect(TokenKind.LBrace);
                EnterScope();
                initializeScope?.Invoke();
                var canFallThrough = ParseStatementBlockContents("block");
                ExitScope();
                Expect(TokenKind.RBrace);
                return canFallThrough;
            }

            private bool ParseStatementBlockContents(string context)
            {
                var canFallThrough = true;
                var enclosingReachability = _interfaceFlowReachable;
                var enclosingWriteReachability = _interfaceWriteReachable;
                while (!Check(TokenKind.RBrace))
                {
                    if (Check(TokenKind.EndOfFile))
                        throw Error(Current, $"Unexpected end of file in {context}.");

                    _interfaceFlowReachable = enclosingReachability && canFallThrough;
                    _interfaceWriteReachable = enclosingWriteReachability && canFallThrough;
                    var statementCanFallThrough = ParseStatement();
                    _interfaceFlowReachable = enclosingReachability;
                    _interfaceWriteReachable = enclosingWriteReachability;
                    if (canFallThrough)
                        canFallThrough = statementCanFallThrough;
                }
                return canFallThrough;
            }


            private void ParsePrint()
            {
                Advance(); // print
                Expect(TokenKind.LParen);
                var type = ParseExpression();
                var className = _lastExpressionClassName;
                Expect(TokenKind.RParen);
                Expect(TokenKind.Semicolon);
                EmitPrint(type, className);
            }


            private ExprType ParseHostIntrinsic(AloeHostIntrinsic intrinsic, bool requireValue)
            {
                var name = Advance();
                if (!string.Equals(name.Lexeme, intrinsic.Name, StringComparison.Ordinal))
                    throw Error(name, $"Expected host intrinsic '{intrinsic.Name}'.");

                if (requireValue && intrinsic.ReturnType == AloeHostValueType.Void)
                    throw Error(name, $"Void host intrinsic '{intrinsic.Name}' cannot be used as a value.");

                Expect(TokenKind.LParen);
                for (var i = 0; i < intrinsic.ParameterTypes.Count; i++)
                {
                    if (i > 0)
                        Expect(TokenKind.Comma);
                    if (Check(TokenKind.RParen))
                        throw Error(Current, $"Host intrinsic '{intrinsic.Name}' expects {intrinsic.ParameterTypes.Count} argument(s).");

                    var expectedType = MapHostType(intrinsic.ParameterTypes[i]);
                    var actualType = ParseExpectedExpression(expectedType);
                    if (actualType != expectedType)
                    {
                        throw Error(
                            Previous,
                            $"Host intrinsic '{intrinsic.Name}' argument {i + 1} expects {FormatType(expectedType)}, found {FormatType(actualType)}.");
                    }
                }

                if (!Check(TokenKind.RParen))
                    throw Error(Current, $"Host intrinsic '{intrinsic.Name}' received too many arguments.");
                Expect(TokenKind.RParen);
                Emit(EnumOpcode.Syscall, (int)intrinsic.Syscall);
                _lastExpressionClassName = null;
                return MapHostType(intrinsic.ReturnType);
            }

            private static ExprType MapHostType(AloeHostValueType type)
                => type switch
                {
                    AloeHostValueType.Int => ExprType.Int,
                    AloeHostValueType.String => ExprType.String,
                    AloeHostValueType.Bool => ExprType.Bool,
                    AloeHostValueType.Void => ExprType.Void,
                    _ => throw new AloeCompileException($"Unsupported host intrinsic value type '{type}'.")
                };


            private void ParseTickIntrinsic()
            {
                var tickToken = Advance(); // tick
                if (_currentFunction?.IsMain != true)
                    throw Error(tickToken, "tick() is only callable from main.");
                RequireNoHeldLock(tickToken, "tick()");

                Expect(TokenKind.LParen);
                if (!Check(TokenKind.RParen))
                    throw Error(Current, "tick() does not accept arguments.");
                Expect(TokenKind.RParen);
                Expect(TokenKind.Semicolon);
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.Tick);
            }


            private void ParseGcStaticMemberStatement()
            {
                var gcToken = Advance(); // GC
                if (_currentFunction?.IsMain != true)
                    throw Error(gcToken, "GC runtime controls are only available from main.");

                Expect(TokenKind.Dot);
                var member = Current;
                if (member.Kind != TokenKind.Identifier && member.Kind != TokenKind.Keyword)
                    throw Error(member, "Expected GC member name.");
                Advance();

                if (string.Equals(member.Lexeme, "debug", StringComparison.Ordinal))
                {
                    Expect(TokenKind.Assign);
                    var valueType = ParseExpression();
                    if (valueType != ExprType.Bool)
                        throw Error(member, "GC.debug must be assigned a bool value.");
                    Expect(TokenKind.Semicolon);
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.GCSetDebug);
                    return;
                }

                Expect(TokenKind.LParen);
                Expect(TokenKind.RParen);
                Expect(TokenKind.Semicolon);

                switch (member.Lexeme)
                {
                    case "require":
                        Emit(EnumOpcode.Syscall, (int)EnumSyscall.GCRequire);
                        break;
                    case "finish":
                        Emit(EnumOpcode.Syscall, (int)EnumSyscall.GCFinish);
                        break;
                    default:
                        throw Error(member, $"Unknown GC member '{member.Lexeme}'. Expected debug, require, or finish.");
                }
            }


            private ExprType ParseGcStaticPropertyRead()
            {
                var gcToken = Advance(); // GC
                if (_currentFunction?.IsMain != true)
                    throw Error(gcToken, "GC runtime controls are only available from main.");

                Expect(TokenKind.Dot);
                var member = Current;
                if (member.Kind != TokenKind.Identifier && member.Kind != TokenKind.Keyword)
                    throw Error(member, "Expected GC static property name.");
                Advance();

                if (!string.Equals(member.Lexeme, "debug", StringComparison.Ordinal))
                    throw Error(member, $"Unknown readable GC static property '{member.Lexeme}'.");

                Emit(EnumOpcode.Syscall, (int)EnumSyscall.GCGetDebug);
                _lastExpressionClassName = null;
                return ExprType.Bool;
            }


            private void ParseReturn()
            {
                var function = _currentFunction
                    ?? throw new AloeCompileException("return outside function.");


                var returnToken = Advance(); // return
                if (_finallyBodies.Count > 0)
                    throw Error(returnToken, "Outward return from a finally body is unsupported in this subset.");


                if (function.ReturnType == ExprType.Void)
                {
                    if (!Check(TokenKind.Semicolon))
                        throw Error(Current, $"Void function '{function.Name}' must use 'return;'.");
                }
                else
                {
                    var expressionStart = _code.Count;
                    var type = ParseExpectedExpression(function.ReturnType, function.ReturnClassName);
                    type = AdaptByteLiteral(returnToken, function.ReturnType, type, expressionStart);
                    var className = _lastExpressionClassName;
                    RequireAssignable(returnToken, function.ReturnType, type, function.ReturnClassName, className);
                }


                Expect(TokenKind.Semicolon);
                EmitFinallyTransfer(FinallyTransferKind.Return, null);
            }


            private ExprType ParseExpression()
            {
                _lastExpressionClassName = null;
                var type = ParseLogicalOr();
                while (Check(TokenKind.PipeGreater))
                    type = ParsePipeForward(type);
                return type;
            }


            private ExprType ParseLogicalOr()
            {
                var expressionStart = _position;
                var type = ParseLogicalAnd();

                while (Current.Lexeme == "or")
                {
                    var rightIsUnreachable = TryEvaluateBooleanConstant(expressionStart, _position,
                        out var leftConstant) && leftConstant;
                    var op = Advance();
                    type = EmitOperatorUnbox(op, type, _lastExpressionClassName, ExprType.Bool);
                    RequireBool(op, type);

                    // Result-less IF blocks preserve short-circuiting through a hidden local.
                    var tempSlot = _nextLocalSlot++;
                    _localTypes.Add(tempSlot, ExprType.Bool);
                    Emit(EnumOpcode.If);
                    _controlDepth++;

                    EmitBoolConstant(true);
                    Emit(EnumOpcode.StoreLocal, tempSlot);

                    Emit(EnumOpcode.Else);
                    var rightEntry = rightIsUnreachable ? CaptureInterfaceFlowState() : null;
                    var enclosingWriteReachability = _interfaceWriteReachable;
                    _interfaceWriteReachable = enclosingWriteReachability && !rightIsUnreachable;
                    var right = ParseLogicalAnd();
                    right = EmitOperatorUnbox(op, right, _lastExpressionClassName, ExprType.Bool);
                    RequireBool(op, right);
                    _interfaceWriteReachable = enclosingWriteReachability;
                    if (rightEntry != null) RestoreInterfaceFlowState(rightEntry);
                    Emit(EnumOpcode.StoreLocal, tempSlot);

                    Emit(EnumOpcode.End);
                    _controlDepth--;
                    Emit(EnumOpcode.LoadLocal, tempSlot);
                    type = ExprType.Bool;
                    _lastExpressionClassName = null;
                }

                return type;
            }


            private ExprType ParseLogicalAnd()
            {
                var expressionStart = _position;
                var type = ParseBitwiseOr();

                while (Current.Lexeme == "and")
                {
                    var rightIsUnreachable = TryEvaluateBooleanConstant(expressionStart, _position,
                        out var leftConstant) && !leftConstant;
                    var op = Advance();
                    type = EmitOperatorUnbox(op, type, _lastExpressionClassName, ExprType.Bool);
                    RequireBool(op, type);

                    var tempSlot = _nextLocalSlot++;
                    _localTypes.Add(tempSlot, ExprType.Bool);
                    Emit(EnumOpcode.If);
                    _controlDepth++;

                    var rightEntry = rightIsUnreachable ? CaptureInterfaceFlowState() : null;
                    var enclosingWriteReachability = _interfaceWriteReachable;
                    _interfaceWriteReachable = enclosingWriteReachability && !rightIsUnreachable;
                    var right = ParseBitwiseOr();
                    right = EmitOperatorUnbox(op, right, _lastExpressionClassName, ExprType.Bool);
                    RequireBool(op, right);
                    _interfaceWriteReachable = enclosingWriteReachability;
                    if (rightEntry != null) RestoreInterfaceFlowState(rightEntry);
                    Emit(EnumOpcode.StoreLocal, tempSlot);

                    Emit(EnumOpcode.Else);
                    EmitBoolConstant(false);
                    Emit(EnumOpcode.StoreLocal, tempSlot);

                    Emit(EnumOpcode.End);
                    _controlDepth--;
                    Emit(EnumOpcode.LoadLocal, tempSlot);
                    type = ExprType.Bool;
                    _lastExpressionClassName = null;
                }

                return type;
            }


            private ExprType ParseBitwiseOr() => ParseBitwise(0);

            private ExprType ParseBitwise(int level)
            {
                if (level == 3)
                    return ParseComparison();
                var kind = level switch { 0 => TokenKind.Pipe, 1 => TokenKind.Caret, _ => TokenKind.Ampersand };
                var type = ParseBitwise(level + 1);
                var enumName = _lastExpressionClassName;
                while (Check(kind))
                {
                    var op = Advance();
                    var rightStart = _code.Count;
                    var right = ParseBitwise(level + 1);
                    UnboxOperatorOperands(op, ref type, enumName, ref right, _lastExpressionClassName, rightStart, ExprType.Int);
                    var intOperands = type == ExprType.Int && right == ExprType.Int;
                    var enumOperands = type == ExprType.Enum && right == ExprType.Enum && enumName != null &&
                        _bitfieldEnums.Contains(enumName) && enumName == _lastExpressionClassName;
                    if (!intOperands && !enumOperands)
                        throw Error(op, "Bitwise operations require two int values or values of the same bitfield enum type.");
                    Emit(kind switch { TokenKind.Pipe => EnumOpcode.BitOr, TokenKind.Caret => EnumOpcode.BitXor, _ => EnumOpcode.BitAnd });
                    _lastExpressionClassName = type == ExprType.Enum ? enumName : null;
                }
                return type;
            }

            private ExprType ParseShift()
            {
                var type = ParseAdditive();
                var enumName = _lastExpressionClassName;
                while (Check(TokenKind.ShiftLeft) || Check(TokenKind.ShiftRight))
                {
                    var op = Advance();
                    var rightStart = _code.Count;
                    var countType = ParseAdditive();
                    UnboxOperatorOperands(op, ref type, enumName, ref countType, _lastExpressionClassName, rightStart, ExprType.Int);
                    var validLeft = type == ExprType.Int ||
                        (type == ExprType.Enum && enumName != null && _bitfieldEnums.Contains(enumName));
                    if (!validLeft || countType != ExprType.Int)
                        throw Error(op, "Shift operations require an int or bitfield enum value and an int count.");
                    Emit(op.Kind == TokenKind.ShiftLeft ? EnumOpcode.BitShiftLeft : EnumOpcode.BitShiftRight);
                    _lastExpressionClassName = type == ExprType.Enum ? enumName : null;
                }
                return type;
            }

            private ExprType ParseComparison()
            {
                if (Current.Lexeme == "invalid") return ParseInvalidReferenceComparison();
                var leftType = ParseShift();
                var leftClassName = _lastExpressionClassName;

                if (Current.Lexeme == "is")
                    return ParseReferenceTypeTest(leftType, leftClassName);


                if (!IsComparison(Current.Kind))
                    return leftType;


                var op = Advance();
                if (Current.Lexeme == "invalid")
                {
                    if (op.Kind is not (TokenKind.EqualEqual or TokenKind.BangEqual) || leftType != ExprType.Object || IsPipeTypeName(leftClassName))
                        throw Error(Current, "invalid is allowed only in heap-reference ==/!= validity checks.");
                    Advance();
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceInvalid);
                    Emit(op.Kind == TokenKind.EqualEqual ? EnumOpcode.CmpEq : EnumOpcode.CmpNe);
                    _lastExpressionClassName = null;
                    return ExprType.Bool;
                }
                var rightStart = _code.Count;
                var rightType = ParseShift();
                var rightClassName = _lastExpressionClassName;

                if (leftType != ExprType.Object || rightType != ExprType.Object ||
                    op.Kind is not (TokenKind.EqualEqual or TokenKind.BangEqual))
                    UnboxOperatorOperands(op, ref leftType, leftClassName, ref rightType, rightClassName, rightStart);

                if (leftType == ExprType.Struct || rightType == ExprType.Struct)
                    return EmitStructComparison(op, leftType, leftClassName, rightType, rightClassName);
                if (IsFunctionTypeName(leftClassName) || IsFunctionTypeName(rightClassName))
                    throw Error(op, "Function values cannot be compared; only == invalid and != invalid are allowed (decision 0094).");


                switch (op.Kind)
                {
                    case TokenKind.EqualEqual:
                    case TokenKind.BangEqual:
                        if (leftType != rightType && !IsNumericType(leftType, rightType))
                            throw Error(
                                op,
                                $"Cannot compare {leftType} and {rightType} with '{op.Lexeme}'.");
                        if (leftType == ExprType.Enum &&
                            !string.Equals(leftClassName, rightClassName, StringComparison.Ordinal))
                            throw Error(op, "Different enum types cannot be compared.");
                        Emit(
                            op.Kind == TokenKind.EqualEqual
                                ? EnumOpcode.CmpEq
                                : EnumOpcode.CmpNe);
                        break;


                    case TokenKind.Less:
                    case TokenKind.LessEqual:
                    case TokenKind.Greater:
                    case TokenKind.GreaterEqual:
                        if (leftType != ExprType.Char || rightType != ExprType.Char)
                            RequireNumericBinary(op, leftType, rightType);
                        Emit(op.Kind switch
                        {
                            TokenKind.Less => EnumOpcode.CmpLt,
                            TokenKind.LessEqual => EnumOpcode.CmpLe,
                            TokenKind.Greater => EnumOpcode.CmpGt,
                            TokenKind.GreaterEqual => EnumOpcode.CmpGe,
                            _ => throw Error(op, "Unsupported comparison operator.")
                        });
                        break;


                    default:
                        throw Error(op, "Unsupported comparison operator.");
                }


                _lastExpressionClassName = null;
                return ExprType.Bool;
            }


            private ExprType ParseAdditive()
            {
                var type = ParseMultiplicative();
                var leftName = _lastExpressionClassName;


                while (Check(TokenKind.Plus) || Check(TokenKind.Minus))
                {
                    var op = Advance();
                    var rightStart = _code.Count;
                    var right = ParseMultiplicative();
                    if (op.Kind == TokenKind.Plus && type == ExprType.String && right == ExprType.String)
                    {
                        // Decision 0077: string + string concatenates; no implicit conversion of other types.
                        Emit(EnumOpcode.Add);
                        leftName = null;
                        _lastExpressionClassName = null;
                        continue;
                    }
                    if (op.Kind == TokenKind.Plus && (type == ExprType.String || right == ExprType.String))
                        throw Error(op, "Operator '+' concatenates only two string operands; other types are not converted implicitly.");
                    UnboxOperatorOperands(op, ref type, leftName, ref right, _lastExpressionClassName, rightStart);
                    RequireNumericBinary(op, type, right);


                    Emit(
                        op.Kind == TokenKind.Plus
                            ? EnumOpcode.Add
                            : EnumOpcode.Sub);


                    type = PromoteNumericType(type, right);
                    leftName = null;
                    _lastExpressionClassName = null;
                }


                return type;
            }


            private ExprType ParseMultiplicative()
            {
                var type = ParseCast();
                var leftName = _lastExpressionClassName;


                while (
                    Check(TokenKind.Star) ||
                    Check(TokenKind.Slash) ||
                    Check(TokenKind.Percent))
                {
                    var op = Advance();
                    var rightStart = _code.Count;
                    var right = ParseCast();
                    UnboxOperatorOperands(op, ref type, leftName, ref right, _lastExpressionClassName, rightStart);
                    RequireNumericBinary(op, type, right);


                    Emit(op.Kind switch
                    {
                        TokenKind.Star => EnumOpcode.Mul,
                        TokenKind.Slash => EnumOpcode.Div,
                        TokenKind.Percent => EnumOpcode.Mod,
                        _ => throw Error(op, "Unsupported multiplicative operator.")
                    });


                    type = PromoteNumericType(type, right);
                    leftName = null;
                    _lastExpressionClassName = null;
                }


                return type;
            }


            private ExprType ParseUnary()
            {
                if (Current.Lexeme == "unbox") return ParseConsumingUnbox();
                if (Check(TokenKind.Minus) || Check(TokenKind.Plus)) return ParseSign();
                if (Check(TokenKind.Tilde))
                {
                    var op = Advance();
                    var type = ParseUnary();
                    var name = _lastExpressionClassName;
                    type = EmitOperatorUnbox(op, type, name, OperatorPrimitiveType(type, name) == ExprType.Object ? ExprType.Int : OperatorPrimitiveType(type, name));
                    if (type != ExprType.Int &&
                        (type != ExprType.Enum || _lastExpressionClassName == null || !_bitfieldEnums.Contains(_lastExpressionClassName)))
                        throw Error(op, "Bitwise complement requires an int or bitfield enum value.");
                    Emit(EnumOpcode.BitNot);
                    return type;
                }

                if (Current.Lexeme == "not")
                {
                    var op = Advance();
                    var type = ParseUnary();
                    type = EmitOperatorUnbox(op, type, _lastExpressionClassName, ExprType.Bool);
                    RequireBool(op, type);


                    EmitBoolConstant(false);
                    Emit(EnumOpcode.CmpEq);
                    _lastExpressionClassName = null;
                    return ExprType.Bool;
                }


                return ParsePrimary();
            }


            private void ParseInstanceMethodCallStatement()
            {
                var targetToken = Expect(TokenKind.Identifier);
                var target = ResolveLocal(targetToken);
                if (target.Type == ExprType.Task) { ParseTaskCall(target, targetToken, throughThis: false); return; }
                if (target.Type != ExprType.Object || target.ClassName == null)
                    throw Error(targetToken, $"Member call requires a statically known class instance; '{targetToken.Lexeme}' is {FormatType(target.Type)}.");

                Expect(TokenKind.Dot);
                var member = Expect(TokenKind.Identifier);
                if (_classes.TryGetValue(target.ClassName, out var functionOwner) && !functionOwner.IsTask &&
                    FindMethod(functionOwner.Name, member.Lexeme) == null &&
                    IsFunctionTypeName(FindField(functionOwner.Name, member.Lexeme)?.ClassName)) // decision 0094: x.f(...);
                {
                    var guardedValue = DecodeFunctionType(FindField(functionOwner.Name, member.Lexeme)!.ClassName!).IsGuarded;
                    Emit(EnumOpcode.LoadLocal, target.Slot);
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
                    if (guardedValue) Emit(EnumOpcode.LoadLocal, target.Slot);
                    ParseOwnedFieldRead(target, targetToken, member);
                    if (ParseFunctionValueCall(member, _lastExpressionClassName!, requireValue: false, guardedValue ? target.Slot : null) != ExprType.Void)
                        throw Error(member, "Ignoring a non-void function value result is not supported by the current compiler subset.");
                    Expect(TokenKind.Semicolon);
                    return;
                }
                if (_classes.TryGetValue(target.ClassName, out var classInfo))
                {
                    ParseInstanceMethodCallStatement(target, classInfo.Name, FindMethod(classInfo.Name, member.Lexeme), member);
                    return;
                }
                if (_interfaces.TryGetValue(target.ClassName, out var interfaceInfo))
                {
                    ParseInstanceMethodCallStatement(target, interfaceInfo.Name,
                        interfaceInfo.Methods.FirstOrDefault(x => x.Name == member.Lexeme), member);
                    return;
                }
                throw Error(targetToken, $"Unknown class or interface '{target.ClassName}'.");
            }

            private void ParseInstanceMethodCallStatement(LocalInfo target, string declaredTypeName, MethodSignature? method, AloeToken member)
            {
                RecordMember(declaredTypeName, member);
                if (method == null || !IsPublicInstanceMethod(method.Function))
                    throw Error(member, NotPublicInstanceMethodMessage(declaredTypeName, member));
                Emit(EnumOpcode.LoadLocal, target.Slot);
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
                ParsePublicMethodStatementTail(declaredTypeName, method.Function, member);
            }

            private void ParseStaticMethodCallStatement(ClassSignature classInfo, AloeToken member)
            {
                RecordMember(classInfo.Name, member);
                var method = classInfo.SynchronousStaticMethods.FirstOrDefault(x => x.Name == member.Lexeme)
                    ?? throw Error(member, $"'{classInfo.Name}.{member.Lexeme}' is not a public static method.");
                var result = ParseResolvedFunctionCall(member, method.Function, requireValue: false, isInstanceSelfCall: false);
                if (result != ExprType.Void)
                    throw Error(member, "Ignoring a non-void static method result is not supported.");
                Expect(TokenKind.Semicolon);
            }


            private void ParseFunctionCallStatement()
            {
                var type = ParseFunctionCall(requireValue: false);
                if (type != ExprType.Void)
                    throw Error(
                        Previous,
                        "Ignoring a non-void function result is not supported by the current compiler subset.");
                Expect(TokenKind.Semicolon);
            }


            private ExprType ParseFunctionCall(bool requireValue)
            {
                if (TryResolveLocal(Current.Lexeme, out var functionValue) && IsFunctionTypeName(functionValue.ClassName))
                {
                    var valueName = Advance();
                    if (DecodeFunctionType(functionValue.ClassName!).IsGuarded)
                        throw Error(valueName, $"guarded function value '{valueName.Lexeme}' needs its owner: call it as x.f() inside lock (x) (spec 19.18).");
                    Emit(EnumOpcode.LoadLocal, functionValue.Slot);
                    return ParseFunctionValueCall(valueName, functionValue.ClassName!, requireValue);
                }
                var name = Expect(TokenKind.Identifier);
                var isInstanceSelfCall = false;
                FunctionSignature? function = null;

                if (!_functionByName.TryGetValue(name.Lexeme, out function))
                {
                    var declaringStruct = _currentFunction?.DeclaringStruct;
                    if (declaringStruct != null)
                    {
                        var method = _structs[declaringStruct].Methods.FirstOrDefault(candidate => candidate.Name == name.Lexeme);
                        if (method != null)
                        {
                            function = method.Function;
                            isInstanceSelfCall = true;
                            RecordMember(declaringStruct, name);
                        }
                    }
                    var declaringClass = _currentFunction?.DeclaringClass;
                    if (function == null && _currentFunction?.IsStaticMethod != true &&
                        declaringClass != null && _classes.TryGetValue(declaringClass, out var classInfo))
                    {
                        var method = FindMethod(classInfo.Name, name.Lexeme);
                        if (method != null)
                        {
                            function = method.Function;
                            isInstanceSelfCall = true;
                            RecordMember(classInfo.Name, name);
                        }
                    }
                }

                if (function == null)
                    throw Error(name, $"Unknown function or private instance method '{name.Lexeme}'.");

                return ParseResolvedFunctionCall(name, function, requireValue, isInstanceSelfCall);
            }

            private ExprType ParseResolvedFunctionCall(AloeToken name, FunctionSignature function,
                bool requireValue, bool isInstanceSelfCall)
            {
                if (function.DeclaringClass is string taskOwner && _classes[taskOwner].IsTask && function.Name.EndsWith(".run", StringComparison.Ordinal))
                    throw Error(name, "Task run can only be called by the scheduler.");
                if (requireValue && function.ReturnType == ExprType.Void)
                    throw Error(name, $"Void function '{name.Lexeme}' cannot be used as a value.");

                var piped = TakePipeForwardArgument();
                var hasParentheses = piped == null || Check(TokenKind.LParen);
                if (hasParentheses)
                    Expect(TokenKind.LParen);
                if (isInstanceSelfCall)
                    Emit(EnumOpcode.LoadLocal, 0); // implicit this

                var argumentIndex = 0;
                if (piped is { } pipedArgument)
                {
                    if (function.Parameters.Count == 0)
                        throw Error(pipedArgument.Token, $"Function '{function.Name}' takes no arguments, so it cannot be the right side of |>.");
                    EmitPipeForwardArgument(pipedArgument, function.Parameters[0].Type, function.Parameters[0].ClassName);
                    argumentIndex = 1;
                }
                if (hasParentheses && !Check(TokenKind.RParen))
                {
                    while (true)
                    {
                        if (argumentIndex >= function.Parameters.Count)
                            throw Error(Current, $"Function '{function.Name}' received too many arguments.");

                        var argumentToken = Current;
                        var expressionStart = _code.Count;
                        var parameter = function.Parameters[argumentIndex];
                        var actualType = ParseExpectedExpression(parameter.Type, parameter.ClassName);
                        var actualClassName = _lastExpressionClassName;
                        actualType = AdaptByteLiteral(argumentToken, parameter.Type, actualType, expressionStart);
                        RequireAssignable(argumentToken, parameter.Type, actualType, parameter.ClassName, actualClassName);
                        argumentIndex++;

                        if (!Check(TokenKind.Comma))
                            break;
                        Advance();
                    }
                }

                if (hasParentheses)
                    Expect(TokenKind.RParen);
                if (argumentIndex != function.Parameters.Count)
                    throw Error(name, $"Function '{function.Name}' expects {function.Parameters.Count} arguments, found {argumentIndex}.");

                EmitFunctionCall(function, argumentIndex);
                _lastExpressionClassName = function.ReturnClassName;
                return function.ReturnType;
            }


            private ExprType ParseStructMethodCall(StructSignature structInfo, AloeToken member, bool requireValue)
            {
                RecordMember(structInfo.Name, member);
                var method = structInfo.Methods.FirstOrDefault(candidate => candidate.Name == member.Lexeme);
                if (method == null)
                    throw Error(member, $"'{structInfo.Name}.{member.Lexeme}' is not a struct method.");
                var function = method.Function;
                if (function.ReturnType == ExprType.Void && requireValue)
                    throw Error(member, $"Void struct method '{function.Name}' cannot be used as a value.");

                Expect(TokenKind.LParen);
                var argumentIndex = 0;
                if (!Check(TokenKind.RParen))
                {
                    while (true)
                    {
                        if (argumentIndex >= function.Parameters.Count)
                            throw Error(Current, $"Method '{function.Name}' received too many arguments.");
                        var argumentToken = Current;
                        var expressionStart = _code.Count;
                        var parameter = function.Parameters[argumentIndex];
                        var actualType = ParseExpectedExpression(parameter.Type, parameter.ClassName);
                        var actualClassName = _lastExpressionClassName;
                        actualType = AdaptByteLiteral(argumentToken, parameter.Type, actualType, expressionStart);
                        RequireAssignable(argumentToken, parameter.Type, actualType, parameter.ClassName, actualClassName);
                        argumentIndex++;
                        if (!Check(TokenKind.Comma)) break;
                        Advance();
                    }
                }
                Expect(TokenKind.RParen);
                if (argumentIndex != function.Parameters.Count)
                    throw Error(member, $"Method '{function.Name}' expects {function.Parameters.Count} arguments, found {argumentIndex}.");
                Emit(EnumOpcode.Call, function.Index);
                _lastExpressionClassName = function.ReturnClassName;
                return function.ReturnType;
            }


            private ExprType ParsePrimary()
            {
                AnswerCompletion();
                if (InTask && Current.Lexeme == "this") return ParseTaskThisRead();
                var type = ParsePrimaryValue();
                if (type == ExprType.Object && IsMapType(_lastExpressionClassName) && Current.Kind is TokenKind.LBracket or TokenKind.Dot)
                    return ParseMapResultRead();
                if (type == ExprType.Object && TryGetNamedBoxType(_lastExpressionClassName, out _) && Check(TokenKind.Dot))
                    return ParseNamedBoxMember(_lastExpressionClassName!);
                if (type == ExprType.Object && TryGetArrayElementType(_lastExpressionClassName, out var elementType) &&
                    Current.Kind is TokenKind.LBracket or TokenKind.Dot)
                    return ParseArrayResultRead(elementType);
                if (type == ExprType.Object && _lastExpressionClassName != null &&
                    IsClassOrInterface(_lastExpressionClassName) && Check(TokenKind.Dot))
                    return ParseReferenceGetters(_lastExpressionClassName);
                return type;
            }

            private ExprType ParsePrimaryValue()
            {
                var expectedFunctionType = _expectedFunctionType; // decision 0094: only the first primary of the expression
                var expectedGuardedOwner = _expectedGuardedOwner;
                _expectedFunctionType = null;
                _expectedGuardedOwner = null;
                if (IsLambdaStart()) return ParseLambda(expectedFunctionType);
                if (Current.Lexeme == "guarded" && Peek(1).Kind == TokenKind.LParen)
                    return ParseLambda(expectedFunctionType, expectedGuardedOwner, guarded: true);
                if (Check(TokenKind.Identifier) && Peek(1).Kind == TokenKind.Dot &&
                    TryResolveLocal(Current.Lexeme, out var boxLocal) && TryGetNamedBoxType(boxLocal.ClassName, out _))
                {
                    Advance();
                    Emit(EnumOpcode.LoadLocal, boxLocal.Slot);
                    _lastExpressionClassName = boxLocal.ClassName;
                    return ExprType.Object;
                }
                if (Check(TokenKind.LBracket)) return IsMapLiteral() ? ParseMapLiteral() : ParseArrayLiteral();
                if (Check(TokenKind.Identifier) && TryResolveLocal(Current.Lexeme, out var arrayLocal) &&
                    (TryGetArrayElementType(arrayLocal.ClassName, out _) || IsMapType(arrayLocal.ClassName)) &&
                    Peek(1).Kind is TokenKind.LBracket or TokenKind.Dot)
                {
                    Advance();
                    Emit(EnumOpcode.LoadLocal, arrayLocal.Slot);
                    _lastExpressionClassName = arrayLocal.ClassName;
                    return arrayLocal.Type;
                }
                if (IsResultFactory()) return ParseResultFactory();
                if (Check(TokenKind.Identifier) && Peek(1).Kind == TokenKind.LBrace && _structs.ContainsKey(Current.Lexeme))
                    return ParseStructLiteral();
                if (Check(TokenKind.Identifier) && Peek(1).Kind == TokenKind.Dot &&
                    TryResolveLocal(Current.Lexeme, out var structTarget) && structTarget.Type == ExprType.Struct)
                {
                    var structInfo = _structs[structTarget.ClassName!];
                    if (Peek(3).Kind == TokenKind.LParen)
                    {
                        var member = Peek(2);
                        Emit(EnumOpcode.LoadLocal, structTarget.Slot);
                        Advance();
                        Expect(TokenKind.Dot);
                        Expect(TokenKind.Identifier);
                        return ParseStructMethodCall(structInfo, member, requireValue: true);
                    }
                    var property = structInfo.Properties.FirstOrDefault(candidate => candidate.Name == Peek(2).Lexeme);
                    if (property != null)
                    {
                        Emit(EnumOpcode.LoadLocal, structTarget.Slot);
                        Advance();
                        Expect(TokenKind.Dot);
                        var member = Expect(TokenKind.Identifier);
                        var propertyType = ParseStructPropertyRead(structInfo, member);
                        return ParseStructResultMembers(propertyType, _lastExpressionClassName);
                    }
                    return ParseStructFieldRead();
                }
                if (Check(TokenKind.Dot) && _typeWithScopes.Count > 0)
                {
                    Advance();
                    var memberToken = Expect(TokenKind.Identifier);
                    if (!TryResolveTypeWithMember(memberToken.Lexeme, out var dotEnumName))
                        throw Error(memberToken, $"Unknown type-based with member '{memberToken.Lexeme}'.");
                    RecordMember(dotEnumName.TypeName, memberToken);
                    if (dotEnumName.InstanceSlot is int instanceSlot)
                        return ParseWithInstanceRead(dotEnumName.TypeName, instanceSlot, memberToken);
                    if (FindWithStaticProperty(dotEnumName, memberToken) is { } staticProperty)
                        return EmitStaticPropertyRead(_classes[dotEnumName.TypeName], staticProperty);
                    if (!_enumMembers.TryGetValue(dotEnumName.TypeName, out var members))
                        throw Error(memberToken, $"Class member '{dotEnumName.TypeName}.{memberToken.Lexeme}' cannot be used as a value in type-based with; only public static properties and static method statements are supported.");
                    var dotEnumValue = members[memberToken.Lexeme];
                    Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromInt(dotEnumValue)));
                    _lastExpressionClassName = dotEnumName.TypeName;
                    return ExprType.Enum;
                }

                if (Current.Lexeme == "this" && Peek(1).Kind == TokenKind.Dot)
                {
                    if (_currentFunction?.DeclaringStruct == null && Peek(2).Kind == TokenKind.Identifier &&
                        Peek(3).Kind == TokenKind.LParen)
                        return ParseThisClassMethodValue();
                    if (_currentFunction?.DeclaringStruct is string structName && Peek(2).Kind == TokenKind.Identifier && Peek(3).Kind == TokenKind.LParen)
                    {
                        Emit(EnumOpcode.LoadLocal, 0);
                        Advance();
                        Expect(TokenKind.Dot);
                        var methodName = Expect(TokenKind.Identifier);
                        return ParseStructMethodCall(_structs[structName], methodName, requireValue: true);
                    }
                    if (_currentFunction?.DeclaringStruct is string propertyStructName && Peek(2).Kind == TokenKind.Identifier &&
                        _structs[propertyStructName].Properties.FirstOrDefault(property => property.Name == Peek(2).Lexeme) is not null)
                    {
                        Emit(EnumOpcode.LoadLocal, 0);
                        Advance();
                        Expect(TokenKind.Dot);
                        var propertyName = Expect(TokenKind.Identifier);
                        var propertyType = ParseStructPropertyRead(_structs[propertyStructName], propertyName);
                        return ParseStructResultMembers(propertyType, _lastExpressionClassName);
                    }
                    return _constructingStruct != null ? ParseStructConstructorFieldRead() :
                        _currentFunction?.DeclaringStruct != null ? ParseStructMethodThisFieldRead() : ParseThisFieldRead();
                }

                if (Current.Lexeme == "pipe" && Peek(1).Kind == TokenKind.Less)
                    return ParsePipeCreate();

                // decision 0094 (spec 19.18): this as a value in class instance code, as in let self = this;
                if (Current.Lexeme == "this" && Peek(1).Kind != TokenKind.Dot && !InTask &&
                    _currentFunction is { DeclaringClass: { } thisClass, IsStaticMethod: false, DeclaringStruct: null })
                {
                    Advance();
                    Emit(EnumOpcode.LoadLocal, 0);
                    _lastExpressionClassName = thisClass;
                    return ExprType.Object;
                }

                if (IsStaticMemberAccess())
                    return ParseStaticPropertyRead();

                if (IsStaticFieldReference())
                    return ParseStaticFieldRead();

                // GC.<property> is a built-in static property, so it must be resolved
                // before the generic "identifier ." instance property read.
                if (Current.Lexeme == "GC" && Peek(1).Kind == TokenKind.Dot)
                    return ParseGcStaticPropertyRead();

                if (Check(TokenKind.Identifier) && Peek(1).Kind == TokenKind.Dot &&
                    _enumMembers.ContainsKey(Current.Lexeme))
                    return ParseEnumLiteral();

                if (Check(TokenKind.Identifier) && Peek(1).Kind == TokenKind.Dot &&
                    Peek(2).Kind == TokenKind.Identifier && Peek(3).Kind == TokenKind.LParen &&
                    !TryResolveLocal(Current.Lexeme, out _) && _classes.ContainsKey(Current.Lexeme))
                    return ParseSynchronousStaticMethodValue();

                if (IsNamedBoxStaticCall()) return ParseNamedBoxStaticCall(); // decision 0120: Integer.Parse(s)

                if (Check(TokenKind.Identifier) && Peek(1).Kind == TokenKind.Dot)
                    return ParseInstancePropertyRead();

                if (Check(TokenKind.IntegerLiteral))
                {
                    var token = Advance();
                    Emit(
                        EnumOpcode.PushConst,
                        AddConstant(AloeValue.FromInt(ParseInt32Literal(token))));
                    _lastExpressionClassName = null;
                    return ExprType.Int;
                }


                if (Check(TokenKind.FloatLiteral))
                {
                    var token = Advance();
                    Emit(
                        EnumOpcode.PushConst,
                        AddConstant(AloeValue.FromFloat(ParseFloat(token))));
                    _lastExpressionClassName = null;
                    return ExprType.Float;
                }


                if (Check(TokenKind.DecimalLiteral))
                {
                    var token = Advance();
                    Emit(
                        EnumOpcode.PushConst,
                        AddConstant(AloeValue.FromDecimal(ParseDecimal(token))));
                    _lastExpressionClassName = null;
                    return ExprType.Decimal;
                }


                if (Check(TokenKind.StringLiteral))
                {
                    var token = Advance();
                    Emit(
                        EnumOpcode.PushConst,
                        AddConstant(AloeValue.FromString(ParseString(token))));
                    _lastExpressionClassName = null;
                    return ExprType.String;
                }


                if (Check(TokenKind.CharLiteral))
                {
                    var token = Advance();
                    Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromChar(ParseChar(token))));
                    _lastExpressionClassName = null;
                    return ExprType.Char;
                }


                if (Check(TokenKind.BoolLiteral))
                {
                    var token = Advance();
                    Emit(
                        EnumOpcode.PushConst,
                        AddConstant(AloeValue.FromBool(token.Lexeme == "true")));
                    _lastExpressionClassName = null;
                    return ExprType.Bool;
                }


                if (Peek(1).Kind == TokenKind.LParen &&
                    HostIntrinsicCatalog.TryGet(Current.Lexeme, out var hostExpression) &&
                    hostExpression.ReturnType != AloeHostValueType.Void)
                    return ParseHostIntrinsic(hostExpression, requireValue: true);


                if (Current.Lexeme == "new")
                    return _structs.ContainsKey(Peek(1).Lexeme) ? ParseNewStruct() : ParseNewObject();


                if (IsNumericConversionCall())
                    return ParseNumericConversion();

                if (Check(TokenKind.Identifier) && Peek(1).Kind == TokenKind.LParen)
                    return ParseFunctionCall(requireValue: true);


                if (Check(TokenKind.Identifier) &&
                    !TryResolveLocal(Current.Lexeme, out _) &&
                    TryResolveEnumWithMember(Current.Lexeme, out var enumName, out var enumValue))
                {
                    RecordMember(enumName, Advance());
                    Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromInt(enumValue)));
                    _lastExpressionClassName = enumName;
                    return ExprType.Enum;
                }


                if (Check(TokenKind.Identifier) && TryParseStandardConstant(out var standardConstantType))
                    return standardConstantType;

                if (TryParseTopLevelConstant(out var constantType))
                    return constantType;

                if (IsFunctionReference()) return ParseFunctionReference(); // decision 0094, after locals, static fields and constants

                if (Check(TokenKind.Identifier))
                {
                    var name = Advance();
                    var local = ResolveLocal(name);
                    Emit(EnumOpcode.LoadLocal, local.Slot);
                    _lastExpressionClassName = local.ClassName;
                    return local.Type;
                }


                if (Check(TokenKind.LParen))
                {
                    if (IsListLiteral()) return ParseArrayLiteral(isList: true);
                    Advance();
                    var type = ParseExpression();
                    Expect(TokenKind.RParen);
                    return type;
                }

                if (Check(TokenKind.LBrace)) return ParseArrayLiteral(isSet: true);


                throw Error(
                    Current,
                    "Expected a literal, local variable, or parenthesized expression.");
            }


            private ExprType ParsePipeCreate()
            {
                Advance(); // pipe
                Expect(TokenKind.Less);
                var elementToken = Advance();
                string elementName;
                ExprType elementType;
                var outerGreaterConsumed = false;
                if (elementToken.Lexeme == "Result" && Check(TokenKind.Less) && !_structs.ContainsKey("Result"))
                {
                    elementName = ScanResultType(ref _position, out outerGreaterConsumed);
                    elementType = ExprType.Struct;
                }
                else if (elementToken.Lexeme == "map")
                {
                    ScanMapType(ref _position, elementToken, out var mapName, out outerGreaterConsumed);
                    if (!TryGetMapTypes(mapName, out var mapKeyType, out _, out var mapValueType, out _) ||
                        mapKeyType != ExprType.String || mapValueType != ExprType.String)
                        throw Error(elementToken, "pipe<map<...>> currently supports map<string/string> elements only.");
                    elementName = mapName!;
                    elementType = ExprType.Object;
                }
                else
                {
                    elementType = elementToken.Lexeme switch
                    {
                        "int" => ExprType.Int,
                        "decimal" => ExprType.Decimal,
                        "char" => ExprType.Char,
                        "float" => ExprType.Float,
                        "byte" => ExprType.Byte,
                        "string" => ExprType.String,
                        "bool" or "boolean" => ExprType.Bool,
                        _ when _structs.ContainsKey(elementToken.Lexeme) => ExprType.Struct,
                        _ => throw Error(elementToken, "pipe<T> currently supports int, decimal, char, float, byte, string, string[], bool, and map<string/string> elements.")
                    };
                    elementName = elementType == ExprType.Bool ? "bool" : elementType == ExprType.Struct ? elementToken.Lexeme : FormatType(elementType);
                    if (elementType == ExprType.String && Check(TokenKind.LBracket) && Peek(1).Kind == TokenKind.RBracket)
                    {
                        Advance();
                        Advance();
                        elementType = ExprType.Object;
                        elementName = "string[]";
                    }
                }
                if (elementType == ExprType.Object && elementName.StartsWith("map<", StringComparison.Ordinal) ||
                    IsResultTypeName(elementName))
                {
                    if (!outerGreaterConsumed) Expect(TokenKind.Greater);
                }
                else Expect(TokenKind.Greater);
                Expect(TokenKind.Dot);
                var create = Expect(TokenKind.Identifier);
                if (!string.Equals(create.Lexeme, "create", StringComparison.Ordinal))
                    throw Error(create, "Expected pipe<T>.create().");
                Expect(TokenKind.LParen);
                var hasCapacity = !Check(TokenKind.RParen);
                int? capacitySlot = null;
                if (hasCapacity)
                {
                    var capacityToken = Current;
                    var capacityType = ParseExpression();
                    if (capacityType != ExprType.Int)
                        throw Error(capacityToken, "pipe<T>.create(capacity) expects an int capacity.");
                    if (Check(TokenKind.Comma))
                        throw Error(Current, "pipe<T>.create accepts at most one capacity argument.");
                    capacitySlot = _nextLocalSlot++;
                    _localTypes[capacitySlot.Value] = ExprType.Int; // typed for direct WASM (decision 0093)
                    Emit(EnumOpcode.StoreLocal, capacitySlot.Value);
                }
                Expect(TokenKind.RParen);

                var typeName = $"pipe<{elementName}>";
                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(typeName)));
                if (!hasCapacity)
                    EmitIntConstant(-1); // -1 = unbounded
                else
                    Emit(EnumOpcode.LoadLocal, capacitySlot!.Value);
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.PipeCreate);
                _lastExpressionClassName = typeName;
                return ExprType.Object;
            }


            private ExprType ParseThisFieldRead()
            {
                var thisToken = Advance(); // this
                var function = _currentFunction;
                if (function?.DeclaringClass == null || function.IsStaticMethod)
                    throw Error(thisToken, "'this' is only available in class instance code.");

                Expect(TokenKind.Dot);
                var fieldToken = Expect(TokenKind.Identifier);
                var field = ResolveField(function.DeclaringClass, fieldToken);
                WarnGuardedTornRead(fieldToken, field, 0);
                Emit(EnumOpcode.LoadLocal, 0);
                EmitIntConstant(field.Index);
                EmitClassFieldRead(field, throughThis: true);
                _lastExpressionClassName = field.ClassName;
                return field.Type;
            }


            private ExprType ParseStructMethodThisFieldRead()
            {
                var function = _currentFunction;
                if (function?.DeclaringStruct is not string structName)
                    throw Error(Current, "'this' is only available in struct instance methods.");
                Advance(); // this
                Expect(TokenKind.Dot);
                var member = Expect(TokenKind.Identifier);
                var field = ResolveStructField(structName, member);
                Emit(EnumOpcode.LoadLocal, 0);
                EmitStructGet(field);
                var type = field.Type;
                var className = field.ClassName;
                while (Check(TokenKind.Dot))
                {
                    Advance();
                    var nestedMember = Expect(TokenKind.Identifier);
                    if (type != ExprType.Struct)
                        throw Error(nestedMember, "Nested this.field reads require a struct field.");
                    var nestedField = ResolveStructField(className, nestedMember);
                    EmitStructGet(nestedField);
                    type = nestedField.Type;
                    className = nestedField.ClassName;
                }
                _lastExpressionClassName = className;
                return type;
            }


            private ExprType ParseInstancePropertyRead()
            {
                var targetToken = Expect(TokenKind.Identifier);
                var target = ResolveLocal(targetToken);
                if (target.Type != ExprType.Object || target.ClassName == null)
                    throw Error(targetToken, $"Member access requires a statically known class instance; '{targetToken.Lexeme}' is {FormatType(target.Type)}.");

                if (_interfaces.ContainsKey(target.ClassName))
                {
                    Emit(EnumOpcode.LoadLocal, target.Slot);
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
                    Expect(TokenKind.Dot);
                    var interfaceMember = Expect(TokenKind.Identifier);
                    if (Check(TokenKind.LParen))
                        return ParsePublicMethodValue(target.ClassName, interfaceMember);
                    return ParseInterfacePropertyRead(target.ClassName, interfaceMember);
                }

                if (!_classes.TryGetValue(target.ClassName, out var classInfo))
                    throw Error(targetToken, $"Unknown class '{target.ClassName}'.");

                Emit(EnumOpcode.LoadLocal, target.Slot);
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
                Expect(TokenKind.Dot);
                var member = Expect(TokenKind.Identifier);
                RecordMember(classInfo.Name, member);
                if (Check(TokenKind.LParen) && !classInfo.IsTask && FindMethod(classInfo.Name, member.Lexeme) == null &&
                    IsFunctionTypeName(FindField(classInfo.Name, member.Lexeme)?.ClassName)) // decision 0094: x.f(...)
                {
                    var guardedValue = DecodeFunctionType(FindField(classInfo.Name, member.Lexeme)!.ClassName!).IsGuarded;
                    if (guardedValue) Emit(EnumOpcode.LoadLocal, target.Slot); // the receiver below stays as the owner
                    ParseOwnedFieldRead(target, targetToken, member);
                    return ParseFunctionValueCall(member, _lastExpressionClassName!, requireValue: true, guardedValue ? target.Slot : null);
                }
                if (Check(TokenKind.LParen) && !classInfo.IsTask)
                    return ParsePublicMethodValue(classInfo.Name, member);
                var property = FindProperty(classInfo.Name, member.Lexeme);
                if (property == null && !classInfo.IsTask && FindField(classInfo.Name, member.Lexeme) != null)
                    return ParseOwnedFieldRead(target, targetToken, member);
                if (property == null)
                    throw Error(member, $"'{classInfo.Name}.{member.Lexeme}' is not a public instance property in the current compiler subset.");

                Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
                EmitResolvedPropertyGetter(property.Getter, member);
                _lastExpressionClassName = property.ClassName;
                return property.Type;
            }

            private FieldSignature ResolveWithField(string className, AloeToken member, int? slot = null)
            {
                if (TryGetNamedBoxType(className, out _))
                    throw Error(member, "Named box payloads are private and their extraction methods are not assignable.");
                if (slot is int ownedSlot && IsOwnedSlot(ownedSlot))
                    return ResolveOwnedField(className, member);
                var field = ResolveField(className, member);
                var declaringClass = _currentFunction?.DeclaringClass;
                if (declaringClass == null || !_classes[declaringClass].Fields.Any(candidate => ReferenceEquals(candidate, field)))
                    throw Error(member, $"Field '{className}.{member.Lexeme}' is private to its declaring class.");
                return field;
            }

            private ExprType ParseWithInstanceRead(string className, int slot, AloeToken member)
            {
                if (TryGetNamedBoxType(className, out _))
                {
                    Emit(EnumOpcode.LoadLocal, slot);
                    return ParseNamedBoxCall(className, member);
                }
                if (_structs.TryGetValue(className, out var structInfo))
                    return ParseStructWithRead(structInfo, slot, member);
                if (_interfaces.ContainsKey(className)) // decision 0108
                {
                    Emit(EnumOpcode.LoadLocal, slot);
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
                    return Check(TokenKind.LParen)
                        ? ParsePublicMethodValue(className, member)
                        : ParseInterfacePropertyRead(className, member);
                }

                var property = FindProperty(className, member.Lexeme);
                Emit(EnumOpcode.LoadLocal, slot);
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
                if (property == null && Check(TokenKind.LParen) && _classes.TryGetValue(className, out var withClass) && !withClass.IsTask)
                    return ParsePublicMethodValue(className, member);
                if (property != null)
                {
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
                    EmitResolvedPropertyGetter(property.Getter, member);
                    _lastExpressionClassName = property.ClassName;
                    return property.Type;
                }
                var field = ResolveWithField(className, member, slot);
                WarnGuardedTornRead(member, field, slot);
                EmitIntConstant(field.Index);
                EmitClassFieldRead(field, throughThis: false);
                _lastExpressionClassName = field.ClassName;
                return field.Type;
            }


            private ExprType ParseNewObject()
            {
                var newPosition = _position;
                Advance(); // new
                var className = Expect(TokenKind.Identifier);
                if (TryGetNamedBoxType(className.Lexeme, out var boxPrimitive))
                    return ParseNamedBoxConstructor(className, boxPrimitive);
                if (!_classes.TryGetValue(className.Lexeme, out var classInfo))
                    throw Error(className, $"Unknown class '{className.Lexeme}'.");
                if (classInfo.IsTask) return ParseNewTask(classInfo, className);

                // Decision 0105: with traits, the object is of the class that extends this one and applies them.
                var hasTraits = _traitApplications.TryGetValue(newPosition, out var application);
                var objectClassName = hasTraits ? application.Class.Name : classInfo.Name;
                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(objectClassName)));
                EmitIntConstant(GetFieldCount(objectClassName));
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.ObjectAllocate);
                var objectSlot = _nextLocalSlot++;
                if (_forWasm) DeclareWasmTemp(objectSlot, ExprType.Object, objectClassName);
                Emit(EnumOpcode.StoreLocal, objectSlot);

                Expect(TokenKind.LParen);
                var constructor = classInfo.Constructor;
                if (constructor == null)
                {
                    if (!Check(TokenKind.RParen))
                        throw Error(Current, $"Class '{classInfo.Name}' has no constructor and cannot accept arguments.");
                    if (classInfo.Fields.Any(x => x.Initializer == null) ||
                        GetBaseClassesRootFirst(classInfo).Any(x => x.Constructor == null && x.Fields.Any(field => field.Initializer == null)))
                        throw Error(className, $"Class '{classInfo.Name}' has fields without initializers but no constructor to initialize them.");
                    Expect(TokenKind.RParen);
                    EmitBaseConstructors(classInfo, objectSlot, className);
                    EmitClassFieldInitializers(classInfo, objectSlot);
                    Emit(EnumOpcode.LoadLocal, objectSlot);
                    if (hasTraits) _position = application.End;
                    _lastExpressionClassName = objectClassName;
                    return ExprType.Object;
                }

                var argumentIndex = 0;
                if (!Check(TokenKind.RParen))
                {
                    while (true)
                    {
                        if (argumentIndex >= constructor.Parameters.Count)
                            throw Error(Current, $"Constructor '{classInfo.Name}' received too many arguments.");
                        var argumentToken = Current;
                        var expressionStart = _code.Count;
                        var parameter = constructor.Parameters[argumentIndex];
                        var actualType = ParseExpectedExpression(parameter.Type, parameter.ClassName);
                        var actualClassName = _lastExpressionClassName;
                        actualType = AdaptByteLiteral(argumentToken, parameter.Type, actualType, expressionStart);
                        RequireAssignable(argumentToken, parameter.Type, actualType, parameter.ClassName, actualClassName);
                        argumentIndex++;
                        if (!Check(TokenKind.Comma))
                            break;
                        Advance();
                    }
                }
                Expect(TokenKind.RParen);
                if (argumentIndex != constructor.Parameters.Count)
                    throw Error(className, $"Constructor '{classInfo.Name}' expects {constructor.Parameters.Count} arguments, found {argumentIndex}.");

                var argumentSlots = new int[argumentIndex];
                for (var i = argumentIndex - 1; i >= 0; i--)
                {
                    argumentSlots[i] = _nextLocalSlot++;
                    if (_forWasm) DeclareWasmTemp(argumentSlots[i], constructor.Parameters[i].Type, constructor.Parameters[i].ClassName);
                    Emit(EnumOpcode.StoreLocal, argumentSlots[i]);
                }

                EmitBaseConstructors(classInfo, objectSlot, className);
                EmitClassFieldInitializers(classInfo, objectSlot);
                Emit(EnumOpcode.LoadLocal, objectSlot); // implicit this argument
                foreach (var argumentSlot in argumentSlots)
                    Emit(EnumOpcode.LoadLocal, argumentSlot);
                Emit(EnumOpcode.Call, constructor.Index);
                Emit(EnumOpcode.LoadLocal, objectSlot);
                if (hasTraits) _position = application.End;
                _lastExpressionClassName = objectClassName;
                return ExprType.Object;
            }


            private ExprType ParseEnumLiteral()
            {
                var enumToken = Advance();
                Expect(TokenKind.Dot);
                var memberToken = Expect(TokenKind.Identifier);
                RecordMember(enumToken.Lexeme, memberToken);
                var members = _enumMembers[enumToken.Lexeme];
                if (!members.TryGetValue(memberToken.Lexeme, out var value))
                    throw Error(memberToken, $"Enum '{enumToken.Lexeme}' has no member '{memberToken.Lexeme}'.");

                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromInt(value)));
                _lastExpressionClassName = enumToken.Lexeme;
                return ExprType.Enum;
            }


            private bool TryResolveEnumWithMember(string memberName, out string enumName, out int value)
            {
                if (TryResolveWithContext(memberName, enumOnly: true, out var context))
                {
                    enumName = context.TypeName;
                    value = _enumMembers[enumName][memberName];
                    return true;
                }

                enumName = string.Empty;
                value = default;
                return false;
            }


            private bool TryResolveTypeWithMember(string memberName, out WithContext typeName)
                => TryResolveWithContext(memberName, enumOnly: false, out typeName);

            private bool TryResolveWithContext(string memberName, bool enumOnly, out WithContext context)
            {
                foreach (var scope in _typeWithScopes)
                {
                    WithContext? match = null;
                    foreach (var candidate in scope)
                    {
                        var hasMember = candidate.InstanceSlot == null &&
                            _enumMembers.TryGetValue(candidate.TypeName, out var members) && members.ContainsKey(memberName);
                        if (!enumOnly && _classes.TryGetValue(candidate.TypeName, out var classInfo))
                            hasMember = (candidate.InstanceSlot == null && (classInfo.SynchronousStaticMethods.Any(method => method.Name == memberName) ||
                                    classInfo.StaticProperties.Any(property => property.Name == memberName))) ||
                                FindMethod(candidate.TypeName, memberName) != null ||
                                FindField(candidate.TypeName, memberName) != null ||
                                FindProperty(candidate.TypeName, memberName) != null;
                        if (!enumOnly && candidate.InstanceSlot != null && _interfaces.TryGetValue(candidate.TypeName, out var interfaceInfo))
                            hasMember = interfaceInfo.Methods.Any(method => method.Name == memberName) ||
                                interfaceInfo.Properties.Any(property => property.Name == memberName);
                        if (!enumOnly && candidate.InstanceSlot != null && _structs.TryGetValue(candidate.TypeName, out var structInfo))
                            hasMember = structInfo.Fields.Any(field => field.Name == memberName) ||
                                structInfo.Methods.Any(method => method.Name == memberName) ||
                                structInfo.Properties.Any(property => property.Name == memberName);
                        if (!enumOnly && candidate.InstanceSlot != null && TryGetNamedBoxType(candidate.TypeName, out var primitive))
                            hasMember = memberName == (primitive switch
                            {
                                ExprType.Int => "ToInt", ExprType.Byte => "ToByte", ExprType.Char => "ToChar",
                                ExprType.Float => "ToFloat", ExprType.Decimal => "ToDecimal", ExprType.String => "ToString",
                                ExprType.Bool => "ToBool", _ => ""
                            });
                        if (!hasMember)
                            continue;
                        if (match != null)
                            throw Error(Current, $"Ambiguous with member '{memberName}' in the same block: '{match.TypeName}' and '{candidate.TypeName}'. Use an explicit target member access.");
                        match = candidate;
                    }
                    if (match != null)
                    {
                        context = match;
                        return true;
                    }
                }

                context = null!;
                return false;
            }


            private ExprType ParseTypeName()
                => ParseTypeName(out _);


            private ExprType ParseTypeName(out string? className)
            {
                if (Check(TokenKind.LParen)) // decision 0094: function types
                {
                    var position = _position;
                    var functionType = ScanType(ref position, allowVoid: false, out className);
                    _position = position;
                    return functionType;
                }
                var type = ParseSingleTypeName(out className);
                if (!Check(TokenKind.LBracket) && !IsSetTypeSuffixAt(_position) && !(Check(TokenKind.LParen) && Peek(1).Kind == TokenKind.RParen)) return type;
                if (type == ExprType.Object && (className?.StartsWith("pipe<", StringComparison.Ordinal) == true || IsMapType(className)))
                    throw Error(Current, "Pipe values are not heap-object array elements.");
                if (type is not (ExprType.Int or ExprType.Bool or ExprType.Byte or ExprType.Char or ExprType.Float or ExprType.Decimal or ExprType.String or ExprType.Enum or ExprType.Struct or ExprType.Object))
                    throw Error(Current, "Array base elements currently support primitive value, string, enum, struct and class/object types.");
                className = type is ExprType.Enum or ExprType.Struct || type == ExprType.Object && className != null ? className : FormatType(type);
                while (Check(TokenKind.LBracket) || IsSetTypeSuffixAt(_position) || Check(TokenKind.LParen) && Peek(1).Kind == TokenKind.RParen)
                {
                    var list = Check(TokenKind.LParen);
                    var set = IsSetTypeSuffixAt(_position);
                    if (set && (type == ExprType.Struct || type == ExprType.Object &&
                        !IsClassOrInterface(className)))
                        throw Error(Current, "Set currently supports primitive, string, enum and class/interface-reference values only.");
                    Advance();
                    Expect(list ? TokenKind.RParen : set ? TokenKind.RBrace : TokenKind.RBracket);
                    className += list ? "()" : set ? "{}" : "[]";
                }
                return ExprType.Object;
            }

            private ExprType ParseSingleTypeName(out string? className)
            {
                var token = Advance();
                className = null;
                if (_classes.TryGetValue(token.Lexeme, out var taskType) && taskType.IsTask)
                { className = taskType.Name; return ExprType.Task; }
                switch (token.Lexeme)
                {
                    case "int": return ExprType.Int;
                    case "byte": return ExprType.Byte;
                    case "char": return ExprType.Char;
                    case "float": return ExprType.Float;
                    case "decimal": return ExprType.Decimal;
                    case "string": return ExprType.String;
                    case "bool":
                    case "boolean": return ExprType.Bool;
                    case "object": return ExprType.Object;
                    case "map": return ScanMapType(ref _position, token, out className);
                    case "pipe":
                        Expect(TokenKind.Less);
                        var elementToken = Advance();
                        if (elementToken.Lexeme == "Result" && Check(TokenKind.Less) && !_structs.ContainsKey("Result"))
                        {
                            var resultName = ScanResultType(ref _position, out var resultGreaterConsumed);
                            if (!resultGreaterConsumed) Expect(TokenKind.Greater);
                            className = $"pipe<{resultName}>";
                            return ExprType.Object;
                        }
                        if (elementToken.Lexeme == "map")
                        {
                            ScanMapType(ref _position, elementToken, out var mapName, out var outerGreaterConsumed);
                            if (!TryGetMapTypes(mapName, out var mapKeyType, out _, out var mapValueType, out _) ||
                                mapKeyType != ExprType.String || mapValueType != ExprType.String)
                                throw Error(elementToken, "pipe<map<...>> currently supports map<string/string> elements only.");
                            if (!outerGreaterConsumed) Expect(TokenKind.Greater);
                            className = $"pipe<{mapName}>";
                            return ExprType.Object;
                        }
                        var elementType = elementToken.Lexeme switch
                        {
                            "int" => ExprType.Int,
                            "decimal" => ExprType.Decimal,
                            "char" => ExprType.Char,
                            "float" => ExprType.Float,
                            "byte" => ExprType.Byte,
                            "string" => ExprType.String,
                            "bool" or "boolean" => ExprType.Bool,
                            _ when _structs.ContainsKey(elementToken.Lexeme) => ExprType.Struct,
                            _ => throw Error(elementToken, "pipe<T> currently supports int, decimal, char, float, byte, string, string[], bool, and declared struct elements.")
                        };
                        var elementName = elementType == ExprType.Bool ? "bool" : elementType == ExprType.Struct ? elementToken.Lexeme : FormatType(elementType);
                        if (elementType == ExprType.String && Check(TokenKind.LBracket) && Peek(1).Kind == TokenKind.RBracket)
                        {
                            Advance();
                            Advance();
                            elementType = ExprType.Object;
                            elementName = "string[]";
                        }
                        Expect(TokenKind.Greater);
                        className = $"pipe<{elementName}>";
                        return ExprType.Object;
                    default:
                        if (token.Lexeme == "Result" && Check(TokenKind.Less) && !_structs.ContainsKey("Result"))
                        {
                            className = ScanResultType(ref _position, out var resultGreaterConsumed);
                            if (resultGreaterConsumed)
                                throw Error(token, "Result<T> is supported as a value type and as a pipe<Result<T>> element.");
                            return ExprType.Struct;
                        }
                        if (_structs.ContainsKey(token.Lexeme))
                        {
                            className = token.Lexeme;
                            return ExprType.Struct;
                        }
                        if (_enumMembers.ContainsKey(token.Lexeme))
                        {
                            className = token.Lexeme;
                            return ExprType.Enum;
                        }
                if ((_classNames.Contains(token.Lexeme) || _interfaceNames.Contains(token.Lexeme) || TryGetNamedBoxType(token.Lexeme, out _)))
                        {
                            className = token.Lexeme;
                            return ExprType.Object;
                        }
                        throw Error(token, $"Type '{token.Lexeme}' is not supported by the current compiler subset.");
                }
            }


            private static string FormatType(ExprType type)
                => type switch
                {
                    ExprType.Int => "int",
                    ExprType.Byte => "byte",
                    ExprType.Char => "char",
                    ExprType.Enum => "enum",
                    ExprType.Float => "float",
                    ExprType.Decimal => "decimal",
                    ExprType.String => "string",
                    ExprType.Bool => "bool",
                    ExprType.Object => "object",
                    ExprType.Struct => "struct",
                    ExprType.Void => "void",
                    _ => type.ToString()
                };


            /// <summary>Function type metadata; strings and arrays (decision 0081) are described only for direct WASM.</summary>
            private EnumValueKind? TypeMetadataKind(ExprType type, string? className) => type switch
            {
                ExprType.Int or ExprType.Enum => EnumValueKind.Int,
                ExprType.Float => EnumValueKind.Float,
                ExprType.Bool => EnumValueKind.Bool,
                ExprType.Byte => EnumValueKind.Byte,
                ExprType.Char => EnumValueKind.Char,
                ExprType.Decimal when _forWasm => EnumValueKind.Decimal, // decision 0091 (13c-3)
                ExprType.String when _forWasm => EnumValueKind.String,
                ExprType.Struct when _forWasm => EnumValueKind.Struct, // exception values only (decision 0082)
                ExprType.Task when _forWasm => EnumValueKind.Task, // decision 0090 (13b)
                ExprType.Object when _forWasm && IsWasmObjectType(className) => EnumValueKind.Object, // decision 0089 (13a)
                ExprType.Object when _forWasm && (className == null || TryGetNamedBoxType(className, out _)) => EnumValueKind.Object, // object and boxes (decision 0091)
                ExprType.Object when _forWasm && IsPipeTypeName(className) => EnumValueKind.Object, // pipes (decision 0093)
                ExprType.Object when _forWasm && IsFunctionTypeName(className) => EnumValueKind.Object, // function values (decision 0094)
                ExprType.Object when _forWasm && className?.EndsWith("[]", StringComparison.Ordinal) == true &&
                    TryGetArrayElementType(className, out var element) => element switch
                {
                    ExprType.Int or ExprType.Enum => EnumValueKind.IntArray,
                    ExprType.Float => EnumValueKind.FloatArray,
                    ExprType.Bool => EnumValueKind.BoolArray,
                    ExprType.Byte => EnumValueKind.ByteArray,
                    ExprType.Char => EnumValueKind.CharArray,
                    ExprType.String => EnumValueKind.StringArray,
                    ExprType.Object when className == "object[]" || IsWasmRecordType(className[..^2]) => EnumValueKind.ObjectArray, // decision 0091
                    ExprType.Decimal or ExprType.Struct => EnumValueKind.ReferenceArray, // decision 0097 item 5
                    ExprType.Object when IsWasmNestedElement(className[..^2]) => EnumValueKind.ReferenceArray,
                    _ => null
                },
                ExprType.Object when _forWasm && WasmCollectionName(type, className) is { } collection => // decision 0091 (13c-2)
                    collection.StartsWith("map:", StringComparison.Ordinal) ? EnumValueKind.Map :
                    collection.StartsWith("set:", StringComparison.Ordinal) ? EnumValueKind.Set : EnumValueKind.List,
                _ => null
            };

            private LocalInfo DeclareImplicitLocal(string name, ExprType type, string? className = null)
            {
                var scope = _scopes.Peek();
                if (scope.ContainsKey(name))
                    throw new AloeCompileException($"Local '{name}' is already declared in this scope.");
                var local = new LocalInfo(_nextLocalSlot++, type, className);
                _localTypes.Add(local.Slot, type);
                _declaredLocals.Add(local.Slot, local);
                scope.Add(name, local);
                return local;
            }


            private LocalInfo DeclareLocal(AloeToken name, ExprType type, string? className = null, bool isCapture = false)
            {
                if (IsReservedStandardName(name.Lexeme))
                    throw Error(name, $"'{name.Lexeme}' is reserved for standard constants (decision 0060).");
                var scope = _scopes.Peek();


                if (scope.ContainsKey(name.Lexeme))
                    throw Error(
                        name,
                        $"Local '{name.Lexeme}' is already declared in this scope.");


                var local = new LocalInfo(_nextLocalSlot++, type, className);
                _localTypes.Add(local.Slot, type);
                _declaredLocals.Add(local.Slot, local);
                scope.Add(name.Lexeme, local);
                if (!isCapture) RecordLocal(name, type, className); // a captured variable is declared outside the lambda
                return local;
            }


            private bool TryResolveLocal(string name, out LocalInfo local)
            {
                foreach (var scope in _scopes)
                {
                    if (scope.TryGetValue(name, out local!))
                        return true;
                }
                local = null!;
                return false;
            }


            private static bool IsPipeTypeName(string? className)
                => className != null && className.StartsWith("pipe<", StringComparison.Ordinal) && className.EndsWith(">", StringComparison.Ordinal);


            private bool TryGetPipeElementType(string? className, out ExprType elementType)
            {
                elementType = ExprType.Void;
                if (!IsPipeTypeName(className))
                    return false;

                var elementName = className![5..^1];
                elementType = elementName switch
                {
                    "int" => ExprType.Int,
                    "decimal" => ExprType.Decimal,
                    "char" => ExprType.Char,
                    "float" => ExprType.Float,
                    "byte" => ExprType.Byte,
                    "string" => ExprType.String,
                    "string[]" => ExprType.Object,
                    "map<string/string>" => ExprType.Object,
                    "bool" => ExprType.Bool,
                    _ when _structs.ContainsKey(elementName) => ExprType.Struct,
                    _ => ExprType.Void
                };
                return elementType != ExprType.Void;
            }

            private static string? GetPipeElementClassName(string? className)
            {
                if (!IsPipeTypeName(className)) return null;
                var elementName = className![5..^1];
                return elementName is "string[]" or "map<string/string>" or "int" or "decimal" or "char" or "float" or "byte" or "string" or "bool"
                    ? elementName is "string[]" or "map<string/string>" ? elementName : null
                    : elementName;
            }


            private LocalInfo ResolveLocal(AloeToken name)
            {
                foreach (var scope in _scopes)
                {
                    if (scope.TryGetValue(name.Lexeme, out var local))
                        return local;
                }


                if (_topLevelConstants.ContainsKey(name.Lexeme))
                    throw Error(name, $"'{name.Lexeme}' is a top-level const; it is a value, not a variable that can be changed.");
                throw Error(name, $"Unknown local variable '{name.Lexeme}'.");
            }


            private void EnterScope()
            {
                _scopes.Push(
                    new Dictionary<string, LocalInfo>(StringComparer.Ordinal));
                _symbolScopes.Push(new List<LocalSymbol>());
            }


            private void ExitScope()
            {
                _scopes.Pop();
                CloseSymbolScope();
            }


            private static bool IsComparison(TokenKind kind)
                => kind is
                    TokenKind.EqualEqual or
                    TokenKind.BangEqual or
                    TokenKind.Less or
                    TokenKind.LessEqual or
                    TokenKind.Greater or
                    TokenKind.GreaterEqual;


            private void RequireAssignable(
                AloeToken token,
                ExprType expected,
                ExprType actual)
                => RequireAssignable(token, expected, actual, null, null);


            private void RequireAssignable(
                AloeToken token,
                ExprType expected,
                ExprType actual,
                string? expectedClassName,
                string? actualClassName)
            {
                if (expected == ExprType.Object && TryGetNamedBoxType(expectedClassName, out var boxPrimitive) && actual == boxPrimitive)
                {
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.PrimitiveBox);
                    return;
                }
                if (expected == ExprType.Object && expectedClassName == null && IsPrimitiveCastType(actual))
                {
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.PrimitiveBox);
                    return;
                }
                if (IsPrimitiveCastType(expected) && actual == ExprType.Object && !IsPipeTypeName(actualClassName))
                {
                    Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(FormatType(expected))));
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.PrimitiveCast);
                    return;
                }
                if (expected != actual)
                    throw Error(token, $"Type mismatch: expected {expected}, found {actual}.");

                if (expected is ExprType.Enum or ExprType.Struct or ExprType.Task &&
                    !string.Equals(expectedClassName, actualClassName, StringComparison.Ordinal))
                    throw Error(token, $"Value type mismatch: expected {expectedClassName}, found {actualClassName ?? "unknown type"}.");

                // Decision 0104: an array stored in object is wrapped in a record named by its runtime type.
                if (_forWasm && expected == ExprType.Object && expectedClassName == null &&
                    actualClassName?.EndsWith("[]", StringComparison.Ordinal) == true && IsWasmElementArray(actualClassName))
                {
                    Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString("array:" + RuntimeArrayName(actualClassName))));
                    Emit(EnumOpcode.Syscall, (int)EnumSyscall.ArrayToObject);
                    return;
                }

                // Decision 0091 (13c-1): in direct WASM, object holds class objects and boxes, which are records.
                // Lists, Sets and Maps are records too and may be stored in object.
                if (_forWasm && expected == ExprType.Object && expectedClassName == null && !IsWasmRecordType(actualClassName) &&
                    WasmCollectionName(ExprType.Object, actualClassName) == null)
                    throw Error(token, $"Direct WASM cannot store {actualClassName} in object yet.");

                if (expected == ExprType.Object && IsFunctionTypeName(expectedClassName) && IsFunctionTypeName(actualClassName))
                {
                    if (!IsFunctionTypeAssignable(expectedClassName!, actualClassName!))
                        throw Error(token, $"Type mismatch: expected {expectedClassName}, found {actualClassName}.");
                    return;
                }
                if (expected == ExprType.Object && expectedClassName != null)
                {
                    if (actualClassName == null ||
                        (!string.Equals(expectedClassName, actualClassName, StringComparison.Ordinal) &&
                         !IsClassAssignable(actualClassName, expectedClassName)))
                        throw Error(token, $"Type mismatch: expected {expectedClassName}, found {actualClassName ?? "object"}.");
                }
            }


            private ExprType AdaptByteLiteral(AloeToken token, ExprType expected, ExprType actual, int expressionStart)
            {
                if (expected != ExprType.Byte || actual != ExprType.Int ||
                    expressionStart < 0 || expressionStart >= _code.Count ||
                    _code.Count != expressionStart + 1)
                    return actual;

                var instruction = _code[expressionStart];
                if (instruction.Opcode != EnumOpcode.PushConst ||
                    (uint)instruction.Operand0 >= (uint)_constants.Count ||
                    !_constants[instruction.Operand0].IsInt)
                    return actual;

                var value = _constants[instruction.Operand0].AsInt;
                if (value is < byte.MinValue or > byte.MaxValue)
                    throw Error(token, $"Byte literal must be between {byte.MinValue} and {byte.MaxValue}.");

                _code[expressionStart] = new Instruction(
                    EnumOpcode.PushConst,
                    AddConstant(AloeValue.FromByte((byte)value)));
                return ExprType.Byte;
            }


            private static void RequireBool(AloeToken op, ExprType type)
            {
                if (type != ExprType.Bool)
                    throw Error(
                        op,
                        $"Operator '{op.Lexeme}' requires bool operands.");
            }


            private void EmitIntConstant(long value)
            {
                Emit(
                    EnumOpcode.PushConst,
                    AddConstant(AloeValue.FromInt(value)));
            }


            private void EmitBoolConstant(bool value)
            {
                Emit(
                    EnumOpcode.PushConst,
                    AddConstant(AloeValue.FromBool(value)));
            }


            private static void RequireIntBinary(
                AloeToken op,
                ExprType left,
                ExprType right)
            {
                if (left != ExprType.Int || right != ExprType.Int)
                    throw Error(
                        op,
                        $"Operator '{op.Lexeme}' is supported only for int in the current compiler subset.");
            }


            private static void RequireNumericBinary(
                AloeToken op,
                ExprType left,
                ExprType right)
            {
                if (!IsNumericType(left, right))
                    throw Error(
                        op,
                        IsNumericType(left) && IsNumericType(right)
                            ? $"Operator '{op.Lexeme}' requires compatible numeric operands; decimal and float cannot be mixed."
                            : $"Operator '{op.Lexeme}' requires numeric operands, found {FormatType(left)} and {FormatType(right)}.");
            }


            private static bool IsNumericType(ExprType type)
                => type is ExprType.Byte or ExprType.Int or ExprType.Float or ExprType.Decimal;


            private static bool IsNumericType(ExprType left, ExprType right)
                => IsNumericType(left) && IsNumericType(right) &&
                   !(left == ExprType.Decimal && right == ExprType.Float) &&
                   !(left == ExprType.Float && right == ExprType.Decimal);


            private static ExprType PromoteNumericType(ExprType left, ExprType right)
                => left == ExprType.Decimal || right == ExprType.Decimal
                    ? ExprType.Decimal
                    : left == ExprType.Float || right == ExprType.Float
                        ? ExprType.Float
                        : ExprType.Int;


            private static double ParseFloat(AloeToken token)
            {
                if (!float.TryParse(
                        token.Lexeme,
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out var value) ||
                    !float.IsFinite(value))
                    throw Error(token, $"Invalid float literal '{token.Lexeme}'.");

                return value;
            }


            private static decimal ParseDecimal(AloeToken token)
            {
                var text = token.Lexeme;
                var number = text[..^2];
                if (!decimal.TryParse(
                        number,
                        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,
                        out var value))
                    throw Error(token, $"Invalid decimal literal '{token.Lexeme}'.");

                return value;
            }


            private static long ParseInteger(AloeToken token)
            {
                var text = token.Lexeme;
                var negative = text.StartsWith("-", StringComparison.Ordinal);
                var unsigned = negative ? text[1..] : text;
                ulong magnitude;


                try
                {
                    // Unsigned parsing keeps 0xFFFFFFFFFFFFFFFF from wrapping to -1.
                    if (unsigned.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        magnitude = Convert.ToUInt64(unsigned[2..], 16);
                    else if (unsigned.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
                        magnitude = Convert.ToUInt64(unsigned[2..], 2);
                    else
                        magnitude = ulong.Parse(
                            unsigned,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture);
                }
                catch (OverflowException)
                {
                    throw IntegerLiteralOutOfRange(token);
                }


                if (magnitude > long.MaxValue)
                    throw IntegerLiteralOutOfRange(token);
                return negative ? -(long)magnitude : (long)magnitude;
            }


            private static long ParseInt32Literal(AloeToken token)
            {
                var value = ParseInteger(token);
                if (value is < int.MinValue or > int.MaxValue)
                    throw IntegerLiteralOutOfRange(token);
                return value;
            }


            private static AloeCompileException IntegerLiteralOutOfRange(AloeToken token)
                => Error(token, $"Integer literal '{token.Lexeme}' is outside the int range (-2147483648 to 2147483647).");


            private static string ParseString(AloeToken token)
            {
                var raw = token.Lexeme;


                if (raw.Length < 2 || raw[0] != '"' || raw[^1] != '"')
                    throw Error(token, "Unterminated string literal.");


                var sb = new StringBuilder();


                for (var i = 1; i < raw.Length - 1; i++)
                {
                    var c = raw[i];


                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }


                    if (++i >= raw.Length - 1)
                        throw Error(token, "Invalid string escape.");


                    sb.Append(raw[i] switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        '"' => '"',
                        '\\' => '\\',
                        _ => throw Error(
                            token,
                            $"Unsupported string escape '\\{raw[i]}'.")
                    });
                }


                return sb.ToString();
            }


            private static char ParseChar(AloeToken token)
            {
                var raw = token.Lexeme;
                if (raw.Length < 3 || raw[0] != '\'' || raw[^1] != '\'')
                    throw Error(token, "Unterminated char literal.");

                var text = raw[1..^1];
                if (text.Length == 1)
                    return text[0];

                if (text.Length == 2 && text[0] == '\\')
                    return text[1] switch
                    {
                        '0' => '\0',
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        '\'' => '\'',
                        '\\' => '\\',
                        _ => throw Error(token, $"Unsupported char escape '\\{text[1]}'.")
                    };

                throw Error(token, "A char literal must contain exactly one UTF-16 code unit.");
            }


            private int AddConstant(AloeValue value)
            {
                var index = _constants.Count;
                _constants.Add(value);
                return index;
            }


            private void Emit(EnumOpcode opcode)
                => _code.Add(new Instruction(opcode));


            private void Emit(EnumOpcode opcode, int operand0)
                => _code.Add(new Instruction(opcode, operand0));


            private void Emit(EnumOpcode opcode, int operand0, int operand1)
                => _code.Add(new Instruction(opcode, operand0, operand1));


            private int EmitPlaceholder(EnumOpcode opcode)
            {
                var index = _code.Count;
                _code.Add(new Instruction(opcode, -1));
                return index;
            }


            private void PatchOperand(int instructionIndex, int operand0)
            {
                var old = _code[instructionIndex];
                _code[instructionIndex] =
                    new Instruction(old.Opcode, operand0, old.Operand1);
            }


            private AloeToken Current
                => _tokens[Math.Min(_position, _tokens.Count - 1)];


            private AloeToken Previous
                => _tokens[Math.Max(0, _position - 1)];


            private AloeToken Peek(int offset)
                => _tokens[Math.Min(_position + offset, _tokens.Count - 1)];

            private bool Check(TokenKind kind)
                => Current.Kind == kind;


            private AloeToken Advance()
            {
                var token = Current;
                if (_position < _tokens.Count - 1)
                    _position++;
                return token;
            }


            private AloeToken Expect(TokenKind kind)
            {
                if (!Check(kind))
                    throw Error(
                        Current,
                        $"Expected {kind}, found '{Current.Lexeme}' ({Current.Kind}).");

                return Advance();
            }


            private AloeToken ExpectLexeme(string lexeme)
            {
                if (!string.Equals(
                    Current.Lexeme,
                    lexeme,
                    StringComparison.Ordinal))
                {
                    throw Error(
                        Current,
                        $"Expected '{lexeme}', found '{Current.Lexeme}'.");
                }

                return Advance();
            }


            private static AloeCompileException Error(
                AloeToken token,
                string message)
                => new(message, token);
        }
    }
}
