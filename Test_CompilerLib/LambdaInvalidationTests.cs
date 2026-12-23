namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0094: delete and unbox of variables a lambda captured.</summary>
public sealed partial class WasmPrintTests
{
    private const string InvalidationTypes = "class C { private field n: int; construct(n: int) { this.n = n; } public property N: int { get { return this.n; } } } ";

    // Decision 0094: a lambda cannot change what it captured; delete and unbox invalidate the variable.
    [TestCase("delete c;", "c", TestName = "CapturedReference_Delete")]
    [TestCase("let n: int = unbox o;", "o", TestName = "CapturedReference_Unbox")]
    [TestCase("delete l;", "l", TestName = "CapturedReference_DeleteList")]
    [TestCase("let g: () -> void = () => { delete c; }; g();", "c", TestName = "CapturedReference_NestedLambda")]
    public void CapturedReferencesCannotBeInvalidated(string statement, string name)
    {
        var source = InvalidationTypes + "function main(args: string[]): int { let c: C = new C(1); let o: Integer = 3; let l: int() = (5, 6); " +
            "let f: () -> void = () => { " + statement + " }; f(); return 0; }";
        var message = $"Cannot write to const local '{name}'";
        Assert.That(() => new AloeCompiler().Compile(source), Throws.TypeOf<AloeCompileException>().With.Message.Contains(message));
        Assert.That(() => new AloeCompiler().CompileForWasm(source), Throws.TypeOf<AloeCompileException>().With.Message.Contains(message));
    }

    [TestCase("let c: C = new C(1); let f: () -> bool = () => { var d = c; delete d; return d == invalid; }; print(f()); print(c.N);", "true|1", TestName = "CapturedReference_CopyCanBeDeleted")]
    [TestCase("let o: Integer = 3; let f: () -> int = () => { let p: Integer = o; let n: int = unbox p; return n; }; print(f()); print(o == invalid);", "3|false", TestName = "CapturedReference_CopyCanBeUnboxed")]
    [TestCase("let f: (C) -> bool = (c: C): bool => { delete c; return c == invalid; }; let a: C = new C(1); print(f(a)); print(a.N);", "true|1", TestName = "CapturedReference_ParameterCanBeDeleted")]
    [TestCase("var a = [new C(1)]; let f: () -> void = () => { delete a[0]; }; f(); print(a[0] == invalid);", "true", TestName = "CapturedReference_ArrayElementCanBeDeleted")]
    [TestCase("let c: C = new C(1); let f: () -> int = () => { return c.N; }; delete c; print(f()); print(c == invalid);", "1|true", TestName = "CapturedReference_OuterDeleteAfterCapture")]
    public void LambdaInvalidationsThatStayAllowed(string body, string expected)
        => AssertVmAndWasm(InvalidationTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);
}
