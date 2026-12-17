using Aloe.CommonLib;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0093 (W16 part 5): the hash standard filters sha256 (-21), sha1 (-24), md4 (-31) and crc32 (-42) in direct
/// WASM. Each reads its input the way the VM does (sha1 and sha256 up to 4096 bytes a turn, crc32 everything that is
/// queued, md4 one byte a turn), hashes the bytes when the input closes, then writes the digest one byte per turn.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private const int StreamingHashBuffer = 4096;
    private static readonly int[] HashFilters = { -21, -24, -31, -42 };

    private static readonly uint[] Sha256K =
    {
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2
    };

    private const byte I32Rotl = 0x77, I32Rotr = 0x78;

    /// <summary>Adds HashStep(context) and the hash functions; returns the step.</summary>
    private static int AddHashHelpers(PipeContext p, Func<int[], int?, Action<Asm>, int[], int> add,
        Func<Asm, Asm> begin, StepParts parts, TextHelpers t)
    {
        var rec = NullableReference(RecordType);
        var str = NullableReference(StringType);
        var ints = NullableReference(Int32ArrayType);
        int Add(int[] parameters, int? result, Action<Asm> body, params int[] locals) => add(parameters, result, body, locals);
        Asm IGet(Asm a, int array, Action<Asm> index) { a.Get(array); index(a); return a.Gc(0x0B, Int32ArrayType); }
        Asm ISet(Asm a, int array, Action<Asm> index, Action<Asm> value) { a.Get(array); index(a); value(a); return a.Gc(0x0E, Int32ArrayType); }
        Asm Const(Asm a, uint value) => a.I32(unchecked((int)value));

        // Pad(bytes, littleEndian): the message padded to 64-byte blocks with its bit length, as 32-bit words.
        // n 2, total 3, words 4, i 5, byte 6, k 7
        var pad = Add(new[] { str, I32 }, ints, a => a
            .Get(0).Len().Set(2)
            .Get(2).I32(8).Op(I32Add).I32(6).Op(I32ShrU).I32(1).Op(I32Add).I32(6).Op(I32Shl).Set(3)
            .Get(3).I32(2).Op(I32ShrU).Gc(0x07, Int32ArrayType).Set(4)
            .For(5, 0, b => b.Get(3), b => b
                .Get(5).Get(2).Op(I32LtS).IfValue(I32, c => c.Get(0).Get(5).StrGet(), c => c
                    .Get(5).Get(2).Op(I32Eq).IfValue(I32, d => d.I32(0x80), d => d
                        .Get(5).Get(3).I32(8).Op(I32Sub).Op(I32GeS).IfValue(I32, e => e
                            .Get(5).Get(3).I32(8).Op(I32Sub).Op(I32Sub).Set(7)
                            .Get(2).Op(I64ExtendI32U).I64(3).Op(I64Shl)
                            .Get(1).IfValue(I32, f => f.Get(7), f => f.I32(7).Get(7).Op(I32Sub)).I32(3).Op(I32Shl).Op(I64ExtendI32U).Op(I64ShrU)
                            .Op(I32WrapI64).I32(0xFF).Op(I32And), e => e.I32(0))))
                .Set(6)
                .Raw(s => ISet(new Asm(s), 4, c => c.Get(5).I32(2).Op(I32ShrU), c =>
                {
                    IGet(c, 4, d => d.Get(5).I32(2).Op(I32ShrU));
                    c.Get(6).Get(1).IfValue(I32, d => d.Get(5).I32(3).Op(I32And), d => d.I32(3).Get(5).I32(3).Op(I32And).Op(I32Sub))
                        .I32(3).Op(I32Shl).Op(I32Shl).Op(I32Or);
                })))
            .Get(4),
            I32, I32, ints, I32, I32, I32);
        // Digest(state, count, littleEndian): the first count words of the state as bytes. out 3, i 4, w 5
        var digest = Add(new[] { ints, I32, I32 }, str, a => a
            .Get(1).I32(2).Op(I32Shl).NewStr().Set(3)
            .For(4, 0, b => b.Get(1).I32(2).Op(I32Shl), b => b
                .Get(3).Get(4)
                .Raw(s => IGet(new Asm(s), 0, c => c.Get(4).I32(2).Op(I32ShrU)))
                .Get(2).IfValue(I32, c => c.Get(4).I32(3).Op(I32And), c => c.I32(3).Get(4).I32(3).Op(I32And).Op(I32Sub)).I32(3).Op(I32Shl)
                .Op(I32ShrU).I32(0xFF).Op(I32And).StrSet())
            .Get(3),
            str, I32, I32);
        Asm NewState(Asm a, params uint[] values)
        {
            foreach (var value in values) Const(a, value);
            return a.Gc(0x08, Int32ArrayType, values.Length);
        }

        // Sha256(bytes): words 1, h 2, w 3, k 4, block 5, i 6, a..h 7..14, t1 15, t2 16, x 17
        var sha256 = Add(new[] { str }, str, a =>
        {
            a.Get(0).I32(0).H(pad).Set(1);
            NewState(a, 0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19).Set(2);
            a.I32(64).Gc(0x07, Int32ArrayType).Set(3);
            NewState(a, Sha256K).Set(4);
            a.For(5, 0, b => b.Get(1).Len().I32(4).Op(I32ShrU), b =>
            {
                b.For(6, 0, c => c.I32(16), c => ISet(c, 3, d => d.Get(6), d => IGet(d, 1, e => e.Get(5).I32(4).Op(I32Shl).Get(6).Op(I32Add))));
                b.For(6, 16, c => c.I32(64), c => ISet(c, 3, d => d.Get(6), d =>
                {
                    IGet(d, 3, e => e.Get(6).I32(16).Op(I32Sub));
                    IGet(d, 3, e => e.Get(6).I32(15).Op(I32Sub)).Tee(17).I32(7).Op(I32Rotr).Get(17).I32(18).Op(I32Rotr).Op(I32Xor).Get(17).I32(3).Op(I32ShrU).Op(I32Xor).Op(I32Add);
                    IGet(d, 3, e => e.Get(6).I32(7).Op(I32Sub)).Op(I32Add);
                    IGet(d, 3, e => e.Get(6).I32(2).Op(I32Sub)).Tee(17).I32(17).Op(I32Rotr).Get(17).I32(19).Op(I32Rotr).Op(I32Xor).Get(17).I32(10).Op(I32ShrU).Op(I32Xor).Op(I32Add);
                }));
                for (var v = 0; v < 8; v++) { var vv = v; IGet(b, 2, c => c.I32(vv)).Set(7 + vv); }
                b.For(6, 0, c => c.I32(64), c =>
                {
                    c.Get(14).Get(11).I32(6).Op(I32Rotr).Get(11).I32(11).Op(I32Rotr).Op(I32Xor).Get(11).I32(25).Op(I32Rotr).Op(I32Xor).Op(I32Add)
                        .Get(11).Get(12).Op(I32And).Get(11).I32(-1).Op(I32Xor).Get(13).Op(I32And).Op(I32Xor).Op(I32Add);
                    IGet(c, 4, d => d.Get(6)).Op(I32Add);
                    IGet(c, 3, d => d.Get(6)).Op(I32Add).Set(15);
                    c.Get(7).I32(2).Op(I32Rotr).Get(7).I32(13).Op(I32Rotr).Op(I32Xor).Get(7).I32(22).Op(I32Rotr).Op(I32Xor)
                        .Get(7).Get(8).Op(I32And).Get(7).Get(9).Op(I32And).Op(I32Xor).Get(8).Get(9).Op(I32And).Op(I32Xor).Op(I32Add).Set(16)
                        .Get(13).Set(14).Get(12).Set(13).Get(11).Set(12).Get(10).Get(15).Op(I32Add).Set(11)
                        .Get(9).Set(10).Get(8).Set(9).Get(7).Set(8).Get(15).Get(16).Op(I32Add).Set(7);
                });
                for (var v = 0; v < 8; v++) { var vv = v; ISet(b, 2, c => c.I32(vv), c => { IGet(c, 2, d => d.I32(vv)); c.Get(7 + vv).Op(I32Add); }); }
            });
            a.Get(2).I32(8).I32(0).H(digest);
        }, ints, ints, ints, ints, I32, I32, I32, I32, I32, I32, I32, I32, I32, I32, I32, I32, I32);

        // Sha1(bytes): words 1, h 2, w 3, block 4, i 5, a..e 6..10, temp 11
        var sha1 = Add(new[] { str }, str, a =>
        {
            a.Get(0).I32(0).H(pad).Set(1);
            NewState(a, 0x67452301, 0xEFCDAB89, 0x98BADCFE, 0x10325476, 0xC3D2E1F0).Set(2);
            a.I32(80).Gc(0x07, Int32ArrayType).Set(3);
            a.For(4, 0, b => b.Get(1).Len().I32(4).Op(I32ShrU), b =>
            {
                b.For(5, 0, c => c.I32(16), c => ISet(c, 3, d => d.Get(5), d => IGet(d, 1, e => e.Get(4).I32(4).Op(I32Shl).Get(5).Op(I32Add))));
                b.For(5, 16, c => c.I32(80), c => ISet(c, 3, d => d.Get(5), d =>
                {
                    IGet(d, 3, e => e.Get(5).I32(3).Op(I32Sub)); IGet(d, 3, e => e.Get(5).I32(8).Op(I32Sub)).Op(I32Xor);
                    IGet(d, 3, e => e.Get(5).I32(14).Op(I32Sub)).Op(I32Xor); IGet(d, 3, e => e.Get(5).I32(16).Op(I32Sub)).Op(I32Xor).I32(1).Op(I32Rotl);
                }));
                for (var v = 0; v < 5; v++) { var vv = v; IGet(b, 2, c => c.I32(vv)).Set(6 + vv); }
                b.For(5, 0, c => c.I32(80), c =>
                {
                    c.Get(6).I32(5).Op(I32Rotl).Get(10).Op(I32Add);
                    IGet(c, 3, d => d.Get(5)).Op(I32Add);
                    c.Get(5).I32(20).Op(I32LtS).IfValue(I32,
                        d => Const(d.Get(7).Get(8).Op(I32And).Get(7).I32(-1).Op(I32Xor).Get(9).Op(I32And).Op(I32Or), 0x5A827999).Op(I32Add),
                        d => d.Get(5).I32(40).Op(I32LtS).IfValue(I32,
                            e => Const(e.Get(7).Get(8).Op(I32Xor).Get(9).Op(I32Xor), 0x6ED9EBA1).Op(I32Add),
                            e => e.Get(5).I32(60).Op(I32LtS).IfValue(I32,
                                f => Const(f.Get(7).Get(8).Op(I32And).Get(7).Get(9).Op(I32And).Op(I32Or).Get(8).Get(9).Op(I32And).Op(I32Or), 0x8F1BBCDC).Op(I32Add),
                                f => Const(f.Get(7).Get(8).Op(I32Xor).Get(9).Op(I32Xor), 0xCA62C1D6).Op(I32Add))))
                        .Op(I32Add).Set(11)
                        .Get(9).Set(10).Get(8).Set(9).Get(7).I32(30).Op(I32Rotl).Set(8).Get(6).Set(7).Get(11).Set(6);
                });
                for (var v = 0; v < 5; v++) { var vv = v; ISet(b, 2, c => c.I32(vv), c => { IGet(c, 2, d => d.I32(vv)); c.Get(6 + vv).Op(I32Add); }); }
            });
            a.Get(2).I32(5).I32(0).H(digest);
        }, ints, ints, ints, I32, I32, I32, I32, I32, I32, I32, I32);

        // Md4(bytes): RFC 1320, like the VM's Md4HashState. words 1, h 2, block 3, work 4..7
        var md4 = Add(new[] { str }, str, a =>
        {
            a.Get(0).I32(1).H(pad).Set(1);
            NewState(a, 0x67452301, 0xEFCDAB89, 0x98BADCFE, 0x10325476).Set(2);
            int[][] orders =
            {
                Enumerable.Range(0, 16).ToArray(),
                new[] { 0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15 },
                new[] { 0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15 }
            };
            int[][] shifts = { new[] { 3, 7, 11, 19 }, new[] { 3, 5, 9, 13 }, new[] { 3, 9, 11, 15 } };
            uint[] constants = { 0, 0x5A827999, 0x6ED9EBA1 };
            a.For(3, 0, b => b.Get(1).Len().I32(4).Op(I32ShrU), b =>
            {
                for (var v = 0; v < 4; v++) { var vv = v; IGet(b, 2, c => c.I32(vv)).Set(4 + vv); }
                for (var round = 0; round < 3; round++)
                    for (var i = 0; i < 16; i++)
                    {
                        var target = (4 - i % 4) % 4;
                        int x = 4 + (target + 1) % 4, y = 4 + (target + 2) % 4, z = 4 + (target + 3) % 4, word = orders[round][i];
                        b.Get(4 + target);
                        switch (round)
                        {
                            case 0: b.Get(x).Get(y).Op(I32And).Get(x).I32(-1).Op(I32Xor).Get(z).Op(I32And).Op(I32Or); break;
                            case 1: b.Get(x).Get(y).Op(I32And).Get(x).Get(z).Op(I32And).Op(I32Or).Get(y).Get(z).Op(I32And).Op(I32Or); break;
                            default: b.Get(x).Get(y).Op(I32Xor).Get(z).Op(I32Xor); break;
                        }
                        b.Op(I32Add);
                        IGet(b, 1, c => c.Get(3).I32(4).Op(I32Shl).I32(word).Op(I32Add)).Op(I32Add);
                        Const(b, constants[round]).Op(I32Add).I32(shifts[round][i % 4]).Op(I32Rotl).Set(4 + target);
                    }
                for (var v = 0; v < 4; v++) { var vv = v; ISet(b, 2, c => c.I32(vv), c => { IGet(c, 2, d => d.I32(vv)); c.Get(4 + vv).Op(I32Add); }); }
            });
            a.Get(2).I32(4).I32(1).H(digest);
        }, ints, ints, I32, I32, I32, I32, I32);

        // Crc32(bytes): the VM's table-driven CRC-32 (reflected, 0xEDB88320), written big-endian. crc 1, i 2, bit 3, out 4
        var crc32 = Add(new[] { str }, str, a => a
            .I32(-1).Set(1)
            .For(2, 0, b => b.Get(0).Len(), b => b
                .Get(1).Get(0).Get(2).StrGet().Op(I32Xor).Set(1)
                .For(3, 0, c => c.I32(8), c => c
                    .Get(1).I32(1).Op(I32And).IfValue(I32,
                        d => Const(d.Get(1).I32(1).Op(I32ShrU), 0xEDB88320).Op(I32Xor),
                        d => d.Get(1).I32(1).Op(I32ShrU)).Set(1)))
            .Get(1).I32(-1).Op(I32Xor).Set(1)
            .I32(4).NewStr().Set(4)
            .For(2, 0, b => b.I32(4), b => b.Get(4).Get(2).Get(1).I32(24).Get(2).I32(3).Op(I32Shl).Op(I32Sub).Op(I32ShrU).I32(0xFF).Op(I32And).StrSet())
            .Get(4),
            I32, I32, I32, str);

        // HashStep(context): in 1, out 2, state 3, buffer 4, digest 5, index 6, function 7
        return Add(new[] { rec }, I32, a =>
        {
            Asm Take(Asm b) { b.Get(4); parts.Pop(b).AsInt31().H(t.Char); return b.Get(1).H(p.WakeWriter); }
            begin(a).Get(0).Item(CtxState).AsInt31().Set(3).Get(0).Item(CtxA).AsRecord().Set(4).Get(0).Item(CtxFunction).AsInt31().Set(7);
            a.Get(3).I32(StDecoded).Op(I32And).Op(I32Eqz).If(b =>
            {
                // md4: one byte a turn
                b.Get(7).I32(-31).Op(I32Eq).If(c => parts.InputCount(c).If(d => Take(d).I32(StepContinue).Return()));
                // crc32: every queued byte
                b.Get(7).I32(-42).Op(I32Eq).If(c => c.Loop(d => { parts.InputCount(d).Op(I32Eqz).BrIf(1); Take(d).Br(0); }));
                // sha1, sha256: up to the VM's 4096-byte buffer, appended when it is full
                b.Get(7).I32(-21).Op(I32Eq).Get(7).I32(-24).Op(I32Eq).Op(I32Or).If(c =>
                {
                    c.Get(0).Item(CtxIndex).AsInt31().Set(6)
                        .Loop(d =>
                        {
                            d.Get(6).I32(StreamingHashBuffer).Op(I32GeS).BrIf(1);
                            parts.InputCount(d).Op(I32Eqz).BrIf(1);
                            Take(d).Get(6).I32(1).Op(I32Add).Set(6).Br(0);
                        })
                        .Get(6).I32(StreamingHashBuffer).Op(I32Eq).If(d => d.Put(0, CtxIndex, e => e.I32(0).Int31()).I32(StepContinue).Return())
                        .Put(0, CtxIndex, d => d.Get(6).Int31());
                });
                parts.InputOpen(b).If(c => parts.WaitInput(c));
                b.Get(4).H(t.String).Set(5).Put(0, CtxB, c => c
                    .Get(7).I32(-21).Op(I32Eq).IfValue(str, d => d.Get(5).H(sha256), d => d
                        .Get(7).I32(-24).Op(I32Eq).IfValue(str, e => e.Get(5).H(sha1), e => e
                            .Get(7).I32(-31).Op(I32Eq).IfValue(str, f => f.Get(5).H(md4), f => f.Get(5).H(crc32)))))
                    .Put(0, CtxIndex, c => c.I32(0).Int31());
                parts.SetState(b, 3, StDecoded);
            });
            a.Get(0).Item(CtxB).AsString().Set(5).Get(0).Item(CtxIndex).AsInt31().Set(6)
                .Get(6).Get(5).Len().Op(I32LtS).If(b =>
                {
                    parts.CanWrite(b);
                    parts.Output(b, c => c.Get(5).Get(6).StrGet().Int31());
                    b.Put(0, CtxIndex, c => c.Get(6).I32(1).Op(I32Add).Int31())
                        .Get(2).H(p.WakeReader).Get(2).H(p.Schedule).I32(StepContinue).Return();
                });
            parts.Done(a);
        }, rec, rec, I32, rec, str, I32, I32);
    }
}
