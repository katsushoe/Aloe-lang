namespace Aloe.CommonLib;

/// <summary>Decision 0123: the limit of new T[n] and its message, the same in the VM and direct WASM.</summary>
public static class AloeArrayLimits
{
    public const int MaxNewLength = 16_777_216;
    public const string NewLengthMessage = "Array length must be within 0..16777216.";
}
