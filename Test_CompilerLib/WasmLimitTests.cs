namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0097: code that direct WASM used to reject now gives the VM's results.</summary>
public sealed partial class WasmPrintTests
{
    private const string LimitTypes = """
interface Scored { property Score: int { get; } property Name: string { get; set; } }
class Small implements Scored {
    field name: string;
    construct() { this.name = "small"; }
    public property Score: int { get { return 1; } }
    public property Name: string { get { return this.name; } set { this.name = value; } }
}
class Large implements Scored {
    field name: string;
    construct() { this.name = "large"; }
    public property Score: int { get { return 40; } }
    public property Name: string { get { return this.name; } set { print("large set"); this.name = value + "!"; } }
}
function rename(target: Scored, name: string): void { target.Name = name; }
class Counter {
    field v: int = 0; field r: float = 0.0; field f: bool = false; field t: decimal = 0:d; field l: char = 'a'; field sm: byte = 0;
    public property Value: int { get { return this.v; } set { this.v = value * 2; } }
    public property Ratio: float { get { return this.r; } set { this.r = value; } }
    public property Flag: bool { get { return this.f; } set { this.f = value; } }
    public property Total: decimal { get { return this.t; } set { this.t = value; } }
    public property Letter: char { get { return this.l; } set { this.l = value; } }
    public property Small: byte { get { return this.sm; } set { this.sm = value; } }
}

""";

    [TestCase("let a: Scored = new Small(); let b: Scored = new Large(); a.Name = \"x\"; b.Name = \"y\"; print(a.Name); print(b.Name); rename(b, \"z\"); print(b.Name); print(a.Score + b.Score);", TestName = "WasmLimit_InterfacePropertySetter")]
    [TestCase("var s = new Small(); s.Name = \"direct\"; print(s.Name); var c = new Counter(); c.Value = 5; c.Value = c.Value + 1; print(c.Value); c.Ratio = 0.5; print(c.Ratio); c.Flag = true; print(c.Flag); c.Total = 1.25:d; print(c.Total); c.Letter = 'q'; print(c.Letter); let b: byte = 7; c.Small = b; print(c.Small);", TestName = "WasmLimit_ClassPropertySetters")]
    [TestCase("let i: int = 3; print(i as int ifnot 9); let f: float = 1.5; print(f as float ifnot 2.0); let b: bool = true; print(b as bool ifnot false); let y: byte = 4; print(y as byte ifnot 0); let c: char = 'k'; print(c as char ifnot 'z');", TestName = "WasmLimit_IdentityCastFallbacks")]
    [TestCase("let s: string = \"text\"; print(s as string); print(s as string ifnot \"other\"); let d: decimal = 1.50:d; print(d as decimal); print(d as decimal ifnot 2:d);", TestName = "WasmLimit_StringAndDecimalCasts")]
    [TestCase("let i: int = 3; print(i as float ifnot 2.5); print(i as string ifnot \"no\"); let y: byte = 4; print(y as int ifnot 7); print(i as byte ifnot 1); print(i as int ifnot throw);", TestName = "WasmLimit_MismatchedCastFallbacks")]
    [TestCase("let i: int = 3; try { print(i as float); } catch (e: InvalidCastException) { print(e.TypeName); print(e.Message); } try { let x: float = i as float ifnot throw; print(x); } catch (e: InvalidCastException) { print(e.Message); }", TestName = "WasmLimit_MismatchedCastThrows")]
    [TestCase("let o: object = 5 as object; print(o as int ifnot 0); print(o as string ifnot \"none\"); let n: Scored = new Small(); let o2: object = n; var q = o2 as Large ifnot new Large(); print(q.Name);", TestName = "WasmLimit_ReferenceCastFallbacks")]
    public void FormerlyRejectedCodeMatchesTheVm(string body)
        => AssertTaskParity(LimitTypes + "function main(args: string[]): int { " + body + " return 0; }");

