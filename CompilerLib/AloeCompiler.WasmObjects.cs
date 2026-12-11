using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        /// <summary>Decision 0089 (13a): source classes (not Tasks) and interfaces are WasmGC records in direct WASM.</summary>
        private bool IsWasmObjectType(string? name)
            => name != null && (_classes.TryGetValue(name, out var classInfo) && !classInfo.IsTask && !IsExternOnlyClass(classInfo) ||
                _interfaces.ContainsKey(name));

        /// <summary>The value kind that direct WASM needs to unbox a field; the VM ignores it, so VM code keeps 0.</summary>
        private int WasmKindOperand(ExprType type, string? className)
            => _forWasm ? (int)(TypeMetadataKind(type, className) ?? EnumValueKind.Unknown) : 0;

        /// <summary>Direct WASM needs the type of every local, including the hidden temporaries the VM leaves untyped.</summary>
        private void DeclareWasmTemp(int slot, ExprType type, string? className)
        {
            _localTypes[slot] = type;
            _declaredLocals[slot] = new LocalInfo(slot, type, className);
        }

        /// <summary>Direct WASM type tests and casts support class and interface targets only.</summary>
        private void RequireWasmObjectCast(AloeToken token, ExprType operandType, string? operandName, string? targetName)
        {
            if (operandType != ExprType.Object || !IsWasmRecordType(operandName) || !IsWasmRecordType(targetName))
                throw Error(token, "Direct WASM supports reference type tests and casts only between class, interface, object and box types.");
        }

        /// <summary>Decision 0091 (13c-1): object and the named boxes are records too.</summary>
        private bool IsWasmRecordType(string? name) => name == null || IsWasmObjectType(name) || TryGetNamedBoxType(name, out _);
    }
}
