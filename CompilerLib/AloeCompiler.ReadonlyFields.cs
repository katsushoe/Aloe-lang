using Aloe.CompilerLib.Lexer;

using Aloe.CommonLib.Constants;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private (FieldSignature Field, bool ThroughThis)? _referenceTargetFieldRead;

        private void EmitClassFieldRead(FieldSignature field, bool throughThis)
        {
            // Direct WASM needs the field's kind to unbox it; the VM ignores the second operand.
            Emit(EnumOpcode.Syscall, (int)(field.Type == ExprType.Object && !IsPipeTypeName(field.ClassName)
                ? EnumSyscall.ReferenceFieldGet : EnumSyscall.ObjectFieldGet), WasmFieldKindOperand(field.Type, field.ClassName));
            _referenceTargetFieldRead = (field, throughThis);
        }

        private void RequireWritableField(AloeToken name, FieldSignature field, bool throughThis)
        {
            if (!field.IsReadOnly) return;
            if (throughThis && _currentFunction is { IsConstructor: true } function &&
                string.Equals(function.DeclaringClass, field.DeclaringClass, StringComparison.Ordinal)) return;
            throw Error(name, $"readonly field '{field.Name}' can be assigned only through this in its declaring class constructor.");
        }
    }
}
