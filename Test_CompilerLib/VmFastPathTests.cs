using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0102: element, struct field and float instructions run on a fast path, alone or as fused
/// sequences. A traced run still executes every instruction through its command, so it gives the expected result.</summary>
public sealed class VmFastPathTests
{
    // Float literals have no exponent form: 1e30, 1e-30 and 3e38.
    private const string Large = "1000000000000000000000000000000.0";
    private const string Small = "0.000000000000000000000000000001";
    private const string Huge = "300000000000000000000000000000000000000.0";

    private const string Bullets = """
struct Bullet { field x: float; field y: float; field vx: float; field hits: int; field on: bool; }
function make(n: int): Bullet() {
    let items: Bullet() = ();
    var i = 0;
    while (i < n) { items.Add(Bullet { x: i * 1.5, y: 0.25, vx: 2.0, hits: i, on: false }); i = i + 1; }
    return items;
}

""";

    private static (List<string> Output, string? Error, long Instructions) Run(Module module, bool trace)
    {
        var settings = new AloeVmSettings();
        settings.Logging.FileEnabled = false;
        settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var output = new List<string>();
        long count = 0;
        vm.OutputWriter = output.Add;
        vm.TraceEnabled = trace;
        vm.TraceWriter = _ => count++;
        string? error = null;
        try { vm.RunFromEntryPoint(); }
        catch (Exception exception) { error = $"{exception.GetType().Name}: {exception.Message}"; }
        return (output, error, count);
    }