    private const string PrintTypes = """
interface Named { method id(): int; }
class Base implements Named { field v: int = 1; public method id(): int { return this.v; } }
class Derived extends Base { }
enum Color { Red, Green }
struct Pair { field a: int; field b: int; }
exception Failed { field code: int; }
exception Worse : Failed { field more: int; }
function twice(x: int): int { return x * 2; }

""";

    [TestCase("let a: int[] = [1, 2]; print(a); let s: string[] = [\"x\"]; print(s); let c: Color[] = [Color.Red]; print(c); let f: float[] = [1.5]; print(f); let n: Base[] = [new Base()]; print(n);", "int[]|string[]|Color[]|float[]|Base[]", TestName = "WasmLimit_PrintArrays")]
    [TestCase("let l: int() = (1, 2); print(l); let s: string{} = {\"x\"}; print(s); let m: map<string/int> = [\"k\": 1]; print(m); let n: map<Color/Base> = []; print(n);", "int()|string{}|map<string/int>|map<Color/Base>", TestName = "WasmLimit_PrintCollections")]
    [TestCase("let b: Base = new Base(); print(b); b = new Derived(); print(b); let i: Named = new Derived(); print(i); let o: object = new Base(); print(o);", "Base|Derived|Derived|Base", TestName = "WasmLimit_PrintObjects")]
    [TestCase("let o: object = 5; print(o); o = \"s\"; print(o); o = 1.5; print(o); o = true; print(o); o = 'c'; print(o); o = 1:d; print(o); let n: Integer = 3; print(n); o = new Base(); print(o);", "int|string|float|bool|char|decimal|int|Base", TestName = "WasmLimit_PrintBoxes")]
    [TestCase("let p: Pair = Pair { a: 1, b: 2 }; print(p); print(p.a);", "Pair|1", TestName = "WasmLimit_PrintStruct")]
    [TestCase("try { throw Failed { Message: \"m\", code: 1 }; } catch (e: Failed) { print(e); } try { throw Worse { Message: \"w\", code: 1, more: 2 }; } catch (e: Exception) { print(e); } try { let z: int = 0; print(1 / z); } catch (e: Exception) { print(e); print(e.TypeName == \"DivideByZeroException\"); }", null, TestName = "WasmLimit_PrintExceptions")]
    [TestCase("var b: Base; print(b); var o: object; print(o); let a: int[] = [1]; delete a; print(a); var c = new Base(); delete c; print(c);", "null|null|null|null", TestName = "WasmLimit_PrintInvalid")]
    [TestCase("let f: (int) -> int = twice; print(f); let g: (string, int) -> void = (s: string, n: int) => print(s); print(g); let show: (int[]) -> void = (x: int[]) => print(x); show([1]);", "(int) -> int|(string, int) -> void|int[]", TestName = "WasmLimit_PrintFunctions")]
    public void PrintShowsTypeNames(string body, string? expected)
    {
        var source = PrintTypes + "function main(args: string[]): int { " + body + " return 0; }";
        var output = new List<string>();
        var vm = QuietVm(new AloeCompiler().Compile(source));
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        if (expected != null) Assert.That(string.Join("|", output), Is.EqualTo(expected));
        AssertTaskParity(source);
    }

    private const string CollectionFunctions = """
class Base { field v: int = 1; public method id(): int { return this.v; } }
class Derived extends Base { }
enum Color { Red, Green }
function sum(l: int()): int { var t = 0; foreach (v in l) { t = t + v; } return t; }
function pair(a: int, b: int): int() { let l: int() = (a, b); return l; }
function grow(l: int()): int() { l.Add(99); return l; }
function counter(): (string) -> int {
    let seen: map<string/int> = [];
    return (w: string): int => { if (seen.ContainsKey(w)) { seen.Set(w, seen[w] + 1); } else { seen.Set(w, 1); } return seen[w]; };
}
class Box {
    field make: (int) -> int() = (n: int): int() => { let l: int() = (n, n); return l; };
    guarded field total: int = 0;
    guarded field onAdd: (int()) -> guarded void = guarded (l: int()) => { this.total = this.total + l.Length; };
    public method run(): void { let f: (int) -> int() = this.make; print(sum(f(4))); let l: int() = (1, 2, 3); lock (this) { this.onAdd(l); print(this.total); } }
}

""";

