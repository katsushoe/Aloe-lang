using Aloe.CommonLib.Exceptions;

namespace Aloe.CommonLib;

/// <summary>Operators that <see cref="AloeValue"/> does not define. The VM and the constants of the compiler use the same code.</summary>
public static class AloeOperators
{
    public static bool Equal(AloeValue left, AloeValue right)
    {
        if (left.IsNumber && right.IsNumber)
        {
            if (IsInteger(left) && IsInteger(right))
                return ToInteger(left) == ToInteger(right);

            if (left.IsDecimal || right.IsDecimal)
            {
                if (left.IsFloat || right.IsFloat)
                    throw new VmException("Decimal and float comparison cannot be mixed.");
                return left.AsDecimal == right.AsDecimal;
            }

            return left.AsFloat.Equals(right.AsFloat);
        }

        if (left.Kind != right.Kind)
            return false;

        if (left.IsBool)
            return left.AsBool == right.AsBool;

        if (left.IsChar)
            return left.AsChar == right.AsChar;

        if (left.IsObject)
            return left.AsObjectId == right.AsObjectId;

        if (left.IsString)
            return string.Equals(
                left.AsString,
                right.AsString,
                StringComparison.Ordinal);

        if (left.IsNull)
            return true;

        throw new VmException(
            $"Equality is not implemented for {left.Kind}.");
    }

    public static int CompareNumber(AloeValue left, AloeValue right)
    {
        if (left.IsChar && right.IsChar)
            return left.AsChar.CompareTo(right.AsChar);

        if (!left.IsNumber || !right.IsNumber)
        {
            throw new VmException(
                $"Ordered comparison requires numeric operands " +
                $"(left={left.Kind}, right={right.Kind}).");
        }

        if (IsInteger(left) && IsInteger(right))
            return ToInteger(left).CompareTo(ToInteger(right));

        if (left.IsDecimal || right.IsDecimal)
        {
            if (left.IsFloat || right.IsFloat)
                throw new VmException("Decimal and float comparison cannot be mixed.");
            return left.AsDecimal.CompareTo(right.AsDecimal);
        }

        return left.AsFloat.CompareTo(right.AsFloat);
    }

    private static bool IsInteger(AloeValue value)
        => value.IsInt || value.IsByte;

    private static long ToInteger(AloeValue value)
        => value.IsByte ? value.AsByte : value.AsInt;

    /// <summary>Remainder with the MOD opcode semantics, decision 0077 stage expressions and decision 0121 constants.</summary>
    public static AloeValue Modulo(AloeValue left, AloeValue right)
    {

        if ((!left.IsInt && !left.IsByte && !left.IsFloat && !left.IsDecimal) ||
            (!right.IsInt && !right.IsByte && !right.IsFloat && !right.IsDecimal))
        {
            throw new VmException(
                $"Mod is defined only for int, float, or decimal operands " +
                $"(left={left.Kind}, right={right.Kind}).");
        }

        if (left.IsDecimal || right.IsDecimal)
        {
            if (left.IsFloat || right.IsFloat)
                throw new VmException("Decimal and float modulo cannot be mixed.");

            var decimalDivisor = right.AsDecimal;
            if (decimalDivisor == 0)
                throw new ZeroDivisionException("Modulo by zero.");

            return AloeValue.FromDecimal(left.AsDecimal % decimalDivisor);
        }

        if ((left.IsInt || left.IsByte) && (right.IsInt || right.IsByte))
        {
            var leftValue = AloeValue.ToInt32(left);
            var rightValue = AloeValue.ToInt32(right);
            if (rightValue == 0)
                throw new ZeroDivisionException("Modulo by zero.");

            // The mathematical remainder is zero, even though CLR's rem
            // instruction can overflow for MinValue / -1.
            return AloeValue.FromInt(rightValue == -1 ? 0 : leftValue % rightValue);
        }

        var divisor = (float)right.AsFloat;
        if (divisor == 0)
            throw new ZeroDivisionException(
                "Modulo by zero.");

        var remainder = (float)((float)left.AsFloat % divisor);
        if (!float.IsFinite(remainder))
            throw new OverflowException("Floating-point modulo produced a non-finite result.");

        return AloeValue.FromFloat(remainder);
    }
}
