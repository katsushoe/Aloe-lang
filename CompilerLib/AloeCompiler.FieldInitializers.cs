using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    // Decision 0075: `field name: Type = initializer;` on class and struct instance fields.
    // Each initializer becomes an internal function without this, parameters or instance members;
    // a class initializer is static code of its class, a struct initializer is a free function.
    private sealed partial class Parser
    {
        // position at '='; leaves position at the terminating ';'.
        private FunctionSignature CollectFieldInitializer(ref int position, string functionName, AloeToken fieldName,
            ExprType type, string? typeName, string? declaringClass)
        {
            position++; // =
            var start = position;
            var depth = 0;
            while (depth > 0 || TokenAt(position).Kind != TokenKind.Semicolon)
            {
                var token = TokenAt(position);
                if (token.Kind == TokenKind.EndOfFile)
                    throw Error(fieldName, $"Unexpected end of file in the initializer of field '{fieldName.Lexeme}'.");
                // decision 0094 part 2: this in a guarded lambda is the owner at the call, not the object being made
                if (token.Lexeme == "this" && TokenAt(start).Lexeme != "guarded")
                    throw Error(token, "Field initializers cannot use this or instance members; assign the value in construct(...).");
                if (token.Kind is TokenKind.LParen or TokenKind.LBrace or TokenKind.LBracket) depth++;
                else if (token.Kind is TokenKind.RParen or TokenKind.RBrace or TokenKind.RBracket) depth--;
                position++;
            }
            if (start == position)
                throw Error(TokenAt(position), $"Field '{fieldName.Lexeme}' needs an initializer value.");
            var function = new FunctionSignature(functionName, _functions.Count, Array.Empty<ParameterSignature>(), type,
                start, position, false, DeclaringClass: declaringClass, ReturnClassName: typeName,
                IsStaticMethod: declaringClass != null, IsFieldInitializer: true);
            _functions.Add(function);
            return function;
        }

        private bool CompileFieldInitializer(FunctionSignature function)
        {
            if (!function.IsFieldInitializer) return false;
            var valueToken = Current;
            var start = _code.Count;
            _expectedGuardedOwner = function.DeclaringClass;
            var actual = ParseExpectedExpression(function.ReturnType, function.ReturnClassName);
            actual = AdaptByteLiteral(valueToken, function.ReturnType, actual, start);
            RequireAssignable(valueToken, function.ReturnType, actual, function.ReturnClassName, _lastExpressionClassName);
            if (_position != function.BodyEnd)
                throw Error(Current, "Expected ';' after the field initializer.");
            Emit(EnumOpcode.Return);
            return true;
        }

        // Runs before the class's own constructor body (and for classes without a constructor at new).
        private void EmitClassFieldInitializers(ClassSignature classInfo, int objectSlot)
        {
            foreach (var field in classInfo.Fields)
            {
                if (field.Initializer == null) continue;
                Emit(EnumOpcode.LoadLocal, objectSlot);
                EmitIntConstant(field.Index);
                Emit(EnumOpcode.Call, field.Initializer.Index);
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.ObjectFieldSet);
            }
        }

        private static void RequireWritableStructField(AloeToken member, FieldSignature field)
        {
            if (field.IsReadOnly && IsResultTypeName(field.DeclaringStruct))
                throw Error(member, $"{field.DeclaringStruct}.{field.Name} is read-only; create a new value with Result.Ok or Result.Err.");
            if (field.IsReadOnly && field.DeclaringStruct == "Error")
                throw Error(member, $"Error.{field.Name} is set by the VM and is read-only.");
            if (field.IsReadOnly)
                throw Error(member, $"readonly struct field '{field.Name}' can be assigned only through this in the constructor of '{field.DeclaringStruct}'.");
        }
    }
}
