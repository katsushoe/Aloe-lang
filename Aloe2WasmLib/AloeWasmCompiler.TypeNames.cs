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
            EmitLocal(s, 0x20, scratchRecord); EmitI32(s, 0); EmitGc(s, 0x0B, RecordType); EmitGc(s, 0x17, StringType);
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
    private static void EmitShortString(Stream s, string text)
    {
        foreach (var c in text) EmitI32(s, c);
        EmitGc(s, 0x08, StringType, text.Length); // array.new_fixed
    }
}
