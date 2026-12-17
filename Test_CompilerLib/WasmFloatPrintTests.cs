using System.Globalization;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0096: direct WASM prints floats with the VM's text (float.ToString, InvariantCulture).</summary>
public sealed partial class WasmPrintTests
{
    private static string FloatMain(string body) => "function main(args: string[]): int { " + body + " return 0; }";

    [TestCase("print(-0.0); print(0.0); print(0.0 * -1.0); print(-2.5); print(1.5);", TestName = "WasmFloatPrint_ZerosAndSigns")]
    [TestCase("print(0.1); print(0.2); print(0.3); print(1.1); print(3.14159); print(2.0 / 3.0); print(123456.7);", TestName = "WasmFloatPrint_ShortestDigits")]
    [TestCase("print(100000000000000000000.0); print(1000000000.0); print(999999999.0); print(123456789.0); print(16777216.0); print(4294967296.0);", TestName = "WasmFloatPrint_LargeValues")]
    [TestCase("print(0.0001); print(0.00001); print(0.000123); print(0.001); print(-0.00001);", TestName = "WasmFloatPrint_SmallValues")]
    [TestCase("print(340282346638528859811704183484516925440.0); print(-340282346638528859811704183484516925440.0); print(0.000000000000000000000000000000000000011754943508222875);", TestName = "WasmFloatPrint_RangeEnds")]
    [TestCase("print(0.0000000000000000000000000000000000000000000014012984643248171); print(0.000000000000000000000000000000000000000000002802596928649634); print(0.0000000000000000000000000000000000000117549421069244107548702944484928734882705242874589333385717453057158887);", TestName = "WasmFloatPrint_Subnormals")]
    [TestCase("let x: float = 1.0; let i: int = 0; while (i < 12) { print(x); x = x * 10.0; i = i + 1; } let y: float = 1.0; i = 0; while (i < 12) { print(y); y = y / 10.0; i = i + 1; }", TestName = "WasmFloatPrint_PowersOfTen")]
    public void FloatPrintMatchesTheVm(string body) => AssertTaskParity(FloatMain(body));

    [Test]
    public void RandomFloatsMatchTheVm()
    {
        var random = new Random(96);
        var body = new System.Text.StringBuilder();
        for (var i = 0; i < 400; i++)
        {
            float value;
            do value = BitConverter.Int32BitsToSingle(random.Next() ^ (random.Next(2) << 31));
            while (!float.IsFinite(value));
            body.Append("print(").Append(Literal(value)).Append("); ");
        }
        AssertTaskParity(FloatMain(body.ToString()));
    }

    [Test]
    public void FloatPrintNeedsNoFloatImport()
    {
        var module = new AloeCompiler().CompileForWasm(FloatMain("print(0.5);"));
        using var actual = RunNode(module, "result = WebAssembly.Module.imports(module).map(i => i.name);");
        Assert.That(actual.RootElement.EnumerateArray().Select(v => v.GetString()), Does.Contain("print_string").And.Not.Contain("print_float"));
    }

    /// <summary>The float's shortest digits written out without an exponent, so the compiler reads back the same float.</summary>
    private static string Literal(float value)
    {
        var text = value.ToString("E8", CultureInfo.InvariantCulture);
        for (var p = 1; p <= 9; p++)
        {
            var candidate = value.ToString("E" + (p - 1), CultureInfo.InvariantCulture);
            if (float.Parse(candidate, CultureInfo.InvariantCulture) == value) { text = candidate; break; }
        }
        var negative = text.StartsWith('-');
        var parts = text.TrimStart('-').Split('E');
        var digits = parts[0].Replace(".", "");
        var point = int.Parse(parts[1], CultureInfo.InvariantCulture) + 1;
        var plain = point <= 0 ? "0." + new string('0', -point) + digits
            : point >= digits.Length ? digits + new string('0', point - digits.Length) + ".0"
            : digits[..point] + "." + digits[point..];
        return (negative ? "-" : "") + plain;
    }
}
