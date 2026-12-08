using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

// CR-2026-12-08: Lists, Sets, Maps and arrays larger than one heap Bank (128 slots) can be created, grown, read and written.
public sealed class LargeCollectionTests
{
    private static List<string> Run(string source, out AloeVm vm)
    {
        var settings = new AloeVmSettings();
        settings.Logging.FileEnabled = false;
        settings.Logging.ConsoleEnabled = false;
        vm = new AloeVm(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source))), settings);
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        return output;
    }

    private static List<string> Run(string source) => Run(source, out _);

    private static string Numbers(int count, Func<int, string> format) =>
        string.Join(", ", Enumerable.Range(0, count).Select(format));

    [Test]
    public void List_LiteralGrowthReadsAndWritesBeyondOneBank()
    {
        var output = Run($$"""
function main(args: string[]): int {
    let literal: int() = ({{Numbers(1200, i => i.ToString())}});
    let grown: int() = ();
    var i = 0;
    while (i < 1000) { grown.Add(i * 2); i = i + 1; }
    grown[999] = 7;
    literal[0] = 5;
    var sum = 0;
    foreach (value in grown) { sum = sum + value; }
    print(literal.Length);
    print(literal[1199] + literal[0]);
    print(grown.Length);
    print(grown[500]);
    print(sum);
    while (grown.Length > 100) { grown.RemoveAt(0); }
    print(grown.Length);
    print(grown[99]);
    return 0;
}
""");
        var sum = Enumerable.Range(0, 999).Sum(i => i * 2) + 7;
        Assert.That(output, Is.EqualTo(new[] { "1200", "1204", "1000", "1000", sum.ToString(), "100", "7" }));
    }

    [Test]
    public void Set_LiteralGrowthAndRemovalBeyondOneBank()
    {
        var output = Run($$"""
function main(args: string[]): int {
    let literal: int{} = {{{Numbers(1100, i => i.ToString())}}};
    let grown: int{} = {};
    var i = 0;
    while (i < 1000) { grown.Add(i); grown.Add(i); i = i + 1; }
    grown.Remove(10);
    print(literal.Count);
    print(literal.Contains(1099));
    print(grown.Count);
    print(grown.Contains(999));
    print(grown.Contains(10));
    return 0;
}
""");
        Assert.That(output, Is.EqualTo(new[] { "1100", "true", "999", "true", "false" }));
    }

    [Test]
    public void Map_LiteralGrowthReadsAndWritesBeyondOneBank()
    {
        var output = Run($$"""
function main(args: string[]): int {
    let literal: map<int/int> = [{{Numbers(1000, i => $"{i}: {i * 3}")}}];
    let grown: map<int/int> = [];
    var i = 0;
    while (i < 1000) { grown.Set(i, i + 1); i = i + 1; }
    grown.Set(700, 42);
    grown.Remove(3);
    print(literal.Count);
    print(literal[999]);
    print(grown.Count);
    print(grown[999]);
    print(grown[700]);
    print(grown.ContainsKey(3));
    return 0;
}
""");
        Assert.That(output, Is.EqualTo(new[] { "1000", "2997", "999", "1000", "42", "false" }));
    }

    [Test]
    public void Array_LiteralBeyondOneBankReadsAndWrites()
    {
        var output = Run($$"""
function main(args: string[]): int {
    let values: int[] = [{{Numbers(1024, i => i.ToString())}}];
    values[1023] = values[1023] + values[1];
    print(values.Length);
    print(values[1023]);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo(new[] { "1024", "1024" }));
    }

    [Test]
    public void Heap_SmallObjectsKeepOrdinaryBanksAndLargeObjectsGetTheirOwn()
    {
        var heap = new AloeHeap();
        var small = heap.Allocate(new byte[8], fieldCount: 128);
        var large = heap.Allocate(new byte[8], fieldCount: 129);
        var next = heap.Allocate(new byte[8], fieldCount: 1);

        var banks = heap.Banks.ToDictionary(x => x.BankId);
        Assert.That(banks[heap.GetEntry(small).BankId].SlotCapacity, Is.EqualTo(128));
        Assert.That(banks[heap.GetEntry(large).BankId].SlotCapacity, Is.EqualTo(256), "rounded up to a power of two");
        Assert.That(banks[heap.GetEntry(next).BankId].SlotCapacity, Is.EqualTo(128), "small objects never use a dedicated Bank");
        Assert.That(heap.Banks.Count(x => x.SlotCapacity == 128), Is.EqualTo(2));
    }

    [Test]
    public void Heap_LargeListGrowsInPlaceAndItsBankIsFreedWithIt()
    {
        var heap = new AloeHeap();
        var list = heap.Allocate(Array.Empty<byte>(), typeName: "list:int");
        var values = new List<AloeValue>();
        int? dedicatedBank = null;
        var bankChanges = 0;
        for (var i = 0; i < 1000; i++)
        {
            values.Add(AloeValue.FromInt(i));
            heap.ResizeCollection(list, values, volatileState: false);
            var bankId = heap.GetEntry(list).BankId;
            if (values.Count > 128 && dedicatedBank != bankId)
            {
                dedicatedBank = bankId;
                bankChanges++;
            }
        }
        Assert.That(bankChanges, Is.EqualTo(3), "dedicated Banks of 256, 512 and 1024 slots");
        Assert.That(heap.Banks.Count(x => x.SlotCapacity > 128), Is.EqualTo(1), "outgrown dedicated Banks are released");
        Assert.That(heap.GetField(list, 999).AsInt, Is.EqualTo(999));

        var gc = new AloeGarbageCollector(heap);
        Assert.That(gc.ReclaimUnreachable(), Is.EqualTo(1));
        Assert.That(heap.Banks.Count(x => x.SlotCapacity > 128), Is.Zero);
    }

    [Test]
    public void LargeCollections_AreFreedAtTick()
    {
        var output = Run("""
function fill(): void {
    let big: int() = ();
    var i = 0;
    while (i < 1000) { big.Add(i); i = i + 1; }
}
function main(args: string[]): int {
    fill();
    tick();
    let kept: int() = ();
    kept.Add(1);
    print(kept.Length);
    return 0;
}
""", out var vm);
        Assert.That(output, Is.EqualTo(new[] { "1" }));
        Assert.That(vm.Heap.Banks.Count(x => x.SlotCapacity > vm.Heap.BankSlotCapacity), Is.Zero);
    }
}
