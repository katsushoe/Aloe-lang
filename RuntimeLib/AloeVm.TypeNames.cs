using Aloe.CommonLib;

namespace Aloe.RuntimeLib;

/// <summary>Decision 0097 item 3: print shows the type name of references and structs.</summary>
public partial class AloeVm
{
    private void PushTypeNameText()
    {
        var name = Pop().AsString;
        var value = Pop();
        if (!value.IsObject)
        {
            Push(AloeValue.FromString(value.IsNull ? "null" : name.Length > 0 ? name : value.ToString()));
            return;
        }
        string? runtimeName = null;
        lock (Heap.SyncRoot)
        {
            if (Heap.ContainsObject(value.AsObjectId)) runtimeName = Heap.GetEntry(value.AsObjectId).TypeName;
        }
        Push(AloeValue.FromString(runtimeName == null ? "null" : name.Length > 0 ? name : SourceTypeName(runtimeName)));
    }

    /// <summary>The source spelling of a heap type name: "box:int" is int, "list:int[]" is int(), "enum:Color[]" is Color[].</summary>
    private static string SourceTypeName(string name)
    {
        if (name.StartsWith("nested:list:", StringComparison.Ordinal)) return SourceTypeName(name[12..]) + "()";
        if (name.StartsWith("nested:array:", StringComparison.Ordinal)) return SourceTypeName(name[13..]) + "[]";
        if (name.StartsWith("list:", StringComparison.Ordinal)) return SourceTypeName(name[5..])[..^2] + "()";
        if (name.StartsWith("set:", StringComparison.Ordinal)) return SourceTypeName(name[4..])[..^2] + "{}";
        if (name.StartsWith("map:", StringComparison.Ordinal))
        {
            var split = name.IndexOf("[]|", StringComparison.Ordinal);
            return "map<" + SourceTypeName(name[4..split]) + "/" + SourceTypeName(name[(split + 3)..])[..^2] + ">";
        }
        if (name.StartsWith("class:", StringComparison.Ordinal)) // the class, its subclasses, then the array suffix
        {
            var brackets = name.IndexOf('[');
            var suffix = brackets < 0 ? "" : name[brackets..];
            return name[6..(brackets < 0 ? name.Length : brackets)].Split('|')[0] + suffix;
        }
        foreach (var prefix in new[] { "box:", "enum:", "struct:" })
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return name[prefix.Length..];
        return name;
    }
}
