namespace Aloe.CompilerLib.Tests;

public sealed class IntegerLiteralRangeTests
{
    [TestCase("2147483648")]
    [TestCase("-2147483649")]
    [TestCase("0x80000000")]
    [TestCase("0xFFFFFFFFFFFFFFFF")]
    [TestCase("0b100000000000000000000000000000000")]
    [TestCase("99999999999999999999")]
    public void OutsideInt32_IsACompileErrorWithAPosition(string literal)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(Program(literal)));
        Assert.That(error!.Message, Does.Contain("outside the int range").And.Contain("line 1"));
    }

    [TestCase("2147483647")]
    [TestCase("-2147483648")]
    [TestCase("0x7FFFFFFF")]
    public void Int32Bounds_AreAccepted(string literal)
        => Assert.DoesNotThrow(() => new AloeCompiler().Compile(Program(literal)));

    [TestCase("'a' + 1", "found char and int")]
    [TestCase("\"a\" < \"b\"", "found string and string")]
    [TestCase("1.5:d + 1.5", "decimal and float cannot be mixed")]
    public void NumericOperatorErrors_NameTheOperands(string expression, string expected)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "function main(args: string[]): int { print(" + expression + "); return 0; }"));
        Assert.That(error!.Message, Does.Contain(expected));
    }

    private static string Program(string literal)
        => "function main(args: string[]): int { let x: int = " + literal + "; return 0; }";
}