    private static (List<string> Output, string? Error) RunBoth(string source)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var expected = Run(module, trace: true);
        var actual = Run(module, trace: false);
        Assert.That(actual.Output, Is.EqualTo(expected.Output));
        Assert.That(actual.Error, Is.EqualTo(expected.Error));
        Assert.That(expected.Instructions, Is.GreaterThan(0));
        Assert.That(actual.Instructions, Is.Zero);
        return (actual.Output, actual.Error);
    }

    [Test]
    public void ElementFields_UpdateInPlaceAndKeepValueCopies()
    {
        var (output, error) = RunBoth(Bullets + """
function main(args: string[]): int {
    let items: Bullet() = make(3);
    let alias: Bullet() = items;
    let before: Bullet = items[1];
    var i = 0;
    while (i < 3) {
        let x: float = items[i].x + items[i].vx * 0.5;
        items[i].x = x;
        items[i].hits = items[i].hits * 2 + 1;
        items[i].on = i == 1;
        i = i + 1;
    }
    print(before.x); print(before.hits); print(alias[1].x); print(alias[1].hits);
    print(alias[1].on); print(alias[2].on); print(items[2].x);
    return 0;
}
""");
        Assert.That(error, Is.Null);
        Assert.That(output, Is.EqualTo(new[] { "1.5", "1", "2.5", "3", "true", "false", "4" }).IgnoreCase);
    }

    [TestCase("items[i].x", "3")]
    [TestCase("items[i].x", "-1")]
    [TestCase("plain[i]", "2")]
    [TestCase("plain[i]", "-1")]
    public void ElementRead_OutOfRangeReportsTheSameError(string expression, string index)
    {
        var (_, error) = RunBoth(Bullets + $$"""
function main(args: string[]): int {
    let items: Bullet() = make(3);
    let plain: float[] = [1.0, 2.0];
    print(items[0].x); print(plain[0]);
    let i: int = {{index}};
    print({{expression}});
    return 0;
}
""");
        Assert.That(error, Does.Contain("Array index must be an int within 0..Length-1."));
    }

    [Test]
    public void ElementWrite_OutOfRangeReportsTheSameErrorAndChangesNothing()
    {
        var (output, error) = RunBoth(Bullets + """
function main(args: string[]): int {
    let items: Bullet() = make(2);
    let i: int = 2;
    let plain: int[] = [1, 2];
    plain[0] = 5;
    print(plain[0]);
    plain[i] = 9;
    return 0;
}
""");
        Assert.That(output, Is.EqualTo(new[] { "5" }));
        Assert.That(error, Does.Contain("Array index must be an int within 0..Length-1."));
    }

    [Test]
    public void ElementAccess_AfterDeletingOneReferenceUsesTheOther()
    {
        var (output, error) = RunBoth(Bullets + """
function main(args: string[]): int {
    let items: Bullet() = make(2);
    let alias: Bullet() = items;
    let i: int = 0;
    print(items[i].y);
    delete items;
    print(alias[i].y);
    return 0;
}
""");
        Assert.That(error, Is.Null);
        Assert.That(output, Is.EqualTo(new[] { "0.25", "0.25" }));
    }

    [TestCase("a * a", Large)]
    [TestCase("a * a", Small)]
    [TestCase("a + a", Huge)]
    [TestCase("0.0 - a - a", Huge)]
    [TestCase("a / 0.0", "1.0")]
    [TestCase("a / " + Large, Small)]
    [TestCase("a / 3.0", "1.0")]
    [TestCase("a / n", "1.0")]
    [TestCase("n / a", "0.0")]
    [TestCase("a * n", "0.1")]
    [TestCase("n - a", "0.1")]
    public void FloatArithmetic_MatchesTheCommands(string expression, string value)
    {
        RunBoth($$"""
function main(args: string[]): int {
    let a: float = {{value}};
    let n: int = 3;
    let r: float = {{expression}};
    print(r);
    return 0;
}
""");
    }

    [Test]
    public void FloatArithmetic_OverflowUnderflowAndZeroDivisionStillThrow()
    {
        const string template = "function main(args: string[]): int {{ let a: float = {0}; let r: float = {1}; print(r); return 0; }}";
        Assert.That(RunBoth(string.Format(template, Large, "a * a")).Error, Does.Contain("overflow"));
        Assert.That(RunBoth(string.Format(template, Small, "a * a")).Error, Does.Contain("underflow"));
        Assert.That(RunBoth(string.Format(template, "0.0", "1.0 / a")).Error, Does.Contain("Division by zero"));
    }

    [TestCase("2147483647", "a + 1")]
    [TestCase("-2147483647", "a - 2")]
    [TestCase("65536", "a * a")]
    [TestCase("7", "a / 0")]
    [TestCase("-7", "a / 2")]
    [TestCase("46340", "a * a")]
    public void IntArithmetic_MatchesTheCommands(string value, string expression)
    {
        RunBoth($$"""
function main(args: string[]): int {
    let a: int = {{value}};
    let r: int = {{expression}};
    print(r);
    return 0;
}
""");
    }

    [Test]
    public void Comparisons_MatchForFloatMixedAndNegativeZero()
    {
        var (_, error) = RunBoth("""
function show(a: float, b: float, n: int): void {
    print(a < b); print(a <= b); print(a > b); print(a >= b); print(a == b); print(a != b);
    print(a < n); print(n <= a); print(n == a); print(n != b);
}
function main(args: string[]): int {
    show(1.5, 2.5, 2); show(2.0, 2.0, 2); show(0.0, 0.0 * -1.0, 0); show(-3.5, 3.5, -3);
    return 0;
}
""");
        Assert.That(error, Is.Null);
    }

    [Test]
    public void ErrorInsideTry_IsCaughtWithTheRightStackAndLocals()
    {
        var (output, error) = RunBoth(Bullets + """
function probe(items: Bullet(), i: int): float {
    var result = -1.0;
    try { result = items[i].x * 2.0 + 1.0; } catch { print("caught"); }
    return result;
}
function main(args: string[]): int {
    let items: Bullet() = make(2);
    print(probe(items, 1) + probe(items, 5) + probe(items, 0));
    return 0;
}
""");
        Assert.That(error, Is.Null);
        Assert.That(output, Is.EqualTo(new[] { "caught", "4" }));
    }

    [Test]
    public void CallsInsideExpressions_ReturnToTheRightFrame()
    {
        var (output, error) = RunBoth("""
function fib(n: int): int { if (n < 2) { return n; } return fib(n - 1) + fib(n - 2); }
function scale(v: float, k: float): float { return v * k; }
function main(args: string[]): int {
    print(fib(15) + fib(5) * 2);
    print(scale(1.5, 2.0) - scale(0.5, 2.0));
    return 0;
}
""");
        Assert.That(error, Is.Null);
        Assert.That(output, Is.EqualTo(new[] { "620", "2" }));
    }

    [Test]
    public void ReplaceModule_DropsTheDecodedCodeOfTheOldModule()
    {
        static Module Compile(string source) => AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var settings = new AloeVmSettings();
        settings.Logging.FileEnabled = false;
        settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(Compile("function main(args: string[]): int { var a = 1; a = a + 41; print(a); return 0; }"), settings);
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        vm.Pop();
        vm.ReplaceModule(Compile("function main(args: string[]): int { var a = 1; a = a - 8; print(a); return 0; }"));
        vm.RunFromEntryPoint();
        Assert.That(output, Is.EqualTo(new[] { "42", "-7" }));
    }
}
