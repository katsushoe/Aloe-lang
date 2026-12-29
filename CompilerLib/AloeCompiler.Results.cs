using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

// Decision 0068: Result<T>, Error, filter outputs of pipe<Result<T>>, failure pass-through and filter `on error`.
// Result<T> is the built-in struct "Result<T>" { IsOk, Value, Error } (all readonly; the unused slot holds false).
public sealed partial class AloeCompiler
{
    private sealed record FilterErrorHandler(string ExceptionType, FunctionSignature Function);

    // standardNames key prefix the module resolver uses for a declaration's fully qualified name.
    internal const string QualifiedNamePrefix = "$qualified$";

    private sealed partial class Parser
    {
        // The Result<T> an expression is expected to produce; only the factory at the very start of that expression uses it.
        private string? _expectedResultName;
        private int _expectedResultPosition = -1;

        private static bool IsResultTypeName(string? name)
            => name != null && name.StartsWith("Result<", StringComparison.Ordinal);

        private static bool IsResultPipeName(string? name)
            => name != null && name.StartsWith("pipe<Result<", StringComparison.Ordinal);

        private void RegisterErrorStruct()
            => _structs.Add("Error", new StructSignature("Error", new()
            {
                new FieldSignature("code", 0, ExprType.String),
                new FieldSignature("message", 1, ExprType.String),
                new FieldSignature("cause", 2, ExprType.Struct, "ExceptionInfo"),
                new FieldSignature("filter", 3, ExprType.String, IsReadOnly: true, DeclaringStruct: "Error"),
                new FieldSignature("stage", 4, ExprType.Int, IsReadOnly: true, DeclaringStruct: "Error"),
                // Hidden (not a source identifier): true once the VM has fixed the failure's origin.
                new FieldSignature("$origin", 5, ExprType.Bool, IsReadOnly: true, DeclaringStruct: "Error")
            }));

        // position at '<' after "Result"; a closing '>>' may also close an enclosing pipe<...>.
        private string ScanResultType(ref int position, out bool outerGreaterConsumed)
        {
            ExpectAt(ref position, TokenKind.Less);
            var innerToken = TokenAt(position);
            if (innerToken.Lexeme == "Result" && TokenAt(position + 1).Kind == TokenKind.Less)
                throw Error(innerToken, "Result<T> cannot hold another Result.");
            var innerType = ScanSingleType(ref position, allowVoid: false, out var innerName);
            if (!IsResultValueType(innerType))
                throw Error(innerToken, "Result<T> holds int, byte, char, float, decimal, bool, string, enum and struct values.");
            outerGreaterConsumed = false;
            if (TokenAt(position).Kind == TokenKind.ShiftRight)
            {
                position++;
                outerGreaterConsumed = true;
            }
            else ExpectAt(ref position, TokenKind.Greater);
            return EnsureResultType(innerType, innerName);
        }

        private static bool IsResultValueType(ExprType type)
            => type is ExprType.Int or ExprType.Byte or ExprType.Char or ExprType.Float or ExprType.Decimal or
                ExprType.Bool or ExprType.String or ExprType.Enum or ExprType.Struct;

        private string EnsureResultType(ExprType type, string? className)
        {
            var name = $"Result<{(type is ExprType.Enum or ExprType.Struct ? className : FormatType(type))}>";
            if (!_structs.ContainsKey(name))
                _structs.Add(name, new StructSignature(name, new()
                {
                    new FieldSignature("IsOk", 0, ExprType.Bool, IsReadOnly: true, DeclaringStruct: name),
                    new FieldSignature("Value", 1, type, type is ExprType.Enum or ExprType.Struct ? className : null,
                        IsReadOnly: true, DeclaringStruct: name),
                    new FieldSignature("Error", 2, ExprType.Struct, "Error", IsReadOnly: true, DeclaringStruct: name)
                }));
            return name;
        }

        private bool IsResultFactory()
            => Current.Lexeme == "Result" && Peek(1).Kind == TokenKind.Dot && Peek(2).Lexeme is "Ok" or "Err" &&
               Peek(3).Kind == TokenKind.LParen && !TryResolveLocal("Result", out _) &&
               !_structs.ContainsKey("Result") && !_classNames.Contains("Result");

