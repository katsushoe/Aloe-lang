using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

// Decision 0074: aloe.log.log / log_ex write through the VM logger (aloevm.json logging settings).
public sealed partial class AloeVm
{
    // Stack: level, message, [exception value], exception flag.
    private void WriteSourceLog()
    {
        var flag = Pop();
        if (!flag.IsInt || flag.AsInt is not (0 or 1))
            throw new VmException("aloe.log expects an exception flag.");
        AloeValue? exception = flag.AsInt == 1 ? Pop() : null;
        var message = Pop();
        var level = Pop();
        if (!message.IsString || !level.IsInt)
            throw new VmException("aloe.log expects a LogLevel and a message.");

        var vmLevel = level.AsInt switch
        {
            1 => AloeLogLevel.Fatal,
            2 => AloeLogLevel.Error,
            4 => AloeLogLevel.Warning,
            8 => AloeLogLevel.Info,
            16 => AloeLogLevel.Debug,
            32 => AloeLogLevel.Trace,
            _ => throw new VmException(
                $"aloe.log needs exactly one LogLevel (Fatal, Error, Warn, Info, Debug or Trace); got the value {level.AsInt}.")
        };

        var text = message.AsString;
        if (exception is { } value)
        {
            if (value.Kind != EnumValueKind.Struct || value.AsStruct.FieldCount < 2 ||
                !value.AsStruct.GetField(0).IsString || !value.AsStruct.GetField(1).IsString)
                throw new VmException("log_ex expects an exception value.");
            text += $" ({value.AsStruct.GetField(1).AsString}: {value.AsStruct.GetField(0).AsString})";
        }
        Logger.Write(vmLevel, text);
    }
}
