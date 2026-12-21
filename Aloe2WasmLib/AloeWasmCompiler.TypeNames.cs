using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0097 item 3: the text print shows for references and structs. A non-empty type name is the static type;
/// with an empty one the name is element 0 of the object's record, without the "box:" of a box. A null reference is "null".
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private static void EmitTypeNameText(Stream s, Module module, int ip, Stack<EnumValueKind> stack, int scratchRecord)
    {
        var constant = module.Code[ip - 1].Operand0;
        if (module.Code[ip - 1].Opcode != EnumOpcode.PushConst || module.Constants[constant].Kind != EnumValueKind.String)
            throw new NotSupportedException("Direct WASM requires the type name constant of TypeNameText.");
        RequirePop(stack, EnumValueKind.String, "TypeNameText");
        if (stack.Count == 0) throw new InvalidOperationException("Stack underflow at TypeNameText.");
        var kind = stack.Pop();
        var name = module.Constants[constant].AsString;
        s.WriteByte(0x1A); // drop the name
        if (kind == EnumValueKind.Null)
        {
            s.WriteByte(0x1A);
            EmitShortString(s, "null");
        }
        else if (name.Length > 0)
        {
            s.WriteByte(0xD1); // ref.is_null
            EmitStringIf(s);
            EmitShortString(s, "null");
            s.WriteByte(0x05);
            EmitShortString(s, name);
            s.WriteByte(0x0B);
        }
        else
        {
            if (kind != EnumValueKind.Object) throw new NotSupportedException($"Direct WASM cannot print the runtime type name of {kind} values.");
            EmitLocal(s, 0x21, scratchRecord);
            EmitLocal(s, 0x20, scratchRecord); s.WriteByte(0xD1);
            EmitStringIf(s);
            EmitShortString(s, "null");
            s.WriteByte(0x05);
            var boxes = RequireExceptions(s).Boxes?.Kinds ?? Array.Empty<EnumValueKind>();
            foreach (var box in boxes)
            {
                EmitBoxTest(s, scratchRecord, BoxTypeName(box));
                EmitStringIf(s);
                EmitShortString(s, BoxTypeName(box)["box:".Length..]);
                s.WriteByte(0x05);
            }
            // A List, Set or Map stored in object prints its source type, as in the VM (element 0 is its runtime name).
            var collections = s_collections?.Select(c => c.Name).ToArray() ?? Array.Empty<string>();
            // Decision 0104: so does an array, whose record is named "array:" and its runtime name.
            collections = collections.Concat(RequireExceptions(s).Objects?.ArrayBoxNames ?? Array.Empty<string>()).ToArray();
            foreach (var collection in collections)
            {
                EmitClassNameTest(s, scratchRecord, new[] { collection });
                EmitStringIf(s);
                EmitShortString(s, SourceTypeName(collection.StartsWith("array:", StringComparison.Ordinal) ? collection[6..] : collection));
                s.WriteByte(0x05);
            }
            EmitLocal(s, 0x20, scratchRecord); EmitI32(s, 0); EmitGc(s, 0x0B, RecordType); EmitGc(s, 0x17, StringType);
            foreach (var _ in collections) s.WriteByte(0x0B);
            foreach (var _ in boxes) s.WriteByte(0x0B);
            s.WriteByte(0x0B);
        }
        stack.Push(EnumValueKind.String);
    }

    private static void EmitStringIf(Stream s)
    {
        s.WriteByte(0x04);
        WriteValueType(s, NullableReference(StringType));
    }

    /// <summary>A string made from its code units, so it needs no data segment.</summary>
    /// <summary>The source spelling of a collection runtime name, as the VM's SourceTypeName: "list:int[]" is int().</summary>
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
        if (name.StartsWith("class:", StringComparison.Ordinal))
        {
            var brackets = name.IndexOf('[');
            var suffix = brackets < 0 ? "" : name[brackets..];
            return name[6..(brackets < 0 ? name.Length : brackets)].Split('|')[0] + suffix;
        }
        foreach (var prefix in new[] { "box:", "enum:", "struct:" })
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return name[prefix.Length..];
        return name;
    }

    private static void EmitShortString(Stream s, string text)
    {
        foreach (var c in text) EmitI32(s, c);
        EmitGc(s, 0x08, StringType, text.Length); // array.new_fixed
    }
}
