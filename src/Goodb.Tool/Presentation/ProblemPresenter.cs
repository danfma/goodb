using System;
using System.Collections.Generic;
using System.Globalization;
using Goodb.Migrations.Applying;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Tool.Presentation;

/// <summary>
/// Says on standard error what is wrong or warned about, so that standard output holds only what was asked for.
/// </summary>
internal static class ProblemPresenter
{
    public static void Show(IEnumerable<DiagnosticInfo> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            Console.Error.WriteLine(LineOf(diagnostic));
        }
    }

    public static void Show(MigrationRefusal refusal) =>
        Console.Error.WriteLine($"error {refusal.Code}: {refusal.Message}");

    public static void Warn(IEnumerable<string> warnings)
    {
        foreach (var warning in warnings)
        {
            Console.Error.WriteLine($"warning: {warning}");
        }
    }

    // As a build writes it, so that an editor or a terminal finds the place.
    private static string LineOf(DiagnosticInfo diagnostic)
    {
        var severity = diagnostic.IsError ? "error" : "warning";
        var problem = $"{severity} {diagnostic.Descriptor.Id}: {diagnostic.Message}";

        if (diagnostic.Location is not { } location)
        {
            return problem;
        }

        var start = location.LineSpan.Start;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{location.FilePath}({start.Line + 1},{start.Character + 1}): {problem}"
        );
    }
}
