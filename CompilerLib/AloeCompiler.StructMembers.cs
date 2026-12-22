using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

// Decision 0107: struct property setters and field-by-field == and !=. Both compile to ordinary functions, so the VM,
// AloeBC and syscalls do not change.
public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private readonly Dictionary<string, FunctionSignature> _structEqualities = new(StringComparer.Ordinal);

        // A setter is a function (this, value) that returns the changed struct; the assignment stores that result back.
        private FunctionSignature? CollectStructSetter(StructSignature signature, AloeToken property, ExprType type,
            string? className, ref int position)
        {
            if (TokenAt(position).Lexeme != "set") return null;
            var token = TokenAt(position++);
            var (start, end) = ScanStructAccessorBody(signature, property, ref position);
            var value = new AloeToken(TokenKind.Identifier, "value", token.Position, token.Line, token.Column, token.SourcePath);
            var setter = new FunctionSignature($"{signature.Name}.set.{property.Lexeme}", _functions.Count,
                new[] { new ParameterSignature(value, type, className) }, ExprType.Struct, start, end, false,
                ReturnClassName: signature.Name, DeclaringStruct: signature.Name, IsStructSetter: true);
            _functions.Add(setter);
            return setter;
        }

        private void ParseStructSetterThisAssignment()
        {
            Advance(); // this
            Expect(TokenKind.Dot);
            ParseStructFieldAssignment(new LocalInfo(0, ExprType.Struct, _currentFunction!.DeclaringStruct),
                Expect(TokenKind.Identifier));
        }

        private void ParseStructSetterReturn()
        {
            Advance(); // return
            if (!Check(TokenKind.Semicolon))
                throw Error(Current, $"Property setter '{_currentFunction!.Name}' must use 'return;'.");
            Expect(TokenKind.Semicolon);
            EmitStructSetterReturn();
        }

        private void EmitStructSetterReturn()
        {
            Emit(EnumOpcode.LoadLocal, 0);
            Emit(EnumOpcode.Return);
        }

        private PropertySignature? FindStructProperty(string? structName, AloeToken member)
            => structName != null && _structs.TryGetValue(structName, out var signature)
                ? signature.Properties.FirstOrDefault(property => property.Name == member.Lexeme) : null;

        private FieldSignature ResolveAssignedStructField(string? structName, AloeToken member)
        {
            if (FindStructProperty(structName, member) != null)
                throw Error(member, $"Property '{structName}.{member.Lexeme}' returns a copy; assign a whole value to the property instead of one of its fields.");
            var field = ResolveStructField(structName, member);
            RequireWritableStructField(member, field);
            return field;
        }

        /// <summary>Both structs are on the stack, evaluated once from left to right.</summary>
        private ExprType EmitStructComparison(AloeToken op, ExprType leftType, string? leftName, ExprType rightType, string? rightName)
        {
            if (op.Kind is not (TokenKind.EqualEqual or TokenKind.BangEqual))
                throw Error(op, $"Structs support only == and !=, not '{op.Lexeme}'.");
            if (leftType != rightType || leftName == null || !string.Equals(leftName, rightName, StringComparison.Ordinal))
                throw Error(op, $"Cannot compare {leftName ?? FormatType(leftType)} and {rightName ?? FormatType(rightType)} with '{op.Lexeme}'; both sides must be the same struct type.");
            Emit(EnumOpcode.Call, StructEquality(op, leftName).Index);
            if (op.Kind == TokenKind.BangEqual)
            {
                EmitBoolConstant(false);
                Emit(EnumOpcode.CmpEq);
            }
            _lastExpressionClassName = null;
            return ExprType.Bool;
        }

        // One comparison function for each compared struct type, appended while compiling like a lambda (decision 0094).
        private FunctionSignature StructEquality(AloeToken op, string structName)
        {
            if (_structEqualities.TryGetValue(structName, out var equality)) return equality;
            if (structName is "Error" or "ExceptionInfo" || IsResultTypeName(structName) || IsExceptionType(structName))
                throw Error(op, $"'{structName}' values cannot be compared; compare their members.");
            foreach (var field in _structs[structName].Fields)
                if (field.Type == ExprType.Struct) StructEquality(op, field.ClassName!);
            AloeToken Name(string name) => new(TokenKind.Identifier, name, op.Position, op.Line, op.Column, op.SourcePath);
            equality = new FunctionSignature($"{structName}.$equals", _functions.Count,
                new[] { new ParameterSignature(Name("left"), ExprType.Struct, structName), new ParameterSignature(Name("right"), ExprType.Struct, structName) },
                ExprType.Bool, _position, _position, false, IsStructEquality: true);
            _functions.Add(equality);
            _structEqualities.Add(structName, equality);
            return equality;
        }

        private bool CompileStructEquality(FunctionSignature function)
        {
            if (!function.IsStructEquality) return false;
            foreach (var field in _structs[function.Parameters[0].ClassName!].Fields)
            {
                Emit(EnumOpcode.LoadLocal, 0);
                EmitStructGet(field);
                Emit(EnumOpcode.LoadLocal, 1);
                EmitStructGet(field);
                if (field.Type == ExprType.Struct)
                {
                    Emit(EnumOpcode.Call, _structEqualities[field.ClassName!].Index);
                    EmitBoolConstant(false);
                    Emit(EnumOpcode.CmpEq);
                }
                else Emit(EnumOpcode.CmpNe);
                Emit(EnumOpcode.If); // the first different field decides
                EmitBoolConstant(false);
                Emit(EnumOpcode.Return);
                Emit(EnumOpcode.End);
            }
            EmitBoolConstant(true);
            Emit(EnumOpcode.Return);
            return true;
        }
    }
}
