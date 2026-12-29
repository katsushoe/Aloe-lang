using System.Diagnostics;
using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Finding room, freeing and tick() must not examine every object or Bank again for each object.</summary>
public sealed class HeapScalingTests
{
    // Far above the needed time (well under a second) and below the quadratic one.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void Allocate_AlwaysUsesTheFirstBankWithRoom(int seed)
    {
        var random = new Random(seed);
        var heap = new AloeHeap(bankSlotCapacity: 16);
        var gc = new AloeGarbageCollector(heap);
        var live = new List<long>();
        var lists = new List<long>();
        for (var step = 0; step < 6000; step++)
        {
            var action = random.Next(100);
            if (action < 50 || live.Count == 0)
            {
                var slots = random.Next(1, 20); // more than 16 slots: a dedicated Bank
                var expected = slots > 16 ? null : heap.Banks.FirstOrDefault(x => x.SlotCapacity == 16 && x.TryFindFreeRange(slots, out _));
                var known = heap.Banks.Select(x => x.BankId).ToHashSet();
                var isList = random.Next(4) == 0;
                var id = heap.Allocate(ReadOnlySpan<byte>.Empty, fieldCount: slots, typeName: isList ? "list:int" : null);
                (isList ? lists : live).Add(id);
                if (expected != null) Assert.That(heap.GetEntry(id).BankId, Is.EqualTo(expected.BankId), $"step {step}");
                else Assert.That(known, Does.Not.Contain(heap.GetEntry(id).BankId), $"step {step}");
            }
            else if (action < 88)
            {
                var index = random.Next(live.Count);
                heap.Sweep(live[index]);
                live.RemoveAt(index);
            }
            else if (action < 96 && lists.Count > 0)
            {
                heap.ResizeCollection(lists[random.Next(lists.Count)],
                    Enumerable.Repeat(AloeValue.FromInt(1), random.Next(1, 60)).ToArray());
            }
            else if (action < 98)
            {
                heap.FreeEmptyDedicatedBanks();
            }
            else
            {
                heap.SetRuntimeTemporaryRoots(live.Concat(lists));
                gc.RunTick(); // moves objects and frees Banks
            }
            Assert.That(heap.Banks.Select(x => x.BankId), Is.Ordered.Ascending);
        }
        foreach (var id in live.Concat(lists)) Assert.That(heap.GetBank(heap.GetEntry(id).BankId).BankId, Is.EqualTo(heap.GetEntry(id).BankId));
    }

    [Test]
    public void ManyObjects_AreCreatedAndFreedInReasonableTime()
    {
        var heap = new AloeHeap();
        var gc = new AloeGarbageCollector(heap);
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 100_000; i++) heap.Allocate(ReadOnlySpan<byte>.Empty, fieldCount: 10);
        Assert.That(watch.Elapsed, Is.LessThan(Limit));
        Assert.That(gc.ReclaimUnreachable(), Is.EqualTo(100_000));
        Assert.That(watch.Elapsed, Is.LessThan(Limit));
        Assert.That(heap.ObjectTable, Is.Empty);
    }

    [Test]
    public void ReferenceGraph_HandlesManyLiveObjectsInReasonableTime()
    {
        const int Count = 30_000;
        var heap = new AloeHeap();
        var owner = heap.Allocate(ReadOnlySpan<byte>.Empty, fieldCount: Count);
        for (var i = 0; i < Count; i++)
            heap.SetField(owner, i, AloeValue.FromObject(heap.Allocate(ReadOnlySpan<byte>.Empty, fieldCount: 1)));
        heap.SetRuntimeTemporaryRoots(new[] { owner });
        var gc = new AloeGarbageCollector(heap);
        var watch = Stopwatch.StartNew();
        Assert.That(gc.ReclaimUnreachable(), Is.Zero);
        gc.ReferenceGraph.Update(); // tick() examines the graph a second time
        Assert.That(watch.Elapsed, Is.LessThan(Limit));
        Assert.That(gc.ReferenceGraph.Groups, Has.Count.EqualTo(Count + 1));
    }

    [Test]
    public void PropertyGetter_DoesNotDependOnTheNumberOfObjects()
    {
        var module = new AloeCompiler().Compile("""
class Item { field v: int; construct() { this.v = 1; } public property V: int { get { return this.v; } } }
function main(args: string[]): int {
    let items: Item[] = new Item[30000];
    let i: int = 0;
    while (i < 30000) { items[i] = new Item(); i = i + 1; }
    let item: Item = items[0];
    let sum: int = 0;
    i = 0;
    while (i < 60000) { sum = sum + item.V; i = i + 1; }
    return sum;
}
""");
        var settings = new AloeVmSettings();
        settings.Logging.ConsoleEnabled = false;
        settings.Logging.FileEnabled = false;
        var vm = new AloeVm(module, settings);
        var watch = Stopwatch.StartNew();
        vm.RunFromEntryPoint();
        Assert.That(vm.Pop().AsInt, Is.EqualTo(60000));
        Assert.That(watch.Elapsed, Is.LessThan(Limit));
    }
}
