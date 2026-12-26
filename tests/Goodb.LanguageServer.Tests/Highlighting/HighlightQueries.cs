using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Goodb.LanguageServer.Tests.Highlighting;

/// <summary>A place in a file as tree-sitter counts it: the line, and the bytes before it on the line.</summary>
internal readonly record struct Place(int Row, int Column);

/// <summary>The captures of the highlight queries, as the <c>tree-sitter</c> CLI finds them.</summary>
internal static partial class HighlightQueries
{
    private const string Cli = "tree-sitter";

    /// <returns>
    /// The capture of each name of each file, by where it starts and ends: the one of the last pattern that captures
    /// it, and of a pattern its last, which Zed tries first.
    /// </returns>
    public static async Task<Dictionary<string, Dictionary<(Place, Place), string>>> Capture(
        string grammar,
        IEnumerable<string> files
    )
    {
        var captures = new Dictionary<string, Dictionary<(Place, Place), string>>(
            StringComparer.Ordinal
        );
        var patterns = new Dictionary<(Place, Place), int>();
        Dictionary<(Place, Place), string> file = [];
        var pattern = 0;
        var output = await Run(grammar, ["query", "src/highlights.scm", .. files]);

        foreach (var line in output.Split('\n'))
        {
            if (PatternLine().Match(line) is { Success: true } header)
            {
                pattern = Number(header, 1);
            }
            else if (CaptureLine().Match(line) is { Success: true } capture)
            {
                var span = (
                    new Place(Number(capture, 2), Number(capture, 3)),
                    new Place(Number(capture, 4), Number(capture, 5))
                );

                if (!patterns.TryGetValue(span, out var earlier) || pattern >= earlier)
                {
                    patterns[span] = pattern;
                    file[span] = capture.Groups[1].Value;
                }
            }
            else if (line.Length > 0 && !char.IsWhiteSpace(line[0]))
            {
                file = captures[line.TrimEnd()] = [];
                patterns.Clear();
            }
        }

        return captures;
    }

    public static bool IsInstalled()
    {
        try
        {
            using var process = Process.Start(
                new ProcessStartInfo(Cli, "--version") { RedirectStandardOutput = true }
            )!;
            process.WaitForExit();

            return process.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    private static async Task<string> Run(string folder, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(Cli, arguments)
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        return process.ExitCode == 0
            ? await output
            : throw new InvalidOperationException(await errors);
    }

    private static int Number(Match match, int group) =>
        int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^\s+pattern: (\d+)")]
    private static partial Regex PatternLine();

    [GeneratedRegex(
        @"capture: (?:\d+ - )?([\w.]+), start: \((\d+), (\d+)\), end: \((\d+), (\d+)\)"
    )]
    private static partial Regex CaptureLine();
}
