using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

public sealed class TaskSchedulerTests
{
    [Test]
    public void RunningTaskRunsExactlyOncePerTickAndStoppedTaskDoesNotRun()
    {
        var (pool, scheduler) = Create(); var output = new List<long>();
        scheduler.Bind("Worker", "run", (id, _) => output.Add(id));
        var running = pool.Create("Worker"); var stopped = pool.Create("Worker"); pool.Start(running);
        scheduler.Tick(); scheduler.Tick(); Assert.That(output, Is.EqualTo(new[] { running, running }));
    }

    [Test]
    public void TypeAndSlotOrderDecidesRunOrder()
    {
        var (pool, scheduler) = Create(); pool.RegisterType("Other"); var output = new List<long>();
        scheduler.Bind("Worker", "run", (id, _) => output.Add(id));
        scheduler.Bind("Other", "run", (id, _) => output.Add(id));
        var other = pool.Create("Other"); var a = pool.Create("Worker"); var b = pool.Create("Worker");
        pool.Start(other); pool.Start(b); pool.Start(a);
        scheduler.Tick(); Assert.That(output, Is.EqualTo(new[] { a, b, other }));
    }

    [Test]
    public void StartingStoppedTaskDuringTickDefersItsRun()
    {
        var (pool, scheduler) = Create(); var output = new List<long>(); var a = pool.Create("Worker"); var b = pool.Create("Worker");
        scheduler.Bind("Worker", "run", (id, _) => { output.Add(id); if (id == a) pool.Start(b); });
        pool.Start(a); scheduler.Tick(); Assert.That(output, Is.EqualTo(new[] { a }));
        scheduler.Tick(); Assert.That(output, Is.EqualTo(new[] { a, a, b }));
    }

    [Test]
    public void StoppingCapturedTaskDuringTickTakesEffectNextTick()
    {
        var (pool, scheduler) = Create(); var output = new List<long>(); var a = pool.Create("Worker"); var b = pool.Create("Worker");
        scheduler.Bind("Worker", "run", (id, _) => { output.Add(id); if (id == a) pool.Stop(b); });
        pool.Start(a); pool.Start(b); scheduler.Tick(); scheduler.Tick();
        Assert.That(output, Is.EqualTo(new[] { a, b, a }));
    }

    [Test]
    public void NewStartedTaskCannotRunInCreationTick()
    {
        var (pool, scheduler) = Create(); var output = new List<long>(); var first = pool.Create("Worker"); long added = 0;
        scheduler.Bind("Worker", "run", (id, _) => { output.Add(id); if (added == 0) { added = pool.Create("Worker"); pool.Start(added); } });
        pool.Start(first); scheduler.Tick(); Assert.That(output, Is.EqualTo(new[] { first }));
        scheduler.Tick(); Assert.That(output, Is.EqualTo(new[] { first, first, added }));
    }

    [Test]
    public void DeletedLaterTaskAndItsReusedSlotAreSkipped()
    {
        var (pool, scheduler) = Create(); var output = new List<long>(); var a = pool.Create("Worker"); var b = pool.Create("Worker"); long replacement = 0;
        var slot = pool.LocationOf(b);
        scheduler.Bind("Worker", "run", (id, _) => { output.Add(id); if (replacement == 0) { pool.Delete(b); replacement = pool.Create("Worker"); pool.Start(replacement); } });
        pool.Start(a); pool.Start(b);
        scheduler.Tick(); Assert.That(output, Is.EqualTo(new[] { a })); Assert.That(pool.LocationOf(replacement), Is.EqualTo(slot));
        scheduler.Tick(); Assert.That(output, Is.EqualTo(new[] { a, a, replacement }));
    }

    [Test]
    public void ActiveDeletionWithholdsSlotUntilCallbackFinallyCompletes()
    {
        var (pool, scheduler) = Create(); var id = pool.Create("Worker"); var slot = pool.LocationOf(id); long during = 0;
        scheduler.Bind("Worker", "run", (target, _) => { try { pool.Delete(target); } finally { during = pool.Create("Worker"); } });
        pool.Start(id); scheduler.Tick(); Assert.That(pool.LocationOf(during), Is.Not.EqualTo(slot));
        Assert.That(pool.LocationOf(pool.Create("Worker")), Is.EqualTo(slot));
    }

    [TestCase(EnumValueKind.Unknown)]
    [TestCase(EnumValueKind.Struct)]
    [TestCase(EnumValueKind.Null)]
    public void UnsupportedMethodParameterKindsAreRejected(EnumValueKind kind)
    {
        var (_, scheduler) = Create(); Assert.Throws<VmException>(() => scheduler.Bind("Worker", "send", (_, _) => { }, kind));
    }

    [Test]
    public void BindingValidatesTypeReservedNamesAndDuplicateMethods()
    {
        var (_, scheduler) = Create();
        Assert.Throws<VmException>(() => scheduler.Bind("Unknown", "send", (_, _) => { }));
        Assert.Throws<VmException>(() => scheduler.Bind("Worker", "start", (_, _) => { }));
        Assert.Throws<VmException>(() => scheduler.Bind("Worker", "run", (_, _) => { }, EnumValueKind.Int));
        scheduler.Bind("Worker", "run", (_, _) => { }); Assert.Throws<VmException>(() => scheduler.Bind("Worker", "run", (_, _) => { }));
    }

