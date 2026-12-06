namespace Aloe.CommonLib.Exceptions;

/// <summary>Decision 0085: an exception thrown by the host implementation of an extern static method.
/// The message is "&lt;.NET exception type&gt;: &lt;message&gt;".</summary>
public sealed class HostException : Exception
{
    public HostException(string message, Exception? innerException = null) : base(message, innerException) { }
}
