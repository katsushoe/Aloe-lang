using System.Globalization;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.CommonLib;

/// <summary>
/// Decision 0080: aloe.system.to_int / to_float / to_byte / to_char / to_decimal. Integer targets truncate toward zero,
/// float targets round to the nearest binary32 (ties to even), and a result outside the target range, or a nonzero
/// value rounded to zero, raises <see cref="OverflowException"/>. The compiler rejects every other operand kind.
/// </summary>
public static class AloeNumericConversion
{
    /// <summary>The operand kinds each conversion accepts (shared by the compiler and the VM).</summary>
    public static bool Accepts(EnumSyscall target, EnumValueKind source) => target switch
    {
        EnumSyscall.NumericToInt or EnumSyscall.NumericToByte =>
            source is EnumValueKind.Int or EnumValueKind.Byte or EnumValueKind.Char or EnumValueKind.Float or EnumValueKind.Decimal,
        EnumSyscall.NumericToFloat or EnumSyscall.NumericToDecimal =>
            source is EnumValueKind.Int or EnumValueKind.Byte or EnumValueKind.Float or EnumValueKind.Decimal,
        EnumSyscall.NumericToChar => source is EnumValueKind.Int or EnumValueKind.Byte or EnumValueKind.Char,
        _ => false
    };

    public static AloeValue Convert(EnumSyscall target, AloeValue value)
    {
        if (!Accepts(target, value.Kind))
            throw new VmException($"Numeric conversion {target} does not accept a {value.Kind} operand.");
        return target switch
        {
            EnumSyscall.NumericToInt => AloeValue.FromInt(Integer(value, int.MinValue, int.MaxValue, "int")),
            EnumSyscall.NumericToByte => AloeValue.FromByte((byte)Integer(value, byte.MinValue, byte.MaxValue, "byte")),
            EnumSyscall.NumericToChar => AloeValue.FromChar((char)Integer(value, char.MinValue, char.MaxValue, "char")),
            EnumSyscall.NumericToFloat => AloeValue.FromFloat(ToFloat(value)),
            _ => AloeValue.FromDecimal(ToDecimal(value))
        };
    }

    private static long Integer(AloeValue value, long minimum, long maximum, string target)
    {
        decimal truncated = value.Kind switch
        {
            EnumValueKind.Int => value.AsInt,
            EnumValueKind.Byte => value.AsByte,
            EnumValueKind.Char => value.AsChar,
            EnumValueKind.Float => double.IsFinite(value.AsFloat) && Math.Abs(value.AsFloat) < 1e20
                ? (decimal)Math.Truncate(value.AsFloat)
                : throw new OverflowException($"The float value is outside the {target} range."),
            _ => Math.Truncate(value.AsDecimal)
        };
        if (truncated < minimum || truncated > maximum)
            throw new OverflowException($"The value {truncated.ToString(CultureInfo.InvariantCulture)} is outside the {target} range.");
        return (long)truncated;
    }

    private static float ToFloat(AloeValue value) => value.Kind switch
    {
        EnumValueKind.Int => (float)(int)value.AsInt,
        EnumValueKind.Byte => value.AsByte,
        EnumValueKind.Float => (float)value.AsFloat,
        // The decimal range (|x| < 7.9e28, smallest nonzero 1e-28) lies inside the finite normal binary32 range,
        // so parsing the exact decimal text rounds correctly and never overflows or underflows.
        _ => float.Parse(value.AsDecimal.ToString(CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture)
    };

    private static decimal ToDecimal(AloeValue value)
    {
        switch (value.Kind)
        {
            case EnumValueKind.Int: return value.AsInt;
            case EnumValueKind.Byte: return value.AsByte;
            case EnumValueKind.Decimal: return value.AsDecimal;
        }
        var single = (float)value.AsFloat;
        if (!float.IsFinite(single) || Math.Abs(single) >= 7.9228162514264337593543950335e28f)
            throw new OverflowException("The float value is outside the decimal range.");
        var text = single.ToString("R", CultureInfo.InvariantCulture);
        var result = decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (result == 0 && single != 0)
            throw new OverflowException("The float value is too small for decimal and would round to zero.");
        return result;
    }
}
