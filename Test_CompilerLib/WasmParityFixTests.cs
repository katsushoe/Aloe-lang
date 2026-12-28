namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0125: places where direct WASM differed from the VM without being documented as limits.</summary>
public sealed partial class WasmPrintTests
{
    private const string Item = "class A { field n: int; construct(n: int) { this.n = n; } public property N: int { get { return this.n; } } } ";

    [TestCase("function s(v: int): int { if (v < 0) { return -1; } else { return 1; } }", "print(s(-5)); print(s(5));", "-1|1", TestName = "End_IfElse")]
    [TestCase("function s(v: int): int { if (v < 0) { return -1; } else if (v == 0) { return 0; } else { return 1; } }", "print(s(0));", "0", TestName = "End_ElseIf")]
    [TestCase("function s(v: int): int { var i = 0; while (true) { i = i + 1; if (i > v) { return i; } } }", "print(s(3));", "4", TestName = "End_EndlessLoop")]
    [TestCase("function s(v: int): float { if (v < 0) { return 0.5; } else { return 1.5; } }", "print(s(1));", "1.5", TestName = "End_Float")]
    [TestCase("function s(v: int): string { if (v < 0) { return \"n\"; } else { return \"p\"; } }", "print(s(1));", "p", TestName = "End_String")]
    [TestCase("class C { public static method s(v: int): int { if (v < 0) { return -1; } else { return 1; } } }", "print(C.s(2));", "1", TestName = "End_StaticMethod")]
    [TestCase("function s(v: int): int { if (v < 0) { return -1; } else { return 1; } }", "print(2);", "2", TestName = "End_NotCalled")]
    public void FunctionsWhoseEndIsNotReachedLoad(string declarations, string body, string expected)
        => AssertVmAndWasm(declarations + " function main(args: string[]): int { " + body + " return 0; }", expected);

    private static string Caught(string statement) => "try { " + statement + " print(\"no\"); } catch (e: Exception) { print(e.TypeName); print(e.Message); }";
    private const string InvalidText = "InvalidReferenceException|Reference variable is invalid or does not identify a live heap object.";

    [TestCase("int", "[1, 2]", "print(a[0]);")]
    [TestCase("int", "[1, 2]", "a[0] = 3;")]
    [TestCase("int", "[1, 2]", "print(a.Length);")]
    [TestCase("int", "[1, 2]", "foreach (x in a) { print(x); }")]
    [TestCase("int", "[1, 2]", "Array.fill(a, 7);")]
    [TestCase("float", "[1.5]", "print(a[0]);")]
    [TestCase("bool", "[true]", "print(a[0]);")]
    [TestCase("string", "[\"s\"]", "print(a[0]);")]
    [TestCase("A", "[new A(1)]", "print(a.Length);")]
    [TestCase("int[]", "[[1]]", "print(a.Length);")]
    public void DeletedArraysThrowInvalidReference(string element, string value, string use)
    {
        AssertVmAndWasm(Item + "function main(args: string[]): int { let t: " + element + "[] = " + value + "; var a = t; delete a; " + Caught(use) + " return 0; }", InvalidText);
        AssertVmAndWasm(Item + "class H { field v: " + element + "[]; construct() { this.v = " + value + "; } public method go(): void { delete this.v; " +
            Caught(use.Replace("a.", "this.v.").Replace("a[", "this.v[").Replace("in a)", "in this.v)").Replace("(a,", "(this.v,")) +
            " } } function main(args: string[]): int { let h: H = new H(); h.go(); return 0; }", InvalidText);
    }

