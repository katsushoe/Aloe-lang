using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.CompilerLib;

/// <summary>
/// Decision 0097 item 3: print of a value that is not a scalar, string or Task shows its type name. Arrays, Lists, Sets,
/// Maps, pipes, function values and structs have the name of their static type, class / interface / object references and
/// boxes the name of the object itself, and exceptions their TypeName. An invalid reference prints null.
/// </summary>
public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        /// <summary>Prints the value on the stack.</summary>
        private void EmitPrint(ExprType type, string? className)
        {
            if (type == ExprType.Struct && IsExceptionValueType(className))
                _code.Add(new Instruction(EnumOpcode.StructGet, 1, _forWasm ? (int)EnumValueKind.String : 0)); // TypeName
            else if (type is ExprType.Struct or ExprType.Object)
            {
                var runtimeName = type == ExprType.Object && (className is null or "object" || IsClassOrInterface(className) ||
                    TryGetNamedBoxType(className, out _));
                Emit(EnumOpcode.PushConst, AddConstant(AloeValue.FromString(runtimeName ? "" : SourceTypeText(type, className))));
                Emit(EnumOpcode.Syscall, (int)EnumSyscall.TypeNameText);
            }
            Emit(EnumOpcode.Syscall, (int)EnumSyscall.Print);
        }

        /// <summary>A type as it is written in source; function types are kept as "fn(int)->int" inside the compiler.</summary>
        private string SourceTypeText(ExprType type, string? className)
        {
            if (!IsFunctionTypeName(className)) return TypeText(type, className);
            var function = DecodeFunctionType(className!);
            return "(" + string.Join(", ", function.Parameters.Select(p => SourceTypeText(p.Type, p.ClassName))) + ") -> " +
                (function.IsGuarded ? "guarded " : "") + SourceTypeText(function.ReturnType, function.ReturnClassName);
        }
    }
}