    [TestCase("let l: int() = (5, 6); let f: () -> int = () => l[0]; print(f()); l[0] = 7; print(f()); let push: (int) -> void = (v: int) => { l.Add(v); }; push(1); push(2); print(l.Length); print(l[3]);", "5|7|4|2", TestName = "WasmLimit_CaptureList")]
    [TestCase("let s: string{} = {\"a\"}; let has: (string) -> bool = (k: string) => s.Contains(k); print(has(\"b\")); s.Add(\"b\"); print(has(\"b\")); let c: (string) -> int = counter(); let d: (string) -> int = counter(); print(c(\"x\")); print(c(\"x\")); print(c(\"y\")); print(d(\"x\"));", "false|true|1|2|1|1", TestName = "WasmLimit_CaptureSetAndMap")]
    [TestCase("let f: (int()) -> int = sum; let l: int() = (5, 6); print(f(l)); let first: (int()) -> int = (x: int()) => x[0]; print(first(l)); let g: (int()) -> int() = grow; let r: int() = g(l); print(r == l); print(l.Length);", "11|5|true|3", TestName = "WasmLimit_ListParameter")]
    [TestCase("let p: (int, int) -> int() = pair; let l: int() = p(3, 4); print(l[0] + l[1]); print(sum(p(8, 9))); foreach (v in p(1, 2)) { print(v); }", "7|17|1|2", TestName = "WasmLimit_ListResult")]
    [TestCase("let count: (string{}) -> int = (s: string{}) => s.Count; let s: string{} = {\"a\", \"b\"}; print(count(s)); let look: (map<string/int>, string) -> int = (m: map<string/int>, k: string) => m[k]; let m: map<string/int> = [\"k\": 5]; print(look(m, \"k\")); let make: () -> map<string/int> = (): map<string/int> => { let n: map<string/int> = [\"z\": 8]; return n; }; let z: map<string/int> = make(); print(z[\"z\"]);", "2|5|8", TestName = "WasmLimit_SetAndMapSignatures")]
    [TestCase("let bs: Base() = (new Derived(), new Base()); let f: (Base()) -> int = (l: Base()) => l.Length; print(f(bs)); let cs: Color() = (Color.Green, Color.Red); let h: (Color()) -> bool = (l: Color()) => l[0] == Color.Green; print(h(cs)); let fs: float() = (1.5, 2.5); let k: () -> float = () => fs[0] + fs[1]; print(k());", "2|true|4", TestName = "WasmLimit_CollectionElementKinds")]
    [TestCase("let b: Box = new Box(); b.run();", "8|3", TestName = "WasmLimit_CollectionFunctionFields")]
    [TestCase("let l: int() = (1, 2); let outer: (int) -> () -> int = (a: int) => () => l[0] + a; let inner: () -> int = outer(10); l[0] = 5; print(inner()); try { let bad: (int) -> int = (i: int) => l[i]; print(bad(9)); } catch (e: IndexOutOfRangeException) { print(e.Message); }", null, TestName = "WasmLimit_CollectionCaptureNestedAndFailure")]
    public void CollectionsWorkWithFunctionValues(string body, string? expected)
    {
        var source = CollectionFunctions + "function main(args: string[]): int { " + body + " return 0; }";
        var output = new List<string>();
        var vm = QuietVm(new AloeCompiler().Compile(source));
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        if (expected != null) Assert.That(string.Join("|", output), Is.EqualTo(expected));
        AssertTaskParity(source);
    }

