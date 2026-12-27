namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0119: catch (e), standalone blocks, and static properties in with (Type), in the VM and direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string SmallTypes = """
exception Failure { field code: int; }
exception quiet { }
interface Shape { method area(): int; }
class Square implements Shape { public method area(): int { return 4; } public method side(): int { return 2; } }
enum Mode { Off, On }
class Config {
    static field count: int = 3;
    static field title: string = "app";
    static field mode: Mode = Mode.Off;
    static field small: byte = 1;
    public static property Count: int { get { print("get"); return count; } set { print("set"); count = value; } }
    public static property Title: string { get { return title; } }
    public static property Current: Mode { get { return mode; } }
    public static property Small: byte { get { return small; } set { small = value; } }
    public static method bump(): void { count = count + 100; }
    public static method inside(): int { mode = Mode.On; with (Config) { .Small = 5; if (.Current == Mode.On) { return .Count; } } return 0; }
}
class Other { static field n: int = 9; public static property N: int { get { return n; } set { n = value; } } }
class Holder { field n: int; construct(n: int) { { this.n = n; } } public property N: int { get { return this.n; } } }
struct Pair { field a: int; field b: int; construct(a: int, b: int) { { this.a = a; } { let t: int = b; this.b = t; } } }
function leave(n: int): int { { if (n > 0) { return 1; } } { return 2; } }
function fail(): void { throw Failure { Message: "bad", code: 7 }; }

""";

    // catch (e) is catch (e: Exception).
    [TestCase("try { print(1 / 0); } catch (e) { print(e.TypeName); }", "ZeroDivisionException", TestName = "CatchName_Builtin")]
    [TestCase("try { fail(); } catch (e) { print(e.TypeName); print(e.Message); }", "Failure|bad", TestName = "CatchName_Declared")]
    [TestCase("try { fail(); } catch (f: Failure) { print(f.code); } catch (e) { print(0); }", "7", TestName = "CatchName_AfterTypes")]
    [TestCase("try { print(1 / 0); } catch (f: Failure) { print(f.code); } catch (e) { print(2); } finally { print(3); }", "2|3", TestName = "CatchName_WithFinally")]
    [TestCase("let e: int = 5; try { print(1 / 0); } catch (e) { e.Message = \"m\"; print(e.Message); } print(e);", "m|5", TestName = "CatchName_Shadows")]
    [TestCase("try { try { fail(); } catch (e) { throw; } } catch (outer) { print(outer.Message); }", "bad", TestName = "CatchName_Rethrow")]
    [TestCase("try { throw quiet { Message: \"q\" }; } catch (quiet) { print(1); }", "1", TestName = "CatchName_LowercaseTypeStaysAType")]
    [TestCase("let e: int = 5; let f: () -> int = () => { try { print(1 / 0); } catch (e) { return 6; } return 0; }; print(f()); print(e);", "6|5", TestName = "CatchName_InLambda")]
    // Standalone blocks.
    [TestCase("let x: int = 1; { let x: int = 2; print(x); { let y: int = x + 1; print(y); } } print(x); {}", "2|3|1", TestName = "Block_Scope")]
    [TestCase("{ var a = 1; print(a); } { var a = \"s\"; print(a); }", "1|s", TestName = "Block_SameNameTwice")]
    [TestCase("print(leave(1)); print(leave(0));", "1|2", TestName = "Block_Return")]
    [TestCase("let i: int = 0; while (true) { { i = i + 1; if (i < 3) { continue; } { break; } } } print(i);", "3", TestName = "Block_LoopTransfer")]
    [TestCase("print(new Holder(4).N); let p: Pair = new Pair(1, 2); print(p.a + p.b);", "4|3", TestName = "Block_Constructors")]
    [TestCase("try { { print(1 / 0); } } catch { { print(8); } } finally { { print(9); } }", "8|9", TestName = "Block_InHandlers")]
    [TestCase("let s: Shape = new Square(); { s = new Square(); } print(s.area());", "4", TestName = "Block_InterfaceWrite")]
    [TestCase("with (Config) { { print(.Title); } }", "app", TestName = "Block_InWith")]
    // Static properties in with (Type).
    [TestCase("with (Config) { print(.Count); .Count = .Count + 1; print(.Count); }", "get|3|get|set|get|4", TestName = "StaticWith_ReadAndWrite")]
    [TestCase("with (Config) { .bump(); print(Config.Count); print(.Title); .Small = 7; print(.Small); }", "get|103|app|7", TestName = "StaticWith_MethodAndByte")]
    [TestCase("with (Config, Mode) { print(.Current == .Off); }", "true", TestName = "StaticWith_Enum")]
    [TestCase("with (Config) { with (Other) { .N = .N + 1; print(.N); print(.Title); } }", "10|app", TestName = "StaticWith_Nested")]
    [TestCase("print(Config.inside()); print(Config.Small);", "get|3|5", TestName = "StaticWith_InOwnStaticCode")]
    public void SmallItemsMatchVm(string body, string expected)
        => AssertVmAndWasm(SmallTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);

    [TestCase("try { print(1); } catch (Eception) { }", "Unknown or unsupported exception type 'Eception'")]
    [TestCase("try { print(1); } catch (Square) { }", "Unknown or unsupported exception type 'Square'")]
    [TestCase("try { print(1); } catch (this) { }", "Expected Identifier")]
    [TestCase("try { print(1); } catch { } catch (e) { }", "catch-all clause must be the final")]
    [TestCase("try { print(1); } catch (e) { } print(e.Message);", "e")]
    [TestCase("{ let x: int = 1; } print(x);", "x")]
    [TestCase("{ print(1);", "end of file")]
    [TestCase("with (Config) { .Title = \"x\"; }", "has no setter")]
    [TestCase("with (Config) { .Count = \"x\"; }", "")]
    [TestCase("with (Config) { .count = 1; }", "Field assignment requires an instance")]
    [TestCase("with (Config) { print(.count); }", "Unknown type-based with member 'count'")]
    [TestCase("with (Config) { .Missing = 1; }", "Field assignment requires an instance")]
    [TestCase("with (Other, Second) { print(.N); }", "Ambiguous with member 'N'")]
    public void SmallItemsReject(string body, string message)
    {
        var source = SmallTypes + "class Second { static field n: int = 1; public static property N: int { get { return n; } } }\n" +
            "function main(args: string[]): int { " + body + " return 0; }";
        Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source))!.Message, Does.Contain(message));
    }

    [Test]
    public void StructConstructorBlock_StillRequiresEveryField()
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "struct P { field a: int; field b: int; construct(a: int) { { this.a = a; } } } function main(args: string[]): int { return 0; }"));
}
