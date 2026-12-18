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

}
