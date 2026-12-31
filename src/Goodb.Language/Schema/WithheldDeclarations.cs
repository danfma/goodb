using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What is not generated because its name in C# is taken (#251). Each name is told by its own rule; generated all the
/// same, it would add errors of C# in code that nobody wrote.
/// </summary>
/// <param name="Units">Where each query and mutation is named.</param>
internal sealed record WithheldDeclarations(EquatableArray<LocationInfo> Units)
{
    public static WithheldDeclarations None { get; } = new([]);

    /// <summary>Whether the unit that is named there is one of them.</summary>
    public bool HoldsUnit(LocationInfo? name) => name is not null && Units.Contains(name);
}
