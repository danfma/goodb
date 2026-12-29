using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;

namespace Goodb.SourceGeneration.Tests;

internal static class ConverterTool
{
    private static readonly Lazy<string> Built = new(Build);

    public static string Executable => Built.Value;

    // Built once per test run: file-based 'dotnet build' shares an intermediate directory per script path,
    // so concurrent builds from separate test classes contend on the same output files.
    private static string Build()
    {
        var output = Path.Combine(AppContext.BaseDirectory, "convert-annotations");

        // Without the servers of the build, which would keep the output open after it.
        var start = new ProcessStartInfo(
            "dotnet",
            ["build", Script(), "--output", output, "--disable-build-servers"]
        )
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var said = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        return process.ExitCode == 0
            ? Path.Combine(output, "convert-annotations.dll")
            : throw new InvalidOperationException(said + error.GetAwaiter().GetResult());
    }

    private static string Script([CallerFilePath] string here = "") =>
        Path.GetFullPath(
            Path.Combine(
                Path.GetDirectoryName(here)!,
                "../../tooling/convert-annotations/convert-annotations.cs"
            )
        );
}
