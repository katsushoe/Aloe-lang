using Aloe.CommonLib;

namespace Aloe.CompilerLib.Tests;

// Decision 0118: using is reserved without syntax, so that a using block can be added after 1.0.
public sealed class ReservedUsingTests
{
    [TestCase("function main(args: string[]): int { var using = 1; return 0; }")]
    [TestCase("function main(args: string[]): int { let using: int = 1; return 0; }")]
    [TestCase("function f(using: int): int { return 1; } function main(args: string[]): int { return 0; }")]
    [TestCase("function using(): int { return 1; } function main(args: string[]): int { return 0; }")]
    [TestCase("class using { construct() { } } function main(args: string[]): int { return 0; }")]
    [TestCase("class A { field using: int = 1; construct() { } } function main(args: string[]): int { return 0; }")]
    public void Using_CannotBeAName(string source)
    {
        Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source));
        Assert.DoesNotThrow(() => new AloeCompiler().Compile(source.Replace("using", "used")), "only the name is wrong");
    }

    [Test]
    public void UsingBlock_IsRejected()
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "class A { construct() { } } function main(args: string[]): int { using (a = new A()) { } return 0; }"))!.Message,
            Does.Contain("using"));

    [Test]
    public void NamesThatContainUsing_AreAccepted()
        => Assert.DoesNotThrow(() => new AloeCompiler().Compile(
            "function main(args: string[]): int { var usingCount = 1; var Using = 2; return usingCount + Using; }"));
}
