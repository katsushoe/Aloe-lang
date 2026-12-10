using Aloe.CommonLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0090 (13b): Tasks and tick() behave the same in the VM and in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string TaskMain = "function main(args: string[]): int { var worker=new Worker(); worker.start(); tick(); print(8); return 0; }";

    [TestCase("task Worker { field value: int; construct(value: int) { this.value=value; print(this.value); } method run(): void { this.value=this.value+1; print(this.value); } } function main(args: string[]): int { var worker=new Worker(40); worker.start(); tick(); tick(); worker.stop(); tick(); delete worker; tick(); return 0; }", TestName = "WasmTask_StartStopDelete")]
    [TestCase("task Worker { method send(value: int): void { print(value); } method run(): void { var alias=this; alias.send(7); print(8); this.stop(); } } function main(args: string[]): int { var worker=new Worker(); worker.send(3); print(1); tick(); worker.start(); tick(); tick(); return 0; }", TestName = "WasmTask_CallSiteMethods")]
    [TestCase("class Target { public method emit(): void { print(9); } } task Worker { field target: Target; construct(target: Target) { this.target=target; } method run(): void { var target=this.target; target.emit(); this.stop(); } } function main(args: string[]): int { var target=new Target(); var worker=new Worker(target); worker.start(); tick(); return 0; }", TestName = "WasmTask_ObjectField")]
    [TestCase("task Worker { field f: float; field b: bool; field c: char; field s: string; construct() { this.f=1.5; this.b=true; this.c='x'; this.s=\"hi\"; } method run(): void { print(this.f); print(this.b); print(this.c); print(this.s); this.stop(); } } function main(args: string[]): int { var worker=new Worker(); worker.start(); tick(); return 0; }", TestName = "WasmTask_ScalarFields")]
    [TestCase("task Worker { method fail(): void { var bad=1/0; } method run(): void { try { this.fail(); } catch(error: Exception) { print(error.TypeName); } finally { print(7); } this.stop(); } } function main(args: string[]): int { var worker=new Worker(); worker.start(); tick(); return 0; }", TestName = "WasmTask_SelfFailureCaught")]
    [TestCase("task Worker { construct() { try { var bad=1/0; } finally { print(7); } } method run(): void { } } function main(args: string[]): int { try { var worker=new Worker(); } catch(ZeroDivisionException) { print(8); } var next=new Worker2(); print(next); return 0; } task Worker2 { method run(): void { } }", TestName = "WasmTask_ConstructorFailure")]
    [TestCase("task Worker { field n: int; construct(n: int) { this.n=n; } method run(): void { print(this.n); } } function main(args: string[]): int { var a=new Worker(1); var b=new Worker(2); var c=new Worker(3); delete b; var d=new Worker(4); a.start(); c.start(); d.start(); tick(); print(a); print(c); print(d); return 0; }", TestName = "WasmTask_TickOrderAfterSlotReuse")]
    [TestCase("task Worker { field n: int; construct(n: int) { this.n=n; } method run(): void { print(this.n); if (this.n == 1) { var x=1/0; } } } function main(args: string[]): int { var a=new Worker(1); var b=new Worker(2); a.start(); b.start(); try { tick(); } catch(ZeroDivisionException) { print(7); } delete a; tick(); return 0; }", TestName = "WasmTask_RunFailureAndLaterTick")]
    [TestCase("task Worker { method run(): void { } } function main(args: string[]): int { var worker=new Worker(); var alias=worker; delete worker; try { alias.start(); } catch(e: InvalidReferenceException) { print(e.Message); } var replacement=new Worker(); print(replacement); return 0; }", TestName = "WasmTask_DeletedStart")]
    [TestCase("task Worker { method send(): void { } method run(): void { } } function main(args: string[]): int { var worker=new Worker(); delete worker; try { worker.send(); } catch(e: InvalidReferenceException) { print(e.Message); } return 0; }", TestName = "WasmTask_DeletedInvoke")]
    [TestCase("task Worker { method run(): void { } } task Other { method run(): void { } } function main(args: string[]): int { var a=new Worker(); var b=new Other(); var c=new Worker(); print(a); print(b); print(c); delete a; var d=new Worker(); print(d); return 0; }", TestName = "WasmTask_Identities")]
    [TestCase("task First { field n: int; construct(n: int) { this.n=n; } method run(): void { print(this.n); } } task Second { method run(): void { print(5); this.stop(); } } function main(args: string[]): int { var s=new Second(); var f=new First(1); s.start(); f.start(); tick(); return 0; }", TestName = "WasmTask_TypeOrder")]
    public void TasksMatchInVmAndDirectWasm(string source) => AssertTaskParity(source);

    [TestCase("delete this;")]
    [TestCase("var self=this; delete self;")]
    public void SelfDeletionMatchesInVmAndDirectWasm(string deletion)
        => AssertTaskParity("task Worker { method run(): void { try { " + deletion + " print(99); } catch(Exception) { print(98); } finally { print(7); } print(97); } } " + TaskMain);

    [Test]
    public void SelfDeletionCallChainMatchesInVmAndDirectWasm()
        => AssertTaskParity("task Worker { method inner(): void { try { delete this; print(99); } finally { print(1); } } method middle(): void { try { this.inner(); print(98); } catch(Exception) { print(97); } finally { print(2); } } method run(): void { try { this.middle(); print(96); } catch(Exception) { print(95); } finally { print(3); } } } " + TaskMain);

    [Test]
    public void NotificationDeletionMatchesInVmAndDirectWasm()
        => AssertTaskParity("task Worker { method kill(): void { try { delete this; } finally { print(7); } } method run(): void { print(98); } } function main(args: string[]): int { var worker=new Worker(); worker.start(); worker.kill(); tick(); print(8); return 0; }");

    [TestCase("this.start();")]
    [TestCase("this.send();")]
    public void CleanupHandlesItsOwnErrorInVmAndDirectWasm(string operation)
        => AssertTaskParity("task Worker { method send(): void { print(99); } method run(): void { try { delete this; } finally { try { " + operation + " } catch(InvalidReferenceException) { print(7); } print(9); } } } " + TaskMain);

    [Test]
    public void CleanupFailureReachesTheCallerInVmAndDirectWasm()
        => AssertTaskParity("task Worker { method kill(): void { try { delete this; } finally { var x=1/0; } } method run(): void { } } function main(args: string[]): int { var worker=new Worker(); try { worker.kill(); } catch(ZeroDivisionException) { print(7); } print(8); return 0; }");

    [Test]
    public void UntypedCatchDoesNotCatchSelfDeletionInVmAndDirectWasm()
        => AssertTaskParity("task Worker { method run(): void { try { delete this; } catch { print(98); } print(97); } } " + TaskMain);

    [Test]
    public void UncaughtRunFailureFailsInVmAndTrapsInDirectWasm()
    {
        const string source = "task Worker { method run(): void { var x=1/0; } } function main(args: string[]): int { var worker=new Worker(); worker.start(); tick(); return 0; }";
        Assert.That(() => QuietVm(new AloeCompiler().Compile(source)).RunFromEntryPoint(), Throws.Exception);
        using var actual = RunNode(new AloeCompiler().CompileForWasm(source), Host);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("trap"));
    }

    private static void AssertTaskParity(string source)
    {
        var vm = QuietVm(new AloeCompiler().Compile(source));
        var expected = new List<string>();
        vm.OutputWriter = expected.Add;
        vm.RunFromEntryPoint();
        Assert.That(vm.Pop().AsInt, Is.Zero);
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().CompileForWasm(source)));
        using var actual = RunNode(module, Host);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("0"));
        Assert.That(actual.RootElement.GetProperty("output").EnumerateArray().Select(v => v.GetString()), Is.EqualTo(expected));
    }
}
