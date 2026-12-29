using Aloe.CompilerLib;
using NUnit.Framework;

namespace Aloe.CompilerLib.Tests;

// Decision 0129: classes, interfaces, traits and exceptions can be used before their declaration.
public partial class WasmPrintTests
{
    private const string OrderMain = "function main(args: string[]): int { let c: C = new C(); print(c.m()); return 0; }\n";

    [TestCase("class C extends B { } class B { public method m(): int { return 1; } }", "1")]
    [TestCase("class C extends B { public override method m(): int { return this.k() + 1; } } " +
        "class B extends A { protected method k(): int { return this.a; } } " +
        "class A { field a: int = 5; public virtual method m(): int { return 0; } }", "6")]
    [TestCase("class C extends B { construct() { super(3); } } class B { field n: int; construct(n: int) { this.n = n; } public method m(): int { return this.n; } }", "3")]
    [TestCase("class C implements I { public method m(): int { return 2; } } interface I { method m(): int; }", "2")]
    [TestCase("class C implements I { public method m(): int { return 2; } } interface I extends J { } interface J { method m(): int; }", "2")]
    [TestCase("class C with T { } trait T { public method m(): int { return 3; } }", "3")]
    [TestCase("class C with T { } trait T with U { public method m(): int { return this.u(); } } trait U { method u(): int { return 4; } }", "4")]
    [TestCase("sealed class C extends B implements I with T { } class B { } interface I { } trait T { public method m(): int { return 3; } }", null)]
    [TestCase("class C { field b: B = new B(); public method m(): int { let b: B = this.b; return b.n(); } } class B { public method n(): int { return 7; } }", "7")]
    [TestCase("class C { public method m(): int { let b: B = new B(this); return b.n(); } public method v(): int { return 8; } } " +
        "class B { field c: C; construct(c: C) { this.c = c; } public method n(): int { let c: C = this.c; return c.v(); } }", "8")]
    [TestCase("class C { public method m(): int { return use(make(), [new B()], new B()); } } function make(): B { return new B(); } " +
        "function use(a: B, list: B[], i: I): int { let b: B = list[0]; return a.n() + b.n() + i.n(); } " +
        "class B implements I { public method n(): int { return 3; } } interface I { method n(): int; }", "9")]
    [TestCase("class C { public method m(): int { let f: (B) -> int = get; return f(new B()); } } function get(b: B): int { return b.n(); } class B { public method n(): int { return 3; } }", "3")]
    [TestCase("class C { public method m(): int { let l: B() = (); l.Add(new B()); let k0: map<string/B> = [\"a\": new B()]; let k: map<string/B> = keep(k0); return l.Length; } } " +
        "function keep(k: map<string/B>): map<string/B> { return k; } class B { }", "1")]
    public void TypesAreUsedBeforeTheirDeclaration(string types, string? expected)
    {
        if (expected == null) Assert.DoesNotThrow(() => new AloeCompiler().Compile(types + "\n" + OrderMain));
        else AssertVmAndWasm(types + "\n" + OrderMain, expected);
    }

    [Test]
    public void ExceptionsAreUsedBeforeTheirDeclaration()
        => AssertVmAndWasm("""
            exception Low : Middle { field low: int; }
            exception Middle : High { field middle: int; }
            exception High { field high: int; }
            function main(args: string[]): int {
                try { throw Low { Message: "x", high: 1, middle: 2, low: 3 }; }
                catch (e: High) { print(e.high); print(e.TypeName); }
                try { throw Low { Message: "x", high: 1, middle: 2, low: 3 }; }
                catch (e: Low) { print(e.high + e.middle * 10 + e.low * 100); }
                return 0;
            }
            """, "1|Low|321");

    [Test]
    public void StaticFieldsKeepTheDeclarationOrder()
        => AssertVmAndWasm("""
            class C extends B { static field c: int = note("C"); public method m(): int { return 0; } }
            class X { static field x: int = note("X"); }
            class B { static field b: int = note("B"); }
            function note(name: string): int { print(name); return 1; }
            """ + "\n" + OrderMain, "C|X|B|0");

    [TestCase("class A extends B { } class B extends A { }", "'A' cannot inherit from itself")]
    [TestCase("class A extends A { }", "'A' cannot inherit from itself")]
    [TestCase("class A extends B { } class B extends C2 { } class C2 extends A { }", "'A' cannot inherit from itself")]
    [TestCase("interface A extends B { } interface B extends A { }", "'A' cannot inherit from itself")]
    [TestCase("exception A : A { }", "'A' cannot inherit from itself")]
    [TestCase("class A extends B { } sealed class B { }", "Sealed class 'B' cannot be extended")]
    [TestCase("class A extends I { } interface I { }", "Base class must be a declared class")]
    [TestCase("class A extends Missing { }", "Base class must be a declared class")]
    [TestCase("class A implements B { } class B { }", "Implemented types must be declared interfaces")]
    [TestCase("class A implements I { } interface I { method m(): int; }", "must provide public method 'm'")]
    [TestCase("class A extends B { public method m(): int { return 1; } } class B { public method m(): int { return 1; } }", "already exists in a base class")]
    [TestCase("class A extends B { } class B { } class B { }", "Class 'B' is already declared")]
    [TestCase("class A { field m: Missing; }", "Type 'Missing' is not supported")]
    public void InvalidHeadersAreRejectedInAnyOrder(string types, string message)
        => Assert.That(() => new AloeCompiler().Compile(types + " function main(args: string[]): int { return 0; }"),
            Throws.TypeOf<AloeCompileException>().With.Message.Contains(message));
}
