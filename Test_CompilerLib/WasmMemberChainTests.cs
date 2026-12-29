using Aloe.CompilerLib;
using NUnit.Framework;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0130: calls, reads and assignments through a chain of members, on the VM and on direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string ChainTypes = """
        struct P { field x: int; field y: int; public property D: int { get { return this.x * 2; } set { this.x = value; } } method dbl(): int { return this.x * 2; } }
        struct Q { field p: P; }
        interface Named { property Tag: int { get; set; } method tag(v: int): void; method score(): int; }
        class B implements Named {
            field n: int = 1;
            field li: int() = ();
            public property N: int { get { return this.n; } set { this.n = value; } }
            public property Tag: int { get { return this.n; } set { this.n = value + 100; } }
            public property L: int() { get { return this.li; } }
            public property Pt: P { get { return P{x: 1, y: 2}; } }
            public method m(): int { return 5; }
            public method set(v: int): void { this.n = v; }
            public method self(): B { return this; }
            public method tag(v: int): void { this.n = v * 10; }
            public virtual method score(): int { return this.n; }
        }
        class B2 extends B { public override method score(): int { return this.m() + 1000; } }

        """;

    private static string ChainProgram(string members, string body, string main = "")
        => ChainTypes + "class C { " + members + " public method run(): void { " + body + " } }\n" +
           "function main(args: string[]): int { let c: C = new C(); c.run(); " + main + " return 0; }";

    [TestCase("field l: int() = (1, 2);", "this.l.Add(5); print(this.l.Length); this.l.RemoveAt(0); print(this.l[0]);", "3|2")]
    [TestCase("field k: map<string/int> = [\"a\": 1];", "this.k.Set(\"b\", 2); print(this.k[\"b\"]); this.k.Remove(\"a\"); print(this.k.Count); print(this.k.ContainsKey(\"a\"));", "2|1|false")]
    [TestCase("field s: int{} = {1, 2};", "this.s.Add(3); this.s.Remove(1); print(this.s.Count); print(this.s.Contains(3)); this.s.Clear(); print(this.s.Count);", "2|true|0")]
    [TestCase("field b: B = new B();", "this.b.set(4); print(this.b.N); this.b.N = 7; print(this.b.N + this.b.m()); this.b.L.Add(3); print(this.b.L.Length);", "4|12|1")]
    [TestCase("field b: B = new B();", "this.b.self().set(8); print(this.b.self().self().N); this.b.self().N = 9; print(this.b.score());", "8|9")]
    [TestCase("field bs: B[] = [new B(), new B2()];", "this.bs[0].set(3); this.bs[1].N = 4; print(this.bs[0].m()); print(this.bs[0].score()); print(this.bs[1].score() + this.bs[1].N); this.bs[1].L.Add(6); print(this.bs[1].L[0]);", "5|3|1009|6")]
    [TestCase("field i: Named = new B2();", "this.i.tag(2); print(this.i.Tag); this.i.Tag = 5; print(this.i.score());", "20|1005")]
    [TestCase("field p: P = P{x: 3, y: 4};", "print(this.p.x); print(this.p.dbl()); print(this.p.D); this.p.x = 9; print(this.p.x); print(this.p.y); this.p.D = 11; print(this.p.x);", "3|6|6|9|4|11")]
    [TestCase("field q: Q = Q{p: P{x: 3, y: 4}};", "print(this.q.p.x); print(this.q.p.dbl()); this.q.p.x = 8; print(this.q.p.x + this.q.p.y);", "3|6|12")]
    [TestCase("field l: int() = (1, 2); field p: P = P{x: 3, y: 4}; field b: B = new B();", "with (this) { .l.Add(1); .p.x = 5; .b.N = 6; .b.set(.b.N + 1); print(.l.Length); print(.p.x); print(.b.m()); print(.b.N); }", "3|5|5|7")]
    public void ChainsOnFieldsWork(string members, string body, string expected) => AssertVmAndWasm(ChainProgram(members, body), expected);

    [Test]
    public void ChainsOnLocalsAndResultsWork() => AssertVmAndWasm(ChainTypes + """
        function make(b: B): B { print("make"); return b; }
        function main(args: string[]): int {
            let b: B = new B();
            b.L.Add(1); b.L.Add(2); print(b.L.Length);
            let q: Q = Q{p: P{x: 2, y: 3}}; print(q.p.dbl());
            let bs: B() = (b, new B()); bs[0].set(5); print(b.N); bs[0].N = 6; print(b.N);
            make(b).set(7); make(b).N = make(b).N + 1; print(b.N);
            return 0;
        }
        """, "2|4|5|6|make|make|make|8");

    [Test]
    public void OwnAndInheritedPropertiesAreReadThroughThis() => AssertVmAndWasm(ChainTypes + """
        class C extends B {
            field x: int = 1; field b: B = new B();
            public property x2: int { get { return this.x * 2; } }
            public property Twice: int { get { return this.x2 * 2; } }
            public property Item: B { get { return this.b; } }
            public method run(): void {
                this.N = 6; print(this.N + this.x2); print(this.Twice);
                this.L.Add(3); print(this.L.Length); print(this.Pt.dbl());
                this.Item.set(8); this.Item.N = this.Item.N + 1; print(this.Item.N);
                if (this.N == 6) { print("yes"); }
            }
        }
        class Same { field V: int = 1; public property V: int { get { return 2; } } public method run(): void { print(this.V); } }
        function main(args: string[]): int { let c: C = new C(); c.run(); let s: Same = new Same(); s.run(); return 0; }
        """, "8|4|1|2|9|yes|1");

    [Test]
    public void ChainsInATaskWork() => AssertVmAndWasm(ChainTypes + """
        task Worker {
            field b: B;
            construct() { this.b = new B(); }
            method run(): void {
                this.b.set(4); this.b.N = this.b.N + 1; this.b.L.Add(3); this.b.self().set(7);
                print(this.b.L.Length); print(this.b.N); print(this.b.m()); this.stop();
            }
        }
        function main(args: string[]): int { let w: Worker = new Worker(); w.start(); tick(); tick(); return 0; }
        """, "1|7|5");

    [Test]
    public void ChainsThroughMapsArraysAndStaticPropertiesWork() => AssertVmAndWasm(ChainTypes + """
        class S { public static property One: B { get { return new B(); } } public static method make(): B { return new B(); } }
        class C {
            field m: map<string/B> = ["a": new B()]; field g: int[][] = [[1, 2], [3, 4]];
            public method run(): void {
                this.m["a"].set(6); this.m["a"].N = this.m["a"].N + 1; print(this.m["a"].N);
                this.g[1][0] = 9; print(this.g[1][0] + this.g[1].Length);
                S.One.set(3); S.make().N = 4; print(S.One.self().N + S.make().m());
                if (this.m["a"].self().N == 7) { print("yes"); }
            }
        }
        function main(args: string[]): int { let c: C = new C(); c.run(); return 0; }
        """, "7|11|6|yes");

    [Test]
    public void TheReceiverIsEvaluatedOnce() => AssertVmAndWasm(ChainProgram(
        "field b: B = new B(); field bs: B[] = [new B(), new B()]; field i: int = 0; method next(): int { this.i = this.i + 1; print(\"next\"); return this.i; } method get(): B { print(\"get\"); return this.b; }",
        "this.get().set(2); this.get().N = 3; this.get().L.Add(4); this.bs[this.next()].N = 5; print(this.bs[1].N); print(this.b.N);"),
        "get|get|get|next|5|3");

    [Test]
    public void AssigningAStructFieldKeepsChangesMadeByTheValue() => AssertVmAndWasm(ChainProgram(
        "field p: P = P{x: 1, y: 1}; method change(): int { this.p.y = 50; return 7; }",
        "this.p.x = this.change(); print(this.p.x); print(this.p.y);"), "7|50");

    [Test]
    public void StructFieldsInTheConstructorAndInStructCodeWork() => AssertVmAndWasm(ChainTypes + """
        struct H { field p: P; construct() { this.p = P{x: 1, y: 2}; this.p.x = 5; }
            method sum(): int { return this.p.dbl() + this.p.D + this.p.x; }
            public property V: int { get { return this.p.dbl(); } set { this.p.x = value; } } }
        class K { readonly field p: P; construct() { this.p = P{x: 1, y: 2}; this.p.x = 6; } public method show(): void { print(this.p.x); print(this.p.y); } }
        function main(args: string[]): int {
            let k: K = new K(); k.show();
            let h: H = new H(); print(h.sum()); h.V = 4; print(h.V);
            return 0;
        }
        """, "6|2|25|8");

    [Test]
    public void GuardedAndOwnedStructFieldsWork() => AssertVmAndWasm(ChainTypes + """
        class G { guarded field p: P = P{x: 1, y: 2}; field o: P = P{x: 3, y: 4};
            guarded method inner(): void { this.p.x = 4; }
            public method run(): void { lock (this) { this.p.y = 3; this.inner(); print(this.p.x + this.p.y); } } }
        function main(args: string[]): int {
            let g: G = new G(); g.run();
            own (g) { g.o.x = 20; .o.y = 1; print(g.o.x + g.o.y); }
            lock (g) { g.p.x = 40; print(g.p.x); }
            return 0;
        }
        """, "7|21|40");
}
