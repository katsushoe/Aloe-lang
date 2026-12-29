using NUnit.Framework;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0126: what object can hold in direct WASM, and casts between types that never match.</summary>
public sealed partial class WasmPrintTests
{
    private const string StorageTypes = """
        class C { public method m(): int { return 7; } }
        class D { }
        class Holder { field o: object; construct(o: object) { this.o = o; } public property IsC: bool { get { return this.o is C; } } }
        function twice(n: int): int { return n * 2; }
        function isInt(o: object): bool { return o is Integer; }

        """;

    private static string StorageProgram(string body) => StorageTypes + "function main(args: string[]): int { " + body + " return 0; }";

    [TestCase("let f: (int) -> int = twice; let o: object = f; let p: object = o; print(o is C); print(p == o); print(isInt(f));", "false|true|false")]
    [TestCase("let o: object = twice; let p: object = twice; print(p == o);", "false")]
    [TestCase("let k: int = 3; let f: (int) -> int = (n: int) => n + k; let h: Holder = new Holder(f); print(h.IsC); print(f(1));", "false|4")]
    [TestCase("let o: object = twice; try { print(o as int); } catch (e) { print(e.TypeName); }", "InvalidCastException")]
    [TestCase("let o: object = twice; try { let c: C = o as C; print(c.m()); } catch (e) { print(e.TypeName); }", "InvalidCastException")]
    [TestCase("let a: object[] = [twice as object, 1 as object]; print(a[0] is Integer); print(a[1] is Integer);", "false|true")]
    [TestCase("print(twice is C);", "false")]
    [TestCase("let o: object = twice; print(o); let l: object() = (twice as object, 1 as object); print(l.Length); print(l[0] is C);", null)]
    [TestCase("let o: object = twice; let p: object = o; delete o; try { print(o is C); lock (p) { print(1); } } catch (e) { print(e.TypeName); }", null)]
    [TestCase("let o: object = twice; o = new C(); print(o is C); o = 1; print(o is Integer);", "true|true")]
    public void ObjectHoldsFunctionValues(string body, string? expected) => AssertVmAndWasm(StorageProgram(body), expected);

    [TestCase("let a: int[] = [1];", "a", "string[]")]
    [TestCase("let a: C[] = [new C()];", "a", "D[]")]
    [TestCase("let a: C[] = [new C()];", "a", "int[]")]
    [TestCase("let a: int[][] = [[1]];", "a", "string[][]")]
    [TestCase("let a: int[] = [1];", "a", "C")]
    [TestCase("let a: int[] = [1];", "a", "int()")]
    [TestCase("let a: int() = (1, 2);", "a", "string()")]
    [TestCase("let a: int() = (1, 2);", "a", "int[]")]
    [TestCase("let a: int() = (1, 2);", "a", "C")]
    [TestCase("let c: C = new C();", "c", "D")]
    [TestCase("let c: C = new C();", "c", "int[]")]
    public void CastsBetweenTypesThatNeverMatchFailAtRunTime(string declaration, string value, string target)
        => AssertVmAndWasm(StorageProgram(declaration +
            $" print({value} is {target}); try {{ let b: {target} = {value} as {target}; print(\"no\"); }} catch (e) {{ print(e.TypeName); print(e.Message); }}"),
            "false|InvalidCastException|Object is not a live reference compatible with the requested type.");

    [TestCase("let a: int[] = [1]; let d: string[] = [\"x\", \"y\"]; let b: string[] = a as string[] ifnot d; print(b.Length);", "2")]
    [TestCase("let a: int[] = [1, 2, 3]; let b: int[] = a as int[]; b[0] = 9; print(a[0]); print(a is int[]); print(a is object);", "9|true|true")]
    [TestCase("let a: int() = (1, 2); let b: int() = a as int(); print(b.Length); print(a is int());", "2|true")]
    [TestCase("let a: int[] = [1]; let o: object = a as object; print(o == a); print((o as int[])[0]);", "true|1")]
    [TestCase("let a: int[] = [1]; delete a; print(a is int[]); try { let b: int[] = a as int[]; print(b.Length); } catch (e) { print(e.TypeName); }", "false|InvalidCastException")]
    public void CastsOfArraysAndListsMatchTheVm(string body, string expected) => AssertVmAndWasm(StorageProgram(body), expected);
}

public sealed partial class WasmPipeTests
{
    private const string PipeStorageTypes = """
        class C { }
        class Holder { field o: object; construct(o: object) { this.o = o; } public property IsC: bool { get { return this.o is C; } } }
        function isInt(o: object): bool { return o is Integer; }

        """;

    // Decision 0126: an exception value as the cause of an Error, in a filter and in a function that it calls.
    private const string ErrorCause = """
        function wrap(e: Exception): Error { return Error { cause: e, code: "wrapped", message: e.Message }; }
        filter invert {
            in: pipe<int>; out: pipe<Result<int>>;
            bound(input, output) { foreach (x in input) { output.write(10 / x); } output.close(); }
            on error (e: Exception): Error { return Error { code: "zero", message: e.Message, cause: e }; }
        }
        filter invertByCall {
            in: pipe<int>; out: pipe<Result<int>>;
            bound(input, output) { foreach (x in input) { output.write(10 / x); } output.close(); }
            on error (e: Exception): Error { return wrap(e); }
        }
        function show(r: Result<int>): void {
            print(r.Error.code); print(r.Error.cause.TypeName); print(r.Error.message == r.Error.cause.Message);
        }
        function main(args: string[]): int {
            let a: pipe<int> = pipe<int>.create(); let b: pipe<Result<int>> = pipe<Result<int>>.create();
            a |: invert | b; a.write(0); a.close();
            foreach (r in b) { show(r); }
            let c: pipe<int> = pipe<int>.create(); let d: pipe<Result<int>> = pipe<Result<int>>.create();
            c |: invertByCall | d; c.write(0); c.close();
            foreach (r in d) { show(r); }
            return 0;
        }
        """;

    [Test]
    public void ErrorCauseTakesAnExceptionValue()
    {
        Assert.That(RunVm(ErrorCause).Output, Is.EqualTo(new[] { "zero", "ZeroDivisionException", "true", "wrapped", "ZeroDivisionException", "true" }));
        PipesMatchTheVm(ErrorCause);
    }

    [TestCase("let p: pipe<int> = pipe<int>.create(2); let o: object = p; p.write(5); print(o is C); print(isInt(p)); p.close(); foreach (x in p) { print(x); }", "false|false|5")]
    [TestCase("let p: pipe<int> = pipe<int>.create(2); let o: object = p; print(o); print(isInt(p));", "pipe<int>|false")]
    [TestCase("let p: pipe<int> = pipe<int>.create(2); let o: object = p; let q: object = p; print(o == q); print(new Holder(p).IsC);", "true|false")]
    [TestCase("let p: pipe<int> = pipe<int>.create(2); let o: object = p; try { let a: int[] = o as int[]; print(a[0]); } catch (e) { print(e.TypeName); }", "InvalidCastException")]
    public void ObjectHoldsPipes(string body, string expected)
    {
        var source = PipeStorageTypes + "function main(args: string[]): int { " + body + " return 0; }";
        Assert.That(RunVm(source).Output, Is.EqualTo(expected.Split('|')));
        PipesMatchTheVm(source);
    }
}
