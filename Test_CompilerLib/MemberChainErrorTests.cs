using Aloe.CompilerLib;
using Aloe.RuntimeLib;
using NUnit.Framework;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0130: what a member chain still rejects.</summary>
[TestFixture]
public sealed class MemberChainErrorTests
{
    [Test]
    public void ATraitCannotReadAPropertyOfItsClass()
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile("""
            trait T { public method m(): int { return this.V; } }
            class C with T { public property V: int { get { return 3; } } }
            function main(args: string[]): int { return 0; }
            """))!.Message, Does.Contain("Trait 'T' methods cannot access class fields"));

    [Test]
    public void APipeInAFieldCanBeWrittenAndClosed()
    {
        var output = new List<string>();
        var vm = new AloeVm(new AloeCompiler().Compile("""
            class C {
                field q: pipe<int>;
                construct() { this.q = pipe<int>.create(); }
                public method run(): void { this.q.write(3); this.q.close(); print("ok"); }
            }
            function main(args: string[]): int { let c: C = new C(); c.run(); return 0; }
            """)) { OutputWriter = output.Add };
        vm.RunFromEntryPoint();
        Assert.That(output, Is.EqualTo(new[] { "ok" }));
    }

    [TestCase("this.b.Pt.x = 1;", "returns a copy")]
    [TestCase("this.b.point().x = 1;", "returns a copy")]
    [TestCase("this.b.Ro = 1;", "Cannot assign a getter-only property.")]
    [TestCase("this.b.n = 1;", "'B.n' is not a property.")]
    [TestCase("print(this.b.n);", "'B.n' is not a public instance property.")]
    [TestCase("this.b.hidden();", "'B.hidden' is not a public instance method.")]
    [TestCase("print(this.b.hidden());", "'B.hidden' is not a public instance method.")]
    [TestCase("this.b.value();", "Ignoring a non-void method result")]
    [TestCase("print(this.b.nothing());", "cannot be used as a value")]
    [TestCase("this.fixed.x = 1;", "readonly field 'fixed'")]
    [TestCase("this.g.x = 1;", "guarded field 'g' can be written only inside lock (this)")]
    [TestCase("let o: C = new C(); o.p.x = 1;", "requires own (o) or lock (o)")]
    [TestCase("this.p.z = 1;", "Struct 'P' has no field 'z'")]
    [TestCase("this.p.x = \"a\";", "expected Int, found String")]
    [TestCase("this.k[\"a\"] = 2;", "Set(key, value)")]
    [TestCase("this.a.Add(1);", "cannot be called as a statement on int[]")]
    [TestCase("print(this.Missing);", "Unknown field 'Missing'")]
    [TestCase("this.Own.x = 1;", "returns a copy")]
    [TestCase("this.b.nothing()", "Expected Semicolon")]
    public void InvalidChainsAreErrors(string body, string expected)
    {
        var source = """
            struct P { field x: int; }
            class B {
                field n: int = 1;
                public property Pt: P { get { return P{x: 1}; } }
                public property Ro: int { get { return 1; } }
                public method point(): P { return P{x: 1}; }
                public method value(): int { return 1; }
                public method nothing(): void { }
                method hidden(): void { }
            }
            class C {
                field b: B = new B(); field p: P = P{x: 1}; field k: map<string/int> = ["a": 1]; field a: int[] = [1];
                readonly field fixed: P = P{x: 1}; guarded field g: P = P{x: 1};
                public property Own: P { get { return P{x: 1}; } }
                public method run(): void { BODY }
            }
            function main(args: string[]): int { return 0; }
            """.Replace("BODY", body);
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source));
        Assert.That(error!.Message, Does.Contain(expected));
    }
}
