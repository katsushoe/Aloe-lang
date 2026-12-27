using System.Globalization;
using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0120: Integer/Byte/Float/Decimal.Parse and the index and key exceptions, in the VM and direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string BadInt = "FormatException: The string is not a valid int.", BadByte = "FormatException: The string is not a valid byte.",
        BadFloat = "FormatException: The string is not a valid float.", BadDecimal = "FormatException: The string is not a valid decimal.",
        IntRange = "OverflowException: The value is outside the int range.", ByteRange = "OverflowException: The value is outside the byte range.",
        FloatRange = "OverflowException: The value is outside the float range.",
        FloatZero = "OverflowException: The value is too small for float and would round to zero.",
        DecimalRange = "OverflowException: Value was either too large or too small for a Decimal.",
        DecimalZero = "OverflowException: The value is too small for decimal and would round to zero.";

    private static string ParseProgram(string box, IEnumerable<string> texts)
        => "function show(s: string): void { try { print(" + box + ".Parse(s)); } catch (e) { print(e.TypeName + \": \" + e.Message); } }\n" +
           "function main(args: string[]): int { " + string.Concat(texts.Select(text => "show(\"" + text + "\"); ")) + "return 0; }";

    // Each case: text, expected output.
    [TestCase("Integer", new[] { "0", "0", "42", "42", "-42", "-42", "+7", "7", " \\t12\\t ", "12", "007", "7", "-0", "0", "2147483647", "2147483647",
        "-2147483648", "-2147483648", "0xff", "255", "0xFf", "255", "-0x80000000", "-2147483648", "+0b101", "5", "0x7fffffff", "2147483647",
        "0000000000000000000000000000012", "12",
        "2147483648", IntRange, "-2147483649", IntRange, "0x80000000", IntRange, "99999999999999999999999999", IntRange,
        "0b100000000000000000000000000000000", IntRange, "", BadInt, "  ", BadInt, "-", BadInt, "+-1", BadInt, "- 1", BadInt, "1 2", BadInt, "1,000", BadInt,
        "1_000", BadInt, "1.0", BadInt, "1e3", BadInt, "0x", BadInt, "0b", BadInt, "0b2", BadInt, "0X10", BadInt, "0xg", BadInt, "ff", BadInt, "12\\n", BadInt,
        "99999999999999999999999999x", BadInt, "１", BadInt }, TestName = "Parse_Integer")]
    [TestCase("Byte", new[] { "0", "0", "255", "255", " 7 ", "7", "0xff", "255", "0b11111111", "255", "0256", ByteRange, "0x100", ByteRange,
        "999999999999999999999", ByteRange, "-1", BadByte, "-0", BadByte, "+1", BadByte, "", BadByte, "1.5", BadByte, "0x", BadByte }, TestName = "Parse_Byte")]
    [TestCase("Float", new[] { "0", "0", "1.5", "1.5", "-1.5", "-1.5", "1.", "1", ".5", "0.5", "+.25", "0.25", "\\t2.5 ", "2.5", "1e3", "1000", "1E+3", "1000",
        "25e-1", "2.5", "0e999999999999", "0", "0.1", "0.1", "16777217", "16777216", "16777217.00000000000000000000000000000001", "16777218",
        "16777219", "16777220", "3.4028235e38", "3.4028235E+38", "3.4028235677973366e38", "3.4028235E+38", "3.4028235677973367e38", FloatRange, "1e39", FloatRange, "-1e999999999999", FloatRange,
        "1e-45", "1E-45", "7.1e-46", "1E-45", "7e-46", FloatZero, "1e-46", FloatZero, "1e-999999999999", FloatZero, "1.17549435e-38", "1.1754944E-38",
        "", BadFloat, ".", BadFloat, "-", BadFloat, "e5", BadFloat, "1e", BadFloat, "1e+", BadFloat, "1.2.3", BadFloat, "1 .5", BadFloat, "NaN", BadFloat,
        "Infinity", BadFloat, "1,5", BadFloat, "1.5f", BadFloat, "0x10", BadFloat, "1e5.0", BadFloat, "1e999999999999x", BadFloat }, TestName = "Parse_Float")]
    [TestCase("Decimal", new[] { "0", "0", "1.50", "1.50", "-1.50", "-1.50", "1.", "1", ".5", "0.5", " +2.5\\t", "2.5", "0.00", "0.00", "-0", "0", "007.10", "7.10",
        "79228162514264337593543950335", "79228162514264337593543950335", "-79228162514264337593543950335", "-79228162514264337593543950335",
        "79228162514264337593543950336", DecimalRange, "79228162514264337593543950335.4", "79228162514264337593543950335",
        "79228162514264337593543950335.5", DecimalRange, "7.92281625142643375935439503355", "7.922816251426433759354395034",
        "0.0000000000000000000000000001", "0.0000000000000000000000000001", "0.00000000000000000000000000005", DecimalZero,
        "0.000000000000000000000000000050000000000000000000000000000000000000000000000000000000000000000001", "0.0000000000000000000000000001",
        "0.00000000000000000000000000015", "0.0000000000000000000000000002", "0.00000000000000000000000000025", "0.0000000000000000000000000002",
        "1.00000000000000000000000000000000000000000000000000", "1.0000000000000000000000000000", "0.0000000000000000000000000000000000", "0.0000000000000000000000000000",
        "1e3", BadDecimal, "", BadDecimal, ".", BadDecimal, "1.5m", BadDecimal, "1,5", BadDecimal, "NaN", BadDecimal, "0x1", BadDecimal }, TestName = "Parse_Decimal")]
    public void ParseMatchesVm(string box, string[] cases)
        => AssertVmAndWasm(ParseProgram(box, cases.Where((_, i) => i % 2 == 0)), string.Join("|", cases.Where((_, i) => i % 2 == 1)));

    // Random texts near the limits, long fractions and midpoints between floats: the VM and direct WASM agree.
    [TestCase("Float")]
    [TestCase("Decimal")]
    public void ParseRandomTextsMatchVm(string box)
    {
        var random = new Random(120);
        string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + random.Next(10))));
        var texts = new List<string>();
        for (var i = 0; i < 150; i++)
        {
            var text = (random.Next(2) == 0 ? "-" : "") + Digits(random.Next(1, box == "Float" ? 45 : 32)) + "." + Digits(random.Next(0, 90));
            texts.Add(box == "Float" ? text + "e" + random.Next(-90, 40) : text);
        }
        if (box == "Float")
            for (var i = 0; i < 60; i++) // the exact midpoint, which fits a double, and its neighbours
            {
                var low = BitConverter.Int32BitsToSingle(random.Next(1, 0x7F7FFFFF));
                var middle = ((double)low + BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(low) + 1)) / 2;
                var exact = middle.ToString("E130", CultureInfo.InvariantCulture);
                var mantissa = exact[..exact.IndexOf('E')];
                var exponent = exact[exact.IndexOf('E')..];
                texts.Add(exact);
                texts.Add(mantissa + "1" + exponent);
            }
        AssertVmAndWasm(ParseProgram(box, texts), null);
    }

    [Test]
    public void FloatParse_IsTheNearestFloat()
    {
        var random = new Random(7);
        for (var i = 0; i < 20000; i++)
        {
            var value = BitConverter.Int32BitsToSingle(random.Next(1, 0x7F800000));
            var text = value.ToString(i % 2 == 0 ? "R" : "E40", CultureInfo.InvariantCulture);
            Assert.That(AloeNumericParse.Parse(EnumSyscall.FloatParse, AloeValue.FromString(text)).AsFloat, Is.EqualTo((double)value), text);
        }
        var many = "0." + new string('0', 20000) + "15e20001"; // the exponent is applied to the digits, not limited on its own
        Assert.That(AloeNumericParse.Parse(EnumSyscall.FloatParse, AloeValue.FromString(many)).AsFloat, Is.EqualTo(1.5));
        Assert.Throws<VmException>(() => AloeNumericParse.Parse(EnumSyscall.FloatParse, AloeValue.FromInt(1)));
    }

    [TestCase("let n: int = Integer.Parse(\"40\") + Integer.Parse(\"2\"); print(n);", "42", TestName = "ParseUse_Arithmetic")]
    [TestCase("let b: byte = Byte.Parse(\"9\"); let d: decimal = Decimal.Parse(\"1.25\"); let f: float = Float.Parse(\"0.5\"); print(b); print(d + 1.0:d); print(f * 2.0);", "9|2.25|1", TestName = "ParseUse_Types")]
    [TestCase("let b: Integer = new Integer(Integer.Parse(\"5\")); print(b.ToInt()); let xs: int[] = [Integer.Parse(\"1\"), 2]; print(xs[Integer.Parse(\"0\")]);", "5|1", TestName = "ParseUse_BoxAndIndex")]
    [TestCase("let f: (string) -> int = (s: string) => Integer.Parse(s); print(f(\"0b11\"));", "3", TestName = "ParseUse_Lambda")]
    [TestCase("let o: object = \"12\"; print(Integer.Parse(o));", "12", TestName = "ParseUse_ObjectArgument")]
    [TestCase("try { let n: int = Integer.Parse(\"x\"); print(n); } catch (FormatException) { print(1); }", "1", TestName = "ParseUse_Statement")]
    [TestCase("try { print(Integer.Parse(\"x\")); } catch (e: SystemException) { print(e.TypeName); }", "FormatException", TestName = "ParseUse_CaughtAsBase")]
    [TestCase("try { print(Integer.Parse(\"x\")); } catch (OverflowException) { print(0); } catch (e: FormatException) { print(e.Message); }", "The string is not a valid int.", TestName = "ParseUse_CatchOrder")]
    [TestCase("try { throw FormatException { Message: \"mine\" }; } catch (e: FormatException) { print(e.Message); }", "mine", TestName = "ParseUse_ThrowFormat")]
    [TestCase("try { throw BadLine { Message: \"m\", line: 3 }; } catch (e: FormatException) { print(e.TypeName); }", "BadLine", TestName = "ParseUse_Base")]
    // Index and key.
    [TestCase("let a: int[] = [1]; let i: int = 1; try { print(a[i]); } catch (e: IndexOutOfRangeException) { print(e.Message); }", "Array index must be an int within 0..Length-1.", TestName = "Index_ArrayRead")]
    [TestCase("let a: int[] = [1]; let i: int = -1; try { a[i] = 2; } catch (e: SystemException) { print(e.TypeName); } print(a[0]);", "IndexOutOfRangeException|1", TestName = "Index_ArrayWrite")]
    [TestCase("let a: string[][] = [[\"a\"]]; try { print(a[0][4]); } catch (IndexOutOfRangeException) { print(1); }", "1", TestName = "Index_Nested")]
    [TestCase("let xs: int() = (1, 2); try { print(xs[2]); } catch (IndexOutOfRangeException) { print(1); } try { xs.RemoveAt(2); } catch (e: IndexOutOfRangeException) { print(e.Message); }", "1|List.RemoveAt index must be within 0..Length-1.", TestName = "Index_List")]
    [TestCase("let m: map<string/int> = [\"a\": 1]; try { print(m[\"b\"]); } catch (IndexOutOfRangeException) { print(0); } catch (e: KeyNotFoundException) { print(e.Message); }", "Map key was not found.", TestName = "Key_Map")]
    [TestCase("let m: map<int> = [\"a\": 1]; try { print(m[\"b\"]); } catch (VmException) { print(0); } catch (e) { print(e.TypeName); }", "KeyNotFoundException", TestName = "Key_IsNotVmException")]
    public void ParseAndIndexUsesMatchVm(string body, string expected)
        => AssertVmAndWasm("exception BadLine : FormatException { field line: int; }\nfunction main(args: string[]): int { " + body + " return 0; }", expected);

    [TestCase("print(Integer.Parse());", "Integer.Parse takes exactly one argument")]
    [TestCase("print(Integer.Parse(\"1\", 2));", "Integer.Parse takes exactly one argument")]
    [TestCase("print(Integer.Parse(1));", "expected String, found Int")]
    [TestCase("print(Integer.TryParse(\"1\"));", "its only static member is Parse")]
    [TestCase("print(String.Parse(\"1\"));", "String has no static members")]
    [TestCase("let b: byte = Integer.Parse(\"1\");", "expected Byte, found Int")]
    [TestCase("Integer.Parse(\"1\");", "Ignoring the result of Integer.Parse")]
    public void ParseRejects(string body, string message)
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile("function main(args: string[]): int { " + body + " return 0; }"))!.Message,
            Does.Contain(message));
}
