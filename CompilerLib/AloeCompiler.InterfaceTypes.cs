using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private bool IsClassOrInterface(string? name)
            => name != null && (_classes.ContainsKey(name) || _interfaces.ContainsKey(name) || _typeDeclarations.ContainsKey(name));

        private void CollectInterfaceParents(InterfaceSignature target, ref int position)
        {
            if (TokenAt(position).Lexeme != "extends")
                return;
            position++;
            while (true)
            {
                var parentToken = TokenAt(position++);
                RequireTypeDeclaration(parentToken);
                if (_traits.ContainsKey(parentToken.Lexeme))
                    throw Error(parentToken, $"Interfaces cannot extend trait '{parentToken.Lexeme}'.");
                if (parentToken.Kind != TokenKind.Identifier ||
                    !_interfaces.TryGetValue(parentToken.Lexeme, out var parent))
                    throw Error(parentToken, "Interface parents must be declared interfaces.");
                if (target.Parents.Contains(parent.Name, StringComparer.Ordinal))
                    throw Error(parentToken, $"Interface parent '{parent.Name}' is listed more than once.");
                target.Parents.Add(parent.Name);
                MergeInheritedPropertyContracts(target, parent, parentToken);
                foreach (var required in parent.Methods)
                {
                    var existing = target.Methods.FirstOrDefault(method => method.Name == required.Name);
                    if (existing == null && target.Properties.Any(property => property.Name == required.Name))
                        throw Error(parentToken, $"Inherited interface member '{required.Name}' is both a method and a property in '{target.Name}'.");
                    if (existing == null)
                        target.Methods.Add(required);
                    else if (!HasMatchingMethodSignature(existing.Function, required.Function.Parameters,
                                 required.Function.ReturnType, required.Function.ReturnClassName))
                        throw Error(parentToken, $"Inherited interface method '{required.Name}' has conflicting signatures in '{target.Name}'.");
                }
                if (TokenAt(position).Kind != TokenKind.Comma)
                    break;
                position++;
            }
        }

        private bool IsInterfaceAssignable(string actualName, string expectedName)
        {
            var pending = new Stack<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            pending.Push(actualName);
            while (pending.TryPop(out var name))
            {
                if (!visited.Add(name) || !_interfaces.TryGetValue(name, out var interfaceInfo))
                    continue;
                if (name == expectedName)
                    return true;
                foreach (var parent in interfaceInfo.Parents)
                    pending.Push(parent);
            }
            return false;
        }

        private ExprType ParseReferenceTypeTest(ExprType operandType, string? operandClassName)
        {
            var operatorToken = Advance();
            if (operandType == ExprType.Struct && IsExceptionValueType(operandClassName))
                return ParseExceptionTypeTest(operatorToken);
            if (operandType != ExprType.Object || IsPipeTypeName(operandClassName))
                throw Error(operatorToken, "The 'is' operator requires a class/object/array reference operand.");

            var targetType = ParseTypeName(out var targetName);
            if (targetType != ExprType.Object)
                throw Error(operatorToken, "The 'is' operator supports reference-type targets only.");

            if (_forWasm) PrepareWasmObjectCast(operatorToken, operandType, operandClassName, targetName);
            var descriptor = ReferenceCastDescriptor(operatorToken, targetName);
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(descriptor)));
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ObjectTryCast);

            // In direct WASM a successful test yields an array, List, Set or Map as its own type (decision 0104), and any
            // other target as a record (decision 0126).
            var resultName = !_forWasm ? operandClassName
                : IsWasmArray(targetName) || WasmCollectionName(ExprType.Object, targetName) != null ? targetName : null;
            var result = DeclareImplicitLocal($"$typeTestValue${_nextLocalSlot}", ExprType.Object, resultName);
            var success = DeclareImplicitLocal($"$typeTestSuccess${_nextLocalSlot}", ExprType.Bool);
            Emit(EnumOpcode.StoreLocal, success.Slot);
            Emit(EnumOpcode.StoreLocal, result.Slot);
            Emit(EnumOpcode.LoadLocal, success.Slot);
            _lastExpressionClassName = null;
            return ExprType.Bool;
        }

    }
}
