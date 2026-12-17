namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0091 (13c-3): decimal gives the results of .NET's System.Decimal in the VM and in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string DecimalTypes = """
function half(x: decimal): decimal { return x / 2; }
function show(label: string, x: decimal): void { print(label); print(x); }
""";

    [TestCase("print(1.50:d + 2); print(10:d / 4); print(7 % 2.5:d); print(1:d / 3); print(2:d / 3); print(-0.0:d); print(0.00:d * -1);", TestName = "WasmDecimal_Basics")]
    [TestCase("var a = 1.1:d; var b = 2.20:d; print(a + b); print(a - b); print(a * b); print(b / a); print(b % a); print(a == 1.10:d); print(a < b); print(b >= a); print(a != b);", TestName = "WasmDecimal_Locals")]
    [TestCase("var x = 79228162514264337593543950335:d; print(x); print(x - 1); print(x / 10); try { print(x + 1); } catch (e: OverflowException) { print(e.Message); } try { print(x * 2); } catch (e: OverflowException) { print(e.Message); }", TestName = "WasmDecimal_Overflow")]
    [TestCase("var t = 0.0000000000000000000000000001:d; try { print(t * t); } catch (e: OverflowException) { print(e.Message); } try { print(t / 100000); } catch (e: OverflowException) { print(e.Message); } try { print(t / 0); } catch (e: ZeroDivisionException) { print(e.Message); } try { print(t % 0); } catch (e: ZeroDivisionException) { print(e.Message); }", TestName = "WasmDecimal_UnderflowAndZero")]
    [TestCase("print(to_int(12.99:d)); print(to_int(-12.99:d)); print(to_byte(255.9:d)); print(to_float(2.5:d)); print(to_decimal(to_float(0.1:d))); print(to_decimal(to_float(1:d / 3))); print(to_decimal(to_float(7922816251426433759354395:d))); print(to_decimal(0.1)); print(to_decimal(10000000000.0)); print(to_decimal(123456.789)); print(to_decimal(0.000001)); print(to_decimal(16777217.0)); print(to_decimal(-3)); print(to_decimal(0.0000000000000000000000001234567));", TestName = "WasmDecimal_Conversions")]
    [TestCase("try { print(to_int(3000000000:d)); } catch (e: OverflowException) { print(e.Message); } try { print(to_byte(-1:d)); } catch (e: OverflowException) { print(e.Message); } try { print(to_decimal(to_float(79228162514264337593543950335:d))); } catch (e: OverflowException) { print(e.Message); } try { print(to_decimal(1000000000000000000000000000000.0)); } catch (e: OverflowException) { print(e.Message); } try { print(to_decimal(0.00000000000000000000000000000000001)); } catch (e: OverflowException) { print(e.Message); }", TestName = "WasmDecimal_ConversionErrors")]
    [TestCase("print(half(5:d)); show(\"v\", 3.000:d * 1.5:d); var acc = 0:d; var i = 0; while (i < 10) { acc = acc + 0.1:d; i = i + 1; } print(acc); print(acc == 1);", TestName = "WasmDecimal_Functions")]
    [TestCase("var x = 79228162514264337593543950335:d; print(x / 1.0000000000000000000000000001:d); print(x / 1.000000000000000000000000001:d); print(1:d / 7); print(x / 3); print(0.0000000000000000000000000003:d / 2); print(-5:d / 0.0000000000000000000000000007:d); try { print(x / 0.99:d); } catch (e: OverflowException) { print(e.Message); }", TestName = "WasmDecimal_DivisionRounding")]
    [TestCase("print(0.1000:d + 0.2:d); print(1:d - 1.000:d); print(-1:d + 1.0:d); print(0.000:d + 5); print(5 - 0.00:d); print(1.00:d * 0); print(0.00000000000001:d * 0.00000000000001:d); print(123456789012345.6789:d * 1000000000.123:d); print(1234567890123456789.0123456789:d * 1.000000001:d);", TestName = "WasmDecimal_ScalesAndSigns")]
    [TestCase("let o: object = 1.50:d; var d = o as decimal ifnot 0:d; print(d); let fixed: decimal = o; print(fixed * 2); let money: Decimal = 2.25:d; let opaque: object = money; var back = opaque as Decimal; print(back.ToDecimal()); let q: object = 5; var e = q as decimal ifnot 9.9:d; print(e); try { var bad = q as decimal; print(bad); } catch (x: InvalidCastException) { print(x.Message); } let taken: decimal = unbox o; print(taken); print(o == invalid);", TestName = "WasmDecimal_Boxes")]
    public void DecimalsMatchInVmAndDirectWasm(string body)
        => AssertTaskParity(DecimalTypes + "\nfunction main(args: string[]): int { " + body + " return 0; }");
}

public sealed partial class WasmPrintTests
{
    private const string DecimalOperations = """