    // The only List in the module is a function value's result that is used at once, with no local of the type.
    // Decision 0099: a lambda that captured an invalid reference fails with InvalidReferenceException when it uses it.
    [TestCase("var b = new Base(); delete b; let f: () -> int = () => b.id(); try { print(f()); } catch (e: Exception) { print(e.TypeName); print(e.Message); } var c = new Base(); let g: () -> int = () => c.id(); delete c; print(g());", TestName = "CapturedInvalidReference_Class")]
    [TestCase("let l: int() = (1, 2); delete l; let f: () -> int = () => l[0]; try { print(f()); } catch (e: InvalidReferenceException) { print(e.TypeName); print(e.Message); } let m: int() = (3, 4); let g: () -> int = () => m[0]; delete m; print(g());", TestName = "CapturedInvalidReference_List")]
    public void CapturedInvalidReferenceFailsLikeADirectRead(string body)
    {
        var source = "class Base { field v: int = 1; public method id(): int { return this.v; } }\nfunction main(args: string[]): int { " + body + " return 0; }";
        var vm = QuietVm(new AloeCompiler().Compile(source));
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(output.Take(2), Is.EqualTo(new[] { "InvalidReferenceException", "Reference variable is invalid or does not identify a live heap object." }));
        AssertTaskParity(source);
    }

    [Test]
    public void CollectionResultUsedDirectlyMatchesVm()
        => AssertTaskParity("function main(args: string[]): int { let f: () -> string() = (): string() => (\"a\", \"b\"); print(f().Length); return 0; }");

    private const string ElementTypes = """
struct Pair { field a: int; field b: int; }
struct Outer { field p: Pair; field s: string; }
class Base { field v: int = 1; public property V: int { get { return this.v; } } }
exception Failed { field code: int; }
class Grid {
    field rows: int[][] = [[1, 2], [3]];
    field prices: decimal[] = [1.5:d, 2.5:d];
    public method sum(): int { var t = 0; foreach (r in this.rows) { foreach (c in r) { t = t + c; } } return t; }
    public method price(i: int): decimal { return this.prices[i]; }
}
function total(a: decimal[]): decimal { var t = 0:d; foreach (x in a) { t = t + x; } return t; }
function rows(n: int): int[][] { return [[n], [n, n]]; }

""";

