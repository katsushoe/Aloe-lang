using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0080: to_int / to_float / to_byte / to_char / to_decimal in the VM and in direct WASM (W11).</summary>
public sealed partial class Aloe2WasmTests
{
    // (result type, expression, expected value expression)
    private static readonly object[] ConversionCases =
    [
        new object[] { "int", "to_int(-3.9)", "-3" },
        new object[] { "int", "to_int(3.9)", "3" },
        new object[] { "int", "to_int(-0.5)", "0" },
        new object[] { "int", "to_int(16777216.0)", "16777216" },
        new object[] { "int", "to_int(2147483520.0)", "2147483520" },
        new object[] { "int", "to_int(-2147483648.0)", "-2147483648" },
        new object[] { "int", "to_int(2147483647)", "2147483647" },
        new object[] { "int", "to_int('A')", "65" },
        new object[] { "int", "to_int(small)", "255" },
        new object[] { "float", "to_float(16777217)", "16777216.0" },
        new object[] { "float", "to_float(2147483647)", "2147483648.0" },
        new object[] { "float", "to_float(-2147483648)", "-2147483648.0" },
        new object[] { "float", "to_float(1)", "1.0" },
        new object[] { "float", "to_float(small)", "255.0" },
        new object[] { "float", "to_float(-1.25)", "-1.25" },
        new object[] { "byte", "to_byte(255)", "small" },
        new object[] { "byte", "to_byte(0)", "zero" },
        new object[] { "byte", "to_byte(255.9)", "small" },
        new object[] { "byte", "to_byte(-0.9)", "zero" },
        new object[] { "byte", "to_byte(to_char(255))", "small" },
        new object[] { "byte", "to_byte(small)", "small" },
        new object[] { "char", "to_char(65)", "'A'" },
        new object[] { "int", "to_int(to_char(small))", "255" },
        new object[] { "int", "to_int(to_char(65535))", "65535" },
        new object[] { "char", "to_char('z')", "'z'" },
        new object[] { "int", "to_int(to_char(to_int(to_byte(to_float(97)))))", "97" },
    ];

    private static readonly object[] OverflowCases =
    [
        new object[] { "int", "to_int(2147483648.0)" },
        new object[] { "int", "to_int(-2147483904.0)" },
        new object[] { "int", "to_int(340000000000000000000000000000000000000.0)" },
        new object[] { "byte", "to_byte(256)" },
        new object[] { "byte", "to_byte(-1)" },
        new object[] { "byte", "to_byte(256.0)" },
        new object[] { "byte", "to_byte(-1.0)" },
        new object[] { "byte", "to_byte(to_char(256))" },
        new object[] { "char", "to_char(65536)" },
        new object[] { "char", "to_char(-1)" },
    ];

