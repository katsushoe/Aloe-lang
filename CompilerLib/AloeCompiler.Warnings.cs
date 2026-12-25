using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

/// <summary>A compiler warning: the program compiles, but the construct is likely a mistake.</summary>
/// <param name="Code">A stable identifier such as <c>lock-order</c>.</param>
/// <param name="Message">The warning text.</param>
/// <param name="Location">Where it was found (file, line and column).</param>
public sealed record AloeCompileWarning(string Code, string Message, string Location)
{
    internal string? SourcePath { get; init; }
    internal int Line { get; init; }
    internal int Column { get; init; }

    public override string ToString() => $"warning {Code}: {Message} ({Location})";
}

public sealed partial class AloeCompiler
{
    private List<AloeCompileWarning> _warnings = new();

    /// <summary>The warnings of the last compilation (decision 0084 step 3b, language spec 19.24).</summary>
    public IReadOnlyList<AloeCompileWarning> Warnings => _warnings;

    private List<AloeCompileWarning> StartWarnings() => _warnings = new List<AloeCompileWarning>();

    private sealed partial class Parser
    {
        public List<AloeCompileWarning>? WarningSink { get; init; }

        private void Warn(AloeToken token, string code, string message)
        {
            if (WarningSink == null)
                return;
            var warning = new AloeCompileWarning(code, message, token.Location)
                { SourcePath = token.SourcePath, Line = token.Line, Column = token.Column };
            if (!WarningSink.Contains(warning)) // speculative parsing can visit the same code twice
                WarningSink.Add(warning);
        }
    }
}