    [TestCase("let o: object = 1.5:d; print(o); let os: object[] = [1, 2.5:d]; print(os[1]); let d: decimal = os[1] as decimal; print(d);", "decimal|decimal|2.5", TestName = "WasmLimit_DecimalInObject")]
    [TestCase("let a: decimal[] = [1.5:d, 2.5:d]; a[0] = a[1] + 1:d; print(a[0]); print(a.Length); print(total(a)); let e: decimal[] = []; print(e.Length); print(a); print(a == a); print(a == e);", "3.5|2|6.0|0|decimal[]|true|false", TestName = "WasmLimit_DecimalArray")]
    [TestCase("let a: Pair[] = [Pair { a: 1, b: 2 }]; a[0].b = 9; let c: Pair = a[0]; a[0].b = 10; print(c.b); print(a[0].b); a[0] = Pair { a: 3, b: 4 }; print(a[0].a); foreach (p in a) { print(p.b); } print(a[0]); let o: Outer[] = [Outer { p: c, s: \"t\" }]; print(o[0].p.b); print(o[0].s);", "9|10|3|4|Pair|9|t", TestName = "WasmLimit_StructArray")]
    [TestCase("let a: Failed[] = [Failed { Message: \"m\", code: 7 }]; print(a[0].Message); print(a[0].code); try { throw a[0]; } catch (e: Failed) { print(e.code); }", "m|7|7", TestName = "WasmLimit_ExceptionArray")]
    [TestCase("let a: int[][] = [[1, 2], [3]]; print(a[1][0]); print(a[0].Length); let r: int[] = a[0]; r[0] = 5; print(a[0][0]); a[0] = [7]; a[1][0] = 8; print(a[0][0] + a[1][0]); print(r == a[0]); print(a[1]); print(rows(4)[1].Length); let g: Grid = new Grid(); print(g.sum()); print(g.price(1));", "3|2|5|15|false|int[]|2|6|2.5", TestName = "WasmLimit_NestedArrays")]
    [TestCase("let s: string[][] = [[\"x\"], [\"y\", \"z\"]]; foreach (r in s) { print(r[r.Length - 1]); } let o: object[][] = [[1, \"s\"]]; print(o[0][1]); let c: int[][][] = [[[1], [2, 3]]]; print(c[0][1][1]); let b: Base[][] = [[new Base()]]; let x: Base = b[0][0]; print(x.V); let d: decimal[][] = [[1.25:d]]; print(d[0][0]);", "x|z|string|3|1|1.25", TestName = "WasmLimit_NestedArrayKinds")]
    [TestCase("let l: object[]() = ([1, \"s\"], [true]); print(l[0][1]); print(l[1][0]); let b: Base[]() = ([new Base()], [new Base()]); print(b[1][0].V);", "string|bool|1", TestName = "WasmLimit_ObjectArraysInLists")]
    [TestCase("let a: int()[] = [(1, 2), (3, 4)]; print(a[1][0]); let l: int() = a[0]; l.Add(9); print(a[0].Length); foreach (x in a) { print(x[0]); } let b: int[]() = ([1, 2], [3]); b.Add([4, 5, 6]); print(b.Length); print(b[2].Length); b[0] = [9]; print(b[0][0]); let n: int()() = ((1, 2), (3, 4)); print(n[1][0]); n[1][0] = 8; print(n[1][0]); print(n);", "3|3|1|3|3|3|9|3|8|int()()", TestName = "WasmLimit_ListsAndArrays")]
    [TestCase("let l: decimal() = (1.5:d, 2.5:d); l.Add(3:d); print(l[2]); l.RemoveAt(0); print(l[0]); let p: Pair() = (Pair { a: 1, b: 2 }, Pair { a: 3, b: 4 }); print(p[1].a); foreach (q in p) { print(q.b); }", "3|2.5|3|2|4", TestName = "WasmLimit_DecimalAndStructLists")]
    [TestCase("let s: decimal{} = {1.5:d, 1.50:d, 2:d}; print(s.Count); print(s.Contains(2.0:d)); foreach (x in s) { print(x); } let m: map<decimal/int> = [1.5:d: 3]; print(m[1.50:d]); m.Set(1.500:d, 4); print(m.Count); let v: map<string/decimal> = [\"a\": 1.5:d]; print(v[\"a\"]); let z: map<string/decimal> = []; print(z.Count);", "2|true|1.5|2|3|1|1.5|0", TestName = "WasmLimit_DecimalSetAndMap")]
    [TestCase("let a: int[][] = [[1], [2]]; delete a[0]; print(a[0] == invalid); try { print(a[0].Length); } catch (e: InvalidReferenceException) { print(e.Message); } try { print(a[5].Length); } catch (e: IndexOutOfRangeException) { print(e.Message); } let gone: int[] = [1]; delete gone; try { a[1] = gone; } catch (e: VmException) { print(e.Message); } try { let n: int[][] = [gone]; } catch (e: VmException) { print(e.Message); } print(a[1][0]);", null, TestName = "WasmLimit_NestedArrayFailures")]
    [TestCase("let f: (decimal[]) -> decimal = total; print(f([1:d, 2:d])); let a: int[][] = [[1], [2, 3]]; let g: (int) -> int[] = (i: int) => a[i]; print(g(1).Length);", "3|2", TestName = "WasmLimit_ElementArraysInFunctionValues")]
    public void ReferenceElementsMatchVm(string body, string? expected)
    {
        var source = ElementTypes + "function main(args: string[]): int { " + body + " return 0; }";
        var output = new List<string>();
        var vm = QuietVm(new AloeCompiler().Compile(source));
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        if (expected != null) Assert.That(string.Join("|", output), Is.EqualTo(expected));
        AssertTaskParity(source);
    }

