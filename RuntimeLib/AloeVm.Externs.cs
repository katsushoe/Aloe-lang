using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.CommonLib.Exceptions;

namespace Aloe.RuntimeLib;

// Decision 0085: extern static methods are implemented by the host. The module is checked when the VM is created: every
// extern it uses must be registered with a matching signature, or the VM is not created and the error lists them all.
public sealed partial class AloeVm
{
    private readonly Dictionary<string, AloeExternBinding> _externs = new(StringComparer.Ordinal);

    /// <summary>The extern static methods (name, signature) a module calls, in declaration order. A declared extern
    /// method that nothing calls is not listed and needs no implementation.</summary>
    public static IReadOnlyList<(string Name, string Signature)> GetExternMethods(Module module)
    {
        ArgumentNullException.ThrowIfNull(module);
        var called = new HashSet<int>();
        foreach (var instruction in module.Code)
            if (instruction.Opcode == EnumOpcode.Call)
                called.Add(instruction.Operand0);
        var externs = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var ip = 2; ip < module.Code.Count; ip++)
        {
            var instruction = module.Code[ip];
            if (instruction.Opcode != EnumOpcode.Syscall || instruction.Operand0 != (int)EnumSyscall.HostCall)
                continue;
            if (ReadExternConstant(module, module.Code[ip - 2]) is not string name ||
                ReadExternConstant(module, module.Code[ip - 1]) is not string signature || signature.IndexOf(':') < 0)
                throw new VmException($"HostCall at {ip} must follow the extern method name and signature constants.");
            var function = FindFunctionAt(module, ip - 2);
            if (function >= 0 && called.Contains(function) && seen.Add(name))
                externs.Add((name, signature));
        }
        return externs;
    }

    private static int FindFunctionAt(Module module, int entryIp)
    {
        for (var i = 0; i < module.Functions.Count; i++)
            if (module.Functions[i].EntryIp == entryIp)
                return i;
        return -1;
    }

    private static string? ReadExternConstant(Module module, Instruction instruction)
        => instruction.Opcode == EnumOpcode.PushConst && instruction.Operand0 >= 0 && instruction.Operand0 < module.Constants.Count &&
           module.Constants[instruction.Operand0].IsString
            ? module.Constants[instruction.Operand0].AsString
            : null;

    private void BindExterns(AloeExternRegistry? registry)
    {
        var missing = new List<string>();
        var mismatched = new List<string>();
        foreach (var (name, signature) in GetExternMethods(_module))
        {
            if (registry == null || !registry.TryGet(name, out var binding))
            {
                missing.Add(name);
                continue;
            }
            if (binding.Mismatch(signature) is string reason)
            {
                mismatched.Add(reason);
                continue;
            }
            _externs[name] = binding;
        }
        if (missing.Count == 0 && mismatched.Count == 0)
            return;
        var parts = new List<string>();
        if (missing.Count > 0)
            parts.Add("extern static methods are not registered by the host: " + string.Join(", ", missing));
        parts.AddRange(mismatched);
        throw new VmException("The module cannot be loaded: " + string.Join("; ", parts) + ".");
    }

    // Stack: name, signature. Arguments are the current frame's parameter slots.
    private void InvokeExtern()
    {
        Pop(); // signature, checked at load time
        var name = Pop();
        var frame = CurrentFrame ?? throw new VmException("HostCall requires an active frame.");
        if (!name.IsString || !_externs.TryGetValue(name.AsString, out var binding))
            throw new VmException($"Extern static method '{(name.IsString ? name.AsString : name.ToString())}' is not bound.");
        var result = binding.Invoke(frame.Locals.AsSpan(0, frame.Function.ParameterCount));
        if (result is AloeValue value)
            Push(value);
    }
}