    [Test]
    public void UnhandledRunFailureIsReportedAtTickAndFaultsUntilReset()
    {
        var (pool, scheduler) = Create(); var id = pool.Create("Worker"); var exception = new InvalidOperationException("task failure"); var calls = 0; var fail = true;
        scheduler.Bind("Worker", "run", (_, _) => { calls++; if (fail) throw exception; });
        pool.Start(id);
        Assert.That(Assert.Throws<InvalidOperationException>(() => scheduler.Tick()), Is.SameAs(exception));
        Assert.That(scheduler.LastFailure, Is.EqualTo(new AloeTaskFailure(id, "Worker", "run", "InvalidOperationException", "task failure")));
        Assert.Throws<VmException>(() => scheduler.Tick()); Assert.That(calls, Is.EqualTo(1));
        scheduler.Reset(); Assert.That(scheduler.LastFailure, Is.Null); fail = false;
        var fresh = pool.Create("Worker"); pool.Start(fresh); scheduler.Tick(); Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public void NestedTickCanBeCaughtSynchronouslyAndOuterTickCompletes()
    {
        var (pool, scheduler) = Create(); var id = pool.Create("Worker"); var count = 0;
        scheduler.Bind("Worker", "run", (_, _) => { Assert.Throws<VmException>(() => scheduler.Tick()); count++; }); pool.Start(id);
        scheduler.Tick(); Assert.That(count, Is.EqualTo(1)); Assert.That(scheduler.LastFailure, Is.Null);
    }

    [Test]
    public void ResetDuringTaskEntryIsRejectedWithoutLosingLiveTasks()
    {
        var (pool, scheduler) = Create(); var id = pool.Create("Worker");
        scheduler.Bind("Worker", "run", (_, _) => Assert.Throws<InvalidOperationException>(() => scheduler.Reset())); pool.Start(id);
        scheduler.Tick(); Assert.That(pool.IsLive(id), Is.True); scheduler.Reset(); Assert.That(pool.IsLive(id), Is.False);
    }

    [Test]
    public void VmTickRunsTaskPhaseBeforeVolatileCommit()
    {
        var vm = Vm(); var obj = vm.Heap.Allocate(new byte[8], fieldCount: 1); vm.Heap.SetField(obj, 0, AloeValue.FromInt(1)); vm.Heap.SetExternalReferenceCount(obj, 1); // decision 0087: the host holds obj across tick()
        vm.TaskPool.RegisterType("Worker"); var id = vm.TaskPool.Create("Worker");
        vm.TaskScheduler.Bind("Worker", "run", (_, _) => { vm.Heap.SetVolatileField(obj, 0, AloeValue.FromInt(2)); Assert.That(vm.Heap.GetCommittedField(obj, 0).AsInt, Is.EqualTo(1)); });
        vm.TaskPool.Start(id); vm.Tick(); Assert.That(vm.Heap.GetCommittedField(obj, 0).AsInt, Is.EqualTo(2));
    }

    [Test]
    public void VmTaskFailureSkipsCommitAndPersistsUntilRuntimeReset()
    {
        var vm = Vm(); var obj = vm.Heap.Allocate(new byte[8], fieldCount: 1); vm.Heap.SetField(obj, 0, AloeValue.FromInt(1)); vm.Heap.SetExternalReferenceCount(obj, 1); // decision 0087: the host holds obj across tick()
        vm.TaskPool.RegisterType("Worker"); var id = vm.TaskPool.Create("Worker"); var exception = new InvalidOperationException("run fault");
        vm.TaskScheduler.Bind("Worker", "run", (_, _) => { vm.Heap.SetVolatileField(obj, 0, AloeValue.FromInt(2)); throw exception; }); vm.TaskPool.Start(id);
        Assert.That(Assert.Throws<InvalidOperationException>(() => vm.Tick()), Is.SameAs(exception));
        Assert.That(vm.Heap.GetCommittedField(obj, 0).AsInt, Is.EqualTo(1)); Assert.That(vm.LastTaskFailure?.MethodName, Is.EqualTo("run"));
        Assert.That(Assert.Throws<InvalidOperationException>(() => vm.Tick()), Is.SameAs(exception));
        vm.RunFromEntryPoint(); vm.Pop(); Assert.That(vm.LastTaskFailure, Is.Null);
    }

    [Test]
    public void VmRejectsNestedTickDuringTaskCallback()
    {
        var vm = Vm(); vm.TaskPool.RegisterType("Worker"); var id = vm.TaskPool.Create("Worker");
        vm.TaskScheduler.Bind("Worker", "run", (_, _) => Assert.Throws<VmException>(() => vm.Tick()));
        vm.TaskPool.Start(id); vm.Tick(); Assert.That(vm.LastTaskFailure, Is.Null);
    }

    private static (AloeTaskPool Pool, AloeTaskScheduler Scheduler) Create()
    {
        var pool = new AloeTaskPool(_ => false, 2); pool.RegisterType("Worker"); return (pool, new AloeTaskScheduler(pool));
    }

    private static AloeVm Vm()
    {
        var settings = new AloeVmSettings(); settings.Logging.ConsoleEnabled = false; settings.Logging.FileEnabled = false;
        return new AloeVm(new AloeCompiler().Compile("function main(args: string[]): int { return 0; }"), settings);
    }
}
