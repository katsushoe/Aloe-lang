using System.Text.Json;
using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

// Decision 0077: `|: while (condition)` (-51) and `|: map (expression)` (-52).
public sealed partial class AloeVm
{
    private static ConditionNode ParsePipelineStageSchema(string json, string property)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return ParseConditionNode(document.RootElement.GetProperty(property), 0);
        }
        catch (VmException) { throw; }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            throw new VmException("The pipeline stage schema is invalid.");
        }
    }

    private static AloeValue EvaluateConcat(ConditionNode node, AloeValue element)
    {
        var left = EvaluateCondition(node.Left!, element);
        var right = EvaluateCondition(node.Right!, element);
        if (!left.IsString || !right.IsString)
            throw new VmException("String concatenation expects two string values.");
        return AloeValue.FromString(left.AsString + right.AsString);
    }

    private static AloeValue EvaluateNegation(AloeValue value)
    {
        if (value.IsInt || value.IsByte) return AloeValue.FromInt(0) - value;
        if (value.IsFloat) return AloeValue.FromFloat(0) - value;
        if (value.IsDecimal) return AloeValue.FromDecimal(0) - value;
        throw new VmException("Unary '-' expects a numeric value.");
    }

    private void RunPipelineStageQuantum(VmExecutionContext context)
    {
        var binding = context.Binding!;
        var input = _pipes[context.InputPipeId];
        var outputId = binding.OutputPipeId;
        var output = _pipes[outputId];
        var expression = binding.StageExpression ?? throw new VmException("Missing pipeline stage schema.");

        if (input.Values.Count == 0)
        {
            if (!input.IsClosed)
            {
                WaitForPipeRead(context.InputPipeId, input, context);
                _contextSuspendRequested = true;
                return;
            }
            CloseStageOutput(outputId, output);
            context.IsCompleted = true;
            return;
        }

        if (binding.StageStopped)
        {
            // After the first false element the rest of the input is drained, so upstream writers never block.
            input.Values.Dequeue();
            WakeOnePipeWriter(context.InputPipeId, input);
            return;
        }

        if (output.IsClosed)
            throw new VmException("Cannot write to a closed pipe.");
        if (output.IsFull)
        {
            WaitForPipeWrite(outputId, output, context);
            _contextSuspendRequested = true;
            return;
        }

        var value = input.Values.Dequeue();
        var result = EvaluateCondition(expression, value);
        if (binding.FunctionIndex == -51)
        {
            if (!result.IsBool)
                throw new VmException("The while stage condition must be bool.");
            if (!result.AsBool)
            {
                binding.StageStopped = true;
                CloseStageOutput(outputId, output);
                WakeOnePipeWriter(context.InputPipeId, input);
                return;
            }
            result = value;
        }
        output.Values.Enqueue(result);
        WakeOnePipeReader(outputId, output);
        WakeOnePipeWriter(context.InputPipeId, input);
        SchedulePipeFilters(outputId, output);
    }

    private void CloseStageOutput(long outputId, PipeState output)
    {
        if (output.IsClosed)
            return;
        output.IsClosed = true;
        WakeAllPipeWriters(outputId, output);
        WakeAllPipeReaders(outputId, output);
        SchedulePipeFilters(outputId, output);
    }
}
