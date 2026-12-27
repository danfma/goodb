using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What is said of a name that does not tell which declaration is meant (ORM043).</summary>
internal static class AmbiguousName
{
    /// <summary>The same of the name of a type of values, a scalar or an alias, which more than one module declares.</summary>
    public static DiagnosticInfo ToldOfType(
        LocationInfo location,
        string owner,
        string written,
        IReadOnlyList<string> modules
    ) =>
        new(
            DiagnosticDescriptors.AmbiguousType,
            location,
            new EquatableArray<string>([
                owner,
                written,
                string.Join(", ", modules),
                QualifiedTypeName.Join(modules[0], written),
            ])
        );

    /// <param name="location">Where the name stands.</param>
    /// <param name="owner">What writes it.</param>
    /// <param name="written">The name.</param>
    /// <param name="modules">
    /// The modules that declare it; one alone when its own files declare it differently, which writing the module does
    /// not settle.
    /// </param>
    public static DiagnosticInfo Told(
        LocationInfo location,
        string owner,
        string written,
        IReadOnlyList<string> modules
    )
    {
        var name = QualifiedTypeName.Parse(written).Name;

        return modules.Count == 1
            ? new DiagnosticInfo(
                DiagnosticDescriptors.DivergentDeclaration,
                location,
                new EquatableArray<string>([owner, name, modules[0]])
            )
            : new DiagnosticInfo(
                DiagnosticDescriptors.AmbiguousEntity,
                location,
                new EquatableArray<string>([
                    owner,
                    name,
                    string.Join(", ", modules),
                    QualifiedTypeName.Join(modules[0], name),
                ])
            );
    }
}
