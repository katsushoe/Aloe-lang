using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

/// <summary>
/// Decision 0095: <c>x |&gt; f(a)</c> means <c>f(x, a)</c> and <c>x |&gt; f</c> means <c>f(x)</c>. The left value is
/// evaluated first, kept in a hidden local and read as the first argument of the call on the right. The operator has
/// the lowest precedence of the binary operators and is left associative. Only compile-time rewriting is involved.
/// </summary>
public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        private sealed record PipeForwardArgument(int Slot, ExprType Type, string? ClassName, AloeToken Token);

        /// <summary>The value waiting to become the first argument of the next call parsed (decision 0095).</summary>
        private PipeForwardArgument? _pipeForwardArgument;

        private ExprType ParsePipeForward(ExprType leftType)
        {
            var op = Advance(); // |>
            if (leftType == ExprType.Void)
                throw Error(op, "The left side of |> must have a value.");
            var leftClassName = _lastExpressionClassName;
            var slot = _nextLocalSlot++;
            if (_forWasm) DeclareWasmTemp(slot, leftType, leftClassName);
            Emit(EnumOpcode.StoreLocal, slot);

            var callee = Current;
            if (callee.Kind != TokenKind.Identifier || Peek(1).Kind == TokenKind.Dot)
                throw Error(callee, "The right side of |> must be a function name or a local function value, optionally with arguments (decision 0095).");

            _pipeForwardArgument = new PipeForwardArgument(slot, leftType, leftClassName, op);
            _lastExpressionClassName = null;
            var type = ParseFunctionCall(requireValue: true);
            if (_pipeForwardArgument != null)
            {
                _pipeForwardArgument = null;
                throw Error(callee, $"'{callee.Lexeme}' is not a function that can be the right side of |> (decision 0095).");
            }
            return type;
        }

        /// <summary>Takes the pending |> value, so the arguments of nested calls never see it.</summary>
        private PipeForwardArgument? TakePipeForwardArgument()
        {
            var argument = _pipeForwardArgument;
            _pipeForwardArgument = null;
            return argument;
        }

        private void EmitPipeForwardArgument(PipeForwardArgument argument, ExprType parameterType, string? parameterClassName)
        {
            Emit(EnumOpcode.LoadLocal, argument.Slot);
            RequireAssignable(argument.Token, parameterType, argument.Type, parameterClassName, argument.ClassName);
        }
    }
}
