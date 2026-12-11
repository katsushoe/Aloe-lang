using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

public sealed class TaskSelfAliasTests
{
    [TestCase("var alias=this;")]
    [TestCase("let alias: Worker=this;")]
    [TestCase("var alias=(this);")]
    [TestCase("var first=this; var alias=first;")]
    public void StableLocalAliasIsSynchronousInsideTryCatchFinally(string declaration)
    {
        var source="task Worker { method fail(): void { var bad=1/0; } method run(): void { "+declaration+" try { alias.fail(); } catch(ZeroDivisionException) { print(7); } finally { print(8); } this.stop(); } } function main(args: string[]): int { var worker=new Worker(); worker.start(); tick(); return 0; }";
        Assert.That(Run(source),Is.EqualTo(new[]{"7","8"}));
    }

    [Test]
    public void StableAliasCanBeReadAcrossLoopIterations()
    {
        var source="task Worker { method send(): void { print(7); } method run(): void { var alias=this; var index=0; while(index < 2) { try { alias.send(); } catch(Exception) { } index=index+1; } this.stop(); } } function main(args: string[]): int { var worker=new Worker(); worker.start(); tick(); return 0; }";
        Assert.That(Run(source),Is.EqualTo(new[]{"7","7"}));
    }

    // Decision 0088: a call to another Task's method runs at the call site, so protected regions may make it.
    [TestCase("var alias=new Worker();")]
    [TestCase("var alias=this; if(true) { alias=new Worker(); }")]
    [TestCase("var alias=this; alias=new Worker();")]
    public void ExternalOrRetargetedAliasRunsAtTheCallSiteInsideProtectedRegion(string declaration)
    {
        var source="task Worker { method send(): void { print(7); } method run(): void { "+declaration+" try { alias.send(); } catch(Exception) { } finally { print(8); } this.stop(); } } function main(args: string[]): int { var worker=new Worker(); worker.start(); tick(); return 0; }";
        Assert.That(Run(source),Is.EqualTo(new[]{"7","8"}));
    }

    [Test]
    public void OtherTaskTypeNotificationRunsAtTheCallSiteInsideProtectedRegion()
    {
        var source="task First { method send(): void { print(7); } method run(): void { } } task Second { method run(): void { var other=new First(); try { other.send(); } catch(Exception) { } this.stop(); } } function main(args: string[]): int { var second=new Second(); second.start(); tick(); return 0; }";
        Assert.That(Run(source),Is.EqualTo(new[]{"7"}));
    }

    [Test]
    public void ConstructorStableAliasCanCallSelfSynchronouslyWhileStopped()
    {
        var source="task Worker { construct() { var alias=this; try { alias.send(); } catch(Exception) { } } method send(): void { print(7); } method run(): void { } } function main(args: string[]): int { var worker=new Worker(); return 0; }";
        Assert.That(Run(source),Is.EqualTo(new[]{"7"}));
    }

    private static List<string> Run(string source)
    {
        var vm=new AloeVm(new AloeCompiler().Compile(source));var output=new List<string>();vm.OutputWriter=output.Add;vm.RunFromEntryPoint();Assert.That(vm.Pop().AsInt,Is.Zero);return output;
    }
}
