using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0092 stage 1: control bounds are computed once per module, branches pop labels in place,
/// opcodes come from a table and the thread state is resolved per run loop. None of this may change results
/// or the number of executed instructions.</summary>
public sealed class VmExecutionSpeedTests
{
    // Nested loops with break and continue inside if/else chains, plus a large if that is usually false.
    internal const string ControlFlowProgram = """
function classify(n: int): int {
    if (n % 15 == 0) { return 3; } else { if (n % 5 == 0) { return 2; } else { if (n % 3 == 0) { return 1; } } }
    return 0;
}
function big(state: int, x: int): int {
    var y = x;
    if (state == 7) {
        y = y + 1; y = y * 2; y = y - 3; y = y + 4; y = y * 5; y = y - 6; y = y + 7; y = y * 8;
    }
    return y;
}
function main(args: string[]): int {
    var total = 0;
    var outer = 0;
    while (outer < 30) {
        var inner = 0;
        while (true) {
            inner = inner + 1;
            if (inner > 20) { break; }
            if (inner % 4 == 0) { continue; }
            total = total + classify(outer * inner);
            if (total > 100000) { break; }
        }
        total = total + big(outer % 8, outer);
        outer = outer + 1;
    }
    print(total);
    return 0;
}
""";

    // Executed instructions of ControlFlowProgram on 561a6a4 (before decision 0092), counted with the trace hook.
    private const long ControlFlowProgramInstructions = 27184;

    private static AloeVm CreateVm(Module module)
    {
        var settings = new AloeVmSettings();
        settings.Logging.FileEnabled = false;
        settings.Logging.ConsoleEnabled = false;
        return new AloeVm(module, settings);
    }

    private static Module Compile(string source) =>
        AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));

    private static (List<string> Output, long Instructions) Run(Module module)
    {
        var vm = CreateVm(module);
        var output = new List<string>();
        long count = 0;
        vm.OutputWriter = output.Add;
        vm.TraceEnabled = true;
        vm.TraceWriter = _ => count++;
        vm.RunFromEntryPoint();
        return (output, count);
    }

    [Test]
    public void ControlFlow_ResultAndInstructionCountMatchTheBaseline()
    {
        var (output, instructions) = Run(Compile(ControlFlowProgram));
        Assert.That(output, Is.EqualTo(new[] { "4948" }));
        Assert.That(instructions, Is.EqualTo(ControlFlowProgramInstructions));
    }

    [Test]
    public void ControlFlow_TracingDoesNotChangeTheResult()
    {
        var module = Compile(ControlFlowProgram);
        var vm = CreateVm(module);
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(output, Is.EqualTo(Run(module).Output));
    }

    [Test]
    public void ReplaceModule_RebuildsTheControlBoundsForTheNewCode()
    {
        // The second module has its if/else at different positions; stale bounds would jump into the wrong code.
        var first = Compile("""
function main(args: string[]): int {
    var i = 0;
    while (i < 3) { if (i == 1) { print("one"); } else { print("other"); } i = i + 1; }
    return 0;
}
""");
        var second = Compile("""
function main(args: string[]): int {
    var a = 10;
    var b = 20;
    var c = a + b;
    if (c > 25) { print("big"); } else { print("small"); }
    var j = 0;
    while (j < 2) { j = j + 1; if (j == 2) { print("two"); } }
    return 0;
}
""");
        var vm = CreateVm(first);
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        vm.Pop();
        vm.ReplaceModule(second);
        vm.RunFromEntryPoint();
        Assert.That(output, Is.EqualTo(new[] { "other", "one", "other", "big", "two" }));
    }

    [Test]
    public void TasksAndNestedVms_KeepTheirOwnThreadState()
    {
        // A Task entry switches the thread state inside the run loop; the caller must see its own stack again.
        var output = RunSource("""
task Counter {
    field n: int;
    construct() { this.n = 0; }
    method add(k: int): void { this.n = this.n + k; print(this.n); }
    method run(): void { print(this.n * 100); this.stop(); }
}
function main(args: string[]): int {
    var c = new Counter();
    var i = 0;
    while (i < 5) { c.add(i); i = i + 1; }
    c.start();
    tick();
    print(i);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo(new[] { "0", "1", "3", "6", "10", "1000", "5" }));
    }

    private static List<string> RunSource(string source)
    {
        var vm = CreateVm(Compile(source));
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        return output;
    }
}
