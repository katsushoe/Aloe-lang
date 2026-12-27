using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;


namespace Aloe.RuntimeLib.OpCommand
{
    internal static class ComparisonSupport
    {
        public static bool Equal(AloeValue left, AloeValue right) => AloeOperators.Equal(left, right);

        public static int CompareNumber(AloeValue left, AloeValue right) => AloeOperators.CompareNumber(left, right);
    }


    internal sealed class CmpEqCommand : IOpcodeCommand
    {
        public void Execute(AloeVm vm, CallFrame frame, in Instruction instruction)
        {
            var right = vm.Pop();
            var left = vm.Pop();
            vm.Push(AloeValue.FromBool(ComparisonSupport.Equal(left, right)));
        }
    }


    internal sealed class CmpNeCommand : IOpcodeCommand
    {
        public void Execute(AloeVm vm, CallFrame frame, in Instruction instruction)
        {
            var right = vm.Pop();
            var left = vm.Pop();
            vm.Push(AloeValue.FromBool(!ComparisonSupport.Equal(left, right)));
        }
    }


    internal sealed class CmpLeCommand : IOpcodeCommand
    {
        public void Execute(AloeVm vm, CallFrame frame, in Instruction instruction)
        {
            var right = vm.Pop();
            var left = vm.Pop();
            vm.Push(AloeValue.FromBool(
                ComparisonSupport.CompareNumber(left, right) <= 0));
        }
    }


    internal sealed class CmpGtCommand : IOpcodeCommand
    {
        public void Execute(AloeVm vm, CallFrame frame, in Instruction instruction)
        {
            var right = vm.Pop();
            var left = vm.Pop();
            vm.Push(AloeValue.FromBool(
                ComparisonSupport.CompareNumber(left, right) > 0));
        }
    }


    internal sealed class CmpGeCommand : IOpcodeCommand
    {
        public void Execute(AloeVm vm, CallFrame frame, in Instruction instruction)
        {
            var right = vm.Pop();
            var left = vm.Pop();
            vm.Push(AloeValue.FromBool(
                ComparisonSupport.CompareNumber(left, right) >= 0));
        }
    }
}
