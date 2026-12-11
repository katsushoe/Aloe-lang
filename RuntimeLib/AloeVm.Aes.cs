using System.Security.Cryptography;
using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

public sealed partial class AloeVm
{
    // Decision 0061: AESencrypt (-49) / AESdecrypt (-50), AES-256-GCM only.
    // Sealed format: 0x01 (format version) + 12-byte nonce + ciphertext + 16-byte tag; no additional authenticated data.
    private const byte AesFormatVersion = 0x01;
    private const int AesKeySize = 32;
    private const int AesNonceSize = 12;
    private const int AesTagSize = 16;
    private const int AesOverhead = 1 + AesNonceSize + AesTagSize;

    /// <summary>Maximum plaintext length (64 MiB); internal so tests can lower it.</summary>
    internal static long AesPlaintextLimit = 64L * 1024 * 1024;

    private static bool IsAesFilter(int index) => index is -49 or -50;

    private static string AesFilterName(int index) => index == -49 ? "AESencrypt" : "AESdecrypt";

    // Copies the 32-byte key out of a byte[] at bind time; the filter zeroes its copy after use.
    private byte[] ReadAesKey(AloeValue keyValue, int index)
    {
        var error = $"The {AesFilterName(index)} standard filter requires a 32-byte byte[] key.";
        if (!keyValue.IsObject || !Heap.ContainsObject(keyValue.AsObjectId))
            throw new VmException(error);
        var entry = Heap.GetEntry(keyValue.AsObjectId);
        if (entry.TypeName != "byte[]" || entry.FieldCount != AesKeySize)
            throw new VmException(error);
        var key = new byte[AesKeySize];
        for (var i = 0; i < AesKeySize; i++)
        {
            var value = Heap.GetField(keyValue.AsObjectId, i);
            if (!value.IsByte)
            {
                CryptographicOperations.ZeroMemory(key);
                throw new VmException(error);
            }
            key[i] = value.AsByte;
        }
        return key;
    }

    private void RunAesFilterQuantum(VmExecutionContext context)
    {
        var input = _pipes[context.InputPipeId];
        var binding = context.Binding!;
        var outputId = binding.OutputPipeId;
        var output = _pipes[outputId];
        var index = binding.FunctionIndex;

        if (context.HashResult == null)
        {
            var limit = index == -49 ? AesPlaintextLimit : AesPlaintextLimit + AesOverhead;
            var buffer = context.ArchiveInput ??= new MemoryStream();
            while (input.Values.Count > 0)
            {
                var value = input.Values.Dequeue();
                if (!value.IsByte)
                    throw new VmException($"The {AesFilterName(index)} standard filter expects byte values.");
                if (buffer.Length >= limit)
                {
                    ReleaseAesState(context, buffer);
                    throw new VmException($"The {AesFilterName(index)} standard filter input exceeds the 64 MiB plaintext limit.");
                }
                buffer.WriteByte(value.AsByte);
                WakeOnePipeWriter(context.InputPipeId, input);
            }
            if (!input.IsClosed)
            {
                WaitForPipeRead(context.InputPipeId, input, context);
                _contextSuspendRequested = true;
                return;
            }

            var bytes = buffer.ToArray();
            ReleaseAesState(context, buffer);
            try
            {
                context.HashResult = index == -49 ? AesSeal(binding, bytes) : AesOpen(binding, bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
                if (binding.Key != null)
                {
                    CryptographicOperations.ZeroMemory(binding.Key);
                    binding.Key = null;
                }
            }
        }

        if (context.HashResultIndex < context.HashResult.Length)
        {
            if (output.IsClosed)
                throw new VmException("Cannot write to a closed pipe.");
            if (output.IsFull)
            {
                WaitForPipeWrite(outputId, output, context);
                _contextSuspendRequested = true;
                return;
            }
            output.Values.Enqueue(AloeValue.FromByte(context.HashResult[context.HashResultIndex++]));
            WakeOnePipeReader(outputId, output);
            SchedulePipeFilters(outputId, output);
            return;
        }

        output.IsClosed = true;
        WakeAllPipeWriters(outputId, output);
        WakeAllPipeReaders(outputId, output);
        SchedulePipeFilters(outputId, output);
        context.IsCompleted = true;
    }

    private static void ReleaseAesState(VmExecutionContext context, MemoryStream buffer)
    {
        if (buffer.TryGetBuffer(out var segment))
            CryptographicOperations.ZeroMemory(segment.AsSpan());
        context.ArchiveInput = null;
    }

    private static AesGcm CreateAesGcm(FilterBinding binding)
    {
        if (!AesGcm.IsSupported)
            throw new VmException($"The {AesFilterName(binding.FunctionIndex)} standard filter is not supported in this environment (AES-GCM is unavailable).");
        if (binding.Key is not { Length: AesKeySize } key)
            throw new VmException($"The {AesFilterName(binding.FunctionIndex)} standard filter requires a 32-byte byte[] key.");
        return new AesGcm(key, AesTagSize);
    }

    private static byte[] AesSeal(FilterBinding binding, byte[] plaintext)
    {
        using var aes = CreateAesGcm(binding);
        var sealedBytes = new byte[AesOverhead + plaintext.Length];
        sealedBytes[0] = AesFormatVersion;
        var nonce = sealedBytes.AsSpan(1, AesNonceSize);
        RandomNumberGenerator.Fill(nonce);
        aes.Encrypt(nonce, plaintext, sealedBytes.AsSpan(1 + AesNonceSize, plaintext.Length),
            sealedBytes.AsSpan(1 + AesNonceSize + plaintext.Length, AesTagSize));
        return sealedBytes;
    }

    // The plaintext is released only after the tag verifies; failures never reveal key, plaintext or ciphertext.
    private static byte[] AesOpen(FilterBinding binding, byte[] sealedBytes)
    {
        if (sealedBytes.Length < AesOverhead)
            throw new VmException("The AESdecrypt standard filter input is too short for the AES-GCM format.");
        if (sealedBytes[0] != AesFormatVersion)
            throw new VmException("The AESdecrypt standard filter input has an unsupported format version.");
        using var aes = CreateAesGcm(binding);
        var length = sealedBytes.Length - AesOverhead;
        var plaintext = new byte[length];
        try
        {
            aes.Decrypt(sealedBytes.AsSpan(1, AesNonceSize), sealedBytes.AsSpan(1 + AesNonceSize, length),
                sealedBytes.AsSpan(1 + AesNonceSize + length, AesTagSize), plaintext);
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new VmException("The AESdecrypt standard filter could not authenticate the input (wrong key or modified data).");
        }
        return plaintext;
    }
}