    // Lists, Sets and Maps in class instance fields and in object: the field read names the collection type in a constant,
    // the record is stored without a box, and object holds it like any record (print, is, as, ifnot and == as in the VM).
    private const string CollectionHolders = "class C { field xs: int(); field m: map<string/int> = [\"k\": 1]; field s: string{}; construct() { this.xs = (1, 2); this.s = {\"a\", \"a\", \"b\"}; } public method add(v: int): void { let l: int() = this.xs; l.Add(v); let mm: map<string/int> = this.m; mm.Set(\"z\", v); } public method items(): int() { return this.xs; } public method replace(): void { this.xs = (9, 8); let ss: string{} = this.s; ss.Add(\"c\"); } public property N: int { get { return this.xs.Length + this.m.Count * 10 + this.s.Count * 100; } } public method show(): void { print(this.xs); print(this.m); print(this.s); foreach (x in this.xs) { print(x); } } public method drop(): void { delete this.xs; } public method first(): int { return this.xs[0]; } } class D extends C { public method twice(): int { return this.first() * 2; } } class Holder { field value: object; construct(v: object) { this.value = v; } public property V: object { get { return this.value; } } }\n";

    [TestCase("var c = new C(); c.add(5); print(c.N); let a: int() = c.items(); a.Add(7); print(c.N); c.show(); c.replace(); print(c.N); print(a.Length);",
        "223|224|int()|map<string/int>|string{}|1|2|5|7|322|4", TestName = "WasmLimit_CollectionClassFields")]
    [TestCase("var c = new C(); c.drop(); try { print(c.first()); } catch (e: Exception) { print(e.TypeName); }",
        "InvalidReferenceException", TestName = "WasmLimit_DeletedCollectionField")]
    [TestCase("var d = new D(); print(d.twice()); d.add(3); print(d.N);", "2|223", TestName = "WasmLimit_InheritedCollectionField")]
    [TestCase("let l: int() = (1, 2); let o: object = l; print(o); print(o is int()); print(o is string{}); let back: int() = o as int(); back.Add(3); print(l.Length); print(o == l); print(l != o);",
        "int()|true|false|3|true|false", TestName = "WasmLimit_ListInObject")]
    [TestCase("let s: string{} = {\"a\"}; let o: object = s; print(o); print(o is int()); let fb: int() = (9, 8); let x: int() = o as int() ifnot fb; print(x[0]); try { let z: int() = o as int() ifnot throw; print(z.Length); } catch (e: InvalidCastException) { print(e.Message); }",
        "string{}|false|9|Object is not a live reference compatible with the requested type.", TestName = "WasmLimit_SetInObject")]
    [TestCase("let m: map<int> = [\"a\": 1]; let o: object = m; print(o); let p: int() = (1, 2); let os: object[] = [o, new Integer(1), p]; print(os[1]); print(os[2]);",
        "map<string/int>|int|int()", TestName = "WasmLimit_MapInObject")]
    [TestCase("let p: int() = (5, 6); var h = new Holder(p); print(h.V); let l: int() = h.V as int(); print(l[1]);", "int()|6", TestName = "WasmLimit_ListInObjectField")]
    public void CollectionsInClassFieldsAndObjectMatchVm(string body, string expected)
    {
        var source = CollectionHolders + "function main(args: string[]): int { " + body + " return 0; }";
        var output = new List<string>();
        var vm = QuietVm(new AloeCompiler().Compile(source));
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(string.Join("|", output), Is.EqualTo(expected));
        AssertTaskParity(source);
    }

    private const string ArrayHolders = CollectionHolders + "enum Color { Red, Green }\n" +
        "function takes(o: object): string { if (o is string[]) { return \"yes\"; } return \"no\"; }\n" +
        "function gives(): object { let r: int[] = [4, 5]; return r; }\n";