        // Result.Ok(value) infers T from the value unless a Result<T> is expected; Result.Err(error) needs the expected type.
        private ExprType ParseResultFactory()
        {
            var expected = _expectedResultPosition == _position ? _expectedResultName : null;
            Advance(); // Result
            Expect(TokenKind.Dot);
            var kind = Advance();
            Expect(TokenKind.LParen);
            var argumentToken = Current;
            var start = _code.Count;
            string name;
            if (kind.Lexeme == "Ok")
            {
                ExprType valueType;
                string? valueName;
                if (expected != null)
                {
                    var valueField = _structs[expected].Fields[1];
                    var actual = ParseExpectedExpression(valueField.Type, valueField.ClassName);
                    var actualName = _lastExpressionClassName;
                    actual = AdaptByteLiteral(argumentToken, valueField.Type, actual, start);
                    RequireAssignable(argumentToken, valueField.Type, actual, valueField.ClassName, actualName);
                    (valueType, valueName, name) = (valueField.Type, valueField.ClassName, expected);
                }
                else
                {
                    valueType = ParseExpression();
                    valueName = _lastExpressionClassName;
                    if (!IsResultValueType(valueType))
                        throw Error(argumentToken, "Result<T> holds int, byte, char, float, decimal, bool, string, enum and struct values.");
                    name = EnsureResultType(valueType, valueType is ExprType.Enum or ExprType.Struct ? valueName : null);
                }
                Expect(TokenKind.RParen);
                var temp = DeclareImplicitLocal($"$result${_nextLocalSlot}", valueType, valueName);
                Emit(EnumOpcode.StoreLocal, temp.Slot);
                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(name)));
                EmitBoolConstant(true);
                Emit(EnumOpcode.LoadLocal, temp.Slot);
                EmitBoolConstant(false);
            }
            else
            {
                name = expected ?? throw Error(kind,
                    "Result.Err needs a known Result<T> type: a declared variable type, a parameter or return type, or a pipe<Result<T>> write.");
                var actual = ParseExpectedExpression(ExprType.Struct, "Error");
                RequireAssignable(argumentToken, ExprType.Struct, actual, "Error", _lastExpressionClassName);
                Expect(TokenKind.RParen);
                var temp = DeclareImplicitLocal($"$result${_nextLocalSlot}", ExprType.Struct, "Error");
                Emit(EnumOpcode.StoreLocal, temp.Slot);
                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(name)));
                EmitBoolConstant(false);
                EmitBoolConstant(false);
                Emit(EnumOpcode.LoadLocal, temp.Slot);
            }
            Emit(EnumOpcode.StructCreate, 3);
            _lastExpressionClassName = name;
            return ExprType.Struct;
        }

        // output.write(value) on pipe<Result<T>>: a T value is written as Ok(value); a Result<T> is written as is.
        private void ParseResultPipeWrite(AloeToken member, string resultName)
        {
            var valueField = _structs[resultName].Fields[1];
            var token = Current;
            var start = _code.Count;
            var actual = ParseExpectedExpression(ExprType.Struct, resultName);
            var actualName = _lastExpressionClassName;
            if (actual == ExprType.Struct && actualName == resultName)
                return;
            actual = AdaptByteLiteral(token, valueField.Type, actual, start);
            if (actual != valueField.Type || actual is ExprType.Enum or ExprType.Struct && actualName != valueField.ClassName)
                throw Error(member, $"pipe<{resultName}>.write expects {FormatValueName(valueField)} or {resultName}, found {(actual is ExprType.Enum or ExprType.Struct ? actualName : FormatType(actual))}.");
            var temp = DeclareImplicitLocal($"$result${_nextLocalSlot}", valueField.Type, valueField.ClassName);
            Emit(EnumOpcode.StoreLocal, temp.Slot);
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(resultName)));
            EmitBoolConstant(true);
            Emit(EnumOpcode.LoadLocal, temp.Slot);
            EmitBoolConstant(false);
            Emit(EnumOpcode.StructCreate, 3);
        }

        private static string FormatValueName(FieldSignature field)
            => field.Type is ExprType.Enum or ExprType.Struct ? field.ClassName! : FormatType(field.Type);

        // Error { code, message[, cause] }: cause defaults to an empty ExceptionInfo and accepts exception values;
        // filter and stage are set by the VM.
        private void RejectVmErrorField(AloeToken member, FieldSignature field)
        {
            if (field.Name is "filter" or "stage")
                throw Error(member, "Error.filter and Error.stage are set by the VM when a failure is written to a filter output.");
        }

        private string? ConvertExceptionCause(ExprType actual, string? actualName)
        {
            if (actual != ExprType.Struct || !IsExceptionType(actualName))
                return actualName;
            var temp = DeclareImplicitLocal($"$cause${_nextLocalSlot}", ExprType.Struct, actualName);
            Emit(EnumOpcode.StoreLocal, temp.Slot);
            if (_forWasm) // decision 0126: direct WASM reads the fields of StructCreate from locals, as in a struct literal
            {
                Emit(EnumOpcode.LoadLocal, temp.Slot);
                _code.Add(new Instruction(EnumOpcode.StructGet, 0, (int)EnumValueKind.String));
                var message = StoreLiteralTemp(ExprType.String, null);
                Emit(EnumOpcode.LoadLocal, temp.Slot);
                _code.Add(new Instruction(EnumOpcode.StructGet, 1, (int)EnumValueKind.String));
                var typeName = StoreLiteralTemp(ExprType.String, null);
                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString("ExceptionInfo")));
                Emit(EnumOpcode.LoadLocal, message);
                Emit(EnumOpcode.LoadLocal, typeName);
                Emit(EnumOpcode.StructCreate, 2);
                return "ExceptionInfo";
            }
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString("ExceptionInfo")));
            Emit(EnumOpcode.LoadLocal, temp.Slot);
            _code.Add(new Instruction(EnumOpcode.StructGet, 0, 0)); // Message
            Emit(EnumOpcode.LoadLocal, temp.Slot);
            _code.Add(new Instruction(EnumOpcode.StructGet, 1, 0)); // TypeName
            Emit(EnumOpcode.StructCreate, 2);
            return "ExceptionInfo";
        }

        private void AddErrorLiteralDefaults(Dictionary<string, int> slots)
        {
            if (!slots.ContainsKey("cause"))
            {
                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString("ExceptionInfo")));
                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(string.Empty)));
                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(string.Empty)));
                Emit(EnumOpcode.StructCreate, 2);
                slots.Add("cause", StoreLiteralTemp(ExprType.Struct, "ExceptionInfo"));
            }
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(string.Empty)));
            slots.Add("filter", StoreLiteralTemp(ExprType.String, null));
            EmitIntConstant(0);
            slots.Add("stage", StoreLiteralTemp(ExprType.Int, null));
            EmitBoolConstant(false);
            slots.Add("$origin", StoreLiteralTemp(ExprType.Bool, null));
        }

        private int StoreLiteralTemp(ExprType type, string? className)
        {
            var temp = DeclareImplicitLocal($"$struct${_nextLocalSlot}", type, className);
            Emit(EnumOpcode.StoreLocal, temp.Slot);
            return temp.Slot;
        }

        // on error (e: ExceptionType): Error { ... }  -- position at "on", after the bound block of a filter.
        private FilterErrorHandler CollectFilterErrorHandler(AloeToken filterName, ref int position, int ordinal)
        {
            var onToken = TokenAt(position);
            position += 2; // on error
            ExpectAt(ref position, TokenKind.LParen);
            var parameterName = TokenAt(position++);
            if (parameterName.Kind != TokenKind.Identifier)
                throw Error(parameterName, "Expected the exception parameter name of 'on error'.");
            ExpectAt(ref position, TokenKind.Colon);
            var exceptionType = TokenAt(position++);
            if (!_exceptionTypes.ContainsKey(exceptionType.Lexeme))
                throw Error(exceptionType, "'on error' handles an exception type: a built-in or declared exception.");
            ExpectAt(ref position, TokenKind.RParen);
            ExpectAt(ref position, TokenKind.Colon);
            var returnType = TokenAt(position++);
            if (returnType.Lexeme != "Error")
                throw Error(returnType, "A filter 'on error' handler returns Error.");
            ExpectAt(ref position, TokenKind.LBrace);
            var bodyStart = position;
            var depth = 1;
            while (depth > 0)
            {
                var token = TokenAt(position);
                if (token.Kind == TokenKind.EndOfFile)
                    throw Error(onToken, $"Unexpected end of file in an 'on error' handler of filter '{filterName.Lexeme}'.");
                if (token.Kind == TokenKind.LBrace) depth++;
                else if (token.Kind == TokenKind.RBrace) depth--;
                position++;
            }
            var function = new FunctionSignature($"$filter${filterName.Lexeme}.$onError{ordinal}", _functions.Count,
                new[] { new ParameterSignature(parameterName, ExprType.Struct, exceptionType.Lexeme) }, ExprType.Struct,
                bodyStart, position - 1, false, ReturnClassName: "Error", IsErrorHandler: true);
            _functions.Add(function);
            return new FilterErrorHandler(exceptionType.Lexeme, function);
        }

        private IEnumerable<string> FilterErrorHandlerLines()
        {
            foreach (var filter in _filterByName.Values)
            {
                if (filter.ErrorHandlers == null || filter.Function == null) continue;
                foreach (var handler in filter.ErrorHandlers)
                {
                    var descriptor = TryGetDeclaredExceptionCatch(handler.ExceptionType, out _)
                        ? "exception:" + handler.ExceptionType : handler.ExceptionType;
                    yield return string.Join('\t', "filter", filter.Name, descriptor,
                        handler.Function.Index.ToString(System.Globalization.CultureInfo.InvariantCulture), "0");
                }
            }
        }

        // A user filter with a Result output, or one fed a Result stream through its plain pipe<T> input.
        private void EmitResultFilterBinding(FilterSignature filter, int inputSlot, int outputSlot, int stage, bool unwrap)
        {
            Emit(EnumOpcode.LoadLocal, inputSlot);
            Emit(EnumOpcode.LoadLocal, outputSlot);
            var schema = System.Text.Json.JsonSerializer.Serialize(new
            {
                type = filter.Name,
                filter = StandardNamesValue.GetValueOrDefault(QualifiedNamePrefix + filter.Name) ?? filter.Name,
                stage,
                unwrap
            });
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(schema)));
            EmitIntConstant(filter.FunctionIndex);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.PipeBindResultFilter);
        }
    }
}
