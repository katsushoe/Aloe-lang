using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0091 (13c-2): List, Set and Map in direct WASM. A collection is a record shared by its aliases:
/// element 0 is the VM's runtime name ("list:int[]", "set:string[]", "map:string[]|int[]"), element 1 the items
/// (a record with spare capacity) and element 2 the count as an i31. Items hold boxed values like object fields; a Map
/// keeps keys and values interleaved in insertion order. Sets and Maps search linearly (decision 0091, item 2), so the
/// order is always the VM's. On the type stack each collection type is its own kind, numbered from CollectionKindBase.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private const int CollectionKindBase = 1000;
    private const int EqRef = 0x6D;

    private static readonly Failure ListRemoveAtIndex = new("IndexOutOfRangeException", "List.RemoveAt index must be within 0..Length-1.");
    private static readonly Failure MapKeyMissing = new("KeyNotFoundException", "Map key was not found.");
    private static readonly Failure CollectionInvalidReference = new("InvalidReferenceException", "Reference variable is invalid or does not identify a live heap object.");
    private static readonly Failure MapKeyIndex = new("VmException", "Map key index must be an int within 0..Count-1.");

    // Helpers, relative to ExceptionContext.Collections.
    private const int EqualsHelperC = 0, IndexOfHelper = 1, NewCollectionHelper = 2, EnsureHelper = 3, GetHelper = 4, SetAtHelper = 5,
        CountHelper = 6, ListAddHelper = 7, ListRemoveAtHelper = 8, RemoveSlotsHelper = 9, SetAddHelper = 10, SetRemoveHelper = 11,
        SetContainsHelper = 12, SetClearHelper = 13, SetUnionHelper = 14, SetIntersectHelper = 15, SetExceptHelper = 16,
        MapGetHelper = 17, MapSetHelper = 18, MapRemoveHelper = 19, MapContainsHelper = 20, MapKeyAtHelper = 21,
        SetFromBufferHelper = 22, MapFromBufferHelper = 23, BoxIntHelper = 24, RequireLiveCollectionHelper = 25;

    private static readonly int[] CollectionSyscalls =
    {
        (int)EnumSyscall.ListAdd, (int)EnumSyscall.ListRemoveAt, (int)EnumSyscall.SetAdd, (int)EnumSyscall.SetRemove,
        (int)EnumSyscall.SetContains, (int)EnumSyscall.SetClear, (int)EnumSyscall.SetUnionWith, (int)EnumSyscall.SetIntersectWith,
        (int)EnumSyscall.SetExceptWith, (int)EnumSyscall.MapCreate, (int)EnumSyscall.MapGet, (int)EnumSyscall.MapSet,
        (int)EnumSyscall.MapRemove, (int)EnumSyscall.MapContainsKey, (int)EnumSyscall.MapCount, (int)EnumSyscall.MapKeyAt
    };

    /// <summary>A collection type: its runtime name, its category ('l', 's' or 'm'), its element or key kind and its value kind.</summary>
    private sealed record CollectionInfo(string Name, char Category, EnumValueKind Element, EnumValueKind Value);

    /// <summary>The collection types of the module being compiled, by kind number; set only during Compile.</summary>
    [ThreadStatic] private static List<CollectionInfo>? s_collections;

    private static bool IsCollection(EnumValueKind kind)
        => (int)kind >= CollectionKindBase && s_collections != null && (int)kind - CollectionKindBase < s_collections.Count;

    private static CollectionInfo Collection(EnumValueKind kind)
        => IsCollection(kind) ? s_collections![(int)kind - CollectionKindBase]
            : throw new InvalidOperationException($"{kind} is not a collection type.");

    private static bool UsesCollections(Module module)
        => module.Functions.Any(f => f.LocalTypes.Any(IsCollection) || f.ReturnType is { } r && IsCollection(r)) ||
           module.Code.Any(i => i.Opcode == EnumOpcode.Syscall && CollectionSyscalls.Contains(i.Operand0)) ||
           Enumerable.Range(0, module.Code.Count).Any(ip => IsCollectionLiteral(module, ip)) ||
           CallsWithCollections(module);

    /// <summary>Whether the instruction at ip is the ArrayCreate of a List or Set literal.</summary>
    private static bool IsCollectionLiteral(Module module, int ip)
        => IsSyscall(module.Code[ip], EnumSyscall.ArrayCreate) && ip >= 2 && module.Code[ip - 2].Opcode == EnumOpcode.PushConst &&
           (uint)module.Code[ip - 2].Operand0 < (uint)module.Constants.Count &&
           module.Constants[module.Code[ip - 2].Operand0] is { Kind: EnumValueKind.String } name &&
           IsCollectionLiteralName(name.AsString);

    /// <summary>The kind of a collection runtime name, adding it to the module's collection types.</summary>
    private static EnumValueKind CollectionKind(string name)
    {
        var collections = s_collections ?? throw new InvalidOperationException("Collection types are known only during Compile.");
        var index = collections.FindIndex(c => c.Name == name);
        if (index >= 0) return (EnumValueKind)(CollectionKindBase + index);
        CollectionInfo info;
        if (name.StartsWith(NestedList, StringComparison.Ordinal))
            info = new(name, 'l', KindOfName(name[NestedList.Length..]), EnumValueKind.Unknown); // decision 0097 item 5
        else if (name.StartsWith("list:", StringComparison.Ordinal))
            info = new(name, 'l', ElementKindOfName(name[5..]), EnumValueKind.Unknown);
        else if (name.StartsWith("set:", StringComparison.Ordinal))
            info = new(name, 's', ElementKindOfName(name[4..]), EnumValueKind.Unknown);
        else if (name.StartsWith("map:", StringComparison.Ordinal) && SplitMapName(name) is var (key, value))
            info = new(name, 'm', ElementKindOfName(key), ElementKindOfName(value));
        else
            throw new NotSupportedException($"Direct WASM does not support collections of type '{name}'.");
        collections.Add(info);
        return (EnumValueKind)(CollectionKindBase + collections.Count - 1);
    }

    /// <summary>The key and value array names of "map:K|V"; class names may contain '|', so the first valid split wins (as in the VM).</summary>
    private static (string Key, string Value)? SplitMapName(string name)
    {
        for (var separator = name.IndexOf('|', 4); separator > 4; separator = name.IndexOf('|', separator + 1))
        {
            var key = name[4..separator];
            var value = name[(separator + 1)..];
            if (IsArrayName(key) && IsArrayName(value)) return (key, value);
        }
        return null;
    }

    private static bool IsArrayName(string name)
    {
        try { ArrayKind(name); return true; }
        catch (NotSupportedException) { return false; }
    }

    /// <summary>Replaces the List, Set and Map metadata kinds with the collection kinds their type names describe.</summary>
    private static Module WithCollectionKinds(Module module)
    {
        if (!module.Functions.Any(f => f.HasTypeNames)) return module;
        var functions = module.Functions.Select(f =>
        {
            if (!f.HasTypeNames) return f;
            var locals = f.LocalTypes.Select((kind, slot) => CollectionKindOf(kind, slot < f.LocalTypeNames.Count ? f.LocalTypeNames[slot] : null, f.Name)).ToArray();
            var result = f.ReturnType is { } kind ? CollectionKindOf(kind, f.ReturnTypeName, f.Name) : (EnumValueKind?)null;
            return new FunctionInfo(f.Name, f.EntryIp, locals.Take(f.ParameterCount).ToArray(), locals, result);
        }).ToArray();
        return new Module(module.Constants, module.Code, functions, module.EntryPointIndex, module.TaskTypes);
    }

    private static EnumValueKind CollectionKindOf(EnumValueKind kind, string? name, string function)
    {
        if (kind is not (EnumValueKind.List or EnumValueKind.Set or EnumValueKind.Map)) return kind;
        return CollectionKind(name ?? throw new NotSupportedException($"Function '{function}' has a {kind} without its type name."));
    }

    /// <summary>How Sets and Maps compare elements: 0 by reference (also i31 values), 1 boxed int, 2 boxed float, 3 string, 4 decimal.</summary>
    private static int EqualityKind(EnumValueKind kind) => kind switch
    {
        EnumValueKind.Int => 1,
        EnumValueKind.Float => 2,
        EnumValueKind.String => 3,
        EnumValueKind.Decimal => 4, // decision 0097 item 5
        _ => 0
    };

    /// <summary>Whether a function needs the collection scratch locals (literals and Map.Set).</summary>
    private static bool NeedsCollectionScratch(Module module, int start, int end)
        => Enumerable.Range(start, end - start).Any(ip =>
            IsSyscall(module.Code[ip], EnumSyscall.MapCreate) || IsSyscall(module.Code[ip], EnumSyscall.MapSet) ||
            IsCollectionLiteral(module, ip));

    /// <summary>The scratch locals: i64, f32, i32, string, the literal buffer record and an anyref.</summary>
    private static readonly int[] CollectionScratchTypes = { I64, 0x7D, I32, NullableReference(StringType), NullableReference(RecordType), AnyRef };

    private static int ScratchLocal(Stream s, EnumValueKind kind)
    {
        var first = (s as CodeStream)?.CollectionScratch ?? -1;
        if (first < 0) throw new InvalidOperationException("Collection code requires the collection scratch locals.");
        return first + kind switch
        {
            EnumValueKind.Int => 0,
            EnumValueKind.Float => 1,
            EnumValueKind.Bool or EnumValueKind.Byte or EnumValueKind.Char => 2,
            EnumValueKind.String => 3,
            _ => 5
        };
    }

    private static int BufferLocal(Stream s) => ((s as CodeStream)?.CollectionScratch ?? 0) + 4;

    private static void EmitCollectionHelper(Stream s, int helper) => EmitCallHelper(s, RequireExceptions(s).Collections + helper);

    /// <summary>Boxes the value on top of the stack as a collection element; ints must fit in 32 bits, as in VM arrays.</summary>
    private static void EmitElementBox(Stream s, EnumValueKind kind)
    {
        if (kind == EnumValueKind.Int) EmitCollectionHelper(s, BoxIntHelper);
        else if (IsArray(kind) || IsCollection(kind)) EmitLiveElement(s, inCollection: true); // decision 0097 item 5
        else EmitBox(s, kind);
    }

    /// <summary>List, Set and Map literals: PushConst name, PushConst count, Syscall ArrayCreate or MapCreate.</summary>
    private static bool TryEmitCollectionCreate(Stream s, Module module, int ip, int end, Stack<EnumValueKind> stack)
    {
        if (ip + 2 >= end || module.Code[ip + 1].Opcode != EnumOpcode.PushConst || module.Code[ip + 2].Opcode != EnumOpcode.Syscall ||
            module.Code[ip + 2].Operand0 is not ((int)EnumSyscall.ArrayCreate or (int)EnumSyscall.MapCreate))
            return false;
        var name = module.Constants[module.Code[ip].Operand0];
        var count = module.Constants[module.Code[ip + 1].Operand0];
        if (name.Kind != EnumValueKind.String || count.Kind != EnumValueKind.Int) return false;
        var isMap = module.Code[ip + 2].Operand0 == (int)EnumSyscall.MapCreate;
        if (!isMap && !IsCollectionLiteralName(name.AsString))
            return false;
        if (count.AsInt is < 0 or > MaxArrayLiteralLength)
            throw new NotSupportedException($"Direct WASM supports collection literals of at most {MaxArrayLiteralLength} elements.");
        var kind = CollectionKind(name.AsString);
        var info = Collection(kind);
        var n = (int)count.AsInt;
        var buffer = BufferLocal(s);
        EmitI32(s, isMap ? 2 * n : n);
        EmitGc(s, 0x07, RecordType); // array.new_default
        EmitLocal(s, 0x21, buffer);
        for (var i = n - 1; i >= 0; i--)
        {
            if (isMap)
            {
                StoreBufferSlot(s, stack, info.Value, buffer, 2 * i + 1);
                StoreBufferSlot(s, stack, info.Element, buffer, 2 * i);
            }
            else
                StoreBufferSlot(s, stack, info.Element, buffer, i);
        }
        EmitNewString(s, info.Name);
        EmitLocal(s, 0x20, buffer);
        switch (info.Category)
        {
            case 'l': EmitI32(s, n); EmitCollectionHelper(s, NewCollectionHelper); break;
            case 's': EmitI32(s, EqualityKind(info.Element)); EmitCollectionHelper(s, SetFromBufferHelper); break;
            default: EmitI32(s, EqualityKind(info.Element)); EmitCollectionHelper(s, MapFromBufferHelper); break;
        }
        stack.Push(kind);
        return true;
    }

    /// <summary>Pops one typed value from the WASM stack into a scratch local and stores it boxed in the buffer.</summary>
    private static void StoreBufferSlot(Stream s, Stack<EnumValueKind> stack, EnumValueKind kind, int buffer, int slot)
    {
        RequirePop(stack, kind, "collection literal");
        var scratch = ScratchLocal(s, kind);
        EmitLocal(s, 0x21, scratch);
        EmitLocal(s, 0x20, buffer);
        EmitI32(s, slot);
        EmitLocal(s, 0x20, scratch);
        EmitElementBox(s, kind);
        EmitGc(s, 0x0E, RecordType); // array.set
    }

    private static bool TryEmitCollectionSyscall(Stream s, EnumSyscall syscall, Stack<EnumValueKind> stack)
    {
        if (syscall is EnumSyscall.ReferenceRequireLive or EnumSyscall.ArrayLength or EnumSyscall.ArrayGet or EnumSyscall.ArraySet)
        {
            var depth = syscall switch { EnumSyscall.ArrayGet => 1, EnumSyscall.ArraySet => 2, _ => 0 };
            if (stack.Count <= depth || !IsCollection(stack.ElementAt(depth))) return false;
        }
        else if (!CollectionSyscalls.Contains((int)syscall))
            return false;

        switch (syscall)
        {
            case EnumSyscall.ReferenceRequireLive:
                EmitCollectionHelper(s, RequireLiveCollectionHelper); // the kind stays on the stack
                return true;
            case EnumSyscall.ArrayLength or EnumSyscall.MapCount:
                PopCollection(stack, syscall, syscall == EnumSyscall.MapCount ? 'm' : null);
                EmitCollectionHelper(s, CountHelper);
                stack.Push(EnumValueKind.Int);
                return true;
            case EnumSyscall.ArrayGet:
            {
                RequirePop(stack, EnumValueKind.Int, "ArrayGet index");
                var info = PopCollection(stack, syscall, null);
                if (info.Category == 'm') throw new NotSupportedException("ArrayGet does not apply to a Map.");
                EmitCollectionHelper(s, GetHelper);
                EmitUnbox(s, info.Element);
                stack.Push(info.Element);
                return true;
            }
            case EnumSyscall.ArraySet:
            {
                var value = PopElement(stack, "ArraySet");
                RequirePop(stack, EnumValueKind.Int, "ArraySet index");
                var info = PopCollection(stack, syscall, 'l');
                RequireElement(info.Element, value, "ArraySet");
                EmitElementBox(s, info.Element);
                EmitCollectionHelper(s, SetAtHelper);
                return true;
            }
            case EnumSyscall.ListAdd:
            {
                var value = PopElement(stack, "List.Add");
                var info = PopCollection(stack, syscall, 'l');
                RequireElement(info.Element, value, "List.Add");
                EmitElementBox(s, info.Element);
                EmitCollectionHelper(s, ListAddHelper);
                return true;
            }
            case EnumSyscall.ListRemoveAt:
                RequirePop(stack, EnumValueKind.Int, "List.RemoveAt index");
                PopCollection(stack, syscall, 'l');
                EmitCollectionHelper(s, ListRemoveAtHelper);
                return true;
            case EnumSyscall.SetAdd or EnumSyscall.SetRemove or EnumSyscall.SetContains:
            {
                var value = PopElement(stack, syscall.ToString());
                var info = PopCollection(stack, syscall, 's');
                RequireElement(info.Element, value, syscall.ToString());
                EmitElementBox(s, info.Element);
                EmitI32(s, EqualityKind(info.Element));
                EmitCollectionHelper(s, syscall switch
                {
                    EnumSyscall.SetAdd => SetAddHelper,
                    EnumSyscall.SetRemove => SetRemoveHelper,
                    _ => SetContainsHelper
                });
                if (syscall == EnumSyscall.SetContains) stack.Push(EnumValueKind.Bool);
                return true;
            }
            case EnumSyscall.SetClear:
                PopCollection(stack, syscall, 's');
                EmitCollectionHelper(s, SetClearHelper);
                return true;
            case EnumSyscall.SetUnionWith or EnumSyscall.SetIntersectWith or EnumSyscall.SetExceptWith:
            {
                var other = PopCollection(stack, syscall, 's');
                var info = PopCollection(stack, syscall, 's');
                if (other.Name != info.Name) throw new InvalidOperationException("Set operations require Sets with the same element type.");
                EmitI32(s, EqualityKind(info.Element));
                EmitCollectionHelper(s, syscall switch
                {
                    EnumSyscall.SetUnionWith => SetUnionHelper,
                    EnumSyscall.SetIntersectWith => SetIntersectHelper,
                    _ => SetExceptHelper
                });
                return true;
            }
            case EnumSyscall.MapGet or EnumSyscall.MapRemove or EnumSyscall.MapContainsKey:
            {
                var key = PopElement(stack, syscall.ToString());
                var info = PopCollection(stack, syscall, 'm');
                RequireElement(info.Element, key, syscall.ToString());
                EmitElementBox(s, info.Element);
                EmitI32(s, EqualityKind(info.Element));
                switch (syscall)
                {
                    case EnumSyscall.MapGet:
                        EmitCollectionHelper(s, MapGetHelper);
                        EmitUnbox(s, info.Value);
                        stack.Push(info.Value);
                        break;
                    case EnumSyscall.MapRemove:
                        EmitCollectionHelper(s, MapRemoveHelper);
                        break;
                    default:
                        EmitCollectionHelper(s, MapContainsHelper);
                        stack.Push(EnumValueKind.Bool);
                        break;
                }
                return true;
            }
            case EnumSyscall.MapSet:
            {
                var value = PopElement(stack, "Map.Set value");
                var key = PopElement(stack, "Map.Set key");
                var info = PopCollection(stack, syscall, 'm');
                RequireElement(info.Value, value, "Map.Set value");
                RequireElement(info.Element, key, "Map.Set key");
                var any = ScratchLocal(s, EnumValueKind.Object);
                EmitElementBox(s, info.Value);
                EmitLocal(s, 0x21, any);
                EmitElementBox(s, info.Element);
                EmitLocal(s, 0x20, any);
                EmitI32(s, EqualityKind(info.Element));
                EmitCollectionHelper(s, MapSetHelper);
                return true;
            }
            case EnumSyscall.MapKeyAt:
            {
                RequirePop(stack, EnumValueKind.Int, "Map key index");
                var info = PopCollection(stack, syscall, 'm');
                EmitCollectionHelper(s, MapKeyAtHelper);
                EmitUnbox(s, info.Element);
                stack.Push(info.Element);
                return true;
            }
            case EnumSyscall.MapCreate:
                throw new NotSupportedException("Direct WASM expects MapCreate after its descriptor and count constants.");
            default:
                return false;
        }
    }

    private static CollectionInfo PopCollection(Stack<EnumValueKind> stack, EnumSyscall syscall, char? category)
    {
        if (stack.Count == 0 || !IsCollection(stack.Peek())) throw new NotSupportedException($"{syscall} requires a List, Set or Map in direct WASM.");
        var info = Collection(stack.Pop());
        if (category is { } expected && info.Category != expected)
            throw new NotSupportedException($"{syscall} does not apply to '{info.Name}'.");
        return info;
    }

    private static EnumValueKind PopElement(Stack<EnumValueKind> stack, string op)
        => stack.Count == 0 ? throw new InvalidOperationException($"Stack underflow at {op}.") : stack.Pop();

    private static void RequireElement(EnumValueKind expected, EnumValueKind actual, string op)
    {
        if (actual == expected || actual == EnumValueKind.Null && IsReference(expected) ||
            actual == EnumValueKind.ObjectArray && expected == EnumValueKind.Object) return;
        throw new InvalidOperationException($"{op} expected {expected}, got {actual}.");
    }

    // ---- Helper bodies ----

    private static void Get(Stream s, int local) => EmitLocal(s, 0x20, local);
    private static void Put(Stream s, int local) => EmitLocal(s, 0x21, local);

    /// <summary>The items record of the collection in the local.</summary>
    private static void Items(Stream s, int collection)
    {
        Get(s, collection); EmitI32(s, 1); EmitGc(s, 0x0B, RecordType); EmitGc(s, 0x17, RecordType); // array.get, ref.cast null
    }

    /// <summary>The count (i32) of the collection in the local.</summary>
    private static void Count(Stream s, int collection)
    {
        Get(s, collection); EmitI32(s, 2); EmitGc(s, 0x0B, RecordType);
        EmitGc(s, 0x16, I31); EmitGc(s, 0x1D); // ref.cast i31, i31.get_s
    }

    private static void StoreCount(Stream s, int collection, Action<Stream> value)
    {
        Get(s, collection); EmitI32(s, 2); value(s); EmitGc(s, 0x1C); EmitGc(s, 0x0E, RecordType); // ref.i31, array.set
    }

    /// <summary>Fails unless 0 &lt;= index (an i64 local) &lt; count of the collection.</summary>
    private static void EmitIndexGuard(Stream s, int collection, int index, Failure failure)
    {
        Get(s, index); s.WriteByte(0x42); WriteS64(s, 0); s.WriteByte(0x53); // i64.lt_s
        Get(s, index); Count(s, collection); s.WriteByte(0xAC); s.WriteByte(0x59); // i64.extend_i32_s, i64.ge_s
        s.WriteByte(0x72); // i32.or
        s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, failure); s.WriteByte(0x0B);
    }

    private static void Locals(Stream s, params int[] types)
    {
        WriteU32(s, (uint)types.Length);
        foreach (var type in types) { WriteU32(s, 1); WriteValueType(s, type); }
    }

    /// <summary>Calls IndexOf over the collection's items: (items, count, step, value local, kind local).</summary>
    private static void EmitIndexOf(Stream s, int collection, int step, int value, int kind)
    {
        Items(s, collection); Count(s, collection); EmitI32(s, step); Get(s, value); Get(s, kind);
        EmitCollectionHelper(s, IndexOfHelper);
    }

    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateCollectionHelpers(ExceptionContext context, int firstHelper)
    {
        context.Collections = firstHelper;
        var record = NullableReference(RecordType);
        var text = NullableReference(StringType);
        return new (int[], int?, Action<Stream>)[]
        {
            (new[] { AnyRef, AnyRef, I32 }, I32, s => // EqualsHelperC: a, b, equality kind
            {
                s.WriteByte(0);
                if (s_collections!.Any(c => c.Element == EnumValueKind.Decimal)) // decision 0097 item 5: 1.5 equals 1.50, as in the VM
                {
                    Get(s, 2); EmitI32(s, 4); s.WriteByte(0x46); s.Write(new byte[] { 0x04, 0x40 });
                    Get(s, 0); EmitGc(s, 0x16, DecimalType); Get(s, 1); EmitGc(s, 0x16, DecimalType);
                    EmitDecimalHelper(s, DecCmp); s.WriteByte(0x45); s.WriteByte(0x0F); // i32.eqz, return
                    s.WriteByte(0x0B);
                }
                Get(s, 2); EmitI32(s, 3); s.WriteByte(0x46); s.Write(new byte[] { 0x04, I32 });
                Get(s, 0); EmitGc(s, 0x17, StringType); Get(s, 1); EmitGc(s, 0x17, StringType);
                EmitHelperCall(s, RequireExceptions(s).FirstHelper, EqualHelper);
                s.WriteByte(0x05);
                Get(s, 2); EmitI32(s, 1); s.WriteByte(0x46); s.Write(new byte[] { 0x04, I32 });
                Get(s, 0); EmitGc(s, 0x16, IntBoxType); EmitGc(s, 0x02, IntBoxType, 0);
                Get(s, 1); EmitGc(s, 0x16, IntBoxType); EmitGc(s, 0x02, IntBoxType, 0); s.WriteByte(0x51); // i64.eq
                s.WriteByte(0x05);
                Get(s, 2); EmitI32(s, 2); s.WriteByte(0x46); s.Write(new byte[] { 0x04, I32 });
                Get(s, 0); EmitGc(s, 0x16, FloatBoxType); EmitGc(s, 0x02, FloatBoxType, 0);
                Get(s, 1); EmitGc(s, 0x16, FloatBoxType); EmitGc(s, 0x02, FloatBoxType, 0); s.WriteByte(0x5B); // f32.eq
                s.WriteByte(0x05);
                if (context.Objects is { ArrayBox: >= 0 } objects) // decision 0104: an array in object is the array it wraps
                {
                    Get(s, 0); Get(s, 1); EmitHelperCall(s, context.FirstHelper + objects.FirstHelper, objects.ArrayBox + 1);
                }
                else
                {
                    Get(s, 0); EmitGc(s, 0x17, EqRef); Get(s, 1); EmitGc(s, 0x17, EqRef); s.WriteByte(0xD3); // ref.eq
                }
                s.WriteByte(0x0B); s.WriteByte(0x0B); s.WriteByte(0x0B);
            }),
            (new[] { record, I32, I32, AnyRef, I32 }, I32, s => // IndexOfHelper: items, count, step, value, kind -> index or -1
            {
                Locals(s, I32); // 5: i
                s.Write(new byte[] { 0x02, 0x40, 0x03, 0x40 });
                Get(s, 5); Get(s, 1); s.WriteByte(0x4E); s.Write(new byte[] { 0x0D, 0x01 }); // i32.ge_s, br_if 1
                Get(s, 0); Get(s, 5); Get(s, 2); s.WriteByte(0x6C); EmitGc(s, 0x0B, RecordType); // items[i * step]
                Get(s, 3); Get(s, 4); EmitCollectionHelper(s, EqualsHelperC);
                s.Write(new byte[] { 0x04, 0x40 }); Get(s, 5); s.WriteByte(0x0F); s.WriteByte(0x0B);
                Get(s, 5); EmitI32(s, 1); s.WriteByte(0x6A); Put(s, 5);
                s.Write(new byte[] { 0x0C, 0x00, 0x0B, 0x0B }); // br 0, end loop, end block
                EmitI32(s, -1);
            }),
            (new[] { text, record, I32 }, record, s => // NewCollectionHelper: name, items, count
            {
                s.WriteByte(0);
                Get(s, 0); Get(s, 1); Get(s, 2); EmitGc(s, 0x1C);
                EmitGc(s, 0x08, RecordType, 3); // array.new_fixed
            }),
            (new[] { record, I32 }, null, s => // EnsureHelper: collection, slots needed
            {
                Locals(s, record, I32); // 2: new items, 3: old length
                Items(s, 0); EmitGc(s, 0x0F); Put(s, 3); // array.len
                Get(s, 3); Get(s, 1); s.WriteByte(0x4E); s.Write(new byte[] { 0x04, 0x40, 0x0F, 0x0B }); // if old >= needed: return
                Get(s, 1); Get(s, 3); s.WriteByte(0x6A); EmitI32(s, 4); s.WriteByte(0x6A); // needed + old + 4 (at least doubles)
                EmitGc(s, 0x07, RecordType); Put(s, 2);
                Get(s, 2); EmitI32(s, 0); Items(s, 0); EmitI32(s, 0); Get(s, 3); EmitGc(s, 0x11, RecordType, RecordType); // array.copy
                Get(s, 0); EmitI32(s, 1); Get(s, 2); EmitGc(s, 0x0E, RecordType);
            }),
            (new[] { record, I64 }, AnyRef, s => // GetHelper: collection, index -> item
            {
                s.WriteByte(0);
                EmitIndexGuard(s, 0, 1, ArrayIndex);
                Items(s, 0); Get(s, 1); s.WriteByte(0xA7); EmitGc(s, 0x0B, RecordType);
            }),
            (new[] { record, I64, AnyRef }, null, s => // SetAtHelper: collection, index, item
            {
                s.WriteByte(0);
                EmitIndexGuard(s, 0, 1, ArrayIndex);
                Items(s, 0); Get(s, 1); s.WriteByte(0xA7); Get(s, 2); EmitGc(s, 0x0E, RecordType);
            }),
            (new[] { record }, I64, s => // CountHelper
            {
                s.WriteByte(0);
                Count(s, 0); s.WriteByte(0xAC); // i64.extend_i32_s
            }),
            (new[] { record, AnyRef }, null, s => // ListAddHelper: collection, item
            {
                Locals(s, I32); // 2: count
                Count(s, 0); Put(s, 2);
                Get(s, 0); Get(s, 2); EmitI32(s, 1); s.WriteByte(0x6A); EmitCollectionHelper(s, EnsureHelper);
                Items(s, 0); Get(s, 2); Get(s, 1); EmitGc(s, 0x0E, RecordType);
                StoreCount(s, 0, b => { Get(b, 2); EmitI32(b, 1); b.WriteByte(0x6A); });
            }),
            (new[] { record, I64 }, null, s => // ListRemoveAtHelper: collection, index
            {
                s.WriteByte(0);
                EmitIndexGuard(s, 0, 1, ListRemoveAtIndex);
                Get(s, 0); Get(s, 1); s.WriteByte(0xA7); EmitI32(s, 1); EmitCollectionHelper(s, RemoveSlotsHelper);
            }),
            (new[] { record, I32, I32 }, null, s => // RemoveSlotsHelper: collection, first slot, width; one element or pair fewer
            {
                Locals(s, record, I32); // 3: items, 4: used slots
                Items(s, 0); Put(s, 3);
                Count(s, 0); Get(s, 2); s.WriteByte(0x6C); Put(s, 4);
                Get(s, 3); Get(s, 1); Get(s, 3); Get(s, 1); Get(s, 2); s.WriteByte(0x6A); // dst, first, src, first + width
                Get(s, 4); Get(s, 1); s.WriteByte(0x6B); Get(s, 2); s.WriteByte(0x6B); // used - first - width
                EmitGc(s, 0x11, RecordType, RecordType); // array.copy
                Get(s, 3); Get(s, 4); Get(s, 2); s.WriteByte(0x6B); s.Write(new byte[] { 0xD0, AnyRef }); Get(s, 2);
                EmitGc(s, 0x10, RecordType); // array.fill: release the freed slots
                StoreCount(s, 0, b => { Count(b, 0); EmitI32(b, 1); b.WriteByte(0x6B); });
            }),
            (new[] { record, AnyRef, I32 }, null, s => // SetAddHelper: collection, value, kind
            {
                s.WriteByte(0);
                EmitIndexOf(s, 0, 1, 1, 2); EmitI32(s, 0); s.WriteByte(0x48); // i32.lt_s
                s.Write(new byte[] { 0x04, 0x40 }); Get(s, 0); Get(s, 1); EmitCollectionHelper(s, ListAddHelper); s.WriteByte(0x0B);
            }),
            (new[] { record, AnyRef, I32 }, null, s => // SetRemoveHelper
            {
                Locals(s, I32); // 3: index
                EmitIndexOf(s, 0, 1, 1, 2); EmitLocal(s, 0x22, 3); EmitI32(s, 0); s.WriteByte(0x4E);
                s.Write(new byte[] { 0x04, 0x40 }); Get(s, 0); Get(s, 3); EmitI32(s, 1); EmitCollectionHelper(s, RemoveSlotsHelper); s.WriteByte(0x0B);
            }),
            (new[] { record, AnyRef, I32 }, I32, s => // SetContainsHelper
            {
                s.WriteByte(0);
                EmitIndexOf(s, 0, 1, 1, 2); EmitI32(s, 0); s.WriteByte(0x4E);
            }),
            (new[] { record }, null, s => // SetClearHelper
            {
                s.WriteByte(0);
                Get(s, 0); EmitI32(s, 1); EmitI32(s, 4); EmitGc(s, 0x07, RecordType); EmitGc(s, 0x0E, RecordType);
                StoreCount(s, 0, b => EmitI32(b, 0));
            }),
            (new[] { record, record, I32 }, null, s => // SetUnionHelper: destination, source, kind
            {
                Locals(s, I32, I32); // 3: j, 4: source count
                Count(s, 1); Put(s, 4);
                s.Write(new byte[] { 0x02, 0x40, 0x03, 0x40 });
                Get(s, 3); Get(s, 4); s.WriteByte(0x4E); s.Write(new byte[] { 0x0D, 0x01 });
                Get(s, 0); Items(s, 1); Get(s, 3); EmitGc(s, 0x0B, RecordType); Get(s, 2); EmitCollectionHelper(s, SetAddHelper);
                Get(s, 3); EmitI32(s, 1); s.WriteByte(0x6A); Put(s, 3);
                s.Write(new byte[] { 0x0C, 0x00, 0x0B, 0x0B });
            }),
            (new[] { record, record, I32 }, null, s => EmitSetFilter(s, keepFound: true)), // SetIntersectHelper
            (new[] { record, record, I32 }, null, s => EmitSetFilter(s, keepFound: false)), // SetExceptHelper
            (new[] { record, AnyRef, I32 }, AnyRef, s => // MapGetHelper: map, key, kind -> value
            {
                Locals(s, I32); // 3: pair index
                EmitIndexOf(s, 0, 2, 1, 2); EmitLocal(s, 0x22, 3); EmitI32(s, 0); s.WriteByte(0x48);
                s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, MapKeyMissing); s.WriteByte(0x0B);
                Items(s, 0); Get(s, 3); EmitI32(s, 2); s.WriteByte(0x6C); EmitI32(s, 1); s.WriteByte(0x6A); EmitGc(s, 0x0B, RecordType);
            }),
            (new[] { record, AnyRef, AnyRef, I32 }, null, s => // MapSetHelper: map, key, value, kind
            {
                Locals(s, I32, I32); // 4: pair index, 5: count
                Items(s, 0); Count(s, 0); EmitI32(s, 2); Get(s, 1); Get(s, 3); EmitCollectionHelper(s, IndexOfHelper);
                EmitLocal(s, 0x22, 4); EmitI32(s, 0); s.WriteByte(0x4E);
                s.Write(new byte[] { 0x04, 0x40 });
                Items(s, 0); Get(s, 4); EmitI32(s, 2); s.WriteByte(0x6C); EmitI32(s, 1); s.WriteByte(0x6A); Get(s, 2); EmitGc(s, 0x0E, RecordType);
                s.WriteByte(0x0F); s.WriteByte(0x0B);
                Count(s, 0); Put(s, 5);
                Get(s, 0); Get(s, 5); EmitI32(s, 2); s.WriteByte(0x6C); EmitI32(s, 2); s.WriteByte(0x6A); EmitCollectionHelper(s, EnsureHelper);
                Items(s, 0); Get(s, 5); EmitI32(s, 2); s.WriteByte(0x6C); Get(s, 1); EmitGc(s, 0x0E, RecordType);
                Items(s, 0); Get(s, 5); EmitI32(s, 2); s.WriteByte(0x6C); EmitI32(s, 1); s.WriteByte(0x6A); Get(s, 2); EmitGc(s, 0x0E, RecordType);
                StoreCount(s, 0, b => { Get(b, 5); EmitI32(b, 1); b.WriteByte(0x6A); });
            }),
            (new[] { record, AnyRef, I32 }, null, s => // MapRemoveHelper
            {
                Locals(s, I32); // 3: pair index
                EmitIndexOf(s, 0, 2, 1, 2); EmitLocal(s, 0x22, 3); EmitI32(s, 0); s.WriteByte(0x4E);
                s.Write(new byte[] { 0x04, 0x40 });
                Get(s, 0); Get(s, 3); EmitI32(s, 2); s.WriteByte(0x6C); EmitI32(s, 2); EmitCollectionHelper(s, RemoveSlotsHelper);
                s.WriteByte(0x0B);
            }),
            (new[] { record, AnyRef, I32 }, I32, s => // MapContainsHelper
            {
                s.WriteByte(0);
                EmitIndexOf(s, 0, 2, 1, 2); EmitI32(s, 0); s.WriteByte(0x4E);
            }),
            (new[] { record, I64 }, AnyRef, s => // MapKeyAtHelper: map, index -> key
            {
                s.WriteByte(0);
                EmitIndexGuard(s, 0, 1, MapKeyIndex);
                Items(s, 0); Get(s, 1); s.WriteByte(0xA7); EmitI32(s, 2); s.WriteByte(0x6C); EmitGc(s, 0x0B, RecordType);
            }),
            (new[] { text, record, I32 }, record, s => // SetFromBufferHelper: name, buffer, kind -> a Set without duplicates
            {
                Locals(s, record, I32); // 3: set, 4: j
                Get(s, 0); Get(s, 1); EmitGc(s, 0x0F); EmitGc(s, 0x07, RecordType); EmitI32(s, 0);
                EmitCollectionHelper(s, NewCollectionHelper); Put(s, 3);
                s.Write(new byte[] { 0x02, 0x40, 0x03, 0x40 });
                Get(s, 4); Get(s, 1); EmitGc(s, 0x0F); s.WriteByte(0x4E); s.Write(new byte[] { 0x0D, 0x01 });
                Get(s, 3); Get(s, 1); Get(s, 4); EmitGc(s, 0x0B, RecordType); Get(s, 2); EmitCollectionHelper(s, SetAddHelper);
                Get(s, 4); EmitI32(s, 1); s.WriteByte(0x6A); Put(s, 4);
                s.Write(new byte[] { 0x0C, 0x00, 0x0B, 0x0B });
                Get(s, 3);
            }),
            (new[] { text, record, I32 }, record, s => // MapFromBufferHelper: name, key/value buffer, kind -> a Map (a later duplicate key replaces the value)
            {
                Locals(s, record, I32); // 3: map, 4: j (slot)
                Get(s, 0); Get(s, 1); EmitGc(s, 0x0F); EmitGc(s, 0x07, RecordType); EmitI32(s, 0);
                EmitCollectionHelper(s, NewCollectionHelper); Put(s, 3);
                s.Write(new byte[] { 0x02, 0x40, 0x03, 0x40 });
                Get(s, 4); Get(s, 1); EmitGc(s, 0x0F); s.WriteByte(0x4E); s.Write(new byte[] { 0x0D, 0x01 });
                Get(s, 3);
                Get(s, 1); Get(s, 4); EmitGc(s, 0x0B, RecordType);
                Get(s, 1); Get(s, 4); EmitI32(s, 1); s.WriteByte(0x6A); EmitGc(s, 0x0B, RecordType);
                Get(s, 2); EmitCollectionHelper(s, MapSetHelper);
                Get(s, 4); EmitI32(s, 2); s.WriteByte(0x6A); Put(s, 4);
                s.Write(new byte[] { 0x0C, 0x00, 0x0B, 0x0B });
                Get(s, 3);
            }),
            (new[] { I64 }, AnyRef, s => // BoxIntHelper: an int element must fit in 32 bits, as in VM arrays
            {
                s.WriteByte(0);
                EmitRangeGuard(s, 0, int.MinValue, int.MaxValue, ArrayElement);
                Get(s, 0); EmitGc(s, 0x00, IntBoxType); // struct.new
            }),
            (new[] { record }, record, s => // RequireLiveCollectionHelper: an unassigned collection local fails as in the VM
            {
                s.WriteByte(0);
                Get(s, 0); s.WriteByte(0xD1); // ref.is_null
                s.Write(new byte[] { 0x04, 0x40 }); EmitFailure(s, CollectionInvalidReference); s.WriteByte(0x0B);
                Get(s, 0);
            })
        };
    }

    /// <summary>Intersect (keep values found in the source) or except (remove them), in the destination's order.</summary>
    private static void EmitSetFilter(Stream s, bool keepFound)
    {
        Locals(s, I32, AnyRef); // 3: i, 4: value
        s.Write(new byte[] { 0x02, 0x40, 0x03, 0x40 });
        Get(s, 3); Count(s, 0); s.WriteByte(0x4E); s.Write(new byte[] { 0x0D, 0x01 });
        Items(s, 0); Get(s, 3); EmitGc(s, 0x0B, RecordType); Put(s, 4);
        Items(s, 1); Count(s, 1); EmitI32(s, 1); Get(s, 4); Get(s, 2); EmitCollectionHelper(s, IndexOfHelper);
        EmitI32(s, 0); s.WriteByte(keepFound ? (byte)0x48 : (byte)0x4E); // not found (intersect) or found (except)
        s.Write(new byte[] { 0x04, 0x40 });
        Get(s, 0); Get(s, 3); EmitI32(s, 1); EmitCollectionHelper(s, RemoveSlotsHelper);
        s.WriteByte(0x05);
        Get(s, 3); EmitI32(s, 1); s.WriteByte(0x6A); Put(s, 3);
        s.WriteByte(0x0B);
        s.Write(new byte[] { 0x0C, 0x00, 0x0B, 0x0B });
    }
}
