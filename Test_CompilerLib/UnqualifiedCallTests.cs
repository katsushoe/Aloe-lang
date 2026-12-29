using NUnit.Framework;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0127: name(...) finds the methods of the type that contains the code before functions.</summary>
public sealed partial class WasmPrintTests
{
    private const string OuterFunctions = "function h(): int { return 1; } function k(): int { return 2; } ";

    private static string CallProgram(string types, string body) => OuterFunctions + types + " function main(args: string[]): int { " + body + " return 0; }";

    [TestCase("class N { public method m(): int { return h(); } private method h(): int { return 6; } }", "let n: N = new N(); print(n.m());", "6")]
    [TestCase("class N { private method h(): int { return 6; } public method m(): int { return h() + h(); } }", "let n: N = new N(); print(n.m());", "12")]
    [TestCase("class B { protected method h(): int { return 7; } } class N extends B { public method m(): int { return h(); } }", "let n: N = new N(); print(n.m());", "7")]
    [TestCase("class N { public method m(): int { return k(); } public static method k(): int { return 8; } }", "let n: N = new N(); print(n.m());", "8")]
    [TestCase("class N { public static method s(): int { return k(); } public static method k(): int { return 8; } }", "print(N.s());", "8")]
    [TestCase("class N { public static method s(): int { let f: () -> int = () => k(); return f(); } public static method k(): int { return 8; } }", "print(N.s());", "8")]
    [TestCase("class N { static field v: int = k(); public static property V: int { get { return v; } } public static method k(): int { return 8; } }", "print(N.V);", "8")]
    [TestCase("class N { field v: int = k(); public property V: int { get { return this.v + k(); } } public static method k(): int { return 8; } }", "print(new N().V);", "16")]
    [TestCase("class N { public method m(): int { return 5 |> twice; } private method twice(n: int): int { return n * 3; } } function twice(n: int): int { return n * 2; }", "let n: N = new N(); print(n.m()); print(5 |> twice);", "15|10")]
    [TestCase("class N { public method m(): void { say(); } private method say(): void { print(\"method\"); } } function say(): void { print(\"function\"); }", "let n: N = new N(); n.m(); say();", "method|function")]
    [TestCase("struct S { field x: int; method m(): int { return h(); } method h(): int { return this.x; } }", "let s: S = S { x: 9 }; print(s.m());", "9")]
    [TestCase("class N { public method m(): int { return to_int(2.5); } private method to_int(a: float): int { return 6; } }", "let n: N = new N(); print(n.m()); print(to_int(2.5));", "6|2")]
    [TestCase("class N { public method m(): int { return h() + k(); } }", "let n: N = new N(); print(n.m());", "3")]
    [TestCase("class N { public method m(): int { let h: () -> int = () => 4; return h(); } private method h(): int { return 6; } }", "let n: N = new N(); print(n.m());", "4")]
    [TestCase("class N { public method m(): int { let f: () -> int = h; return f(); } private method h(): int { return 6; } }", "let n: N = new N(); print(n.m());", "1")]
    [TestCase("class B { public static method k(): int { return 8; } } class N extends B { public method m(): int { return k(); } }", "let n: N = new N(); print(n.m());", "2")]
    [TestCase("trait T { public method m(): int { return h(); } } class N with T { public method h(): int { return 6; } }", "let n: N = new N(); print(n.m());", "1")]
    [TestCase("trait T { require method h(): int; public method m(): int { return h(); } } class N with T { public method h(): int { return 6; } }", "let n: N = new N(); print(n.m());", "6")]
    [TestCase("trait T { public method m(): int { return j(); } } class N with T { public method j(): int { return 6; } }", "let n: N = new N(); print(n.m());", "6")]
    [TestCase("trait T { public method m(): int { let f: () -> int = () => h(); return f(); } } class N with T { public method h(): int { return 6; } } class O with T { }", "let n: N = new N(); print(n.m()); let o: O = new O(); print(o.m());", "1|1")]
    [TestCase("interface I { method v(): int; } class A implements I { public method v(): int { return 1; } } class C implements I { public method v(): int { return 3; } } function make(): A { return new A(); } class N { public method m(): int { let i: I = make(); return i.v(); } private method make(): C { return new C(); } }", "let n: N = new N(); print(n.m());", "3")]
    public void BareCallFindsTheMethodsOfItsTypeFirst(string types, string body, string expected)
        => AssertVmAndWasm(CallProgram(types, body), expected);