    [TestCase("A[]", "[new A(1), new A(2)]", "delete this.v[0]; print(this.v[0] == invalid); print(this.v[1].N);", "true|2", TestName = "Slot_DeleteObjectElement")]
    [TestCase("Integer[]", "[1, 2]", "delete this.v[0]; print(this.v[0] == invalid);", "true", TestName = "Slot_DeleteBoxElement")]
    [TestCase("int[][]", "[[1], [2]]", "delete this.v[0]; print(this.v[1][0]); print(this.v[0] == invalid);", "2|true", TestName = "Slot_DeleteArrayElement")]
    [TestCase("A[][]", "[[new A(1)], [new A(2)]]", "delete this.v[1][0]; print(this.v[1][0] == invalid); print(this.v[0][0].N);", "true|1", TestName = "Slot_DeleteNestedElement")]
    [TestCase("Integer[]", "[4, 5]", "let n: int = unbox this.v[1]; print(n); print(this.v[1] == invalid);", "5|true", TestName = "Slot_UnboxFieldElement")]
    [TestCase("Integer", "6", "let n: int = unbox this.v; print(n); print(this.v == invalid);", "6|true", TestName = "Slot_UnboxField")]
    [TestCase("Integer[]", "[4, 5]", "let t: Integer[] = [7, 8]; var a = t; let n: int = unbox a[0]; print(n); print(a[0] == invalid); delete a[1]; print(a[1] == invalid);", "7|true|true", TestName = "Slot_LocalElement")]
    [TestCase("A()", "(new A(1), new A(2))", "delete this.v[0]; print(this.v[0] == invalid); print(this.v[1].N);", "true|2", TestName = "Slot_DeleteListElement")]
    public void ReferenceSlotsKeepTheirTypes(string type, string value, string body, string expected)
        => AssertVmAndWasm(Item + "class H { field v: " + type + "; construct() { this.v = " + value + "; } public method go(): void { " + body +
            " } } function main(args: string[]): int { let h: H = new H(); h.go(); return 0; }", expected);

    private const string Noise = "function noise(): void { try { try { throw Exception { Message: \"noise\" }; } finally { print(\"n\"); } } catch (e: Exception) { print(e.Message); } } ";

    [TestCase("try { print(1 / z); } finally { delete this; }", TestName = "SelfDelete_InFinally")]
    [TestCase("try { print(1 / z); } finally { this.kill(); }", TestName = "SelfDelete_InMethod")]
    [TestCase("try { print(1 / z); } finally { this.killInFinally(); }", TestName = "SelfDelete_InnermostExceptionWins")]
    [TestCase("try { print(1 / z); } finally { noise(); delete this; }", TestName = "SelfDelete_AfterHandledException")]
    [TestCase("try { print(1 / z); } finally { this.end(); }", TestName = "SelfDelete_InNestedEntry")]
    [TestCase("try { print(1 / z); } finally { try { throw Exception { Message: \"x\" }; } catch (e: Exception) { delete this; } }", TestName = "SelfDelete_InCatchInsideFinally")]
    [TestCase("try { try { print(1 / z); } finally { delete this; } } finally { print(\"outer\"); }", TestName = "SelfDelete_OuterFinallyRuns")]
    [TestCase("try { try { print(1 / z); } finally { delete this; } } catch (e: Exception) { print(\"caught\"); }", TestName = "SelfDelete_OuterCatchDoesNotHandle")]
    [TestCase("try { try { print(1 / z); } finally { delete this; } } finally { throw Exception { Message: \"later\" }; }", TestName = "SelfDelete_LaterExceptionWins")]
    [TestCase("try { print(1 / z); } catch (e: Exception) { delete this; }", TestName = "SelfDelete_InCatchDropsTheException")]
    [TestCase("noise(); delete this;", TestName = "SelfDelete_WithoutPendingException")]
    [TestCase("while (true) { try { try { print(1 / z); } finally { print(\"f\"); } } catch (e: Exception) { break; } } delete this;", TestName = "SelfDelete_AfterBreak")]
    [TestCase("delete this;", TestName = "SelfDelete_Alone")]
    public void TaskDeletingItselfKeepsThePendingException(string body)
        => AssertVmAndWasm(Noise + "task W { method end(): void { delete this; } method kill(): void { noise(); delete this; } method killInFinally(): void { try { throw Exception { Message: \"inner\" }; } finally { delete this; } } method run(): void { var z = 0; " + body +
            " print(\"end\"); } } function main(args: string[]): int { var w = new W(); w.start(); try { tick(); print(\"ok\"); } catch (e: Exception) { print(e.TypeName); print(e.Message); } " +
            "try { tick(); } catch (e: Exception) { print(e.Message); } return 0; }", null);

