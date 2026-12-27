using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

// Decision 0117: -x is 0 - x and +x is 0 + x for every numeric operand.
public sealed class UnarySignTests
{
    [TestCase("var x = 42; return -x;", -42)]
    [TestCase("var x = 42; return +x;", 42)]
    [TestCase("return -(5);", -5)]
    [TestCase("return - 5;", -5)]
    [TestCase("return +5;", 5)]
    [TestCase("return - 2147483648;", int.MinValue)]
    [TestCase("return -(-5);", 5)]
    [TestCase("var x = 5; return - -x;", 5)]
    [TestCase("var x = 5; return -x - -x;", 0)]
    [TestCase("var x = 5; return 3 * -x + 1;", -14)]
    [TestCase("var x = 5; return 3 * -1 + x;", 2)]
    [TestCase("var x = 5; return -x * -x;", 25)]
    [TestCase("var x = 7; return -x / 2;", -3)]
    [TestCase("var x = 1; return -x << 2;", -4)]
    [TestCase("var x = 5; return -~x;", 6)]
    [TestCase("var x = 5; return ~-x;", 4)]
    [TestCase("return -(5) + 3;", -2)]
    [TestCase("return 10-+5;", 5)]
    [TestCase("var a = [4]; return -a[0];", -4)]
    [TestCase("var a = [4, 7]; return a[-(-1)];", 7)]
    [TestCase("return -twice(3);", -6)]
    [TestCase("return twice(-twice(1));", -4)]
    [TestCase("var b = new Box(); return -b.Value;", -9)]
    [TestCase("let f: (int) -> int = (n: int) => -n; return f(8);", -8)]
    [TestCase("let o: object = \"a\"; return o as int ifnot -1;", -1)]
    [TestCase("let o: object = \"a\"; var x = 6; return o as int ifnot -x;", -6)]
    [TestCase("let b: byte = 200; let i: int = -b; return i;", -200)]
    [TestCase("let b: byte = +5; return b + 0;", 5)]
    [TestCase("var n = new Integer(4); return -n;", -4)]
    [TestCase("let o: object = 4; let i: int = -o; return i;", -4)]
    [TestCase("if (-1.5 == -(1.5)) { return 1; } return 0;", 1)]
    [TestCase("var x = 2.25:d; if (-x == -2.25:d) { return 1; } return 0;", 1)]
    [TestCase("var x = 1; if (-x < 0 and not (-x > 0)) { return 1; } return 0;", 1)]
    [TestCase("if (-(5) + 3 == -2) { return 1; } return 0;", 1)]
    public void SignedOperand_Evaluates(string body, int expected)
        => Assert.That(Run(body), Is.EqualTo(expected));

    [TestCase("var x = -2147483648; return -x;")]
    [TestCase("return -(-2147483648);")]
    public void NegatingTheSmallestInt_Overflows(string body)
        => Assert.Throws<OverflowException>(() => Run(body));

    [TestCase("return -true;", "Unary '-' requires a numeric operand, found bool")]
    [TestCase("print(-\"a\"); return 0;", "found string")]
    [TestCase("print(+\"a\"); return 0;", "Unary '+' requires a numeric operand, found string")]
    [TestCase("print(-'a'); return 0;", "found char")]
    [TestCase("print(-Kind.A); return 0;", "Unary '-' requires a numeric operand")]
    [TestCase("let o: object = 1; print(-o); return 0;", "Unary '-' requires a numeric operand")]
    [TestCase("return - 2147483649;", "outside the int range")]
    [TestCase("return +2147483648;", "outside the int range")]
    [TestCase("return -;", "")]
    public void InvalidOperand_IsRejected(string body, string message)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(Program(body)));
        Assert.That(error!.Message, Does.Contain(message));
    }

    // The constant analysis must read -(5) + 3 as -2, not as -(5 + 3).
    [TestCase("-(5) + 3 == -8")]
    [TestCase("- 5 + 3 == -8")]
    [TestCase("+(5) - 3 == 8")]
    public void ConstantAnalysis_BindsTheSignFirst(string condition)
    {
        var source = "class C { field x: int; construct() { if (" + condition + ") { this.x = 1; } } } function main(args: string[]): int { return 0; }";
        Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source));
    }

    private static string Program(string body)
        => "enum Kind { A } class Box { public property Value: int { get { return 9; } } } function twice(n: int): int { return n * 2; } " +
           "function main(args: string[]): int { " + body + " }";

    private static long Run(string body)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(Program(body))));
        var settings = new AloeVmSettings();
        settings.Logging.ConsoleEnabled = false;
        settings.Logging.FileEnabled = false;
        var vm = new AloeVm(module, settings);
        vm.RunFromEntryPoint();
        return vm.Pop().AsInt;
    }
}

public sealed partial class WasmPrintTests
{
    [TestCase("var x = 42; print(-x); print(+x); print(- -x); print(3 * -x);", TestName = "WasmUnarySign_Int")]
    [TestCase("var x = 1.5; print(-x); print(+x); var z = 0.0; print(-z); print(-x * 2);", TestName = "WasmUnarySign_Float")]
    [TestCase("var x = 1.10:d; print(-x); print(+x); print(-x - -x);", TestName = "WasmUnarySign_Decimal")]
    [TestCase("let b: byte = 200; print(-b); print(+b);", TestName = "WasmUnarySign_Byte")]
    [TestCase("let a: int = -2147483648; try { print(-a); } catch (e: OverflowException) { print(e.Message); }", TestName = "WasmUnarySign_Overflow")]
    public void UnarySignsMatchInVmAndDirectWasm(string body)
        => AssertTaskParity("function main(args: string[]): int { " + body + " return 0; }");
}
