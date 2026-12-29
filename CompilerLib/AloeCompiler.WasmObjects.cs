using Aloe.CommonLib;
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

        /// <summary>
        /// Decision 0106: the second operand of a virtual call whose type no class implements. Direct WASM normally takes
        /// the result kind from an implementation; here it is given as for a class field, or 0 for void. VM code keeps 0.
        /// </summary>
        private int WasmDispatchResultOperand(ExprType type, string? className)
            => !_forWasm || type == ExprType.Void ? 0 : WasmFieldKindOperand(type, className);

        /// <summary>Direct WASM needs the type of every local, including the hidden temporaries the VM leaves untyped.</summary>
        private void DeclareWasmTemp(int slot, ExprType type, string? className)
        {
            _localTypes[slot] = type;
            _declaredLocals[slot] = new LocalInfo(slot, type, className);
        }

        /// <summary>
        /// Direct WASM type tests and casts support class, interface, object, box, array, List, Set and Map targets. Decision
        /// 0126: the operand may have any type that object can hold; an array is stored in object first.
        /// </summary>
        private void PrepareWasmObjectCast(AloeToken token, ExprType operandType, string? operandName, string? targetName)
        {
            if (operandType != ExprType.Object || !CanWasmObjectHold(operandName) ||
                !IsWasmRecordType(targetName) && WasmCollectionName(ExprType.Object, targetName) == null && !IsWasmArray(targetName)) // decision 0104
                throw Error(token, "Direct WASM supports reference type tests and casts only between class, interface, object, box, array, List, Set and Map types.");
            if (IsWasmArray(operandName)) EmitArrayToObject(operandName!);
        }

        private bool IsWasmArray(string? name)
            => name?.EndsWith("[]", StringComparison.Ordinal) == true && IsWasmElementArray(name);

        /// <summary>The types whose values direct WASM can store in object. All but arrays are records already.</summary>
        private bool CanWasmObjectHold(string? name)
            => IsWasmRecordType(name) || IsWasmArray(name) || WasmCollectionName(ExprType.Object, name) != null ||
                IsPipeTypeName(name) || IsFunctionTypeName(name); // decision 0126

        /// <summary>Decision 0104: an array stored in object is wrapped in a record named by its runtime type.</summary>
        private void EmitArrayToObject(string arrayName)
        {
            Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString("array:" + RuntimeArrayName(arrayName))));
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.ArrayToObject);
        }

        /// <summary>
        /// The second operand of a class field read for direct WASM: the field's kind, or for a List, Set or Map field
        /// minus the constant index of its runtime name minus 1, as for ArrayGet. The VM ignores it.
        /// </summary>
        private int WasmFieldKindOperand(ExprType type, string? className)
            => WasmCollectionName(type, className) is { } collection ? -AddConstant(AloeValue.FromString(collection)) - 1
                : WasmKindOperand(type, className);

        /// <summary>
        /// Decision 0091 (13c-2): the runtime name of a List, Set or Map ("list:int[]", "set:class:Node[]",
        /// "map:string[]|int[]") whose elements, keys and values direct WASM can hold; otherwise null.
        /// </summary>
        private string? WasmCollectionName(ExprType type, string? className)
        {
            if (!_forWasm || type != ExprType.Object || className == null) return null;
            if (className.EndsWith("()", StringComparison.Ordinal) || className.EndsWith("{}", StringComparison.Ordinal))
                return IsWasmElementArray(className[..^2] + "[]") ? RuntimeArrayName(className) : null;
            if (!TryGetMapTypes(className, out var keyType, out var keyName, out var valueType, out var valueName)) return null;
            var runtimeKey = keyType is ExprType.Enum or ExprType.Object ? keyName : FormatType(keyType);
            var runtimeValue = valueType is ExprType.Enum or ExprType.Object ? valueName : FormatType(valueType);
            return IsWasmElementArray(runtimeKey + "[]") && IsWasmElementArray(runtimeValue + "[]")
                ? RuntimeMapName(runtimeKey, runtimeValue) : null;
        }

        private bool IsWasmElementArray(string arrayName)
            => TypeMetadataKind(ExprType.Object, arrayName) is >= EnumValueKind.IntArray and <= EnumValueKind.ObjectArray or EnumValueKind.ReferenceArray;

        /// <summary>Decision 0097 item 5: an array or List that direct WASM can hold as an array or List element.</summary>
        private bool IsWasmNestedElement(string name)
            => TypeMetadataKind(ExprType.Object, name) is >= EnumValueKind.IntArray and <= EnumValueKind.ObjectArray or
                EnumValueKind.ReferenceArray or EnumValueKind.List;

        /// <summary>The second operand of ArrayGet for direct WASM: the element kind of a ReferenceArray, or minus the constant
        /// index of a List element's runtime name minus 1. The VM ignores it, so VM code keeps 0.</summary>
        private int WasmElementOperand(string? arrayName)
        {
            if (!_forWasm || TypeMetadataKind(ExprType.Object, arrayName) != EnumValueKind.ReferenceArray ||
                !TryGetArrayElementType(arrayName, out var element)) return 0;
            var elementName = arrayName![..^2];
            return WasmCollectionName(element, elementName) is { } collection ? -AddConstant(AloeValue.FromString(collection)) - 1
                : (int)TypeMetadataKind(element, elementName)!.Value;
        }

        /// <summary>Decision 0091 (13c-1): object and the named boxes are records too.</summary>
        private bool IsWasmRecordType(string? name) => name == null || IsWasmObjectType(name) || TryGetNamedBoxType(name, out _);
    }
}
