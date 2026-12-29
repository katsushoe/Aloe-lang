using Aloe.CompilerLib;
using Aloe.RuntimeLib;
using NUnit.Framework;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0132: properties of the class in trait methods, and literals without an end.</summary>
[TestFixture]
public sealed class TraitPropertyAndLiteralErrorTests
{
    private const string Class = """

        class B { field n: int = 0; public property N: int { get { return this.n; } set { this.n = value; } } }
        class C extends B with T {
            field v: int = 0;
            public property V: int { get { return this.v; } set { this.v = value; } }
            public method put(x: int): void { this.V = x; with (this) { .N = .V + 1; } print(this.V + this.N); }
            public method mine(): int { return 9; }
            public method show(): void { with (this) { .put(.mine()); } }
        }
        function main(args: string[]): int { let c: C = new C(); c.m(); return 0; }
        """;

    private static string Trait(string body) => $"trait T {{ require method put(x: int): void; public method m(): void {{ {body} }} }}" + Class;

    [TestCase("this.V = 1;")]
    [TestCase("this.N = 1;")]
    [TestCase("lock (this) { this.V = 1; }")]
    [TestCase("print(this.V);")]
    [TestCase("with (this) { .V = 1; }")]
    [TestCase("with (this) { .N = 1; }")]
    [TestCase("with (this) { print(.V); }")]
    [TestCase("with (this) { .v = 1; }")]
    public void ATraitCannotUseAPropertyOfItsClass(string body)
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(Trait(body)))!.Message,
            Does.Contain("Trait 'T' methods cannot access class fields or properties; call a required method instead."));

    [TestCase("this.show();", "show")]
    [TestCase("with (this) { .show(); }", "show")]
    [TestCase("with (this) { print(.mine()); }", "mine")]
    [TestCase("with (this) { .put(.mine()); }", "mine")]
    public void ATraitCannotCallAMethodThatItDoesNotKnow(string body, string name)
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(Trait(body)))!.Message,
            Does.Contain($"Trait 'T' methods may call only its own, included or required methods; '{name}' is not one of them."));

    // The class itself and a value of the class type keep their access.
    [TestCase("this.put(3);", "7")]
    [TestCase("with (this) { .put(3); }", "7")]
    [TestCase("let c: C = this; c.show(); with (c) { .show(); print(.mine()); }", "19|19|9")]
    [TestCase("let c: C = this; c.V = 4; print(c.V); with (c) { .V = 5; print(.V); }", "4|5")]
    public void OtherAccessStays(string body, string expected)
    {
        var output = new List<string>();
        var vm = new AloeVm(new AloeCompiler().Compile(Trait(body))) { OutputWriter = output.Add };
        vm.RunFromEntryPoint();
        Assert.That(string.Join("|", output), Is.EqualTo(expected));
    }

    [TestCase("print(\"ab\ncd\");", 2, 11)]
    [TestCase("print(\"ab\r\ncd\");", 2, 11)]
    [TestCase("print(\"ab);", 2, 11)]
    [TestCase("print(\"ab\\\ncd\");", 2, 11)]
    [TestCase("let c: char = 'ab';", 2, 19)]
    public void AnUnclosedLiteralIsReportedWhereItStarts(string statement, int line, int column)
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
                "function main(args: string[]): int {\n    " + statement + "\n    return 0;\n}\n"))!.Message,
            Does.Contain("A string or character literal is not closed.").And.Contain($"line {line}, col {column}"));

    [Test]
    public void AnUnclosedLiteralInAnImportedFileNamesTheFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "aloe-literal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "util"));
        try
        {
            File.WriteAllText(Path.Combine(root, "util", "a.aloe"), "namespace util;\nfunction f(): string { return \"a\nb\"; }\n");
            var main = Path.Combine(root, "main.aloe");
            File.WriteAllText(main, "import util.f;\nfunction main(args: string[]): int { print(f()); return 0; }\n");
            Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().CompileFiles(main))!.Message,
                Does.Contain("A string or character literal is not closed.").And.Contain("util/a.aloe, line 2, col 31"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
