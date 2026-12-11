using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib.OpCommand;

internal sealed class StructCommand : IOpcodeCommand
{
    public void Execute(AloeVm vm, CallFrame frame, in Instruction instruction)
    {
        switch (instruction.Opcode)
        {
            case EnumOpcode.StructCreate:
                var count = instruction.Operand0;
                if (count < 0 || count >= vm.ValueStack.Count)
                    throw new VmException("StructCreate requires a type name and the declared number of fields.");
                var fields = new AloeValue[count];
                for (var i = count - 1; i >= 0; i--) fields[i] = vm.Pop();
                var name = vm.Pop();
                if (!name.IsString || string.IsNullOrEmpty(name.AsString))
                    throw new VmException("StructCreate requires a nonempty type name string.");
                vm.Push(AloeValue.FromStruct(new AloeStructValue(name.AsString, fields)));
                break;
            case EnumOpcode.StructGet:
                if (vm.ValueStack.Count < 1) throw new VmException("StructGet requires a struct value.");
                var source = vm.Pop().AsStruct;
                // Decision 0068: Result<T>.Value needs Ok and Result<T>.Error needs Err.
                if (instruction.Operand0 is 1 or 2 && source.TypeName.StartsWith("Result<", StringComparison.Ordinal) &&
                    source.FieldCount == 3 && source.GetField(0).IsBool && source.GetField(0).AsBool == (instruction.Operand0 == 2))
                    throw new InvalidOperationException(instruction.Operand0 == 1
                        ? "Result.Value requires an Ok result; check IsOk first."
                        : "Result.Error requires an Err result; check IsOk first.");
                vm.Push(source.GetField(instruction.Operand0));
                break;
            case EnumOpcode.StructSet:
                if (vm.ValueStack.Count < 2) throw new VmException("StructSet requires a struct and replacement value.");
                var value = vm.Pop();
                vm.Push(AloeValue.FromStruct(vm.Pop().AsStruct.WithField(instruction.Operand0, value)));
                break;
            default:
                throw new VmException($"Invalid struct opcode {instruction.Opcode}.");
        }
    }
}