    [TestCaseSource(nameof(ConversionCases))]
    public void NumericConversion_MatchesInVmAndDirectWasm(string type, string expression, string expected)
    {
        var source = ConversionSource(type, expression, expected);
        Assert.That(RunVm(new AloeCompiler().Compile(source)), Is.EqualTo(1));
        var wasm = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().CompileForWasm(source)));
        Assert.That(RunWasm(new[] { wasm }), Is.EqualTo(new[] { "1" }));
    }

    [TestCaseSource(nameof(OverflowCases))]
    public void NumericConversion_OutOfRange_RaisesOverflowAndTraps(string type, string expression)
    {
        var vmSource = $$"""
            function main(args: string[]): int {
                let small: byte = 255;
                try { let value: {{type}} = {{expression}}; return 0; }
                catch (OverflowException) { return 1; }
            }
            """;
        Assert.That(RunVm(new AloeCompiler().Compile(vmSource)), Is.EqualTo(1));
        var wasmSource = $$"""
            function main(args: string[]): int { let small: byte = 255; let value: {{type}} = {{expression}}; return 0; }
            """;
        Assert.That(RunWasm(new[] { new AloeCompiler().CompileForWasm(wasmSource) }), Is.EqualTo(new[] { "trap" }));
    }

    [TestCase("to_int(2.9:d)", "int", "2")]
    [TestCase("to_int(-2.9:d)", "int", "-2")]
    [TestCase("to_byte(255.5:d)", "byte", "small")]
    [TestCase("to_float(0.1:d)", "float", "0.1")]
    [TestCase("to_decimal(0.1)", "decimal", "0.1:d")]
    [TestCase("to_decimal(16777217)", "decimal", "16777217:d")]
    [TestCase("to_decimal(small)", "decimal", "255:d")]
    [TestCase("to_decimal(-1.5)", "decimal", "-1.5:d")]
    [TestCase("to_decimal(2.5:d)", "decimal", "2.5:d")]
    public void DecimalConversions_RunInTheVm(string expression, string type, string expected)
        => Assert.That(RunVm(new AloeCompiler().Compile(ConversionSource(type, expression, expected))), Is.EqualTo(1));

    [TestCase("int", "to_int(2147483648:d)")]
    [TestCase("byte", "to_byte(256:d)")]
    [TestCase("decimal", "to_decimal(100000000000000000000000000000.0)")]
    [TestCase("decimal", "to_decimal(0.000000000000000000000000000001)")]
    public void DecimalConversions_OutOfRange_RaiseOverflow(string type, string expression)
    {
        var source = $$"""
            function main(args: string[]): int {
                try { let value: {{type}} = {{expression}}; return 0; }
                catch (OverflowException) { return 1; }
            }
            """;
        Assert.That(RunVm(new AloeCompiler().Compile(source)), Is.EqualTo(1));
    }

    [TestCase("to_int(true)")]
    [TestCase("to_int(\"1\")")]
    [TestCase("to_float('a')")]
    [TestCase("to_decimal('a')")]
    [TestCase("to_char(1.5)")]
    [TestCase("to_char(1.5:d)")]
    [TestCase("to_int(Mode.On)")]
    [TestCase("to_int(boxed)")]
    [TestCase("to_int()")]
    [TestCase("to_int(1, 2)")]
    public void InvalidConversionArguments_AreCompileErrors(string expression)
    {
        var source = $$"""
            enum Mode { Off, On }
            function main(args: string[]): int { let boxed: object = 1; var value = {{expression}}; return 0; }
            """;
        Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source));
    }

    [TestCase("let value: decimal = to_decimal(1);")]
    [TestCase("let value: int = to_int(1.5:d);")]
    public void DecimalConversions_CompileForDirectWasm(string statement) // decision 0091 (13c-3)
        => Assert.DoesNotThrow(() => new AloeCompiler().CompileForWasm(
            $"function main(args: string[]): int {{ {statement} return 0; }}"));

    [Test]
    public void QualifiedNamesWorkAndUserFunctionsTakePrecedence()
    {
        Assert.That(RunVm(new AloeCompiler().Compile(
            "function main(args: string[]): int { return aloe.system.to_int(42.9); }")), Is.EqualTo(42));
        Assert.That(RunVm(new AloeCompiler().Compile(
            "function to_int(value: float): int { return 7; } function main(args: string[]): int { return to_int(42.9); }")), Is.EqualTo(7));
    }

    [Test]
    public void SharedConversionHelper_FollowsTheDecisionTable()
    {
        Assert.That(AloeNumericConversion.Convert(CommonLib.Constants.EnumSyscall.NumericToDecimal, AloeValue.FromFloat(0.1f)).AsDecimal,
            Is.EqualTo(0.1m));
        Assert.That(AloeNumericConversion.Convert(CommonLib.Constants.EnumSyscall.NumericToFloat, AloeValue.FromDecimal(0.1m)).AsFloat,
            Is.EqualTo((double)0.1f));
        Assert.Throws<OverflowException>(() =>
            AloeNumericConversion.Convert(CommonLib.Constants.EnumSyscall.NumericToInt, AloeValue.FromFloat(float.MaxValue)));
        Assert.That(AloeNumericConversion.Accepts(CommonLib.Constants.EnumSyscall.NumericToChar, CommonLib.Constants.EnumValueKind.Float), Is.False);
    }

    private static string ConversionSource(string type, string expression, string expected) => $$"""
        function main(args: string[]): int {
            let small: byte = 255;
            let zero: byte = 0;
            let value: {{type}} = {{expression}};
            let expected: {{type}} = {{expected}};
            if (value == expected) { return 1; }
            return 0;
        }
        """;
}
