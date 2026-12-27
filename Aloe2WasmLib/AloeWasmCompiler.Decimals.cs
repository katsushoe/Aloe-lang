using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0091 (13c-3): decimal in direct WASM with the results of .NET's System.Decimal. A decimal is an immutable
/// struct (lo, mid, hi, flags) laid out like decimal.GetBits. Arithmetic works on big integers held in i64 arrays of
/// eight 32-bit limbs: the exact result is computed and then reduced the way .NET's DecCalc does (round half to even
/// with a sticky digit; division follows DecCalc.VarDecDiv step by step, including SearchScale and Unscale). The model
/// was checked bit for bit against System.Decimal before it was written here.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private const int DecimalType = ExceptionGcTypeCount; // follows the exception types, only in modules with decimals
    private const int Limbs = 8;

    private static readonly Failure DecimalOverflow = new("OverflowException", "Value was either too large or too small for a Decimal.");
    private static readonly Failure DecimalMultiplyUnderflow = new("OverflowException", "Decimal multiplication underflowed.");
    private static readonly Failure DecimalDivideUnderflow = new("OverflowException", "Decimal division underflowed.");
    private static readonly Failure DecimalFloatRange = new("OverflowException", "The float value is outside the decimal range.");
    private static readonly Failure DecimalFloatTooSmall = new("OverflowException", "The float value is too small for decimal and would round to zero.");

    // Helpers, relative to ExceptionContext.Decimals.
    private const int BnNew = 0, BnFromDec = 1, BnMulSmall = 2, BnDivSmall = 3, BnAdd = 4, BnSub = 5, BnCmp = 6, BnIsZero = 7,
        BnFits96 = 8, BnCopy = 9, BnMul = 10, BnDivMod = 11, BnShl1 = 12, BnScaleUp = 13, DecMake = 14, DecReduce = 15,
        BnAddSmall = 16, DecIsZero = 17, DecAdd = 18, DecNegate = 19, DecSub = 20, DecMul = 21, DecDiv = 22, DecSearchScale = 23,
        DecOvfl = 24, DecMod = 25, DecCmp = 26, DecFromInt = 27, DecToString = 28, DecTrunc = 29, DecToFloat = 30, DecFromFloat = 31,
        BnShl = 32, BnBitLength = 33;

    /// <summary>Decision 0096: set during Compile when the module prints a float (the text comes from FloatToString).</summary>
    [ThreadStatic] private static bool s_floatPrint;
    [ThreadStatic] private static bool s_floatPrintFound;

    private static bool UsesDecimals(Module module)
        => s_floatPrint || module.Functions.Any(f => f.LocalTypes.Contains(EnumValueKind.Decimal) || f.ReturnType == EnumValueKind.Decimal) ||
           module.Constants.Any(c => c.Kind == EnumValueKind.Decimal) ||
           // decision 0097 item 5: decimal elements of arrays, Lists, Sets and Maps
           s_collections?.Any(c => c.Element == EnumValueKind.Decimal || c.Value == EnumValueKind.Decimal) == true ||
           module.Code.Any(i => IsSyscall(i, EnumSyscall.ArrayGet) && i.Operand1 == (int)EnumValueKind.Decimal) ||
           module.Code.Any(i => IsSyscall(i, EnumSyscall.NumericToDecimal) || IsSyscall(i, EnumSyscall.DecimalParse)) ||
           // decision 0093 part 3: decimal values in pipeline stage schemas
           UsesPipes(module) && module.Constants.Any(c => c.Kind == EnumValueKind.String && c.AsString.Contains("\"decimal\"", StringComparison.Ordinal));

    private static bool IsDecimal(EnumValueKind kind) => kind == EnumValueKind.Decimal;

    private static void EmitDecimalHelper(Stream s, int helper) => EmitCallHelper(s, RequireExceptions(s).Decimals + helper);

    private static void WriteDecimalGcType(Stream s)
        => s.Write(new byte[] { 0x5F, 0x04, 0x7F, 0x00, 0x7F, 0x00, 0x7F, 0x00, 0x7F, 0x00 }); // (struct i32 i32 i32 i32), immutable

    private static void EmitDecimalConstant(Stream s, decimal value)
    {
        RequireExceptions(s);
        foreach (var bits in decimal.GetBits(value)) EmitI32(s, bits);
        EmitGc(s, 0x00, DecimalType); // struct.new
    }

    /// <summary>The decimal scratch local of the function being emitted.</summary>
    private static int DecimalScratch(Stream s)
        => (s as CodeStream)?.DecimalScratch is >= 0 and var local ? local : throw new InvalidOperationException("Decimal code requires the decimal scratch local.");

    /// <summary>Converts an int or byte operand on top of the stack to decimal.</summary>
    private static void EmitToDecimal(Stream s, EnumValueKind kind)
    {
        switch (kind)
        {
            case EnumValueKind.Decimal: return;
            case EnumValueKind.Byte or EnumValueKind.Char: s.WriteByte(0xAD); break; // i64.extend_i32_u
            case EnumValueKind.Int: break;
            default: throw new InvalidOperationException($"Decimal arithmetic does not accept {kind}.");
        }
        EmitDecimalHelper(s, DecFromInt);
    }

    /// <summary>Arithmetic and comparisons with a decimal operand; the other operand may be an int or byte (as in the VM).</summary>
    private static bool TryEmitDecimalBinary(Stream s, EnumOpcode opcode, Stack<EnumValueKind> stack)
    {
        if (stack.Count < 2 || !IsDecimal(stack.Peek()) && !IsDecimal(stack.ElementAt(1))) return false;
        var right = stack.Pop();
        var left = stack.Pop();
        if (!IsDecimal(left))
        {
            var scratch = DecimalScratch(s);
            EmitToDecimal(s, right);
            EmitLocal(s, 0x21, scratch);
            EmitToDecimal(s, left);
            EmitLocal(s, 0x20, scratch);
        }
        else EmitToDecimal(s, right);
        switch (opcode)
        {
            case EnumOpcode.Add: EmitDecimalHelper(s, DecAdd); stack.Push(EnumValueKind.Decimal); return true;
            case EnumOpcode.Sub: EmitDecimalHelper(s, DecSub); stack.Push(EnumValueKind.Decimal); return true;
            case EnumOpcode.Mul: EmitDecimalHelper(s, DecMul); stack.Push(EnumValueKind.Decimal); return true;
            case EnumOpcode.Div: EmitDecimalHelper(s, DecDiv); stack.Push(EnumValueKind.Decimal); return true;
            case EnumOpcode.Mod: EmitDecimalHelper(s, DecMod); stack.Push(EnumValueKind.Decimal); return true;
        }
        EmitDecimalHelper(s, DecCmp);
        EmitI32(s, 0);
        s.WriteByte(opcode switch
        {
            EnumOpcode.CmpEq => 0x46, EnumOpcode.CmpNe => 0x47, EnumOpcode.CmpLt => 0x48,
            EnumOpcode.CmpLe => 0x4C, EnumOpcode.CmpGt => 0x4A, EnumOpcode.CmpGe => 0x4E,
            _ => throw new NotSupportedException($"Direct WASM does not support {opcode} on decimal values.")
        });
        stack.Push(EnumValueKind.Bool);
        return true;
    }

    /// <summary>NumericTo* with a decimal source or a decimal target.</summary>
    private static bool TryEmitDecimalConversion(Stream s, Stack<EnumValueKind> stack, EnumSyscall target, int scratch)
    {
        if (stack.Count == 0) return false;
        var source = stack.Peek();
        if (target == EnumSyscall.NumericToDecimal)
        {
            stack.Pop();
            switch (source)
            {
                case EnumValueKind.Float: EmitDecimalHelper(s, DecFromFloat); break;
                case EnumValueKind.Int or EnumValueKind.Byte or EnumValueKind.Decimal: EmitToDecimal(s, source); break;
                default: throw new NotSupportedException($"NumericToDecimal does not accept a {source} operand in direct WASM.");
            }
            stack.Push(EnumValueKind.Decimal);
            return true;
        }
        if (!IsDecimal(source)) return false;
        stack.Pop();
        if (target == EnumSyscall.NumericToFloat)
        {
            EmitDecimalHelper(s, DecToFloat);
            stack.Push(EnumValueKind.Float);
            return true;
        }
        var (minimum, maximum, result) = target switch
        {
            EnumSyscall.NumericToInt => ((long)int.MinValue, (long)int.MaxValue, EnumValueKind.Int),
            EnumSyscall.NumericToByte => (0L, (long)byte.MaxValue, EnumValueKind.Byte),
            EnumSyscall.NumericToChar => (0L, (long)char.MaxValue, EnumValueKind.Char),
            _ => throw new NotSupportedException($"{target} does not accept a decimal operand in direct WASM.")
        };
        EmitDecimalHelper(s, DecTrunc); // truncated toward zero; huge values saturate outside every range
        EmitLocal(s, 0x22, scratch);
        EmitRangeGuard(s, scratch, minimum, maximum,
            new Failure("OverflowException", $"The value is outside the {result.ToString().ToLowerInvariant()} range."));
        if (result != EnumValueKind.Int) s.WriteByte(0xA7);
        stack.Push(result);
        return true;
    }

    // ---- Helper bodies ----

    private const byte I32Eqz = 0x45, I32Eq = 0x46, I32Ne = 0x47, I32LtS = 0x48, I32GtS = 0x4A, I32LeS = 0x4C, I32GeS = 0x4E,
        I64Eqz = 0x50, I64Eq = 0x51, I64Ne = 0x52, I64LtS = 0x53, I64LtU = 0x54, I64GtU = 0x56, I64LeU = 0x58, I64GeU = 0x5A,
        I32Add = 0x6A, I32Sub = 0x6B, I32Mul = 0x6C, I32And = 0x71, I32Or = 0x72, I32Xor = 0x73, I32Shl = 0x74, I32ShrS = 0x75, I32ShrU = 0x76,
        I64Add = 0x7C, I64Sub = 0x7D, I64Mul = 0x7E, I64DivU = 0x80, I64RemU = 0x82, I64And = 0x83, I64Or = 0x84, I64Shl = 0x86, I64ShrU = 0x88,
        I32WrapI64 = 0xA7, I64ExtendI32U = 0xAD, I64ExtendI32S = 0xAC;

    /// <summary>A small structured emitter for the decimal helpers.</summary>
    private sealed partial class Asm
    {
        private readonly Stream _s;
        public Asm(Stream s) => _s = s;
        public Asm Get(int local) { EmitLocal(_s, 0x20, local); return this; }
        public Asm Set(int local) { EmitLocal(_s, 0x21, local); return this; }
        public Asm Tee(int local) { EmitLocal(_s, 0x22, local); return this; }
        public Asm I32(int value) { EmitI32(_s, value); return this; }
        public Asm I64(long value) { _s.WriteByte(0x42); WriteS64(_s, value); return this; }
        public Asm Op(params byte[] opcodes) { _s.Write(opcodes); return this; }
        public Asm Call(int helper) { EmitDecimalHelper(_s, helper); return this; }
        public Asm Fail(Failure failure) { EmitFailure(_s, failure); return this; }
        public Asm Return() { _s.WriteByte(0x0F); return this; }
        public Asm Drop() { _s.WriteByte(0x1A); return this; }
        public Asm Br(int depth) { _s.WriteByte(0x0C); WriteU32(_s, (uint)depth); return this; }
        public Asm BrIf(int depth) { _s.WriteByte(0x0D); WriteU32(_s, (uint)depth); return this; }
        /// <summary>Limb i of the array in the local (as i64).</summary>
        public Asm Limb(int array, Action<Asm> index) { Get(array); index(this); EmitGc(_s, 0x0B, Int64ArrayType); return this; }
        public Asm SetLimb(int array, Action<Asm> index, Action<Asm> value) { Get(array); index(this); value(this); EmitGc(_s, 0x0E, Int64ArrayType); return this; }
        public Asm Field(int field) { EmitGc(_s, 0x02, DecimalType, field); return this; } // struct.get
        public Asm NewDecimal() { EmitGc(_s, 0x00, DecimalType); return this; }
        public Asm If(Action<Asm> then) { _s.Write(new byte[] { 0x04, 0x40 }); then(this); _s.WriteByte(0x0B); return this; }
        public Asm IfElse(Action<Asm> then, Action<Asm> otherwise)
        {
            _s.Write(new byte[] { 0x04, 0x40 }); then(this); _s.WriteByte(0x05); otherwise(this); _s.WriteByte(0x0B); return this;
        }
        public Asm IfValue(int type, Action<Asm> then, Action<Asm> otherwise)
        {
            _s.WriteByte(0x04); WriteValueType(_s, type); then(this); _s.WriteByte(0x05); otherwise(this); _s.WriteByte(0x0B); return this;
        }
        /// <summary>block { loop { body } }: inside the body, Br(1) leaves and Br(0) repeats.</summary>
        public Asm Loop(Action<Asm> body) { _s.Write(new byte[] { 0x02, 0x40, 0x03, 0x40 }); body(this); _s.Write(new byte[] { 0x0B, 0x0B }); return this; }
        /// <summary>for (i = from; i &lt; to; i++) with an i32 local; Br(1) inside the body breaks.</summary>
        public Asm For(int i, int from, Action<Asm> to, Action<Asm> body)
        {
            I32(from).Set(i);
            return Loop(a =>
            {
                a.Get(i); to(a); a.Op(I32GeS).BrIf(1);
                body(a);
                a.Get(i).I32(1).Op(I32Add).Set(i).Br(0);
            });
        }
        /// <summary>for (i = from; i &gt;= 0; i--).</summary>
        public Asm ForDown(int i, Action<Asm> from, Action<Asm> body)
        {
            from(this); Set(i);
            return Loop(a =>
            {
                a.Get(i).I32(0).Op(I32LtS).BrIf(1);
                body(a);
                a.Get(i).I32(1).Op(I32Sub).Set(i).Br(0);
            });
        }
    }

    private static void DecimalLocals(Stream s, params int[] types) => Locals(s, types);

    /// <summary>Pushes the scale (0..28) of the decimal in the local.</summary>
    private static void EmitScale(Asm a, int local) => a.Get(local).Field(3).I32(16).Op(I32ShrU).I32(0xFF).Op(I32And);

    /// <summary>Pushes 1 when the decimal in the local is negative (its sign bit, even for zero).</summary>
    private static void EmitSign(Asm a, int local) => a.Get(local).Field(3).I32(31).Op(I32ShrU);

    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateDecimalHelpers(ExceptionContext context, int firstHelper)
    {
        context.Decimals = firstHelper;
        var arr = NullableReference(Int64ArrayType);
        var dec = NullableReference(DecimalType);
        var text = NullableReference(StringType);
        const long Mask = 0xFFFFFFFFL;
        return new (int[], int?, Action<Stream>)[]
        {
            (Array.Empty<int>(), arr, s => // BnNew
            {
                s.WriteByte(0);
                EmitI32(s, Limbs); EmitGc(s, 0x07, Int64ArrayType);
            }),
            (new[] { dec }, arr, s => // BnFromDec
            {
                DecimalLocals(s, arr); // 1
                var a = new Asm(s);
                a.Call(BnNew).Set(1);
                for (var field = 0; field < 3; field++)
                    a.SetLimb(1, x => x.I32(field), x => x.Get(0).Field(field).Op(I64ExtendI32U));
                a.Get(1);
            }),
            (new[] { arr, I64 }, null, s => // BnMulSmall: a *= m (m < 2^31)
            {
                DecimalLocals(s, I32, I64, I64); // 2 i, 3 carry, 4 t
                new Asm(s).For(2, 0, x => x.I32(Limbs), a =>
                {
                    a.Limb(0, x => x.Get(2)).Get(1).Op(I64Mul).Get(3).Op(I64Add).Set(4);
                    a.SetLimb(0, x => x.Get(2), x => x.Get(4).I64(Mask).Op(I64And));
                    a.Get(4).I64(32).Op(I64ShrU).Set(3);
                });
            }),
            (new[] { arr, I64 }, I64, s => // BnDivSmall: a /= d, returns the remainder (d < 2^31)
            {
                DecimalLocals(s, I32, I64, I64); // 2 i, 3 rem, 4 t
                var a = new Asm(s);
                a.ForDown(2, x => x.I32(Limbs - 1), b =>
                {
                    b.Get(3).I64(32).Op(I64Shl).Limb(0, x => x.Get(2)).Op(I64Or).Set(4);
                    b.SetLimb(0, x => x.Get(2), x => x.Get(4).Get(1).Op(I64DivU));
                    b.Get(4).Get(1).Op(I64RemU).Set(3);
                });
                a.Get(3);
            }),
            (new[] { arr, arr }, null, s => // BnAdd: a += b
            {
                DecimalLocals(s, I32, I64, I64);
                new Asm(s).For(2, 0, x => x.I32(Limbs), a =>
                {
                    a.Limb(0, x => x.Get(2)).Limb(1, x => x.Get(2)).Op(I64Add).Get(3).Op(I64Add).Set(4);
                    a.SetLimb(0, x => x.Get(2), x => x.Get(4).I64(Mask).Op(I64And));
                    a.Get(4).I64(32).Op(I64ShrU).Set(3);
                });
            }),
            (new[] { arr, arr }, null, s => // BnSub: a -= b (a >= b)
            {
                DecimalLocals(s, I32, I64, I64); // 2 i, 3 borrow, 4 t
                new Asm(s).For(2, 0, x => x.I32(Limbs), a =>
                {
                    a.Limb(0, x => x.Get(2)).Limb(1, x => x.Get(2)).Op(I64Sub).Get(3).Op(I64Sub).Set(4);
                    a.SetLimb(0, x => x.Get(2), x => x.Get(4).I64(Mask).Op(I64And));
                    a.Get(4).I64(0).Op(I64LtS).Op(I64ExtendI32U).Set(3);
                });
            }),
            (new[] { arr, arr }, I32, s => // BnCmp: -1, 0 or 1
            {
                DecimalLocals(s, I32);
                var a = new Asm(s);
                a.ForDown(2, x => x.I32(Limbs - 1), b =>
                {
                    b.Limb(0, x => x.Get(2)).Limb(1, x => x.Get(2)).Op(I64Ne).If(c =>
                        c.Limb(0, x => x.Get(2)).Limb(1, x => x.Get(2)).Op(I64GtU).I32(2).Op(I32Mul).I32(1).Op(I32Sub).Return());
                });
                a.I32(0);
            }),
            (new[] { arr }, I32, s => // BnIsZero
            {
                s.WriteByte(0);
                var a = new Asm(s).I64(0);
                for (var i = 0; i < Limbs; i++) a.Limb(0, x => x.I32(i)).Op(I64Or);
                a.Op(I64Eqz);
            }),
            (new[] { arr }, I32, s => // BnFits96
            {
                s.WriteByte(0);
                var a = new Asm(s).I64(0);
                for (var i = 3; i < Limbs; i++) a.Limb(0, x => x.I32(i)).Op(I64Or);
                a.Op(I64Eqz);
            }),
            (new[] { arr }, arr, s => // BnCopy
            {
                DecimalLocals(s, arr);
                var a = new Asm(s).Call(BnNew).Tee(1).I32(0).Get(0).I32(0).I32(Limbs);
                EmitGc(s, 0x11, Int64ArrayType, Int64ArrayType); // array.copy
                a.Get(1);
            }),
            (new[] { arr, arr }, arr, s => // BnMul: a * b (truncated to 256 bits; decimal products need 192)
            {
                DecimalLocals(s, arr, I32, I32, I64, I64); // 2 r, 3 i, 4 j, 5 carry, 6 t
                var a = new Asm(s).Call(BnNew).Set(2);
                a.For(3, 0, x => x.I32(Limbs), b =>
                {
                    b.I64(0).Set(5);
                    b.For(4, 0, x => x.I32(Limbs).Get(3).Op(I32Sub), c =>
                    {
                        c.Limb(0, x => x.Get(3)).Limb(1, x => x.Get(4)).Op(I64Mul)
                            .Limb(2, x => x.Get(3).Get(4).Op(I32Add)).Op(I64Add).Get(5).Op(I64Add).Set(6);
                        c.SetLimb(2, x => x.Get(3).Get(4).Op(I32Add), x => x.Get(6).I64(Mask).Op(I64And));
                        c.Get(6).I64(32).Op(I64ShrU).Set(5);
                    });
                });
                a.Get(2);
            }),
            (new[] { arr, arr }, arr, s => // BnDivMod: returns a / b and leaves a % b in a (binary long division)
            {
                DecimalLocals(s, arr, arr, I32); // 2 q, 3 r, 4 bit
                var a = new Asm(s).Call(BnNew).Set(2).Call(BnNew).Set(3);
                a.ForDown(4, x => x.Get(0).Call(BnBitLength).I32(1).Op(I32Sub), b =>
                {
                    b.Get(3).Call(BnShl1);
                    b.SetLimb(3, x => x.I32(0), x => x.Limb(3, y => y.I32(0))
                        .Limb(0, y => y.Get(4).I32(5).Op(I32ShrU)).Get(4).I32(31).Op(I32And).Op(I64ExtendI32U).Op(I64ShrU).I64(1).Op(I64And)
                        .Op(I64Or));
                    b.Get(3).Get(1).Call(BnCmp).I32(0).Op(I32GeS).If(c =>
                    {
                        c.Get(3).Get(1).Call(BnSub);
                        c.SetLimb(2, x => x.Get(4).I32(5).Op(I32ShrU), x => x.Limb(2, y => y.Get(4).I32(5).Op(I32ShrU))
                            .I64(1).Get(4).I32(31).Op(I32And).Op(I64ExtendI32U).Op(I64Shl).Op(I64Or));
                    });
                });
                a.Get(0).I32(0).Get(3).I32(0).I32(Limbs);
                EmitGc(s, 0x11, Int64ArrayType, Int64ArrayType);
                a.Get(2);
            }),
            (new[] { arr }, null, s => // BnShl1
            {
                DecimalLocals(s, I32, I64, I64);
                new Asm(s).For(1, 0, x => x.I32(Limbs), a =>
                {
                    a.Limb(0, x => x.Get(1)).I64(1).Op(I64Shl).Get(2).Op(I64Or).Set(3);
                    a.SetLimb(0, x => x.Get(1), x => x.Get(3).I64(Mask).Op(I64And));
                    a.Get(3).I64(32).Op(I64ShrU).Set(2);
                });
            }),
            (new[] { arr, I32 }, null, s => // BnScaleUp: a *= 10^k
            {
                DecimalLocals(s, I64); // 2 m
                var a = new Asm(s);
                a.Loop(b => b.Get(1).I32(9).Op(I32LtS).BrIf(1).Get(0).I64(1_000_000_000).Call(BnMulSmall).Get(1).I32(9).Op(I32Sub).Set(1).Br(0));
                a.I64(1).Set(2);
                a.Loop(b => b.Get(1).I32(0).Op(I32LeS).BrIf(1).Get(2).I64(10).Op(I64Mul).Set(2).Get(1).I32(1).Op(I32Sub).Set(1).Br(0));
                a.Get(0).Get(2).Call(BnMulSmall);
            }),
            (new[] { arr, I32, I32 }, dec, s => // DecMake: limbs 0..2, scale and sign
            {
                s.WriteByte(0);
                var a = new Asm(s);
                for (var i = 0; i < 3; i++) a.Limb(0, x => x.I32(i)).Op(I32WrapI64);
                a.Get(1).I32(16).Op(I32Shl).Get(2).I32(31).Op(I32Shl).Op(I32Or).NewDecimal();
            }),
            (new[] { arr, I32, I32 }, dec, s => // DecReduce: .NET ScaleResult (scale <= 28 and 96 bits, round half to even)
            {
                DecimalLocals(s, I32, I64, I64); // 3 k, 4 last digit, 5 sticky
                var a = new Asm(s);
                a.Loop(outer =>
                {
                    outer.I32(0).Set(3).I64(0).Set(4).I64(0).Set(5);
                    outer.Loop(inner =>
                    {
                        inner.Get(1).Get(3).Op(I32Sub).I32(28).Op(I32GtS).Get(0).Call(BnFits96).Op(I32Eqz).Op(I32Or).Op(I32Eqz).BrIf(1);
                        inner.Get(3).Get(1).Op(I32Eq).If(x => x.Fail(DecimalOverflow));
                        inner.Get(5).Get(4).Op(I64Or).Set(5);
                        inner.Get(0).I64(10).Call(BnDivSmall).Set(4);
                        inner.Get(3).I32(1).Op(I32Add).Set(3).Br(0);
                    });
                    outer.Get(3).Op(I32Eqz).If(x => x.Get(0).Get(1).Get(2).Call(DecMake).Return());
                    outer.Get(4).I64(5).Op(I64GtU)
                        .Get(4).I64(5).Op(I64Eq).Get(5).I64(0).Op(I64Ne).Limb(0, x => x.I32(0)).I64(1).Op(I64And).Op(I32WrapI64).Op(I32Or).Op(I32And)
                        .Op(I32Or).If(x => x.Get(0).I64(1).Call(BnAddSmall));
                    outer.Get(1).Get(3).Op(I32Sub).Set(1);
                    outer.Get(0).Call(BnFits96).If(x => x.Get(0).Get(1).Get(2).Call(DecMake).Return());
                    outer.Br(0); // the rounding carried past 96 bits: divide by 10 again
                });
                a.Op(0x00); // unreachable
            }),
            (new[] { arr, I64 }, null, s => // BnAddSmall
            {
                DecimalLocals(s, I32, I64);
                new Asm(s).For(2, 0, x => x.I32(Limbs), a =>
                {
                    a.Limb(0, x => x.Get(2)).Get(1).Op(I64Add).Set(3);
                    a.SetLimb(0, x => x.Get(2), x => x.Get(3).I64(Mask).Op(I64And));
                    a.Get(3).I64(32).Op(I64ShrU).Set(1);
                });
            }),
            (new[] { dec }, I32, s => // DecIsZero
            {
                s.WriteByte(0);
                new Asm(s).Get(0).Field(0).Get(0).Field(1).Op(I32Or).Get(0).Field(2).Op(I32Or).Op(I32Eqz);
            }),
            (new[] { dec, dec }, dec, s => EmitDecimalAdd(new Asm(s), s, arr)), // DecAdd
            (new[] { dec }, dec, s => // DecNegate
            {
                s.WriteByte(0);
                new Asm(s).Get(0).Field(0).Get(0).Field(1).Get(0).Field(2).Get(0).Field(3).I32(int.MinValue).Op(I32Xor).NewDecimal();
            }),
            (new[] { dec, dec }, dec, s => // DecSub
            {
                s.WriteByte(0);
                new Asm(s).Get(0).Get(1).Call(DecNegate).Call(DecAdd);
            }),
            (new[] { dec, dec }, dec, s => EmitDecimalMul(new Asm(s), s, arr, dec)), // DecMul
            (new[] { dec, dec }, dec, s => EmitDecimalDiv(new Asm(s), s, arr, dec)), // DecDiv
            (new[] { arr, I32 }, I32, s => EmitSearchScale(new Asm(s), s)), // DecSearchScale
            (new[] { I32, I32 }, I64, s => // DecOvfl: entry p (0..7) of .NET's PowerOvfl table, field 0 Hi or 1 MidLo
            {
                s.WriteByte(0);
                var table = new (long Hi, long MidLo)[]
                {
                    (429496729, (2576980377L << 32) | 2576980377L), (42949672, (4123168604L << 32) | 687194767L),
                    (4294967, (1271310319L << 32) | 2645699854L), (429496, (3133608139L << 32) | 694066715L),
                    (42949, (2890341191L << 32) | 2216890319L), (4294, (4154504685L << 32) | 2369172679L),
                    (429, (2133437386L << 32) | 4102387834L), (42, (4078814305L << 32) | 410238783L)
                };
                var a = new Asm(s);
                for (var p = 0; p < table.Length; p++)
                {
                    var entry = table[p];
                    a.Get(0).I32(p).Op(I32Eq).If(x => x.Get(1).IfValue(I64, y => y.I64(entry.MidLo), y => y.I64(entry.Hi)).Return());
                }
                a.Op(0x00);
            }),
            (new[] { dec, dec }, dec, s => EmitDecimalMod(new Asm(s), s, arr)), // DecMod
            (new[] { dec, dec }, I32, s => EmitDecimalCmp(new Asm(s), s, arr)), // DecCmp
            (new[] { I64 }, dec, s => // DecFromInt
            {
                DecimalLocals(s, I32, I64); // 1 neg, 2 magnitude
                var a = new Asm(s);
                a.Get(0).I64(0).Op(I64LtS).Set(1);
                a.Get(1).IfValue(I64, x => x.I64(0).Get(0).Op(I64Sub), x => x.Get(0)).Set(2);
                a.Get(2).Op(I32WrapI64).Get(2).I64(32).Op(I64ShrU).Op(I32WrapI64).I32(0).Get(1).I32(31).Op(I32Shl).NewDecimal();
            }),
            (new[] { dec }, text, s => EmitDecimalToString(new Asm(s), s, arr, text)), // DecToString
            (new[] { dec }, I64, s => // DecTrunc: truncated toward zero; magnitudes of 2^62 and more saturate
            {
                DecimalLocals(s, arr, I64); // 1 n, 2 value
                var a = new Asm(s);
                a.Get(0).Call(BnFromDec).Set(1);
                a.Get(1); EmitScale(a, 0); a.Call(BnDropDigits).Drop();
                a.Limb(1, x => x.I32(2)).I64(0).Op(I64Ne)
                    .Limb(1, x => x.I32(1)).I64(0x3FFFFFFF).Op(I64GtU).Op(I32Or)
                    .IfValue(I64, x => x.I64(1L << 62), x => x.Limb(1, y => y.I32(1)).I64(32).Op(I64Shl).Limb(1, y => y.I32(0)).Op(I64Or)).Set(2);
                EmitSign(a, 0);
                a.IfValue(I64, x => x.I64(0).Get(2).Op(I64Sub), x => x.Get(2));
            }),
            (new[] { dec }, 0x7D, s => EmitDecimalToFloat(new Asm(s), s, arr)), // DecToFloat
            (new[] { 0x7D }, dec, s => EmitDecimalFromFloat(new Asm(s), s, arr, dec)), // DecFromFloat
            (new[] { arr, I32 }, null, s => // BnShl: a <<= k
            {
                DecimalLocals(s);
                new Asm(s).Loop(b => b.Get(1).I32(0).Op(I32LeS).BrIf(1).Get(0).Call(BnShl1).Get(1).I32(1).Op(I32Sub).Set(1).Br(0));
            }),
            (new[] { arr }, I32, s => // BnBitLength
            {
                DecimalLocals(s, I32); // 1 i
                var a = new Asm(s);
                a.ForDown(1, x => x.I32(Limbs - 1), b =>
                    b.Limb(0, x => x.Get(1)).I64(0).Op(I64Ne).If(c =>
                        c.Get(1).I32(32).Op(I32Mul).I32(64).Op(I32Add).Limb(0, x => x.Get(1)).Op(0x79).Op(I32WrapI64).Op(I32Sub).Return())); // i64.clz
                a.I32(0);
            }),
            (new[] { arr, I32 }, I32, s => // BnDropDigits: divides a by 10^scale, truncating
            {
                DecimalLocals(s);
                new Asm(s).Loop(b => b.Get(1).I32(0).Op(I32LeS).BrIf(1).Get(0).I64(10).Call(BnDivSmall).Drop().Get(1).I32(1).Op(I32Sub).Set(1).Br(0)).I32(0);
            }),
            (new[] { dec }, I32, s => // DecSign: the sign bit
            {
                s.WriteByte(0);
                EmitSign(new Asm(s), 0);
            }),
            (new[] { arr, I32, I32 }, I32, s => // DecOverflowUnscale(q, scale, sticky): .NET OverflowUnscale, returns the new scale
            {
                DecimalLocals(s, I64); // 3 remainder digit
                var a = new Asm(s);
                a.Get(1).I32(1).Op(I32Sub).Tee(1).I32(0).Op(I32LtS).If(x => x.Fail(DecimalOverflow));
                // the 96-bit quotient wrapped: its value is 2^96 plus the low 96 bits
                for (var i = 3; i < Limbs; i++) a.SetLimb(0, x => x.I32(i), x => x.I64(i == 3 ? 1 : 0));
                a.Get(0).I64(10).Call(BnDivSmall).Set(3);
                a.Get(3).I64(5).Op(I64GtU)
                    .Get(3).I64(5).Op(I64Eq).Get(2).Limb(0, x => x.I32(0)).I64(1).Op(I64And).Op(I32WrapI64).Op(I32Or).Op(I32And)
                    .Op(I32Or).If(x => x.Get(0).I64(1).Call(BnAddSmall));
                a.Get(1);
            }),
            (new[] { arr, arr, I32 }, 0x7D, s => EmitRatioToFloat(new Asm(s), s, arr)), // BnRatioToFloat(num, den, sign)
            (new[] { arr, arr, I32 }, I32, s => // BnCmpPow10(num, den, e): compares num with den * 10^e
            {
                DecimalLocals(s, arr, arr); // 3 N, 4 D
                var a = new Asm(s);
                a.Get(0).Call(BnCopy).Set(3).Get(1).Call(BnCopy).Set(4);
                a.Get(2).I32(0).Op(I32GeS).IfElse(x => x.Get(4).Get(2).Call(BnScaleUp), x => x.Get(3).I32(0).Get(2).Op(I32Sub).Call(BnScaleUp));
                a.Get(3).Get(4).Call(BnCmp);
            }),
            (new[] { 0x7D }, text, s => EmitFloatToString(new Asm(s), s, arr, text)), // FloatToString (decision 0096)
        };
    }

    private const int BnDropDigits = 34, DecSign = 35, DecOverflowUnscale = 36, BnRatioToFloat = 37, BnCmpPow10 = 38, FloatToString = 39;

    /// <summary>
    /// DecAdd(x, y): .NET DecAddSub. A zero mantissa with the smaller scale returns the other operand unchanged; an exact
    /// zero difference takes the sign of the smaller-scale operand (x when the scales are equal).
    /// </summary>
    private static void EmitDecimalAdd(Asm a, Stream s, int arr)
    {
        DecimalLocals(s, I32, I32, I32, arr, arr, I32, I32, I32); // 2 sx, 3 sy, 4 scale, 5 X, 6 Y, 7 cmp, 8 nx, 9 ny
        EmitScale(a, 0); a.Set(2); EmitScale(a, 1); a.Set(3);
        EmitSign(a, 0); a.Set(8); EmitSign(a, 1); a.Set(9);
        a.Get(2).Get(3).Op(I32LtS).If(x => x.Get(0).Call(DecIsZero).If(y => y.Get(1).Return()));
        a.Get(3).Get(2).Op(I32LtS).If(x => x.Get(1).Call(DecIsZero).If(y => y.Get(0).Return()));
        a.Get(2).Get(3).Get(2).Get(3).Op(I32GtS).Op(0x1B).Set(4); // select: max
        a.Get(0).Call(BnFromDec).Tee(5).Get(4).Get(2).Op(I32Sub).Call(BnScaleUp);
        a.Get(1).Call(BnFromDec).Tee(6).Get(4).Get(3).Op(I32Sub).Call(BnScaleUp);
        a.Get(8).Get(9).Op(I32Eq).If(x => x.Get(5).Get(6).Call(BnAdd).Get(5).Get(4).Get(8).Call(DecReduce).Return());
        a.Get(5).Get(6).Call(BnCmp).Set(7);
        a.Get(7).Op(I32Eqz).If(x => x.Get(5).Get(6).Call(BnSub).Get(5).Get(4)
            .Get(8).Get(9).Get(2).Get(3).Op(I32LeS).Op(0x1B).Call(DecMake).Return());
        a.Get(7).I32(0).Op(I32GtS).If(x => x.Get(5).Get(6).Call(BnSub).Get(5).Get(4).Get(8).Call(DecReduce).Return());
        a.Get(6).Get(5).Call(BnSub).Get(6).Get(4).Get(9).Call(DecReduce);
    }

    /// <summary>DecMul(x, y): .NET VarDecMul (its 32-bit by 32-bit path keeps a zero product's sign and scale) and the VM's underflow check.</summary>
    private static void EmitDecimalMul(Asm a, Stream s, int arr, int dec)
    {
        DecimalLocals(s, arr, I32, I32, dec); // 2 product, 3 scale, 4 sign, 5 result
        EmitScale(a, 0); EmitScale(a, 1); a.Op(I32Add).Set(3);
        EmitSign(a, 0); EmitSign(a, 1); a.Op(I32Xor).Set(4);
        a.Get(0).Call(BnFromDec).Get(1).Call(BnFromDec).Call(BnMul).Set(2);
        a.Get(0).Field(1).Get(0).Field(2).Op(I32Or).Get(1).Field(1).Op(I32Or).Get(1).Field(2).Op(I32Or).Op(I32Eqz).IfElse(
            small => small.Get(3).I32(28).Op(I32LeS).IfElse(
                x => x.Get(2).Get(3).Get(4).Call(DecMake).Set(5),
                x => x.Get(3).I32(28 + 19).Op(I32GtS).IfElse(
                    y => y.Call(BnNew).I32(0).I32(0).Call(DecMake).Set(5),
                    y => y.Get(2).Get(3).Get(4).Call(DecReduce).Set(5))),
            large => large.Get(2).Call(BnIsZero).IfElse(
                x => x.Get(2).I32(0).I32(0).Call(DecMake).Set(5),
                x => x.Get(2).Get(3).Get(4).Call(DecReduce).Set(5)));
        a.Get(5).Call(DecIsZero).Get(0).Call(DecIsZero).Op(I32Eqz).Op(I32And).Get(1).Call(DecIsZero).Op(I32Eqz).Op(I32And)
            .If(x => x.Fail(DecimalMultiplyUnderflow));
        a.Get(5);
    }

    /// <summary>DecDiv(x, y): .NET VarDecDiv step by step, then the VM's zero-divisor and underflow checks.</summary>
    private static void EmitDecimalDiv(Asm a, Stream s, int arr, int dec)
    {
        // 2 remainder, 3 divisor, 4 quotient, 5 scale, 6 unscale, 7 power, 8 digits, 9 doubled remainder, 10 result
        DecimalLocals(s, arr, arr, arr, I32, I32, I32, arr, arr, dec);
        a.Get(1).Call(DecIsZero).If(x => x.Fail(DivisionByZero));
        a.Get(0).Call(BnFromDec).Set(2).Get(1).Call(BnFromDec).Set(3);
        EmitScale(a, 0); EmitScale(a, 1); a.Op(I32Sub).Set(5);
        a.Get(2).Get(3).Call(BnDivMod).Set(4);
        a.Loop(step =>
        {
            step.Get(2).Call(BnIsZero).IfElse(
                exact => exact.Get(5).I32(0).Op(I32GeS).BrIf(2) // done: if, loop, block -> depth 2 leaves the loop
                    .I32(0).Get(5).Op(I32Sub).Tee(7).I32(9).Get(7).I32(9).Op(I32LtS).Op(0x1B).Set(7),
                inexact =>
                {
                    inexact.I32(1).Set(6);
                    inexact.Get(5).I32(28).Op(I32Eq).IfElse(x => x.I32(0).Set(7), x => x.Get(4).Get(5).Call(DecSearchScale).Set(7));
                    inexact.Get(7).Op(I32Eqz).If(round =>
                    {
                        round.Get(2).Call(BnCopy).Tee(9).I64(2).Call(BnMulSmall);
                        round.Get(9).Get(3).Call(BnCmp).Set(7);
                        round.Get(7).I32(0).Op(I32GtS)
                            .Get(7).Op(I32Eqz).Limb(4, x => x.I32(0)).I64(1).Op(I64And).Op(I32WrapI64).Op(I32And).Op(I32Or)
                            .If(up =>
                            {
                                up.Get(4).I64(1).Call(BnAddSmall);
                                up.Get(4).Call(BnFits96).Op(I32Eqz).If(o => EmitOverflowUnscale(o, 4, 5, sticky: x => x.I32(1)));
                            });
                        round.Br(3); // done: if, if, loop, block -> depth 3 leaves the loop
                    });
                });
            step.Get(5).Get(7).Op(I32Add).Set(5);
            step.Get(4).Get(7).Call(BnScaleUp);
            step.Get(4).Call(BnFits96).Op(I32Eqz).If(x => x.Fail(DecimalOverflow));
            step.Get(2).Get(7).Call(BnScaleUp);
            step.Get(2).Get(3).Call(BnDivMod).Set(8);
            step.Get(4).Get(8).Call(BnAdd);
            step.Get(4).Call(BnFits96).Op(I32Eqz).If(x =>
            {
                EmitOverflowUnscale(x, 4, 5, sticky: y => y.Get(2).Call(BnIsZero).Op(I32Eqz));
                x.Br(2); // leave the loop
            });
            step.Br(0);
        });
        a.Get(6).If(x => x.Loop(strip =>
        {
            strip.Get(5).I32(0).Op(I32LeS).BrIf(1);
            strip.Get(4).Call(BnCopy).I64(10).Call(BnDivSmall).I64(0).Op(I64Ne).BrIf(1);
            strip.Get(4).I64(10).Call(BnDivSmall).Drop().Get(5).I32(1).Op(I32Sub).Set(5).Br(0);
        }));
        EmitSign(a, 0); EmitSign(a, 1); a.Op(I32Xor).Set(6);
        a.Get(4).Get(5).Get(6).Call(DecMake).Set(10);
        a.Get(10).Call(DecIsZero).Get(0).Call(DecIsZero).Op(I32Eqz).Op(I32And).If(x => x.Fail(DecimalDivideUnderflow));
        a.Get(10);
    }

    /// <summary>Calls DecOverflowUnscale on the quotient local and stores the new scale.</summary>
    private static void EmitOverflowUnscale(Asm a, int quotient, int scale, Action<Asm> sticky)
    {
        a.Get(quotient).Get(scale); sticky(a); a.Call(DecOverflowUnscale).Set(scale);
    }

    /// <summary>DecSearchScale(q, scale): a port of .NET's SearchScale.</summary>
    private static void EmitSearchScale(Asm a, Stream s)
    {
        DecimalLocals(s, I64, I64, I32); // 2 resHi, 3 resMidLo, 4 cur
        a.Limb(0, x => x.I32(2)).Set(2);
        a.Limb(0, x => x.I32(1)).I64(32).Op(I64Shl).Limb(0, x => x.I32(0)).Op(I64Or).Set(3);
        a.I32(0).Set(4);
        // block "have": every exit with a known cur branches out of it
        s.Write(new byte[] { 0x02, 0x40 });
        a.Get(2).I64(429496729).Op(I64GtU).BrIf(0);
        a.Get(1).I32(28 - 9).Op(I32GtS).IfElse(
            x => x.I32(28).Get(1).Op(I32Sub).Set(4).Get(2).Get(4).I32(1).Op(I32Sub).I32(0).Call(DecOvfl).Op(I64LtU).BrIf(1),
            x => x.Get(2).I64(4).Op(I64LtU).Get(2).I64(4).Op(I64Eq).Get(3).I64(5441186219426131129).Op(I64LeU).Op(I32And).Op(I32Or)
                .If(y => y.I32(9).Return()));
        a.Get(2).I64(42949).Op(I64GtU).IfElse(
            x => x.Get(2).I64(4294967).Op(I64GtU).IfElse(
                y => y.I32(2).Set(4).Get(2).I64(42949672).Op(I64GtU).If(z => z.I32(1).Set(4)),
                y => y.I32(4).Set(4).Get(2).I64(429496).Op(I64GtU).If(z => z.I32(3).Set(4))),
            x => x.Get(2).I64(429).Op(I64GtU).IfElse(
                y => y.I32(6).Set(4).Get(2).I64(4294).Op(I64GtU).If(z => z.I32(5).Set(4)),
                y => y.I32(8).Set(4).Get(2).I64(42).Op(I64GtU).If(z => z.I32(7).Set(4))));
        a.Get(2).Get(4).I32(1).Op(I32Sub).I32(0).Call(DecOvfl).Op(I64Eq)
            .Get(3).Get(4).I32(1).Op(I32Sub).I32(1).Call(DecOvfl).Op(I64GtU).Op(I32And)
            .If(x => x.Get(4).I32(1).Op(I32Sub).Set(4));
        s.WriteByte(0x0B);
        a.Get(4).Get(1).Op(I32Add).I32(0).Op(I32LtS).If(x => x.Fail(DecimalOverflow));
        a.Get(4);
    }

    /// <summary>DecMod(x, y): .NET VarDecMod: the exact remainder at the larger scale with the dividend's sign.</summary>
    private static void EmitDecimalMod(Asm a, Stream s, int arr)
    {
        DecimalLocals(s, I32, I32, I32, arr, arr, I32); // 2 sx, 3 sy, 4 scale, 5 X, 6 Y, 7 cmp
        a.Get(1).Call(DecIsZero).If(x => x.Fail(ModuloByZero));
        a.Get(0).Call(DecIsZero).If(x => x.Get(0).Return());
        EmitScale(a, 0); a.Set(2); EmitScale(a, 1); a.Set(3);
        a.Get(2).Get(3).Get(2).Get(3).Op(I32GtS).Op(0x1B).Set(4);
        a.Get(0).Call(BnFromDec).Tee(5).Get(4).Get(2).Op(I32Sub).Call(BnScaleUp);
        a.Get(1).Call(BnFromDec).Tee(6).Get(4).Get(3).Op(I32Sub).Call(BnScaleUp);
        a.Get(5).Get(6).Call(BnCmp).Tee(7).I32(0).Op(I32LtS).If(x => x.Get(0).Return());
        a.Get(7).Op(I32Eqz).If(x => x.Call(BnNew).Get(4).Get(0).Call(DecSign).Call(DecMake).Return());
        a.Get(5).Get(6).Call(BnDivMod).Drop();
        a.Get(5).Get(4).Get(0).Call(DecSign).Call(DecMake);
    }


    /// <summary>DecCmp(x, y): -1, 0 or 1 by value (zeros are equal whatever their sign and scale).</summary>
    private static void EmitDecimalCmp(Asm a, Stream s, int arr)
    {
        DecimalLocals(s, I32, I32, I32, arr, arr); // 2 sign of x (-1/0/1), 3 sign of y, 4 scale, 5 X, 6 Y
        foreach (var (value, local) in new[] { (0, 2), (1, 3) })
        {
            a.Get(value).Call(DecIsZero).IfValue(I32, x => x.I32(0), x => { EmitSign(x, value); x.IfValue(I32, y => y.I32(-1), y => y.I32(1)); }).Set(local);
        }
        a.Get(2).Get(3).Op(I32Ne).If(x => x.Get(2).Get(3).Op(I32GtS).I32(2).Op(I32Mul).I32(1).Op(I32Sub).Return());
        a.Get(2).Op(I32Eqz).If(x => x.I32(0).Return());
        EmitScale(a, 0); EmitScale(a, 1); a.Op(I32GtS).IfValue(I32, x => EmitScale(x, 0), x => EmitScale(x, 1)).Set(4);
        a.Get(0).Call(BnFromDec).Tee(5).Get(4); EmitScale(a, 0); a.Op(I32Sub).Call(BnScaleUp);
        a.Get(1).Call(BnFromDec).Tee(6).Get(4); EmitScale(a, 1); a.Op(I32Sub).Call(BnScaleUp);
        a.Get(5).Get(6).Call(BnCmp).Get(2).Op(I32Mul);
    }

    /// <summary>DecToString(d): decimal.ToString(CultureInfo.InvariantCulture); a negative zero prints without a sign.</summary>
    private static void EmitDecimalToString(Asm a, Stream s, int arr, int text)
    {
        DecimalLocals(s, arr, I32, I32, I32, I32, text, I32, I32); // 1 n, 2 scale, 3 digits, 4 length, 5 sign, 6 text, 7 position, 8 k
        EmitScale(a, 0); a.Set(2);
        a.Get(0).Call(BnFromDec).Set(1);
        a.Loop(x => x.Get(1).Call(BnIsZero).BrIf(1).Get(1).I64(10).Call(BnDivSmall).Drop().Get(3).I32(1).Op(I32Add).Set(3).Br(0));
        a.Get(3).Get(2).I32(1).Op(I32Add).Get(3).Get(2).I32(1).Op(I32Add).Op(I32GtS).Op(0x1B).Set(3); // max(digits, scale + 1)
        a.Get(0).Call(DecIsZero).Op(I32Eqz); EmitSign(a, 0); a.Op(I32And).Set(5);
        a.Get(3).Get(2).I32(0).Op(I32GtS).Op(I32Add).Get(5).Op(I32Add).Set(4);
        a.Get(4); EmitGc(s, 0x07, StringType); a.Set(6);
        a.Get(0).Call(BnFromDec).Set(1);
        a.Get(4).I32(1).Op(I32Sub).Set(7);
        a.Get(5).If(x => { x.Get(6).I32(0).I32('-'); EmitGc(s, 0x0E, StringType); });
        a.For(8, 0, x => x.Get(3), x =>
        {
            x.Get(2).I32(0).Op(I32GtS).Get(8).Get(2).Op(I32Eq).Op(I32And).If(y =>
            {
                y.Get(6).Get(7).I32('.'); EmitGc(s, 0x0E, StringType);
                y.Get(7).I32(1).Op(I32Sub).Set(7);
            });
            x.Get(6).Get(7).Get(1).I64(10).Call(BnDivSmall).Op(I32WrapI64).I32('0').Op(I32Add); EmitGc(s, 0x0E, StringType);
            x.Get(7).I32(1).Op(I32Sub).Set(7);
        });
        a.Get(6);
    }

    /// <summary>num / den (both nonzero, at most the float range) rounded half to even, as float.Parse does with exact text;
    /// below the normal range the result is subnormal (decision 0096).</summary>
    private static void EmitRatioToFloat(Asm a, Stream s, int arr)
    {
        DecimalLocals(s, I32, arr, arr, arr, I64, I32); // 3 e, 4 N, 5 D, 6 Q, 7 q, 8 cmp
        a.Get(0).Call(BnBitLength).Get(1).Call(BnBitLength).Op(I32Sub).I32(24).Op(I32Sub).Set(3);
        a.Loop(x =>
        {
            x.Get(0).Call(BnCopy).Set(4).Get(1).Call(BnCopy).Set(5);
            x.Get(3).I32(0).Op(I32LtS).IfElse(y => y.Get(4).I32(0).Get(3).Op(I32Sub).Call(BnShl), y => y.Get(5).Get(3).Call(BnShl));
            x.Get(4).Get(5).Call(BnDivMod).Set(6);
            x.Limb(6, y => y.I32(1)).I64(32).Op(I64Shl).Limb(6, y => y.I32(0)).Op(I64Or).Set(7);
            x.Get(7).I64(1 << 24).Op(I64GeU).If(y => y.Get(3).I32(1).Op(I32Add).Set(3).Br(1));
            x.Get(7).I64(1 << 23).Op(I64LtU).If(y => y.Get(3).I32(1).Op(I32Sub).Set(3).Br(1));
        });
        a.Get(3).I32(-149).Op(I32LtS).If(x => // subnormal: q = num * 2^149 / den
        {
            x.I32(-149).Set(3);
            x.Get(0).Call(BnCopy).Set(4).Get(1).Call(BnCopy).Set(5);
            x.Get(4).I32(149).Call(BnShl);
            x.Get(4).Get(5).Call(BnDivMod).Set(6);
            x.Limb(6, y => y.I32(1)).I64(32).Op(I64Shl).Limb(6, y => y.I32(0)).Op(I64Or).Set(7);
        });
        a.Get(4).I64(2).Call(BnMulSmall);
        a.Get(4).Get(5).Call(BnCmp).Tee(8).I32(0).Op(I32GtS).Get(8).Op(I32Eqz).Get(7).Op(I32WrapI64).I32(1).Op(I32And).Op(I32And).Op(I32Or)
            .If(x => x.Get(7).I64(1).Op(I64Add).Set(7));
        a.Get(7).I64(1 << 24).Op(I64Eq).If(x => x.I64(1 << 23).Set(7).Get(3).I32(1).Op(I32Add).Set(3));
        a.Get(7).I64(1 << 23).Op(I64LtU).IfValue(I32,
            x => x.Get(2).I32(31).Op(I32Shl).Get(7).Op(I32WrapI64).Op(I32Or),
            x => x.Get(2).I32(31).Op(I32Shl).Get(3).I32(150).Op(I32Add).I32(23).Op(I32Shl).Op(I32Or)
                .Get(7).Op(I32WrapI64).I32(0x7FFFFF).Op(I32And).Op(I32Or))
            .Op(0xBE); // f32.reinterpret_i32
    }

    /// <summary>DecToFloat(d): float.Parse of the decimal's invariant text (a zero, even negative, gives +0).</summary>
    private static void EmitDecimalToFloat(Asm a, Stream s, int arr)
    {
        DecimalLocals(s, arr); // 1 den
        a.Get(0).Call(DecIsZero).If(x => { s.WriteByte(0x43); WriteF32(s, 0f); x.Return(); });
        a.Call(BnNew).Set(1).SetLimb(1, x => x.I32(0), x => x.I64(1));
        a.Get(1); EmitScale(a, 0); a.Call(BnScaleUp);
        a.Get(0).Call(BnFromDec).Get(1); EmitSign(a, 0); a.Call(BnRatioToFloat);
    }

    /// <summary>
    /// DecFromFloat(f): decimal.Parse(f.ToString("R")) as the VM does. The shortest round-trip digits are the first
    /// precision (1..9) whose correctly rounded value converts back to the same float; decimal.Parse then rounds to
    /// 28 decimal places half to even.
    /// </summary>
    private static void EmitDecimalFromFloat(Asm a, Stream s, int arr, int dec)
    {
        // 1 bits, 2 sign, 3 num, 4 den, 5 E, 6 p, 7 t, 8 N, 9 D, 10 Q, 11 digits, 12 cmp, 13 x, 14 exponent, 15 result
        DecimalLocals(s, I32, I32, arr, arr, I32, I32, I32, arr, arr, arr, I64, I32, I32, I32, dec);
        void F32(float value) { s.WriteByte(0x43); WriteF32(s, value); }
        a.Get(0).Get(0).Op(0x5C); // f32.ne: NaN
        a.Get(0).Op(0x8B); F32(7.9228162514264337593543950335e28f); a.Op(0x60).Op(I32Or) // f32.abs, f32.ge
            .If(x => x.Fail(DecimalFloatRange));
        a.Get(0).Op(0xBC).Set(1); // i32.reinterpret_f32
        a.Get(1).I32(31).Op(I32ShrU).Set(2);
        a.Get(0); F32(0f); a.Op(0x5B).If(x => x.I32(0).I32(0).I32(0).Get(2).I32(31).Op(I32Shl).NewDecimal().Return()); // f32.eq
        a.Get(0).Op(0x8B); F32(1e-30f); a.Op(0x5D).If(x => x.Fail(DecimalFloatTooSmall)); // f32.lt: far below 0.5E-28
        // |f| = m * 2^k with m = 1.fraction * 2^23
        a.Call(BnNew).Set(3).Call(BnNew).Set(4);
        a.SetLimb(3, x => x.I32(0), x => x.Get(1).I32(0x7FFFFF).Op(I32And).I32(0x800000).Op(I32Or).Op(I64ExtendI32U));
        a.SetLimb(4, x => x.I32(0), x => x.I64(1));
        a.Get(1).I32(23).Op(I32ShrU).I32(0xFF).Op(I32And).I32(150).Op(I32Sub).Set(14);
        a.Get(14).I32(0).Op(I32GeS).IfElse(x => x.Get(3).Get(14).Call(BnShl), x => x.Get(4).I32(0).Get(14).Op(I32Sub).Call(BnShl));
        // E with 10^E <= |f| < 10^(E+1)
        a.Get(14).I32(23).Op(I32Add).I32(77).Op(I32Mul).I32(8).Op(I32ShrS).Set(5);
        a.Loop(x => x.Get(3).Get(4).Get(5).Call(BnCmpPow10).I32(0).Op(I32GeS).BrIf(1).Get(5).I32(1).Op(I32Sub).Set(5).Br(0));
        a.Loop(x => x.Get(3).Get(4).Get(5).I32(1).Op(I32Add).Call(BnCmpPow10).I32(0).Op(I32LtS).BrIf(1).Get(5).I32(1).Op(I32Add).Set(5).Br(0));
        a.For(6, 1, x => x.I32(10), x =>
        {
            x.Get(6).I32(1).Op(I32Sub).Get(5).Op(I32Sub).Set(7);
            x.Get(3).Call(BnCopy).Set(8).Get(4).Call(BnCopy).Set(9);
            x.Get(7).I32(0).Op(I32GeS).IfElse(y => y.Get(8).Get(7).Call(BnScaleUp), y => y.Get(9).I32(0).Get(7).Op(I32Sub).Call(BnScaleUp));
            x.Get(8).Get(9).Call(BnDivMod).Set(10);
            x.Limb(10, y => y.I32(1)).I64(32).Op(I64Shl).Limb(10, y => y.I32(0)).Op(I64Or).Set(11);
            x.Get(8).I64(2).Call(BnMulSmall);
            x.Get(8).Get(9).Call(BnCmp).Tee(12).I32(0).Op(I32GtS).Get(12).Op(I32Eqz).Get(11).Op(I32WrapI64).I32(1).Op(I32And).Op(I32And).Op(I32Or)
                .If(y => y.Get(11).I64(1).Op(I64Add).Set(11));
            x.Get(5).Get(6).Op(I32Sub).I32(1).Op(I32Add).Set(13); // the candidate is digits * 10^x
            x.Call(BnNew).Set(8).Call(BnNew).Set(9);
            x.SetLimb(8, y => y.I32(0), y => y.Get(11).I64(0xFFFFFFFFL).Op(I64And)).SetLimb(8, y => y.I32(1), y => y.Get(11).I64(32).Op(I64ShrU));
            x.SetLimb(9, y => y.I32(0), y => y.I64(1));
            x.Get(13).I32(0).Op(I32GeS).IfElse(y => y.Get(8).Get(13).Call(BnScaleUp), y => y.Get(9).I32(0).Get(13).Op(I32Sub).Call(BnScaleUp));
            x.Get(8).Get(9).I32(0).Call(BnRatioToFloat).Get(0).Op(0x8B).Op(0x5B).BrIf(1); // f32.eq: the shortest digits round-trip
        });
        // the text has no trailing zeros, so decimal.Parse keeps the scale of the significant digits
        a.Loop(x => x.Get(11).I64(10).Op(I64RemU).I64(0).Op(I64Ne).BrIf(1).Get(11).I64(10).Op(I64DivU).Set(11).Get(13).I32(1).Op(I32Add).Set(13).Br(0));
        a.Call(BnNew).Set(8);
        a.SetLimb(8, y => y.I32(0), y => y.Get(11).I64(0xFFFFFFFFL).Op(I64And)).SetLimb(8, y => y.I32(1), y => y.Get(11).I64(32).Op(I64ShrU));
        a.Get(13).I32(0).Op(I32GeS).IfElse(
            x => x.Get(8).Get(13).Call(BnScaleUp).Get(8).I32(0).Get(2).Call(DecReduce).Set(15),
            x => x.Get(8).I32(0).Get(13).Op(I32Sub).Get(2).Call(DecReduce).Set(15));
        a.Get(15).Call(DecIsZero).If(x => x.Fail(DecimalFloatTooSmall));
        a.Get(15);
    }

    /// <summary>
    /// FloatToString(f) (decision 0096): float.ToString(CultureInfo.InvariantCulture) of .NET Core 3.0 and later. The digits
    /// are the shortest that convert back to f (as in DecFromFloat); with n digits and the value 0.d1..dn * 10^k, the text is
    /// d.ddddE+XX when k &gt; 9 or k &lt; -3 and a plain decimal otherwise. Zero keeps its sign ("-0"); NaN and the
    /// infinities print as .NET does. The rules were checked against .NET on 4.8 million floats.
    /// </summary>
    private static void EmitFloatToString(Asm a, Stream s, int arr, int text)
    {
        // 1 bits, 2 sign, 3 num, 4 den, 5 E, 6 p, 7 t, 8 N, 9 D, 10 Q, 11 digits, 12 cmp, 13 x, 14 exponent, 15 n, 16 point,
        // 17 scientific, 18 fraction digits, 19 streamed digits, 20 tail, 21 length, 22 text, 23 position, 24 i, 25 e, 26 rest
        DecimalLocals(s, I32, I32, arr, arr, I32, I32, I32, arr, arr, arr, I64, I32, I32, I32, I32, I32, I32, I32, I32, I32, I32, text,
            I32, I32, I32, I64);
        void Text(Asm x, string value)
        {
            x.I32(value.Length); EmitGc(s, 0x07, StringType); x.Set(22);
            for (var i = 0; i < value.Length; i++) { x.Get(22).I32(i).I32(value[i]); EmitGc(s, 0x0E, StringType); }
            x.Get(22).Return();
        }
        void Put(Asm x, Action<Asm> ch)
        {
            x.Get(22).Get(23); ch(x); EmitGc(s, 0x0E, StringType);
            x.Get(23).I32(1).Op(I32Sub).Set(23);
        }
        a.Get(0).Op(0xBC).Set(1); // i32.reinterpret_f32
        a.Get(1).I32(31).Op(I32ShrU).Set(2);
        a.Get(1).I32(0x7FFFFFFF).Op(I32And).I32(0x7F800000).Op(0x4B).If(x => Text(x, "NaN")); // i32.gt_u
        a.Get(1).I32(0x7FFFFFFF).Op(I32And).I32(0x7F800000).Op(I32Eq).If(x => x.Get(2).IfElse(y => Text(y, "-Infinity"), y => Text(y, "Infinity")));
        a.Get(1).I32(0x7FFFFFFF).Op(I32And).Op(I32Eqz).If(x => x.Get(2).IfElse(y => Text(y, "-0"), y => Text(y, "0")));
        // |f| = m * 2^k (subnormals have no implicit bit)
        a.Call(BnNew).Set(3).Call(BnNew).Set(4);
        a.Get(1).I32(23).Op(I32ShrU).I32(0xFF).Op(I32And).Tee(14).Op(I32Eqz).IfElse(
            x => x.SetLimb(3, y => y.I32(0), y => y.Get(1).I32(0x7FFFFF).Op(I32And).Op(I64ExtendI32U)).I32(-149).Set(14),
            x => x.SetLimb(3, y => y.I32(0), y => y.Get(1).I32(0x7FFFFF).Op(I32And).I32(0x800000).Op(I32Or).Op(I64ExtendI32U))
                .Get(14).I32(150).Op(I32Sub).Set(14));
        a.SetLimb(4, y => y.I32(0), y => y.I64(1));
        a.Get(14).I32(0).Op(I32GeS).IfElse(x => x.Get(3).Get(14).Call(BnShl), x => x.Get(4).I32(0).Get(14).Op(I32Sub).Call(BnShl));
        // E with 10^E <= |f| < 10^(E+1)
        a.Get(14).I32(23).Op(I32Add).I32(77).Op(I32Mul).I32(8).Op(I32ShrS).Set(5);
        a.Loop(x => x.Get(3).Get(4).Get(5).Call(BnCmpPow10).I32(0).Op(I32GeS).BrIf(1).Get(5).I32(1).Op(I32Sub).Set(5).Br(0));
        a.Loop(x => x.Get(3).Get(4).Get(5).I32(1).Op(I32Add).Call(BnCmpPow10).I32(0).Op(I32LtS).BrIf(1).Get(5).I32(1).Op(I32Add).Set(5).Br(0));
        a.For(6, 1, x => x.I32(10), x =>
        {
            x.Get(6).I32(1).Op(I32Sub).Get(5).Op(I32Sub).Set(7);
            x.Get(3).Call(BnCopy).Set(8).Get(4).Call(BnCopy).Set(9);
            x.Get(7).I32(0).Op(I32GeS).IfElse(y => y.Get(8).Get(7).Call(BnScaleUp), y => y.Get(9).I32(0).Get(7).Op(I32Sub).Call(BnScaleUp));
            x.Get(8).Get(9).Call(BnDivMod).Set(10);
            x.Limb(10, y => y.I32(1)).I64(32).Op(I64Shl).Limb(10, y => y.I32(0)).Op(I64Or).Set(11);
            x.Get(8).I64(2).Call(BnMulSmall);
            x.Get(8).Get(9).Call(BnCmp).Tee(12).I32(0).Op(I32GtS).Get(12).Op(I32Eqz).Get(11).Op(I32WrapI64).I32(1).Op(I32And).Op(I32And).Op(I32Or)
                .If(y => y.Get(11).I64(1).Op(I64Add).Set(11));
            x.Get(5).Get(6).Op(I32Sub).I32(1).Op(I32Add).Set(13); // the candidate is digits * 10^x
            x.Call(BnNew).Set(8).Call(BnNew).Set(9);
            x.SetLimb(8, y => y.I32(0), y => y.Get(11).I64(0xFFFFFFFFL).Op(I64And)).SetLimb(8, y => y.I32(1), y => y.Get(11).I64(32).Op(I64ShrU));
            x.SetLimb(9, y => y.I32(0), y => y.I64(1));
            x.Get(13).I32(0).Op(I32GeS).IfElse(y => y.Get(8).Get(13).Call(BnScaleUp), y => y.Get(9).I32(0).Get(13).Op(I32Sub).Call(BnScaleUp));
            x.Get(8).Get(9).I32(0).Call(BnRatioToFloat).Get(0).Op(0x8B).Op(0x5B).BrIf(1); // f32.eq: the shortest digits round-trip
        });
        a.Loop(x => x.Get(11).I64(10).Op(I64RemU).I64(0).Op(I64Ne).BrIf(1).Get(11).I64(10).Op(I64DivU).Set(11).Get(13).I32(1).Op(I32Add).Set(13).Br(0));
        // n digits; the point k = x + n
        a.I32(0).Set(15).Get(11).Set(26);
        a.Loop(x => x.Get(15).I32(1).Op(I32Add).Set(15).Get(26).I64(10).Op(I64DivU).Tee(26).Op(I64Eqz).BrIf(1).Br(0));
        a.Get(13).Get(15).Op(I32Add).Set(16);
        a.Get(16).I32(9).Op(I32GtS).Get(16).I32(-3).Op(I32LtS).Op(I32Or).Set(17);
        // fraction digits: scientific n - 1; k > 0 max(n - k, 0); otherwise n - k (with the leading zeros)
        a.Get(17).IfValue(I32, x => x.Get(15).I32(1).Op(I32Sub),
            x => x.Get(16).I32(0).Op(I32GtS).IfValue(I32,
                y => y.Get(15).Get(16).Op(I32Sub).Tee(18).I32(0).Get(18).I32(0).Op(I32GtS).Op(0x1B), // select
                y => y.Get(15).Get(16).Op(I32Sub))).Set(18);
        a.Get(17).Get(16).I32(0).Op(I32GtS).Op(I32Or).IfValue(I32, x => x.Get(15), x => x.Get(15).Get(16).Op(I32Sub)).Set(19);
        // tail: "E+XX" or the zeros after the digits
        a.Get(17).IfValue(I32, x => x.I32(4), x => x.Get(16).Get(15).Op(I32Sub).Tee(20).I32(0).Get(20).I32(0).Op(I32GtS).Op(0x1B)).Set(20);
        a.Get(2).Get(20).Op(I32Add).Get(19).Op(I32Add).Get(18).I32(0).Op(I32GtS).Op(I32Add)
            .Get(17).Op(I32Eqz).Get(16).I32(0).Op(I32LeS).Op(I32And).Op(I32Add).Set(21);
        a.Get(21); EmitGc(s, 0x07, StringType); a.Set(22);
        a.Get(21).I32(1).Op(I32Sub).Set(23);
        a.Get(17).IfElse(x =>
        {
            x.Get(16).I32(1).Op(I32Sub).Set(25);
            x.Get(25).I32(0).Op(I32LtS).IfValue(I32, y => y.I32(0).Get(25).Op(I32Sub), y => y.Get(25)).Set(24);
            Put(x, y => y.Get(24).I32(10).Op(0x70).I32('0').Op(I32Add)); // i32.rem_u
            Put(x, y => y.Get(24).I32(10).Op(0x6E).I32('0').Op(I32Add)); // i32.div_u (|exponent| <= 45)
            Put(x, y => y.Get(25).I32(0).Op(I32LtS).IfValue(I32, z => z.I32('-'), z => z.I32('+')));
            Put(x, y => y.I32('E'));
        }, x => x.For(24, 0, y => y.Get(20), y => Put(y, z => z.I32('0'))));
        a.Get(11).Set(26);
        a.For(24, 0, x => x.Get(19), x =>
        {
            x.Get(24).Get(18).Op(I32Eq).Get(24).I32(0).Op(I32GtS).Op(I32And).If(y => Put(y, z => z.I32('.')));
            Put(x, y => y.Get(26).I64(10).Op(I64RemU).Op(I32WrapI64).I32('0').Op(I32Add));
            x.Get(26).I64(10).Op(I64DivU).Set(26);
        });
        a.Get(17).Op(I32Eqz).Get(16).I32(0).Op(I32LeS).Op(I32And).If(x => { Put(x, y => y.I32('.')); Put(x, y => y.I32('0')); });
        a.Get(2).If(x => Put(x, y => y.I32('-')));
        a.Get(22);
    }
}
