using Aloe.Repl;
using Aloe.RuntimeLib;
using NUnit.Framework;


namespace Aloe.CompilerLib.Tests;


[TestFixture]
public sealed class AloeReplSessionTests
{
    [Test]
    public void Variables_PersistAcrossSubmissions()
    {
        var repl = new AloeReplSession();


        Assert.That(repl.Submit("var x = 10;").Success, Is.True);
        var assignment = repl.Submit("x = x + 5;");
        Assert.That(assignment.Success, Is.True, assignment.Error);


        var result = repl.Submit("x");


        Assert.That(result.Success, Is.True);
        Assert.That(result.Output, Is.EqualTo("15\n"));
    }


    [Test]
    public void SuccessfulStatements_ContinueOnTheSameVmAndRetainHeapReferences()
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("""
class Counter {
    field value: int;
    construct(value: int) { this.value = value; }
    public method increment(): void { this.value = this.value + 1; }
    public property Value: int { get { return this.value; } }
}
""").Success, Is.True);
        Assert.That(repl.Submit("var counter = new Counter(41);").Success, Is.True);
        var vmField = typeof(AloeReplSession).GetField("_vm", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var firstVm = vmField.GetValue(repl);

        Assert.That(repl.Submit("counter.increment();").Success, Is.True);
        var increment = repl.Submit("tick();");
        Assert.That(increment.Success, Is.True, increment.Error);
        Assert.That(vmField.GetValue(repl), Is.SameAs(firstVm));
        Assert.That(repl.Submit("counter.Value").Output, Is.EqualTo("42\n"));
        Assert.That(vmField.GetValue(repl), Is.SameAs(firstVm));
    }


    [Test]
    public void RuntimeFailure_FaultsSessionWithoutReplayingSuccessfulSource()
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("var value = 10;").Success, Is.True);

        var failed = repl.Submit("value = 99; print(1 / 0);");

        Assert.That(failed.Success, Is.False);
        var blocked = repl.Submit("value");
        Assert.That(blocked.Success, Is.False);
        Assert.That(blocked.Error, Does.Contain("faulted"));
        Assert.That(repl.Submit(":reset").Success, Is.True);
        Assert.That(repl.Submit("value").Success, Is.False);
    }


    [TestCase("readLine()")]
    [TestCase("sleep(1);")]
    public void HostIntrinsic_IsRejectedWhenSessionCapabilityIsDisabled(string source)
    {
        var repl = new AloeReplSession(new AloeVmSettings
        {
            AllowedHostCapabilities = AloeHostCapability.None
        });

        var result = repl.Submit(source);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.Contain("requires capability"));
        Assert.That(repl.Submit(":reset").Success, Is.True);
    }


    [Test]
    public void GcDebug_InIncrementalExecutionReportsReplAllocationBreakdown()
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("GC.debug = true;").Success, Is.True);

        var result = repl.Submit("GC.debug = false;");

        Assert.That(result.Success, Is.True);
        Assert.That(result.Output, Does.Contain("[REPL-PERF]"));
        Assert.That(result.Output, Does.Contain("compileAllocatedBytes="));
        Assert.That(result.Output, Does.Contain("vmCreateAllocatedBytes="));
        Assert.That(result.Output, Does.Contain("runAllocatedBytes="));
        Assert.That(result.Output, Does.Contain("totalAllocatedBytes="));
    }


    [Test]
    public void ComparisonExpression_IsEvaluatedAsExpression()
    {
        var repl = new AloeReplSession();


        Assert.That(repl.Submit("var x = 10;").Success, Is.True);


        var result = repl.Submit("x == 10");


        Assert.That(result.Success, Is.True);
        Assert.That(result.Output, Is.EqualTo("true\n"));
    }


    [Test]
    public void IfElse_AndModulo_WorkAcrossSubmissions()
    {
        var repl = new AloeReplSession();


        Assert.That(repl.Submit("var x = 15;").Success, Is.True);


        var result = repl.Submit("""
if (x % 15 == 0) {
    print("FizzBuzz");
} else {
    print("other");
}
""");


        Assert.That(result.Success, Is.True);
        Assert.That(result.Output, Is.EqualTo("FizzBuzz\n"));
    }


    [Test]
    public void LogicalWords_WorkAsExpressions()
    {
        var repl = new AloeReplSession();


        var result = repl.Submit("not false and true");


        Assert.That(result.Success, Is.True);
        Assert.That(result.Output, Is.EqualTo("true\n"));
    }


    [Test]
    public void UserFunction_PersistsAcrossSubmissions()
    {
        var repl = new AloeReplSession();


        Assert.That(repl.Submit("var baseValue = 10;").Success, Is.True);
        Assert.That(repl.Submit("""
function add(a: int, b: int): int {
    return a + b;
}
""").Success, Is.True);


        var result = repl.Submit("add(baseValue, 32)");


        Assert.That(result.Success, Is.True);
        Assert.That(result.Output, Is.EqualTo("42\n"));
    }


    [Test]
    public void UserFunction_WithNestedEarlyReturn_PersistsAcrossSubmissions()
    {
        var repl = new AloeReplSession();


        Assert.That(repl.Submit("""
function classify(value: int): int {
    if (value < 0) {
        return -1;
    }
    if (value == 0) {
        return 0;
    }
    return 1;
}
""").Success, Is.True);


        Assert.That(repl.Submit("classify(-2)").Output, Is.EqualTo("-1\n"));
        Assert.That(repl.Submit("classify(0)").Output, Is.EqualTo("0\n"));
        Assert.That(repl.Submit("classify(9)").Output, Is.EqualTo("1\n"));
    }


    [Test]
    public void VoidFunction_CanPrintFromReplStatement()
    {
        var repl = new AloeReplSession();


        Assert.That(repl.Submit("""
function announce(value: string): void {
    print(value);
}
""").Success, Is.True);


        var result = repl.Submit("announce(\"Aloe\");");


        Assert.That(result.Success, Is.True);
        Assert.That(result.Output, Is.EqualTo("Aloe\n"));
    }


    [Test]
    public void BreakAndContinue_WorkInsideReplWhile()
    {
        var repl = new AloeReplSession();


        Assert.That(repl.Submit("var i = 0;").Success, Is.True);
        Assert.That(repl.Submit("var sum = 0;").Success, Is.True);


        var result = repl.Submit("""
while (i < 10) {
    i = i + 1;
    if (i == 3 or i == 5) { continue; }
    if (i >= 8 and not (i == 9)) { break; }
    sum = sum + i;
}
""");


        Assert.That(result.Success, Is.True);
        Assert.That(repl.Submit("sum").Output, Is.EqualTo("20\n"));
    }


    [Test]
    public void PreviousPrintOutput_IsNotRepeated()
    {
        var repl = new AloeReplSession();


        var first = repl.Submit("print(1);");
        var second = repl.Submit("print(2);");


        Assert.That(first.Output, Is.EqualTo("1\n"));
        Assert.That(second.Output, Is.EqualTo("2\n"));
    }


    [Test]
    public void WhileAndAssignments_Persist()
    {
        var repl = new AloeReplSession();


        Assert.That(repl.Submit("var sum = 0;").Success, Is.True);
        Assert.That(repl.Submit("let i: int = 1;").Success, Is.True);


        Assert.That(repl.Submit("""
while (i <= 10) {
    sum = sum + i;
    i = i + 1;
}
""").Success, Is.True);


        Assert.That(repl.Submit("sum").Output, Is.EqualTo("55\n"));
    }


    [Test]
    public void Reset_ClearsSessionState()
    {
        var repl = new AloeReplSession();


        Assert.That(repl.Submit("var x = 1;").Success, Is.True);


        repl.Reset();


        var result = repl.Submit("x");


        Assert.That(result.Success, Is.False);
    }


    [Test]
    public void CompleteProgramWithMain_IsExecutedAsEntered()
    {
        var repl = new AloeReplSession();


        var result = repl.Submit("""
function main(args: string[]): int {
    print(42);
    return 0;
}
""");


        Assert.That(result.Success, Is.True);
        Assert.That(result.Output, Is.EqualTo("42\n"));
        Assert.That(repl.History, Is.Empty);
    }


    [Test]
    public void CompleteProgramWithMain_DoesNotReplaceInteractiveSession()
    {
        var repl = new AloeReplSession();


        Assert.That(repl.Submit("var x = 10;").Success, Is.True);

        var standalone = repl.Submit("""
function main(args: string[]): int {
    print(99);
    return 0;
}
""");


        Assert.That(standalone.Success, Is.True);
        Assert.That(standalone.Output, Is.EqualTo("99\n"));
        Assert.That(repl.Submit("x").Output, Is.EqualTo("10\n"));
    }


    [Test]
    public void ClassDeclaration_PersistsAtModuleScope()
    {
        var repl = new AloeReplSession();

        Assert.That(repl.Submit("""
class Node {
    construct() {
    }
}
""").Success, Is.True);

        var result = repl.Submit("var node = new Node();");

        Assert.That(result.Success, Is.True);
        Assert.That(repl.CurrentProgramSource, Does.Contain("class Node"));
        Assert.That(repl.CurrentProgramSource, Does.Contain("var node = new Node();"));
    }


    [Test]
    public void CompleteMain_CanUsePersistedClassAndFunctionDeclarations()
    {
        var repl = new AloeReplSession();

        Assert.That(repl.Submit("""
class Node {
    construct() {
    }
}
""").Success, Is.True);

        Assert.That(repl.Submit("""
function makeGarbage(): void {
    var node = new Node();
}
""").Success, Is.True);

        var result = repl.Submit("""
function main(args: string[]): int {
    makeGarbage();
    tick();
    GC.require();
    return 0;
}
""");

        Assert.That(result.Success, Is.True);
    }


    [Test]
    public void GcDebug_EmitsReplPerfAllocationBreakdown()
    {
        var repl = new AloeReplSession();

        var result = repl.Submit("""
function main(args: string[]): int {
    GC.debug = true;
    GC.require();
    GC.debug = false;
    return 0;
}
""");

        Assert.That(result.Success, Is.True);
        Assert.That(result.Output, Does.Contain("[REPL-PERF]"));
        Assert.That(result.Output, Does.Contain("compileAllocatedBytes="));
        Assert.That(result.Output, Does.Contain("vmCreateAllocatedBytes="));
        Assert.That(result.Output, Does.Contain("runAllocatedBytes="));
        Assert.That(result.Output, Does.Contain("totalAllocatedBytes="));
        Assert.That(result.Output, Does.Contain("managedDeltaBytes="));
    }


    [Test]
    public void HostGcCommand_ReportsBeforeAfterAndCollections()
    {
        var repl = new AloeReplSession();

        var result = repl.Submit(":hostgc");

        Assert.That(result.Success, Is.True);
        Assert.That(result.Output, Does.StartWith("[HOST-GC]"));
        Assert.That(result.Output, Does.Contain("beforeBytes="));
        Assert.That(result.Output, Does.Contain("afterBytes="));
        Assert.That(result.Output, Does.Contain("reclaimedBytes="));
        Assert.That(result.Output, Does.Contain("gen0="));
        Assert.That(result.Output, Does.Contain("gen1="));
        Assert.That(result.Output, Does.Contain("gen2="));
    }


    // Each input is submitted in turn; the outputs of all inputs are joined.
    private static string SubmitAll(params string[] inputs)
    {
        var repl = new AloeReplSession();
        return string.Concat(inputs.Select(input =>
        {
            var result = repl.Submit(input);
            Assert.That(result.Success, Is.True, $"{input}: {result.Error}");
            return result.Output;
        }));
    }


    [TestCase("let f: (int) -> int = (x: int) => x * 2; print(f(21));", "42\n")]
    [TestCase("let f: () -> int = () => 5; print(f());", "5\n")]
    [TestCase("let f: (int) -> void = (x: int) => { print(x); }; f(3);", "3\n")]
    public void Lambda_RunsInOneInput(string input, string expected)
        => Assert.That(SubmitAll(input), Is.EqualTo(expected));


    [Test]
    public void Lambda_IsKeptAndNotRunAgainByLaterInputs()
        => Assert.That(SubmitAll(
            "var n = 10;",
            "let add: (int) -> int = (x: int) => x + n;",
            "print(add(1));",
            "n = 100;",
            "add(2)",
            "let five: () -> int = () => 5;",
            "five() + add(3)"), Is.EqualTo("11\n12\n18\n"));


    [Test]
    public void Lambda_KeepsItsFunctionWhenDeclarationsAreAdded()
        => Assert.That(SubmitAll(
            "let twice: (int) -> int = (x: int) => x * 2;",
            "function minus(x: int): int { return 0 - x; }",
            "twice(21)",
            "let named: (int) -> int = minus;",
            "function make(): (int) -> int { return (x: int) => x + 1000; }",
            "class Box { public property Value: int { get { return 7; } } }",
            "let made: (int) -> int = make();",
            "function last(): (int) -> int { return (x: int) => x + 5; }",
            "print(twice(4)); print(named(4)); print(made(4));",
            "var box = new Box(); print(box.Value);"), Is.EqualTo("42\n8\n-4\n1004\n7\n"));


    [Test]
    public void Lambda_InAClassFieldKeepsItsFunctionWhenDeclarationsAreAdded()
        => Assert.That(SubmitAll(
            """
class Holder {
    field f: (int) -> int;
    construct(f: (int) -> int) { this.f = f; }
    public method call(x: int): int { let f: (int) -> int = this.f; return f(x); }
}
""",
            "var holder = new Holder((x: int) => x * 3);",
            "function other(x: int): int { return 0; }",
            "holder.call(5)"), Is.EqualTo("15\n"));


    [Test]
    public void Lambda_WithAnotherResultTypeRuns()
        => Assert.That(SubmitAll(
            "let same: (int) -> bool = (x: int) => x == 1;",
            "same(1)",
            "same(2)"), Is.EqualTo("true\nfalse\n"));


    private const string Counter =
        "class Counter { static field n: int = start(10); public static method next(): int { n = n + 1; return n; } }";
    private const string Start = "function start(n: int): int { print(\"start\"); return n; }";


    // The static state is initialized once, by the input that declares the class (decision 0013).
    [Test]
    public void StaticField_OfAClassDeclaredAfterStatementsIsInitializedOnce()
        => Assert.That(SubmitAll(
            Start,
            "let x: int = 1; print(\"pay\");",
            Counter,
            "Counter.next()",
            "var y = Counter.next(); print(y + x);",
            "Counter.next()"), Is.EqualTo("pay\nstart\n11\n13\n13\n"));


    [Test]
    public void StaticField_ClassesDeclaredInTurnDoNotRunEarlierStatementsAgain()
        => Assert.That(SubmitAll(
            "print(1); print(2); print(3); print(4); print(5); print(6); print(7); print(8); print(9);",
            Start,
            Counter,
            "class Second { static field a: int = Counter.next(); static readonly field b: int = 100; " +
                "public static property Value: int { get { return b + a; } } }",
            "import aloe.log.LogLevel;",
            "print(Second.Value);",
            "class Third { static field c: int = 7; public static property C: int { get { return c; } } }",
            "Third.C + Counter.next()"), Is.EqualTo("1\n2\n3\n4\n5\n6\n7\n8\n9\nstart\n111\n19\n"));


    [Test]
    public void StaticField_ClassesDeclaredInOneInput()
        => Assert.That(SubmitAll(
            "var x = 1;",
            "class A { static field a: int = 1; public static property V: int { get { return a; } } }\n" +
                "class B { static field b: int = A.V + 1; public static property V: int { get { return b; } } }",
            "A.V + B.V + x"), Is.EqualTo("4\n"));


    [Test]
    public void StaticField_InitializerCannotReadLocalsOfTheSession()
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("var secret = 3;").Success, Is.True);
        var result = repl.Submit("class A { static field a: int = secret; }");
        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.Contain("'secret'"));
        Assert.That(repl.Submit("secret").Output, Is.EqualTo("3\n"));
    }


    [TestCase("if (false) { print(1); }", "else { print(2); }", "else")]
    [TestCase("if (true) { print(1); }", "else if (true) { print(2); }", "else")]
    [TestCase("if (true) { print(1); }", "// note\n/* more */ else { print(2); }", "else")]
    [TestCase("try { print(1); } catch (e: Exception) { print(3); }", "finally { print(2); }", "finally")]
    [TestCase("try { print(1); } finally { print(3); }", "catch (e: Exception) { print(2); }", "catch")]
    public void Input_CannotContinueTheStatementOfAnEarlierInput(string first, string second, string keyword)
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit(first).Success, Is.True);
        var result = repl.Submit(second);
        Assert.That(result.Success, Is.False);
        Assert.That(result.Output, Is.Empty);
        Assert.That(result.Error, Does.StartWith(keyword + " must be entered together"));
        Assert.That(repl.Submit("1 + 2").Output, Is.EqualTo("3\n"));
        Assert.That(repl.Submit("if (false) { print(1); } else { print(4); }").Output, Is.EqualTo("4\n"));
    }


    [TestCase("struct P { field x: int; }", "let p: P = P { x: 3 };", "p.x", "3\n")]
    [TestCase("enum Color { Red, Green }", "let c: Color = Color.Green;", "c == Color.Green", "true\n")]
    [TestCase("bitfield enum F { A, B }", "let f: F = F.A | F.B;", "f == F.A", "false\n")]
    [TestCase("exception Bad { field code: int; }", "try { throw Bad { Message: \"m\", code: 4 }; } catch (e: Bad) { print(e.code); }", "1", "4\n1\n")]
    [TestCase("sealed class S { public property V: int { get { return 5; } } }", "let s: S = new S();", "s.V", "5\n")]
    [TestCase("sealed struct P { field x: int; }", "let p: P = P { x: 3 };", "p.x", "3\n")]
    [TestCase("// a note\nclass S { public property V: int { get { return 5; } } }", "let s: S = new S();", "s.V", "5\n")]
    [TestCase("/* a note */ function five(): int { return 5; }", "var x = five();", "x", "5\n")]
    [TestCase("interface I { property V: int { get; } }", "class C implements I { public property V: int { get { return 6; } } }", "new C().V", "6\n")]
    public void Declarations_OfEveryKindAreAccepted(string declaration, string second, string expression, string expected)
        => Assert.That(SubmitAll("var before = 1;", declaration, second, expression), Is.EqualTo(expected));


    [Test]
    public void Filter_DeclaredInAnInputIsUsedByALaterOne()
        => Assert.That(SubmitAll(
            "filter twice { in: pipe<int>; out: pipe<int>; bound(input, output) { foreach (x in input) { output.write(x * 2); } output.close(); } }",
            "let a: pipe<int> = pipe<int>.create(); let b: pipe<int> = pipe<int>.create(); a |: twice | b; a.write(4); a.close(); foreach (x in b) { print(x); }"),
            Is.EqualTo("8\n"));


    [Test]
    public void DeclarationWords_AreStillVariableNames()
        => Assert.That(SubmitAll("var filter = 1; var internal = 2;", "filter = filter + 4;", "filter + internal"), Is.EqualTo("7\n"));


    [Test]
    public void Task_KeepsItsStateWhenLaterInputsMoveItsFunctions()
        => Assert.That(SubmitAll(
            "task W { field n: int; construct(n: int) { this.n = n; } method add(k: int): void { this.n = this.n + k; } method run(): void { this.n = this.n + 1; print(this.n); } }",
            "var w = new W(10); w.start();",
            "tick();",
            "function helper(): int { return 7; }",
            "class K { public property V: int { get { return 1; } } }",
            "w.add(helper());",
            "task V { method run(): void { print(\"v\"); } }",
            "var v = new V(); v.start();",
            "tick();",
            "delete w; tick();"), Is.EqualTo("11\n19\nv\nv\n"));


    [Test] // decision 0126
    public void Constant_IsUsedByFunctionsClassesAndOtherConstants()
        => Assert.That(SubmitAll(
            "const N: int = 3;",
            "function twice(): int { return N * 2; }",
            "class C { public static property V: int { get { return N + N; } } }",
            "const M: int = N + 1; // a note",
            "/* a note */ const K: int = 1; const L: int = 2;",
            "N", "twice()", "C.V", "M", "K + L"), Is.EqualTo("3\n6\n6\n4\n3\n"));


    [Test]
    public void Constant_WithARunTimeValueStaysLocal()
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("var x = 4;").Success, Is.True);
        Assert.That(repl.Submit("const a: int = x + 1;").Error, Is.Null);
        Assert.That(repl.Submit("a").Output, Is.EqualTo("5\n"));
        Assert.That(repl.Submit("function f(): int { return a; }").Success, Is.False);
        Assert.That(repl.Submit("a = 1;").Success, Is.False);
    }


    [TestCase("const N: int = 1;", "const N: int = 2;")]
    [TestCase("const N: int = 1;", "const N: int = 1;")]
    [TestCase("let N: int = 1;", "const N: int = 2;")]
    public void Constant_CannotBeDeclaredAgain(string first, string second)
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit(first).Success, Is.True);
        var result = repl.Submit(second);
        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.Contain("already declared"));
        Assert.That(repl.Submit("N").Output, Is.EqualTo("1\n"));
    }


    [Test]
    public void Constant_WithARunTimeValueDoesNotHideATopLevelConstant()
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("var x = 4;").Success, Is.True);
        Assert.That(repl.Submit("const N: int = 1;").Success, Is.True);
        Assert.That(repl.Submit("const N: int = x;").Error, Does.Contain("already declared"));
        Assert.That(repl.Submit("N").Output, Is.EqualTo("1\n"));
    }


    [Test]
    public void Constant_IsForgottenByResetAndUsedByACompleteProgram()
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("const N: int = 1;").Success, Is.True);
        Assert.That(repl.Submit("function main(args: string[]): int { print(N); return 0; }").Output, Is.EqualTo("1\n"));
        repl.Submit(":reset");
        Assert.That(repl.Submit("const N: int = 2;").Error, Is.Null);
        Assert.That(repl.Submit("N").Output, Is.EqualTo("2\n"));
    }


    [TestCase("\"{x}\"", "{x}\n")]
    [TestCase("\"a;\"", "a;\n")]
    [TestCase("\"}\"", "}\n")]
    [TestCase("'{'", "{\n")]
    [TestCase("'\"'", "\"\n")]
    [TestCase("P { x: 1 } == P { x: 1 }", "true\n")]
    [TestCase("read(P { x: x }) + 1", "6\n")]
    [TestCase("apply((n: int) => { return n + 1; })", "6\n")]
    [TestCase("x // a note", "5\n")]
    [TestCase("print(x); // a note", "5\n")]
    [TestCase("foreach (y in [1, 2]) { print(y); }", "1\n2\n")]
    [TestCase("{ let y: int = 3; print(y); }", "3\n")]
    [TestCase("// only a note", "")]
    public void Expression_IsFoundByTokens(string input, string expected)
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("struct P { field x: int; }").Success, Is.True);
        Assert.That(repl.Submit("function apply(f: (int) -> int): int { return f(5); }").Success, Is.True);
        Assert.That(repl.Submit("function read(p: P): int { return p.x; }").Success, Is.True);
        Assert.That(repl.Submit("var x = 5;").Success, Is.True);
        Assert.That(AloeReplInput.IsComplete(input), Is.True);
        var result = repl.Submit(input);
        Assert.That(result.Error, Is.Null);
        Assert.That(result.Output, Is.EqualTo(expected));
        Assert.That(repl.Submit("x").Output, Is.EqualTo("5\n"));
    }


    [Test] // the limits that the specification states
    public void Input_IsCompiledAndRunOnItsOwn()
    {
        const string even = "function even(n: int): bool { if (n == 0) { return true; } return odd(n - 1); }";
        const string odd = "function odd(n: int): bool { if (n == 0) { return false; } return even(n - 1); }";
        var repl = new AloeReplSession();
        Assert.That(repl.Submit(even).Success, Is.False);
        Assert.That(repl.Submit(even + "\n" + odd).Error, Is.Null);
        Assert.That(repl.Submit("even(4)").Output, Is.EqualTo("true\n"));
        Assert.That(repl.Submit("filter twice { in: pipe<int>; out: pipe<int>; bound(input, output) { foreach (x in input) { output.write(x * 2); } output.close(); } }").Error, Is.Null);
        Assert.That(repl.Submit("let a: pipe<int> = pipe<int>.create(); let b: pipe<int> = pipe<int>.create(); a |: twice | b; a.write(1);").Error, Does.Contain("deadlock").IgnoreCase);
        Assert.That(repl.Submit("1").Error, Does.Contain(":reset"));
    }


    [TestCase("'{'", true)]
    [TestCase("'\"'", true)]
    [TestCase("'\\''", true)]
    [TestCase("'\\\\'", true)]
    [TestCase("let c: char = '(", true)] // the compiler reports the missing quote
    [TestCase("if (c == '}') {", false)]
    [TestCase("/* { */ 1", true)]
    [TestCase("/* a note", false)]
    [TestCase("\"'\" + (", false)]
    [TestCase("// it's {\n1", true)]
    public void IsComplete_SkipsCharactersAndComments(string input, bool expected)
        => Assert.That(AloeReplInput.IsComplete(input), Is.EqualTo(expected));


    [Test]
    public void MultilineInput_WaitsForClosingBrace()
    {
        Assert.That(
            AloeReplInput.IsComplete("if (true) {"),
            Is.False);


        Assert.That(
            AloeReplInput.IsComplete(
                "if (true) {\nprint(1);\n} else {\nprint(2);\n}"),
            Is.True);
    }
}
