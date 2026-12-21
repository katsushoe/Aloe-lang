using Aloe.Aloe2Wasm;
using Aloe.CommonLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0101: the host reads the last Task failure of direct WASM with the values of the VM's LastTaskFailure.</summary>
public sealed partial class WasmPrintTests
{
    private const string FailureHost = Host + """

const failure = () => instance.exports.aloe_task_failure_id() === 0n ? null
 : [String(instance.exports.aloe_task_failure_id()), ...[0, 1, 2, 3].map(part => read(instance.exports.aloe_task_failure_text(part)))].join('|');
result.failure = failure();
result.missing = instance.exports.aloe_task_failure_text(4) === null && instance.exports.aloe_task_failure_text(-1) === null;
""";

    private const string RunAndCatch = " function main(args: string[]): int { var first=new Worker(); var worker=new Worker(); worker.start(); try { tick(); } catch(e: Exception) { print(e.TypeName); print(e.Message); } return 0; }";

    [TestCase("task Worker { method run(): void { this.stop(); } }" + RunAndCatch, null, TestName = "WasmTaskFailure_None")]
    [TestCase("task Worker { method run(): void { var x=1/0; } }" + RunAndCatch, "2|Worker|run|ZeroDivisionException", TestName = "WasmTaskFailure_Runtime")]
    [TestCase("task Worker { method run(): void { throw InvalidOperationException { Message: \"日本\" }; } }" + RunAndCatch, "2|Worker|run|InvalidOperationException|日本", TestName = "WasmTaskFailure_Thrown")]
    [TestCase("exception AppError { field code: int; } task Worker { method run(): void { throw AppError { Message: \"bad\", code: 3 }; } }" + RunAndCatch, "2|Worker|run|AppError|bad", TestName = "WasmTaskFailure_UserType")]
    [TestCase("task Worker { method inner(): void { var x=1/0; } method run(): void { this.inner(); } }" + RunAndCatch, "2|Worker|run|ZeroDivisionException", TestName = "WasmTaskFailure_NestedMethod")]
    [TestCase("task Worker { method run(): void { try { var x=1/0; } catch(Exception) { print(1); } } }" + RunAndCatch, null, TestName = "WasmTaskFailure_HandledInRun")]
    [TestCase("task Worker { method run(): void { try { delete this; } finally { print(1); } } }" + RunAndCatch, null, TestName = "WasmTaskFailure_SelfDeletion")]
    [TestCase("task Worker { method run(): void { try { delete this; } finally { var x=1/0; } } }" + RunAndCatch, "2|Worker|run|ZeroDivisionException", TestName = "WasmTaskFailure_CleanupAfterDeletion")]
    [TestCase("task Worker { construct() { var x=1/0; } method run(): void { } } function main(args: string[]): int { try { var worker=new Worker(); } catch(ZeroDivisionException) { print(1); } return 0; }", null, TestName = "WasmTaskFailure_ConstructorIsNotRecorded")]
    [TestCase("task Worker { method fail(): void { var x=1/0; } method run(): void { } } function main(args: string[]): int { var worker=new Worker(); try { worker.fail(); } catch(ZeroDivisionException) { print(1); } return 0; }", null, TestName = "WasmTaskFailure_CallIsNotRecorded")]
    [TestCase("task A { method run(): void { var x=1/0; } } task B { method run(): void { throw InvalidOperationException { Message: \"b\" }; } } function main(args: string[]): int { var a=new A(); var b=new B(); a.start(); try { tick(); } catch(Exception) { print(1); } a.stop(); tick(); b.start(); try { tick(); } catch(Exception) { print(2); } delete b; tick(); return 0; }", "2|B|run|InvalidOperationException|b", TestName = "WasmTaskFailure_LastOneStays")]
    public void TaskFailureMatchesInVmAndDirectWasm(string source, string? expectedStart)
    {
        var vm = QuietVm(new AloeCompiler().Compile(source));
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        var failure = vm.LastTaskFailure is { } f ? string.Join('|', f.TaskId, f.TaskType, f.MethodName, f.ExceptionType, f.Message) : null;
        if (expectedStart == null) Assert.That(failure, Is.Null);
        else Assert.That(failure, Does.StartWith(expectedStart));
        using var actual = RunNode(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().CompileForWasm(source))), FailureHost);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("0"));
        Assert.That(actual.RootElement.GetProperty("output").EnumerateArray().Select(v => v.GetString()), Is.EqualTo(output));
        Assert.That(actual.RootElement.GetProperty("failure").GetString(), Is.EqualTo(failure));
        Assert.That(actual.RootElement.GetProperty("missing").GetBoolean(), Is.True);
    }

    [Test]
    public void TaskFailureStaysReadableAfterTheTrap()
    {
        const string source = "task Worker { method run(): void { var x=1/0; } } function main(args: string[]): int { var worker=new Worker(); worker.start(); tick(); return 0; }";
        using var actual = RunNode(new AloeCompiler().CompileForWasm(source), FailureHost);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("trap"));
        Assert.That(actual.RootElement.GetProperty("failure").GetString(), Does.StartWith("1|Worker|run|ZeroDivisionException|"));
    }

    [Test]
    public void TaskFailureExportsExistOnlyInTaskModules()
    {
        using var actual = RunNode(new AloeCompiler().CompileForWasm("class Box { public method hit(): void { print(1); } } function main(args: string[]): int { var b=new Box(); b.hit(); return 0; }"), Host);
        Assert.That(actual.RootElement.GetProperty("exports").EnumerateArray().Select(v => v.GetString()), Has.None.StartsWith("aloe_task_failure"));
    }
}
