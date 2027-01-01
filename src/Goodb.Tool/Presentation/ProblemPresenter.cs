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
    private static GivenOptions _given = GivenOptions.None;

    /// <summary>Each command says it before anything else: one process runs one command.</summary>
    public static void CommandsCarry(GivenOptions given) => _given = given;

    /// <summary>A message as it is said, its commands with the options of the command in use.</summary>
    public static string Said(string message) => Said(message, []);

    /// <summary>A message as it is said, but for the texts that it cites, which stay as they are.</summary>
    public static string Said(string message, IReadOnlyList<string> cited) =>
        _given.CompletedIn(message, cited);

    /// <summary>A cancellation as it is said: what it cites stays as it is.</summary>
    public static string SaidOf(MigrationCanceledException cancellation) =>
        _given.CompletedIn(cancellation.Message, cancellation.Cited);

    public static void Show(IEnumerable<DiagnosticInfo> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            Console.Error.WriteLine(Said(LineOf(diagnostic)));
        }
    }

    public static void Show(MigrationRefusal refusal) =>
        Console.Error.WriteLine(
            _given.CompletedIn($"error {refusal.Code}: {refusal.Message}", refusal.Cited)
        );

    public static void Warn(IEnumerable<string> warnings)
    {
        foreach (var warning in warnings)
        {
            Console.Error.WriteLine(Said($"warning: {warning}"));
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
