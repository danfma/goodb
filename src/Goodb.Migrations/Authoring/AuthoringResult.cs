using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Authoring;

/// <summary>What became of a request.</summary>
/// <param name="Diagnostics">What there is to tell: with an error among them, nothing was written.</param>
/// <param name="Written">The path of the file that was written, or null.</param>
internal sealed record AuthoringResult(
    IReadOnlyList<DiagnosticInfo> Diagnostics,
    string? Written = null
)
{
    public bool HasErrors => Diagnostics.Any(IsError);

    public static bool IsError(DiagnosticInfo diagnostic) =>
        diagnostic.Descriptor.DefaultSeverity == DiagnosticSeverity.Error;
}
