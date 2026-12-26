using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Tool.CommandLine;

namespace Goodb.Tool.Projects;

/// <summary>What a `dotnet` command ended with.</summary>
internal sealed record DotnetRun(int ExitCode, string Output, string Error)
{
    /// <summary>Everything it wrote, to show when it fails.</summary>
    public string Transcript => $"{Output}\n{Error}".Trim();
}

/// <summary>Runs the .NET SDK for a project.</summary>
internal static class DotnetCli
{
    // A build server that the command started may keep the pipes open after it ends.
    private static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Runs in the folder of the project, whose global.json chooses the SDK. Cancelled, it stops the command, and what
    /// the command started, before it throws.
    /// </summary>
    public static async Task<DotnetRun> RunAsync(
        ProjectFile project,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var start = new ProcessStartInfo(
            Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet"
        )
        {
            WorkingDirectory = project.Directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Start(start);
        var output = new StringBuilder();
        var error = new StringBuilder();

        var drained = Task.WhenAll(
            DrainAsync(process.StandardOutput, output),
            DrainAsync(process.StandardError, error)
        );

        await EndAsync(process, cancellationToken);

        // A terminal interrupts the command too, which may then end first, as if it had failed.
        cancellationToken.ThrowIfCancellationRequested();
        await Task.WhenAny(drained, Task.Delay(DrainLimit, CancellationToken.None));

        return new DotnetRun(process.ExitCode, Read(output), Read(error));
    }

    // The commands of a build are processes of their own: a signal sent to the tool alone does not reach them.
    private static async Task EndAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);

            throw;
        }
    }

    private static string Read(StringBuilder written)
    {
        lock (written)
        {
            return written.ToString().Trim();
        }
    }

    private static Process Start(ProcessStartInfo start)
    {
        try
        {
            return Process.Start(start)!;
        }
        catch (Win32Exception exception)
        {
            throw new CommandFailedException(
                $"The .NET SDK is needed to read a project, and '{start.FileName}' did not start: {exception.Message}"
            );
        }
    }

    private static async Task DrainAsync(StreamReader stream, StringBuilder output)
    {
        while (await stream.ReadLineAsync() is { } line)
        {
            lock (output)
            {
                output.AppendLine(line);
            }
        }
    }
}
