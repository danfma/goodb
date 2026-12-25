using Goodb.SourceGeneration.Diagnostics;
using Microsoft.CodeAnalysis;
using CodeAnalysis = Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Reporting;

/// <summary>What the front end found, as Roslyn reports it (call only in the output stage).</summary>
internal static class RoslynDiagnostics
{
    public static Diagnostic ToDiagnostic(this DiagnosticInfo info)
    {
        var args = new object[info.MessageArgs.Count];

        for (var i = 0; i < args.Length; i++)
        {
            args[i] = info.MessageArgs[i];
        }

        return Diagnostic.Create(Translate(info.Descriptor), Translate(info.Location), args);
    }

    private static CodeAnalysis.DiagnosticDescriptor Translate(
        Diagnostics.DiagnosticDescriptor descriptor
    ) =>
        new(
            descriptor.Id,
            descriptor.Title,
            descriptor.MessageFormat,
            descriptor.Category,
            Translate(descriptor.DefaultSeverity),
            descriptor.IsEnabledByDefault,
            descriptor.Description
        );

    private static CodeAnalysis.DiagnosticSeverity Translate(
        Diagnostics.DiagnosticSeverity severity
    ) =>
        severity switch
        {
            Diagnostics.DiagnosticSeverity.Hidden => CodeAnalysis.DiagnosticSeverity.Hidden,
            Diagnostics.DiagnosticSeverity.Info => CodeAnalysis.DiagnosticSeverity.Info,
            Diagnostics.DiagnosticSeverity.Warning => CodeAnalysis.DiagnosticSeverity.Warning,
            _ => CodeAnalysis.DiagnosticSeverity.Error,
        };

    private static Location? Translate(LocationInfo? location) =>
        location is null
            ? null
            : Location.Create(
                location.FilePath,
                new CodeAnalysis.Text.TextSpan(location.TextSpan.Start, location.TextSpan.Length),
                new CodeAnalysis.Text.LinePositionSpan(
                    Translate(location.LineSpan.Start),
                    Translate(location.LineSpan.End)
                )
            );

    private static CodeAnalysis.Text.LinePosition Translate(Diagnostics.LinePosition position) =>
        new(position.Line, position.Character);
}
