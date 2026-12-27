using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    /// <summary>Decision 0123: new T[n] and Array.fill(array, value).</summary>
    private sealed partial class Parser
    {
        private ExprType ParseNewArray()
        {
            var token = Advance(); // new
            var typeToken = Current;
            var position = _position;
            var type = ScanSingleType(ref position, allowVoid: false, out var typeName);
            _position = position;
            var elementName = type is ExprType.Enum or ExprType.Struct || type == ExprType.Object && typeName != null ? typeName! : FormatType(type);
            if (!TryGetArrayElementType(elementName + "[]", out _))
                throw Error(typeToken, $"Arrays cannot have elements of type '{elementName}'.");

            Expect(TokenKind.LBracket);
            if (Check(TokenKind.RBracket)) throw Error(Current, "new T[n] requires the number of elements.");
            var lengthToken = Current;
            RequireAssignable(lengthToken, ExprType.Int, ParseExpectedExpression(ExprType.Int));
            Expect(TokenKind.RBracket);
            while (Check(TokenKind.LBracket))
            {
                Advance();
                if (!Check(TokenKind.RBracket))
                    throw Error(Current, "Only the first length can be given; create the inner arrays separately, as in 'a[i] = new int[m];'.");
                Advance();
                elementName += "[]";
                type = ExprType.Object;
            }
            var arrayName = elementName + "[]";
            if (_forWasm && TypeMetadataKind(ExprType.Object, arrayName) == null)
                throw Error(token, "Direct WASM does not support this array, List or Set element type.");

            // The length is evaluated first; a struct value may run field initializers.
            var length = DeclareImplicitLocal($"$arrayLength${_nextLocalSlot}", ExprType.Int);
            Emit(EnumOpcode.StoreLocal, length.Slot);
            EmitFirstValue(typeToken, type, elementName, isElement: true);
            Emit(EnumOpcode.LoadLocal, length.Slot);
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(RuntimeArrayName(arrayName))));
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ArrayNew);
            _lastExpressionClassName = arrayName;
            return ExprType.Object;
        }

        private void EmitFirstValue(AloeToken token, ExprType type, string? name, bool isElement)
        {
            switch (type)
            {
                case ExprType.Int: EmitIntConstant(0); break;
                case ExprType.Bool: EmitValue(AloeValue.FromBool(false)); break;
                case ExprType.Byte: EmitValue(AloeValue.FromByte(0)); break;
                case ExprType.Char: EmitValue(AloeValue.FromChar('\0')); break;
                case ExprType.Float: EmitValue(AloeValue.FromFloat(0)); break;
                case ExprType.Decimal: EmitValue(AloeValue.FromDecimal(0)); break;
                case ExprType.String: EmitValue(AloeValue.FromString(string.Empty)); break;
                case ExprType.Enum:
                    if (!_enumMembers[name!].ContainsValue(0))
                        throw Error(token, $"new T[n] needs a first value, but enum '{name}' has no member with the value 0; use an array literal.");
                    EmitIntConstant(0);
                    break;
                case ExprType.Struct when _structs.TryGetValue(name!, out var signature) && !IsExceptionType(name!):
                    // Direct WASM reads the fields of StructCreate from locals, as in a struct literal.
                    var slots = new List<int>();
                    foreach (var field in signature.Fields)
                    {
                        if (field.Initializer != null) Emit(EnumOpcode.Call, field.Initializer.Index);
                        else EmitFirstValue(token, field.Type, field.ClassName, isElement: false);
                        var temp = DeclareImplicitLocal($"$struct${_nextLocalSlot}", field.Type, field.ClassName);
                        Emit(EnumOpcode.StoreLocal, temp.Slot);
                        slots.Add(temp.Slot);
                    }
                    EmitValue(AloeValue.FromString(name!));
                    foreach (var slot in slots) Emit(EnumOpcode.LoadLocal, slot);
                    Emit(EnumOpcode.StructCreate, signature.Fields.Count);
                    break;
                case ExprType.Object when isElement: Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceInvalid); break;
                default: throw Error(token, $"new T[n] has no first value for '{name}'; use an array literal.");
            }
        }

        private void EmitValue(AloeValue value) => Emit(EnumOpcode.PushConst, AddConstant(value));

        private bool IsArrayStaticCall()
            => Current.Kind == TokenKind.Identifier && Current.Lexeme == "Array" && Peek(1).Kind == TokenKind.Dot &&
               !TryResolveLocal("Array", out _) && !_classes.ContainsKey("Array") && !_structs.ContainsKey("Array") &&
               !_enumMembers.ContainsKey("Array") && !_interfaces.ContainsKey("Array");

        private void ParseArrayFill(bool isStatement)
        {
            var token = Advance(); // Array
            Expect(TokenKind.Dot);
            var member = Expect(TokenKind.Identifier);
            if (member.Lexeme != "fill") throw Error(member, $"Array has no static member '{member.Lexeme}'; its only static member is fill.");
            if (!isStatement) throw Error(token, "Array.fill returns no value; use it as a statement.");
            if (_currentFunction?.IsPropertyGetter == true)
                throw Error(token, "Property getters cannot assign array elements.");
            const string arguments = "Array.fill takes an array and a value.";
            Expect(TokenKind.LParen);
            if (Check(TokenKind.RParen)) throw Error(Current, arguments);
            var arrayToken = Current;
            var arrayType = ParseExpression();
            var arrayName = _lastExpressionClassName;
            if (arrayType != ExprType.Object || arrayName?.EndsWith("[]", StringComparison.Ordinal) != true ||
                !TryGetArrayElementType(arrayName, out var elementType))
                throw Error(arrayToken, "The first argument of Array.fill must be an array.");
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ReferenceRequireLive);
            if (!Check(TokenKind.Comma)) throw Error(Current, arguments);
            Advance();
            var elementName = elementType is ExprType.Enum or ExprType.Struct or ExprType.Object ? arrayName[..^2] : null;
            if (elementName == "object") elementName = null;
            var valueToken = Current;
            var start = _code.Count;
            var actual = ParseExpectedExpression(elementType, elementName);
            actual = AdaptByteLiteral(valueToken, elementType, actual, start);
            RequireAssignable(valueToken, elementType, actual, elementName, _lastExpressionClassName);
            if (!Check(TokenKind.RParen)) throw Error(Current, arguments);
            Advance();
            Expect(TokenKind.Semicolon);
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ArrayFill);
            _lastExpressionClassName = null;
        }
    }
}
