using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;


namespace Aloe.RuntimeLib.OpCommand
{
    internal sealed class ModCommand : IOpcodeCommand
    {
        public void Execute(AloeVm vm, CallFrame frame, in Instruction instruction)
        {
            var right = vm.Pop();
            var left = vm.Pop();
            vm.Push(Compute(left, right));
        }

        /// <summary>Remainder with the MOD opcode semantics (also used by decision 0077 stage expressions).</summary>
        internal static AloeValue Compute(AloeValue left, AloeValue right) => AloeOperators.Modulo(left, right);
    }
}
