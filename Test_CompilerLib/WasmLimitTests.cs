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
    [TestCase("let l: int() = (1, 2); let outer: (int) -> () -> int = (a: int) => () => l[0] + a; let inner: () -> int = outer(10); l[0] = 5; print(inner()); try { let bad: (int) -> int = (i: int) => l[i]; print(bad(9)); } catch (e: VmException) { print(e.Message); }", null, TestName = "WasmLimit_CollectionCaptureNestedAndFailure")]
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
    [Test]
    public void CollectionResultUsedDirectlyMatchesVm()
        => AssertTaskParity("function main(args: string[]): int { let f: () -> string() = (): string() => (\"a\", \"b\"); print(f().Length); return 0; }");
}
