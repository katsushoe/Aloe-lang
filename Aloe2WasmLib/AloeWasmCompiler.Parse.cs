using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0120: Integer.Parse, Byte.Parse, Float.Parse and Decimal.Parse in direct WASM, with the steps and limits of
/// AloeNumericParse. Float.Parse divides exact big integers and rounds half to even, as float.Parse does.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    // Helpers, relative to ExceptionContext.Parse.
    private const int ParseTrimStart = 0, ParseTrimEnd = 1, ParseInt = 2, ParseScan = 3, WideMulAdd = 4, WideCmp = 5, WideSub = 6,
        ParseFloat = 7, ParseDecimal = 8;
    private const int WideLimbs = 20; // 640 bits; the largest value, 10^166 shifted by two bits, needs 554
    private const int ScanNegative = 0, ScanCount = 1, ScanExponent = 2, ScanSticky = 3, ScanDigits = 4;

    private static readonly EnumSyscall[] ParseSyscalls =
        [EnumSyscall.IntegerParse, EnumSyscall.ByteParse, EnumSyscall.FloatParse, EnumSyscall.DecimalParse];

    private static Failure ParseBad(string type) => new("FormatException", AloeNumericParse.FormatMessage(type));
    private static Failure ParseRange(string type) => new("OverflowException", AloeNumericParse.RangeMessage(type));
    private static Failure ParseZero(string type) => new("OverflowException", AloeNumericParse.ZeroMessage(type));

    private static bool UsesParse(Module module) => module.Code.Any(i => ParseSyscalls.Any(syscall => IsSyscall(i, syscall)));

    private static bool TryEmitParse(Stream s, EnumSyscall syscall, Stack<EnumValueKind> stack)
    {
        if (!ParseSyscalls.Contains(syscall)) return false;
        RequirePop(stack, EnumValueKind.String, syscall.ToString());
        var helpers = RequireExceptions(s).Parse;
        switch (syscall)
        {
            case EnumSyscall.IntegerParse:
                EmitI32(s, 0); EmitCallHelper(s, helpers + ParseInt); stack.Push(EnumValueKind.Int); break;
            case EnumSyscall.ByteParse:
                EmitI32(s, 1); EmitCallHelper(s, helpers + ParseInt); s.WriteByte(I32WrapI64); stack.Push(EnumValueKind.Byte); break;
            case EnumSyscall.FloatParse: EmitCallHelper(s, helpers + ParseFloat); stack.Push(EnumValueKind.Float); break;
            default: EmitCallHelper(s, helpers + ParseDecimal); stack.Push(EnumValueKind.Decimal); break;
        }
        return true;
    }

    private static (int[] Parameters, int? Result, Action<Stream> Body)[] CreateParseHelpers(ExceptionContext context, int firstHelper)
    {
        context.Parse = firstHelper;
        var str = NullableReference(StringType);
        var arr = NullableReference(Int64ArrayType);
        Action<Stream> Body(Action<Asm> body, params int[] locals) => s => { Locals(s, locals); body(new Asm(s)); };
        Asm Call(Asm a, int helper) => a.H(firstHelper + helper);
        // the character at the local is a space or a tab
        Asm Blank(Asm a, int text, Action<Asm> index, int c)
        {
            a.Get(text); index(a);
            return a.StrGet().Tee(c).I32(' ').Op(I32Eq).Get(c).I32('\t').Op(I32Eq).Op(I32Or);
        }
        // i < end ? text[i] : 0
        Asm At(Asm a, int text, int i, int end) => a.Get(i).Get(end).Op(I32LtS).IfValue(I32, x => x.Get(text).Get(i).StrGet(), x => x.I32(0));
        Asm Inc(Asm a, int local, int delta = 1) => a.Get(local).I32(delta).Op(I32Add).Set(local);
        Asm FloatValue(Asm a, float value) => a.Raw(s => { s.WriteByte(0x43); WriteF32(s, value); });

        var helpers = new List<(int[], int?, Action<Stream>)>
        {
            (new[] { str }, I32, Body(a => a // ParseTrimStart(text)
                .Loop(b =>
                {
                    b.Get(1).Get(0).Len().Op(I32GeS).BrIf(1);
                    Blank(b, 0, x => x.Get(1), 2).Op(I32Eqz).BrIf(1);
                    Inc(b, 1).Br(0);
                })
                .Get(1), I32, I32)),
            (new[] { str, I32 }, I32, Body(a => a // ParseTrimEnd(text, start)
                .Get(0).Len().Set(2)
                .Loop(b =>
                {
                    b.Get(2).Get(1).Op(I32LeS).BrIf(1);
                    Blank(b, 0, x => x.Get(2).I32(1).Op(I32Sub), 3).Op(I32Eqz).BrIf(1);
                    Inc(b, 2, -1).Br(0);
                })
                .Get(2), I32, I32)),
            (new[] { str, I32 }, I64, Body(a => // ParseInt(text, isByte)
            {
                const int Text = 0, IsByte = 1, I = 2, End = 3, C = 4, Negative = 5, Radix = 6, Limit = 7, Value = 8, Digit = 9;
                void Fail(Asm b, Func<string, Failure> failure) => b.Get(IsByte).IfElse(x => x.Fail(failure("byte")), x => x.Fail(failure("int")));
                Call(a.Get(Text), ParseTrimStart).Set(I);
                Call(a.Get(Text).Get(I), ParseTrimEnd).Set(End);
                a.Get(IsByte).Op(I32Eqz).If(b =>
                {
                    At(b, Text, I, End).Tee(C).I32('-').Op(I32Eq).Tee(Negative)
                        .Get(C).I32('+').Op(I32Eq).Op(I32Or).If(x => Inc(x, I));
                });
                a.I32(10).Set(Radix);
                At(a, Text, I, End).I32('0').Op(I32Eq).Get(I).I32(1).Op(I32Add).Get(End).Op(I32LtS).Op(I32And).If(b =>
                {
                    b.Get(Text).Get(I).I32(1).Op(I32Add).StrGet().Tee(C).I32('x').Op(I32Eq).If(x => x.I32(16).Set(Radix));
                    b.Get(C).I32('b').Op(I32Eq).If(x => x.I32(2).Set(Radix));
                    b.Get(Radix).I32(10).Op(I32Ne).If(x => Inc(x, I, 2));
                });
                a.Get(I).Get(End).Op(I32GeS).If(b => Fail(b, ParseBad));
                a.Get(IsByte).IfValue(I64, b => b.I64(255), b => b.I64(int.MaxValue).Get(Negative).Op(I64ExtendI32U).Op(I64Add)).Set(Limit);
                a.Loop(b =>
                {
                    b.Get(I).Get(End).Op(I32GeS).BrIf(1);
                    b.I32(99).Set(Digit).Get(Text).Get(I).StrGet().Set(C);
                    void Range(char from, char to, int first) => b.Get(C).I32(from).Op(I32GeS).Get(C).I32(to).Op(I32LeS).Op(I32And)
                        .If(x => x.Get(C).I32(from - first).Op(I32Sub).Set(Digit));
                    Range('0', '9', 0); Range('a', 'f', 10); Range('A', 'F', 10);
                    b.Get(Digit).Get(Radix).Op(I32GeS).If(x => Fail(x, ParseBad));
                    b.Get(Value).Get(Limit).Op(I64LeU).If(x => x
                        .Get(Value).Get(Radix).Op(I64ExtendI32U).Op(I64Mul).Get(Digit).Op(I64ExtendI32U).Op(I64Add).Set(Value));
                    Inc(b, I).Br(0);
                });
                a.Get(Value).Get(Limit).Op(I64GtU).If(b => Fail(b, ParseRange));
                a.Get(Negative).IfValue(I64, b => b.I64(0).Get(Value).Op(I64Sub), b => b.Get(Value));
            }, I32, I32, I32, I32, I32, I64, I64, I32)),
            (new[] { str, I32 }, arr, Body(a => // ParseScan(text, isDecimal): see the Scan constants
            {
                const int Text = 0, IsDecimal = 1, I = 2, End = 3, C = 4, R = 5, Count = 6, Exponent = 7, Sticky = 8, Seen = 9, Fraction = 10,
                    Written = 11, Negative = 12;
                void Digit(Asm b) => b.Get(C).I32('0').Op(I32GeS).Get(C).I32('9').Op(I32LeS).Op(I32And).Op(I32Eqz).BrIf(1); // leaves the loop
                void Put(int index, int local) => a.Get(R).I32(index).Get(local).Op(I64ExtendI32S).Raw(s => EmitGc(s, 0x0E, Int64ArrayType));
                a.I32(ScanDigits + AloeNumericParse.MaxDigits).Gc(0x07, Int64ArrayType).Set(R);
                Call(a.Get(Text), ParseTrimStart).Set(I);
                Call(a.Get(Text).Get(I), ParseTrimEnd).Set(End);
                At(a, Text, I, End).Tee(C).I32('-').Op(I32Eq).Tee(Negative).Get(C).I32('+').Op(I32Eq).Op(I32Or).If(b => Inc(b, I));
                a.Loop(b =>
                {
                    At(b, Text, I, End).Tee(C).I32('.').Op(I32Eq).Get(Fraction).Op(I32Eqz).Op(I32And)
                        .If(x => Inc(x.I32(1).Set(Fraction), I).Br(1));
                    Digit(b);
                    b.I32(1).Set(Seen).Get(Exponent).Get(Fraction).Op(I32Sub).Set(Exponent);
                    b.Get(Count).Get(C).I32('0').Op(I32Ne).Op(I32Or).If(x => x.Get(Count).I32(AloeNumericParse.MaxDigits).Op(I32LtS).IfElse(
                        y => Inc(y.Get(R).Get(Count).I32(ScanDigits).Op(I32Add).Get(C).I32('0').Op(I32Sub).Op(I64ExtendI32U).Gc(0x0E, Int64ArrayType), Count),
                        y => Inc(y, Exponent).Get(C).I32('0').Op(I32Ne).If(z => z.I32(1).Set(Sticky))));
                    Inc(b, I).Br(0);
                });
                At(a, Text, I, End).I32(0x20).Op(I32Or).I32('e').Op(I32Eq).Get(Seen).Op(I32And).Get(IsDecimal).Op(I32Eqz).Op(I32And).If(b =>
                {
                    Inc(b, I).I32(0).Set(Seen);
                    At(b, Text, I, End).Tee(C).I32('-').Op(I32Eq).Tee(Fraction).Get(C).I32('+').Op(I32Eq).Op(I32Or).If(x => Inc(x, I));
                    b.Loop(x =>
                    {
                        At(x, Text, I, End).Set(C);
                        Digit(x);
                        x.I32(1).Set(Seen).Get(Written).I32(AloeNumericParse.MaxExponent).Op(I32LtS).If(y => y
                            .Get(Written).I32(10).Op(I32Mul).Get(C).Op(I32Add).I32('0').Op(I32Sub).Set(Written));
                        Inc(x, I).Br(0);
                    });
                    b.Get(Exponent).Get(Fraction).IfValue(I32, x => x.I32(0).Get(Written).Op(I32Sub), x => x.Get(Written)).Op(I32Add).Set(Exponent);
                });
                a.Get(Seen).Op(I32Eqz).Get(I).Get(End).Op(I32Ne).Op(I32Or).If(b => b.Get(IsDecimal)
                    .IfElse(x => x.Fail(ParseBad("decimal")), x => x.Fail(ParseBad("float"))));
                Put(ScanNegative, Negative); Put(ScanCount, Count); Put(ScanExponent, Exponent); Put(ScanSticky, Sticky);
                a.Get(R);
            }, I32, I32, I32, arr, I32, I32, I32, I32, I32, I32, I32)),
            (new[] { arr, I64, I64 }, null, Body(a => a // WideMulAdd: a = a * m + add (both below 2^31)
                .For(3, 0, x => x.I32(WideLimbs), b => b
                    .Limb(0, x => x.Get(3)).Get(1).Op(I64Mul).Get(2).Op(I64Add).Set(4)
                    .SetLimb(0, x => x.Get(3), x => x.Get(4).I64(0xFFFFFFFF).Op(I64And))
                    .Get(4).I64(32).Op(I64ShrU).Set(2)), I32, I64)),
            (new[] { arr, arr }, I32, Body(a => a // WideCmp: -1, 0 or 1
                .ForDown(2, x => x.I32(WideLimbs - 1), b => b
                    .Limb(0, x => x.Get(2)).Limb(1, x => x.Get(2)).Op(I64Ne).If(c => c
                        .Limb(0, x => x.Get(2)).Limb(1, x => x.Get(2)).Op(I64GtU).I32(2).Op(I32Mul).I32(1).Op(I32Sub).Return()))
                .I32(0), I32)),
            (new[] { arr, arr }, null, Body(a => a // WideSub: a -= b (a >= b)
                .For(2, 0, x => x.I32(WideLimbs), b => b
                    .Limb(0, x => x.Get(2)).Limb(1, x => x.Get(2)).Op(I64Sub).Get(3).Op(I64Sub).Set(4)
                    .SetLimb(0, x => x.Get(2), x => x.Get(4).I64(0xFFFFFFFF).Op(I64And))
                    .Get(4).I64(0).Op(I64LtS).Op(I64ExtendI32U).Set(3)), I32, I64, I64)),
            (new[] { str }, 0x7D, Body(a => // ParseFloat(text)
            {
                const int Text = 0, D = 1, N = 2, M = 3, Count = 4, Exponent = 5, E2 = 6, Q = 7, I = 8, Cmp = 9;
                Asm MulAdd(Asm b, int number, long factor) => Call(b.Get(number).I64(factor).I64(0), WideMulAdd);
                Asm Compare(Asm b) => Call(b.Get(N).Get(M), WideCmp);
                Call(a.Get(Text).I32(0), ParseScan).Set(D);
                a.Limb(D, x => x.I32(ScanCount)).Op(I32WrapI64).Tee(Count).Op(I32Eqz).If(b =>
                    b.Limb(D, x => x.I32(ScanNegative)).Op(I32WrapI64).IfValue(0x7D, x => FloatValue(x, -0f), x => FloatValue(x, 0f)).Return());
                a.Limb(D, x => x.I32(ScanExponent)).Op(I32WrapI64).Set(Exponent);
                a.Get(Count).Get(Exponent).Op(I32Add).I32(39).Op(I32GtS).If(b => b.Fail(ParseRange("float")));
                a.Get(Count).Get(Exponent).Op(I32Add).I32(-45).Op(I32LtS).If(b => b.Fail(ParseZero("float")));
                foreach (var number in new[] { N, M }) a.I32(WideLimbs).Gc(0x07, Int64ArrayType).Set(number);
                a.SetLimb(M, x => x.I32(0), x => x.I64(1));
                a.For(I, 0, x => x.Get(Count), b =>
                    Call(b.Get(N).I64(10).Limb(D, x => x.Get(I).I32(ScanDigits).Op(I32Add)), WideMulAdd));
                a.Limb(D, x => x.I32(ScanSticky)).Op(I32WrapI64).If(b => Inc(Call(b.Get(N).I64(10).I64(1), WideMulAdd), Exponent, -1));
                a.Loop(b => Inc(MulAdd(b.Get(Exponent).I32(0).Op(I32LeS).BrIf(1), N, 10), Exponent, -1).Br(0));
                a.Loop(b => Inc(MulAdd(b.Get(Exponent).Op(I32Eqz).BrIf(1), M, 10), Exponent).Br(0));
                // N / M * 2^E2 with 1 <= N / M < 2, or E2 = -126 below the normal range
                a.Loop(b => Inc(MulAdd(Compare(b).I32(0).Op(I32LtS).BrIf(1), M, 2), E2).Br(0));
                a.Loop(b => Inc(MulAdd(Compare(b).I32(0).Op(I32GeS).BrIf(1).Get(E2).I32(-126).Op(I32LeS).BrIf(1), N, 2), E2, -1).Br(0));
                a.Get(E2).I32(127).Op(I32GtS).If(b => b.Fail(ParseRange("float")));
                a.For(I, 0, x => x.I32(24), b =>
                {
                    b.Get(Q).I32(1).Op(I32Shl).Set(Q);
                    Compare(b).I32(0).Op(I32GeS).If(x => Inc(Call(x.Get(N).Get(M), WideSub), Q));
                    MulAdd(b, N, 2);
                });
                Compare(a).Tee(Cmp).I32(0).Op(I32GtS).Get(Cmp).Op(I32Eqz).Get(Q).Op(I32And).Op(I32Or).If(b => Inc(b, Q)); // half to even
                a.Get(E2).I32(126).Op(I32Add).I32(23).Op(I32Shl).Get(Q).Op(I32Add).Tee(Q); // a carry moves into the exponent
                a.Op(I32Eqz).If(b => b.Fail(ParseZero("float")));
                a.Get(Q).I32(0x7F800000).Op(I32GeS).If(b => b.Fail(ParseRange("float")));
                a.Get(Q).Limb(D, x => x.I32(ScanNegative)).Op(I32WrapI64).I32(31).Op(I32Shl).Op(I32Or).Op(0xBE); // f32.reinterpret_i32
            }, arr, arr, arr, I32, I32, I32, I32, I32, I32))
        };
        if (context.Decimals < 0) return helpers.ToArray();
        var dec = NullableReference(DecimalType);
        helpers.Add((new[] { str }, dec, Body(a => // ParseDecimal(text)
        {
            const int Text = 0, D = 1, N = 2, Count = 3, Exponent = 4, Used = 5, Sticky = 6, I = 7, Result = 8;
            const int Enough = 60; // digits that fit the 256-bit integers; a nonzero digit after them only breaks ties
            Call(a.Get(Text).I32(1), ParseScan).Set(D);
            a.Limb(D, x => x.I32(ScanCount)).Op(I32WrapI64).Set(Count);
            a.Limb(D, x => x.I32(ScanExponent)).Op(I32WrapI64).Set(Exponent);
            a.Limb(D, x => x.I32(ScanSticky)).Op(I32WrapI64).Set(Sticky);
            a.Get(Count).Get(Exponent).Op(I32Add).I32(29).Op(I32GtS).If(b => b.Fail(DecimalOverflow));
            a.Call(BnNew).Set(N);
            a.For(I, 0, x => x.Get(Count), b => b.Get(I).I32(Enough).Op(I32LtS).IfElse(
                x => Inc(x.Get(N).I64(10).Call(BnMulSmall).Get(N).Limb(D, y => y.Get(I).I32(ScanDigits).Op(I32Add)).Call(BnAddSmall), Used),
                x => x.Limb(D, y => y.Get(I).I32(ScanDigits).Op(I32Add)).I64(0).Op(I64Ne).If(y => y.I32(1).Set(Sticky))));
            a.Get(Exponent).Get(Count).Op(I32Add).Get(Used).Op(I32Sub).Set(Exponent); // the exponent of the last used digit
            a.Get(Sticky).If(b => Inc(b.Get(N).I64(10).Call(BnMulSmall).Get(N).I64(1).Call(BnAddSmall), Exponent, -1));
            a.Get(N).I32(0).Get(Exponent).Op(I32Sub).Limb(D, x => x.I32(ScanNegative)).Op(I32WrapI64).Call(DecReduce).Tee(Result)
                .Call(DecIsZero).Get(Count).I32(0).Op(I32Ne).Op(I32And).If(b => b.Fail(ParseZero("decimal")));
            a.Get(Result);
        }, arr, arr, I32, I32, I32, I32, I32, dec)));
        return helpers.ToArray();
    }
}
