using System;

namespace Goodb.Tool.CommandLine;

/// <summary>A command cannot go on: what to say on standard error and the exit code to end with.</summary>
internal sealed class CommandFailedException : Exception
{
    public CommandFailedException(string message, int exitCode = 1)
        : base(message) => ExitCode = exitCode;

    public int ExitCode { get; }
}