    [Test]
    public void TaskDeletionDoesNotUseThePendingExceptionOfItsCaller()
        => AssertVmAndWasm("task W { method run(): void { delete this; } method end(): void { delete this; } } function main(args: string[]): int { var w = new W(); var v = new W(); w.start(); " +
            "try { try { throw Exception { Message: \"m\" }; } finally { tick(); v.end(); print(\"f\"); } } catch (e: Exception) { print(e.Message); } return 0; }", "f|m");

    private const string CatchAfterDeletion = "task W { method run(): void { try { delete this; } finally { try { throw Exception { Message: \"inside\" }; } catch (e: Exception) { print(e.Message); } print(\"after\"); } } } ";

    [Test]
    public void CatchInsideAFinallyWorksDuringATaskDeletion()
        => AssertVmAndWasm(CatchAfterDeletion + "function main(args: string[]): int { var w = new W(); w.start(); tick(); print(\"end\"); return 0; }", "inside|after|end");

    private const string ExitText = "exit() can be called only from main and functions it calls synchronously, not from Object, Task, filter or error handler code.";
    private const string Quit = "function quit(): void { exit(3); } ";

    [TestCase("task W { method run(): void { quit(); } }", "var w = new W(); w.start(); try { tick(); } catch (e: Exception) { print(e.TypeName); print(e.Message); }", TestName = "TaskExit_Run")]
    [TestCase("task W { method m(): void { quit(); } method run(): void { } }", "var w = new W(); try { w.m(); } catch (e: Exception) { print(e.TypeName); print(e.Message); }", TestName = "TaskExit_Method")]
    [TestCase("task W { construct() { quit(); } method run(): void { } }", "try { var w = new W(); } catch (e: Exception) { print(e.TypeName); print(e.Message); }", TestName = "TaskExit_Constructor")]
    public void ExitInATaskThrows(string declaration, string body)
    {
        var source = Quit + declaration + " function main(args: string[]): int { " + body + " return 0; }";
        Assert.That(RunHostVm(source).Output, Is.EqualTo(new[] { "VmException", ExitText }));
        using var actual = RunHostWasm(source);
        Assert.That(Strings(actual, "output"), Is.EqualTo(new[] { "VmException", ExitText }));
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("0"));
        Assert.That(actual.RootElement.GetProperty("exitCode").ValueKind, Is.EqualTo(System.Text.Json.JsonValueKind.Null));
    }

    [Test]
    public void ExitInTheErrorHandlerIsIgnored()
    {
        const string source = "import aloe.log.LogLevel; function h(l: LogLevel, m: string, x: ExceptionInfo): void { print(\"h\"); exit(4); } " +
            "function main(args: string[]): int { set_error_handler(h); throw Exception { Message: \"q\" }; }";
        using var actual = RunHostWasm(source);
        Assert.That(Strings(actual, "output"), Is.EqualTo(new[] { "h" }));
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("trap"));
        Assert.That(actual.RootElement.GetProperty("exitCode").ValueKind, Is.EqualTo(System.Text.Json.JsonValueKind.Null));
    }

    [Test]
    public void ExitFromMainStillEndsAModuleWithTasks()
    {
        using var actual = RunHostWasm(Quit + "task W { method run(): void { } } function main(args: string[]): int { var w = new W(); w.start(); tick(); quit(); return 0; }");
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("exit"));
        Assert.That(actual.RootElement.GetProperty("exitCode").GetInt32(), Is.EqualTo(3));
    }
}
