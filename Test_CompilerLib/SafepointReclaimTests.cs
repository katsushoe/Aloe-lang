using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0087 (lock migration step 4): tick() is a safepoint that frees unreachable objects.</summary>
public sealed class SafepointReclaimTests
{
    private const string Prelude = """
namespace t;
class Probe { extern static method objects(): int; }
class Node { construct() { } }
class Holder {
    field child: Node;
    construct(child: Node) { this.child = child; }
}
class Loop {
    field self: Loop;
    construct() { }
}
class Pair {
    field other: Pair;
    construct() { }
}
function link(): Pair { var a = new Pair(); var b = new Pair(); own (a, b) { a.other = b; b.other = a; } return a; }

""";

    private static List<string> Run(string body)
    {
        AloeVm? vm = null;
        var registry = new AloeExternRegistry().Register("t.Probe.objects", () => (long)vm!.Heap.ObjectTable.Count);
        var settings = new AloeVmSettings();
        settings.Logging.FileEnabled = false;
        settings.Logging.ConsoleEnabled = false;
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(Prelude + body)));
        vm = new AloeVm(module, settings, registry);
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        return output;
    }

    [Test]
    public void Tick_FreesUnreachableObjects_WithoutGcRequire()
    {
        var output = Run("""
function makeGarbage(): void { var holder = new Holder(new Node()); }
function main(args: string[]): int {
    makeGarbage();
    print(Probe.objects());
    tick();
    print(Probe.objects());
    return 0;
}
""");
        Assert.That(output, Is.EqualTo(new[] { "2", "0" }), "the Holder and the Node it alone referenced are freed in one tick");
    }

    [Test]
    public void Tick_KeepsObjectsReachableFromLocalsAndFields()
    {
        var output = Run("""
function main(args: string[]): int {
    var keep = new Holder(new Node());
    var single = new Node();
    tick();
    print(Probe.objects());
    tick();
    print(Probe.objects());
    return 0;
}
""");
        Assert.That(output, Is.EqualTo(new[] { "3", "3" }));
    }

    [Test]
    public void Tick_FreesCycles_OnceNothingOutsideReachesThem()
    {
        var output = Run("""
function makeCycles(): void {
    var a = new Loop();
    own (a) { a.self = a; }
    var b = link();
}
function main(args: string[]): int {
    var held = link();
    makeCycles();
    print(Probe.objects());
    tick();
    print(Probe.objects());
    return 0;
}
""");
        Assert.That(output, Is.EqualTo(new[] { "5", "2" }), "the self-cycle and the unheld Pair cycle are freed; the held Pair cycle stays");
    }

    [Test]
    public void Delete_InvalidatesOnlyTheVariable_AndTheObjectIsFreedWhenTheLastReferenceGoes()
    {
        var output = Run("""
function dropBoth(): void {
    var a = new Node();
    var b = a;
    delete a;
}
function main(args: string[]): int {
    var x = new Node();
    var alias = x;
    delete x;
    tick();
    print(Probe.objects());
    print(invalid == x);
    print(invalid == alias);
    dropBoth();
    tick();
    print(Probe.objects());
    return 0;
}
""");
        Assert.That(output, Is.EqualTo(new[] { "1", "true", "false", "1" }));
    }

    [Test]
    public void ReclaimUnreachable_SkipsWhenTheHeapIsUnchanged()
    {
        var heap = new AloeHeap();
        var kept = heap.Allocate(new byte[8]);
        var dropped = heap.Allocate(new byte[8]);
        heap.SetRuntimeTemporaryRoots(new[] { kept });
        var gc = new AloeGarbageCollector(heap);

        Assert.That(gc.ReclaimUnreachable(), Is.EqualTo(1));
        Assert.That(heap.ContainsObject(kept), Is.True);
        Assert.That(heap.ContainsObject(dropped), Is.False);
        var groupsVersion = gc.ReferenceGraph.Update().GraphVersion;
        Assert.That(gc.ReclaimUnreachable(), Is.Zero);
        Assert.That(gc.ReferenceGraph.Update().GraphVersion, Is.EqualTo(groupsVersion));

        heap.SetRuntimeTemporaryRoots(Array.Empty<long>());
        Assert.That(gc.ReclaimUnreachable(), Is.EqualTo(1), "a changed root set is examined again");
        Assert.That(heap.ContainsObject(kept), Is.False);
    }
}