    // Decision 0104: arrays in object, as in the VM.
    [TestCase("let a: int[] = [1, 2]; let o: object = a; print(o); print(o is int[]); print(o is float[]); let b: int[] = o as int[]; b[0] = 9; print(a[0]); print(o == a); print(a != o); let o2: object = a; print(o == o2); let c: int[] = [1, 2]; let o3: object = c; print(o == o3); print(o != o3);",
        "int[]|true|false|9|true|false|true|false|true", TestName = "WasmLimit_IntArrayInObject")]
    [TestCase("let s: string[] = [\"x\"]; let f: float[] = [1.5]; let bb: byte = to_byte(1); let y: byte[] = [bb]; let ch: char[] = ['q']; let bo: bool[] = [true]; let os: object[] = [s, f, y, ch, bo]; foreach (v in os) { print(v); } print(os[3] is char[]); print(os[3] is byte[]); let back: char[] = os[3] as char[]; print(back[0]);",
        "string[]|float[]|byte[]|char[]|bool[]|true|false|q", TestName = "WasmLimit_ScalarArraysInObject")]
    [TestCase("let d: decimal[] = [1.5:d]; let n: int[][] = [[1], [2, 3]]; let cs: C[] = [new C()]; let co: Color[] = [Color.Green]; let ob: object[] = [new Integer(1)]; let os: object[] = [d, n, cs, co, ob]; foreach (v in os) { print(v); } print(os[2] is C[]); print(os[2] is D[]); print(os[2] is object[]); print(os[3] is int[]); let nn: int[][] = os[1] as int[][]; print(nn[1][1]); let dd: decimal[] = os[0] as decimal[]; print(dd[0]); let cc: Color[] = os[3] as Color[]; print(cc[0]);",
        "decimal[]|int[][]|C[]|Color[]|object[]|true|false|false|false|3|1.5|1", TestName = "WasmLimit_ReferenceArraysInObject")]
    [TestCase("let s: string[] = [\"q\"]; print(takes(s)); let i: int[] = [1]; print(takes(i)); let g: object = gives(); print(g); let y: int[] = g as int[]; print(y[1]);",
        "yes|no|int[]|5", TestName = "WasmLimit_ArraysThroughObjectParameters")]
    [TestCase("let a: int[] = [1]; let o: object = a; let z: float[] = [0.5]; let f: float[] = o as float[] ifnot z; print(f[0]); let w: int[] = o as int[] ifnot throw; print(w[0]); try { let s: string[] = o as string[]; print(s[0]); } catch (e: InvalidCastException) { print(e.Message); } print(o is C); let n: object = new Integer(3); print(n is int[]);",
        "0.5|1|Object is not a live reference compatible with the requested type.|false|false", TestName = "WasmLimit_ArrayCastsFromObject")]
    [TestCase("let a: int[] = [3, 4]; var h = new Holder(a); print(h.V); let back: int[] = h.V as int[]; print(back[1]); let lo: object() = (h.V, new Integer(1)); print(lo[0] == a); print(lo[1] == a); let ol: object = lo; print(ol);",
        "int[]|4|true|false|object()", TestName = "WasmLimit_ArraysInObjectFieldsAndLists")]
    public void ArraysInObjectMatchVm(string body, string expected)
    {
        var source = ArrayHolders + "function main(args: string[]): int { " + body + " return 0; }";
        var output = new List<string>();
        var vm = QuietVm(new AloeCompiler().Compile(source));
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(string.Join("|", output), Is.EqualTo(expected));
        AssertTaskParity(source);
    }

    // The specification notes say direct WASM supports these combinations.
    [TestCase("let l: int() = (1, 2); lock (l) { print(l.Length); } let m: map<string/int> = [\"a\": 1]; lock (m) { print(m.Count); }", "2|1", TestName = "WasmSpecNote_LockCollections")]
    [TestCase("let a: Result<int> = Result.Ok(5); print(a.IsOk); print(a.Value); let b: Result<int> = Result.Err(Error { code: \"x\", message: \"m\" }); print(b.IsOk); print(b.Error.code);", "true|5|false|x", TestName = "WasmSpecNote_ResultValues")]
    [TestCase("let a: Integer[] = [new Integer(3), new Integer(4)]; let n: int = a[1]; print(n); let b: Byte = new Byte(255); print(b == 255);", "4|true", TestName = "WasmSpecNote_NamedBoxes")]
    [TestCase("const d: decimal = 1.5:d; var a = 2.5:d; var b = d; swap(a, b); print(a); print(b);", "1.5|2.5", TestName = "WasmSpecNote_DecimalConstAndSwap")]
    public void SpecificationNotesMatchVm(string body, string expected)
        => AssertVmAndWasm("function main(args: string[]): int { " + body + " return 0; }", expected);
}
