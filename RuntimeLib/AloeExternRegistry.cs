using System.Reflection;
using Aloe.CommonLib;

namespace Aloe.RuntimeLib;

/// <summary>
/// Decision 0085: the host implementations of extern static methods, keyed by the namespace-qualified method name
/// ("Neon.Input.isDown"). Parameters and results map int to long or int, float to double or float, bool to bool,
/// string to string and enum to an enum type, long or int; a void result maps to a void delegate.
/// Only registered methods can be used: a module that uses an unregistered or mismatched one cannot be loaded.
/// </summary>
public sealed class AloeExternRegistry
{
    private readonly Dictionary<string, AloeExternBinding> _bindings = new(StringComparer.Ordinal);

    /// <summary>Registers (or replaces) the implementation of an extern static method.</summary>
    public AloeExternRegistry Register(string qualifiedName, Delegate implementation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(qualifiedName);
        ArgumentNullException.ThrowIfNull(implementation);
        var method = implementation.Method;
        var parameters = method.GetParameters().Select(parameter => parameter.ParameterType).ToArray();
        foreach (var type in parameters)
            if (ClrCode(type) is null)
                throw new ArgumentException($"Extern '{qualifiedName}' has a parameter of unsupported type {type}; use long/int, double/float, bool, string or an enum.", nameof(implementation));
        if (method.ReturnType != typeof(void) && ClrCode(method.ReturnType) is null)
            throw new ArgumentException($"Extern '{qualifiedName}' returns unsupported type {method.ReturnType}; use void, long/int, double/float, bool, string or an enum.", nameof(implementation));
        _bindings[qualifiedName] = new AloeExternBinding(qualifiedName, implementation, parameters, method.ReturnType);
        return this;
    }

    public bool Contains(string qualifiedName) => _bindings.ContainsKey(qualifiedName);

    public IReadOnlyCollection<string> Names => _bindings.Keys;

    internal bool TryGet(string qualifiedName, out AloeExternBinding binding) => _bindings.TryGetValue(qualifiedName, out binding!);

    // i int, f float, b bool, s string, e enum (or int), v void.
    internal static char? ClrCode(Type type)
    {
        if (type.IsEnum) return 'e';
        if (type == typeof(long) || type == typeof(int)) return 'i';
        if (type == typeof(double) || type == typeof(float)) return 'f';
        if (type == typeof(bool)) return 'b';
        if (type == typeof(string)) return 's';
        if (type == typeof(void)) return 'v';
        return null;
    }
}

internal sealed class AloeExternBinding
{
    private readonly Delegate _implementation;
    private readonly Type[] _parameters;
    private readonly Type _returnType;

    public AloeExternBinding(string name, Delegate implementation, Type[] parameters, Type returnType)
    {
        Name = name;
        _implementation = implementation;
        _parameters = parameters;
        _returnType = returnType;
    }

    public string Name { get; }

    public bool ReturnsValue => _returnType != typeof(void);

    /// <summary>Why this implementation cannot serve the Aloe declaration with <paramref name="signature"/>, or null.</summary>
    public string? Mismatch(string signature)
    {
        var separator = signature.IndexOf(':');
        var parameterCodes = signature[..separator];
        var resultCode = signature[(separator + 1)..];
        if (parameterCodes.Length != _parameters.Length)
            return $"'{Name}' takes {parameterCodes.Length} argument(s) in Aloe but the registered implementation takes {_parameters.Length}";
        for (var i = 0; i < _parameters.Length; i++)
            if (!Compatible(parameterCodes[i], _parameters[i]))
                return $"parameter {i + 1} of '{Name}' is {Describe(parameterCodes[i])} in Aloe but {_parameters[i].Name} in the registered implementation";
        if (!Compatible(resultCode[0], _returnType))
            return $"'{Name}' returns {Describe(resultCode[0])} in Aloe but {_returnType.Name} in the registered implementation";
        return null;
    }

    public AloeValue? Invoke(ReadOnlySpan<AloeValue> arguments)
    {
        var values = new object?[_parameters.Length];
        for (var i = 0; i < values.Length; i++)
            values[i] = ToClr(arguments[i], _parameters[i]);
        object? result;
        try
        {
            result = _implementation.DynamicInvoke(values);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            var inner = exception.InnerException;
            throw new Aloe.CommonLib.Exceptions.HostException($"{inner.GetType().FullName}: {inner.Message}", inner);
        }
        return ReturnsValue ? ToAloe(result, _returnType) : null;
    }

    private static bool Compatible(char code, Type type) => code switch
    {
        'e' => type.IsEnum || type == typeof(long) || type == typeof(int),
        _ => AloeExternRegistry.ClrCode(type) == code,
    };

    private static string Describe(char code) => code switch
    {
        'i' => "int",
        'f' => "float",
        'b' => "bool",
        's' => "string",
        'e' => "enum",
        _ => "void",
    };

    private static object? ToClr(AloeValue value, Type type)
    {
        if (type.IsEnum) return Enum.ToObject(type, value.AsInt);
        if (type == typeof(long)) return value.AsInt;
        if (type == typeof(int)) return checked((int)value.AsInt);
        if (type == typeof(double)) return value.AsFloat;
        if (type == typeof(float)) return (float)value.AsFloat;
        if (type == typeof(bool)) return value.AsBool;
        return value.IsNull ? null : value.AsString;
    }

    private static AloeValue ToAloe(object? value, Type type)
    {
        if (type.IsEnum) return AloeValue.FromInt(Convert.ToInt64(value));
        if (type == typeof(long)) return AloeValue.FromInt((long)value!);
        if (type == typeof(int)) return AloeValue.FromInt((int)value!);
        if (type == typeof(double)) return AloeValue.FromFloat((double)value!);
        if (type == typeof(float)) return AloeValue.FromFloat((float)value!);
        if (type == typeof(bool)) return AloeValue.FromBool((bool)value!);
        return AloeValue.FromString((string?)value ?? string.Empty);
    }
}