function ops(a: decimal, b: decimal): void {
    try { print(a + b); } catch (e: OverflowException) { print(e.Message); }
    try { print(a - b); } catch (e: OverflowException) { print(e.Message); }
    try { print(a * b); } catch (e: OverflowException) { print(e.Message); }
    try { print(a / b); } catch (e: OverflowException) { print(e.Message); } catch (e: ZeroDivisionException) { print(e.Message); }
    try { print(a % b); } catch (e: ZeroDivisionException) { print(e.Message); }
    print(a < b); print(a == b); print(a >= b);
    try { print(to_int(a)); } catch (e: OverflowException) { print(e.Message); }
    try { print(to_decimal(to_float(b))); } catch (e: OverflowException) { print(e.Message); }
}
""";

    [Test]
    public void DecimalFieldsMatchInVmAndDirectWasm()
        => AssertTaskParity("""
class Account {
    field balance: decimal;
    construct(b: decimal) { this.balance = b; }
    public property Balance: decimal { get { return this.balance; } }
    public method deposit(x: decimal): void { this.balance = this.balance + x; }
}
function main(args: string[]): int { var a = new Account(10.50:d); a.deposit(0.25:d); a.deposit(-11:d); print(a.Balance); return 0; }
""");

    /// <summary>Random operands of every size and scale: each operation prints its result or its exception message.</summary>
    [TestCase(20261214, TestName = "WasmDecimal_RandomDifferential1")]
    [TestCase(91, TestName = "WasmDecimal_RandomDifferential2")]
    [TestCase(13, TestName = "WasmDecimal_RandomDifferential3")]
    public void RandomDecimalOperationsMatchInVmAndDirectWasm(int seed)
    {
        var random = new Random(seed);
        var body = new System.Text.StringBuilder();
        for (var i = 0; i < 120; i++)
            body.Append("ops(").Append(RandomDecimalLiteral(random)).Append(", ").Append(RandomDecimalLiteral(random)).Append("); ");
        var source = DecimalOperations + "\nfunction main(args: string[]): int { " + body + "return 0; }";
        var vm = QuietVm(new AloeCompiler().Compile(source));
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(output, Has.Count.EqualTo(120 * 10));
        Assert.That(output, Does.Contain("Value was either too large or too small for a Decimal."));
        Assert.That(output, Does.Contain("Division by zero."));
        AssertTaskParity(source);
    }

    private static string RandomDecimalLiteral(Random random)
    {
        if (random.Next(12) == 0) return random.Next(2) == 0 ? "0:d" : "0.000:d";
        var bits = random.Next(1, 97); // mantissas of every length up to 96 bits
        var mantissa = System.Numerics.BigInteger.Zero;
        for (var bit = 0; bit < bits - 1; bit++) mantissa = mantissa * 2 + random.Next(2);
        mantissa += System.Numerics.BigInteger.One << (bits - 1);
        var bytes = mantissa.ToByteArray();
        Array.Resize(ref bytes, 12);
        var value = new decimal(BitConverter.ToInt32(bytes, 0), BitConverter.ToInt32(bytes, 4), BitConverter.ToInt32(bytes, 8),
            random.Next(2) == 0, (byte)random.Next(29));
        return value.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":d";
    }
}

public sealed partial class WasmPrintTests
{
    [TestCase("function main(args: string[]): int { var xs: decimal[] = new decimal[2]; print(xs.Length); return 0; }", TestName = "WasmDecimal_ArrayUnsupported")]
    [TestCase("function main(args: string[]): int { let xs: decimal() = (1.5:d, 2.5:d); print(xs.Length); return 0; }", TestName = "WasmDecimal_ListUnsupported")]
    [TestCase("function main(args: string[]): int { var s = \"v=\" + 1.5:d; print(s); return 0; }", TestName = "WasmDecimal_ConcatUnsupported")]
    public void UnsupportedDecimalUsesAreRejected(string source)
        => Assert.That(() => new Aloe.Aloe2Wasm.AloeWasmCompiler().Compile(Aloe.CommonLib.AloeBcCodec.Read(Aloe.CommonLib.AloeBcCodec.Write(new AloeCompiler().CompileForWasm(source)))),
            Throws.InstanceOf<NotSupportedException>().Or.InstanceOf<AloeCompileException>());
}