    [TestCase("class N { public static method s(): int { return h(); } public method h(): int { return 6; } }")]
    [TestCase("class N { field v: int = h(); public method h(): int { return 6; } }")]
    [TestCase("class N { static field v: int = h(); public method h(): int { return 6; } }")]
    [TestCase("class N { public method m(): int { let f: () -> int = () => h(); return f(); } public method h(): int { return 6; } }")]
    [TestCase("class N { public method m(): int { let f: () -> () -> int = () => { let g: () -> int = () => h(); return g; }; let g0: () -> int = f(); return g0(); } public method h(): int { return 6; } }")]
    [TestCase("struct S { field x: int; method m(): int { let f: () -> int = () => h(); return f(); } method h(): int { return 6; } }")]
    [TestCase("trait T { public method m(): int { let f: () -> int = () => h(); return f(); } public method h(): int { return 6; } } class N with T { }")]
    public void BareCallOfAnInstanceMethodNeedsThis(string types)
        => Assert.That(() => new AloeCompiler().Compile(CallProgram(types, "")),
            Throws.TypeOf<AloeCompileException>().With.Message.Contains("'h' is an instance method of"));

    private const string VirtualTypes = """
        class B {
            public virtual method v(): int { return 1; }
            public virtual method add(a: int, b: int): int { return a + b; }
            public virtual method show(): void { print("B"); }
            public method all(): void {
                print(v()); print(this.v()); show(); print(2 |> add(3)); print(add(1, v()));
                let f: () -> int = twice; print(f());
            }
            public property P: int { get { return v() * 10; } }
        }
        class D extends B {
            public override method v(): int { return 2; }
            public override method add(a: int, b: int): int { return a * b * 100; }
            public override method show(): void { print("D"); }
        }
        class E extends D { public override method v(): int { return 3; } public method mine(): int { return v(); } }
        class M { construct() { print(name()); } public virtual method name(): string { return "base"; } }
        class N extends M { construct() { super(); } public override method name(): string { return "derived"; } }
        class Down { public virtual method count(n: int): int { if (n == 0) { return 0; } else { return count(n - 1) + 1; } } }
        class Half extends Down { public override method count(n: int): int { if (n == 0) { return 50; } else { return n; } } }
        class Pipe1 { public virtual method one(a: int): int { return a; } public method run(): int { return 7 |> one; } }
        class Pipe2 extends Pipe1 { public override method one(a: int): int { return a + 1; } }
        function twice(): int { return 8; }

        """;

    [TestCase("let b: B = new B(); b.all(); print(b.P);", "1|1|B|5|2|8|10")]
    [TestCase("let b: B = new D(); b.all(); print(b.P);", "2|2|D|600|200|8|20")]
    [TestCase("let e: E = new E(); print(e.mine()); let b: B = e; print(b.P); b.show();", "3|30|D")]
    [TestCase("let m: M = new N(); m = new M(); print(m.name());", "derived|base|base")]
    [TestCase("let d: Down = new Down(); print(d.count(3)); d = new Half(); print(d.count(3));", "3|3")]
    [TestCase("let p: Pipe1 = new Pipe1(); print(p.run()); p = new Pipe2(); print(p.run());", "7|8")]
    public void BareCallRunsTheOverrideLikeAThisCall(string body, string expected) // decision 0128
        => AssertVmAndWasm(VirtualTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);

    [TestCase("public method m(): void { lock (this) { g(); } }", "1")]
    [TestCase("public method m(): void { lock (this) { outer(); } } guarded method outer(): void { g(); }", "1")]
    [TestCase("public method m(): void { g(); }", null)]
    [TestCase("public method m(): void { lock (this) { } g(); }", null)]
    [TestCase("construct() { g(); } public method m(): void { }", null)]
    public void BareCallOfAGuardedMethodNeedsTheLock(string members, string? expected) // decision 0128
    {
        string Source(string text) => "class G { guarded method g(): void { print(1); } " + text +
            " } function main(args: string[]): int { let x: G = new G(); x.m(); return 0; }";
        if (expected != null) { AssertVmAndWasm(Source(members), expected); return; }
        foreach (var text in new[] { members, members.Replace("g()", "this.g()") })
            Assert.That(() => new AloeCompiler().Compile(Source(text)), Throws.TypeOf<AloeCompileException>()
                .With.Message.Contains("guarded method 'g' can be called only inside lock (this)"));
    }
}
