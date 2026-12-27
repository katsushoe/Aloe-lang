using System.Globalization;
using System.Text;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.CommonLib;

/// <summary>
/// Decision 0120: Integer.Parse, Byte.Parse, Float.Parse and Decimal.Parse. The text is checked against the grammar of
/// the language specification (2.4.2) first, so a string that is not a number always raises <see cref="FormatException"/>
/// and only a well-formed number raises <see cref="OverflowException"/>. Direct WASM has the same steps in
/// AloeWasmCompiler.Parse.cs.
/// </summary>
public static class AloeNumericParse
{
    /// <summary>More digits than the 113 a midpoint between two binary32 values can have.</summary>
    public const int MaxDigits = 120;
    public const int MaxExponent = 100_000_000;
    public const string DecimalRange = "Value was either too large or too small for a Decimal.";

    public static string FormatMessage(string type) => $"The string is not a valid {type}.";
    public static string RangeMessage(string type) => $"The value is outside the {type} range.";
    public static string ZeroMessage(string type) => $"The value is too small for {type} and would round to zero.";

    public static AloeValue Parse(EnumSyscall target, AloeValue value)
    {
        if (!value.IsString) throw new VmException("Parse requires a string.");
        var text = value.AsString.AsSpan().Trim(" \t");
        return target switch
        {
            EnumSyscall.IntegerParse => AloeValue.FromInt(ParseInteger(text, isByte: false)),
            EnumSyscall.ByteParse => AloeValue.FromByte((byte)ParseInteger(text, isByte: true)),
            EnumSyscall.FloatParse => AloeValue.FromFloat(ParseFloat(text)),
            EnumSyscall.DecimalParse => AloeValue.FromDecimal(ParseDecimal(text)),
            _ => throw new VmException($"{target} is not a Parse operation.")
        };
    }

    private static long ParseInteger(ReadOnlySpan<char> text, bool isByte)
    {
        var type = isByte ? "byte" : "int";
        var negative = !isByte && text.StartsWith("-");
        if (negative || !isByte && text.StartsWith("+")) text = text[1..];
        var radix = text.StartsWith("0x") ? 16 : text.StartsWith("0b") ? 2 : 10;
        if (radix != 10) text = text[2..];
        if (text.IsEmpty) throw new FormatException(FormatMessage(type));
        var limit = isByte ? byte.MaxValue : negative ? 1L << 31 : int.MaxValue;
        long magnitude = 0;
        foreach (var c in text)
        {
            var digit = char.IsAsciiHexDigit(c) ? Convert.ToInt32(c.ToString(), 16) : radix;
            if (digit >= radix) throw new FormatException(FormatMessage(type));
            if (magnitude <= limit) magnitude = magnitude * radix + digit; // stays above the limit once it passes it
        }
        if (magnitude > limit) throw new OverflowException(RangeMessage(type));
        return negative ? -magnitude : magnitude;
    }

    /// <summary>The digits from the first nonzero one (value = digits * 10^Exponent); Sticky: a nonzero digit was dropped.</summary>
    private readonly record struct Digits(bool Negative, string Text, int Exponent, bool Sticky);

    private static Digits Scan(ReadOnlySpan<char> text, string type, bool allowExponent)
    {
        var digits = new StringBuilder();
        var i = 0;
        var exponent = 0;
        bool negative = text.StartsWith("-"), seen = false, fraction = false, sticky = false;
        if (negative || text.StartsWith("+")) i++;
        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '.' && !fraction) { fraction = true; continue; }
            if (!char.IsAsciiDigit(c)) break;
            seen = true;
            if (fraction) exponent--;
            if (digits.Length == 0 && c == '0') continue;
            if (digits.Length < MaxDigits) digits.Append(c);
            else { exponent++; sticky |= c != '0'; }
        }
        if (allowExponent && seen && i < text.Length && text[i] is 'e' or 'E')
        {
            i++;
            var negativeExponent = i < text.Length && text[i] == '-';
            if (negativeExponent || i < text.Length && text[i] == '+') i++;
            seen = false;
            var written = 0;
            for (; i < text.Length && char.IsAsciiDigit(text[i]); i++)
            {
                seen = true;
                if (written < MaxExponent) written = written * 10 + text[i] - '0';
            }
            exponent += negativeExponent ? -written : written;
        }
        if (!seen || i != text.Length) throw new FormatException(FormatMessage(type));
        return new Digits(negative, digits.ToString(), exponent, sticky);
    }

    private static float ParseFloat(ReadOnlySpan<char> text)
    {
        var digits = Scan(text, "float", allowExponent: true);
        if (digits.Text.Length == 0) return digits.Negative ? -0f : 0f;
        var magnitude = digits.Text.Length + digits.Exponent; // the value is 0.d1d2... * 10^magnitude
        if (magnitude > 39) throw new OverflowException(RangeMessage("float"));
        if (magnitude < -45) throw new OverflowException(ZeroMessage("float"));
        var normalized = digits.Sticky ? $"{digits.Text}1E{digits.Exponent - 1}" : $"{digits.Text}E{digits.Exponent}";
        var result = float.Parse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (!float.IsFinite(result)) throw new OverflowException(RangeMessage("float"));
        if (result == 0) throw new OverflowException(ZeroMessage("float"));
        return digits.Negative ? -result : result;
    }

    private static decimal ParseDecimal(ReadOnlySpan<char> text)
    {
        var digits = Scan(text, "decimal", allowExponent: false);
        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var result))
            throw new OverflowException(DecimalRange);
        if (result == 0 && digits.Text.Length != 0) throw new OverflowException(ZeroMessage("decimal"));
        return result;
    }
}
