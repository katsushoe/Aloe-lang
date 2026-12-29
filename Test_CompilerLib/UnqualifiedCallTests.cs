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
}
