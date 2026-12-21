using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0104: strings, arrays of int, enum, float, bool, byte, char and string, and decimals at the exported function
/// boundary. Such functions are exported with their WasmGC reference types, which the host holds as opaque values. The
/// host makes and reads them with the accessors below (strings with those of decision 0086). An invalid (null)
/// reference argument traps, as the host passed something Aloe code cannot hold.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private const int ArrayRef = 0x6A; // (ref null array)

    private static readonly (EnumValueKind Kind, string Name)[] BoundaryArrays =
    {
        (EnumValueKind.IntArray, "int"), (EnumValueKind.FloatArray, "float"), (EnumValueKind.BoolArray, "bool"),
        (EnumValueKind.ByteArray, "byte"), (EnumValueKind.CharArray, "char"), (EnumValueKind.StringArray, "string")
    };

    /// <summary>Whether a value of the kind can cross the exported function boundary.</summary>
    private static bool IsBoundaryKind(EnumValueKind kind)
        => !IsReference(kind) || kind is EnumValueKind.String or EnumValueKind.Decimal || BoundaryArrays.Any(a => a.Kind == kind);

    /// <summary>Whether the host can call the function: every parameter and the result can cross the boundary.</summary>
    private static bool IsExportable(FunctionInfo function)
        => function.ParameterTypes.All(IsBoundaryKind) && (function.ReturnType is not { } result || IsBoundaryKind(result));

    /// <summary>The reference kinds in the signatures of the exported functions.</summary>
    private static HashSet<EnumValueKind> BoundaryKinds(Module module)
        => Enumerable.Range(0, module.Functions.Count).Where(i => !IsExtern(module, i) && IsExportable(module.Functions[i]))
            .SelectMany(i => module.Functions[i].ParameterTypes.Take(module.Functions[i].ParameterCount)
                .Concat(module.Functions[i].ReturnType is { } result ? new[] { result } : Array.Empty<EnumValueKind>()))
            .Where(IsReference).ToHashSet();

    /// <summary>The host accessors for the arrays and decimals at the boundary, with their export names.</summary>
    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateBoundaryHelpers(Module module, int firstHelper,
        out (string Name, int Helper)[] exports)
    {
        var kinds = BoundaryKinds(module);
        var helpers = new List<(int[], int?, Action<Stream>)>();
        var names = new List<(string, int)>();
        void Add(string name, int[] parameters, int? result, Action<Stream> body)
        {
            names.Add((name, firstHelper + helpers.Count));
            helpers.Add((parameters, result, s => { s.WriteByte(0); body(s); }));
        }
        if (kinds.Any(IsArray))
            Add("aloe_array_length", new[] { ArrayRef }, I32, s => { EmitLocal(s, 0x20, 0); EmitGc(s, 0x0F); }); // array.len
        foreach (var (kind, name) in BoundaryArrays)
        {
            if (!kinds.Contains(kind)) continue;
            var type = ArrayType(kind);
            var array = NullableReference(type);
            var element = ElementTypes[type];
            Add($"aloe_{name}_array_new", new[] { I32 }, array, s =>
            {
                if (kind == EnumValueKind.StringArray)
                {
                    EmitGc(s, 0x08, StringType, 0); // array.new_fixed: elements start as "", never null
                    EmitLocal(s, 0x20, 0); EmitGc(s, 0x06, type); // array.new
                }
                else
                {
                    EmitLocal(s, 0x20, 0); EmitGc(s, 0x07, type); // array.new_default: 0, 0.0, false, 0 or '\0'
                }
            });
            Add($"aloe_{name}_array_get", new[] { array, I32 }, element, s =>
            {
                EmitLocal(s, 0x20, 0); EmitLocal(s, 0x20, 1); EmitGc(s, 0x0B, type); // array.get
            });
            Add($"aloe_{name}_array_set", new[] { array, I32, element }, null, s =>
            {
                EmitLocal(s, 0x20, 0); EmitLocal(s, 0x20, 1); EmitLocal(s, 0x20, 2);
                switch (kind) // keep each element in its range, as Aloe code does
                {
                    case EnumValueKind.BoolArray: EmitI32(s, 0); s.WriteByte(0x47); break; // i32.ne
                    case EnumValueKind.ByteArray: EmitI32(s, 0xFF); s.WriteByte(0x71); break; // i32.and
                    case EnumValueKind.CharArray: EmitI32(s, 0xFFFF); s.WriteByte(0x71); break;
                }
                EmitGc(s, 0x0E, type); // array.set
            });
        }
        if (kinds.Contains(EnumValueKind.Decimal))
        {
            Add("aloe_decimal_new", new[] { I32, I32, I32, I32 }, NullableReference(DecimalType), s =>
            {
                // The flags of decimal.GetBits: a scale of at most 28 in bits 16-23, the sign in bit 31, nothing else.
                EmitLocal(s, 0x20, 3); EmitI32(s, 0x7F00FFFF); s.WriteByte(0x71);
                EmitLocal(s, 0x20, 3); EmitI32(s, 16); s.WriteByte(0x76); EmitI32(s, 0xFF); s.WriteByte(0x71); // i32.shr_u, i32.and
                EmitI32(s, 28); s.WriteByte(0x4B); s.WriteByte(0x72); // i32.gt_u, i32.or
                s.Write(new byte[] { 0x04, 0x40, 0x00, 0x0B }); // if: unreachable
                for (var part = 0; part < 4; part++) EmitLocal(s, 0x20, part);
                EmitGc(s, 0x00, DecimalType); // struct.new
            });
            Add("aloe_decimal_bits", new[] { NullableReference(DecimalType), I32 }, I32, s =>
            {
                for (var part = 0; part < 4; part++)
                {
                    EmitLocal(s, 0x20, 1); EmitI32(s, part); s.WriteByte(0x46); // i32.eq
                    s.Write(new byte[] { 0x04, 0x40 });
                    EmitLocal(s, 0x20, 0); EmitGc(s, 0x02, DecimalType, part); s.WriteByte(0x0F); // struct.get, return
                    s.WriteByte(0x0B);
                }
                s.WriteByte(0x00); // unreachable: parts are 0 (lo) to 3 (flags)
            });
        }
        exports = names.ToArray();
        return helpers.ToArray();
    }
}
