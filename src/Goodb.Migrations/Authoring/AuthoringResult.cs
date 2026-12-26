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
    /// <summary>The migrations whose lines were added to the lock, by <c>goodb migration lock</c>.</summary>
    public IReadOnlyList<string> Listed { get; init; } = [];

    /// <summary>The <c>todo</c> of the file that was written (<c>ORM237</c>), each with its line.</summary>
    public IReadOnlyList<DiagnosticInfo> Undecided { get; init; } = [];

    /// <summary>
    /// The entities whose change the plan could not write, and left for a later <c>create</c>.
    /// </summary>
    public IReadOnlyList<string> Unwritten { get; init; } = [];

    public bool HasErrors => Diagnostics.Any(x => x.IsError);
}
