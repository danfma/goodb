using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// ORM072 of a parameter that is all that a <c>select</c> or a <c>returning</c> gives (127): one that has the name of a
/// member is more likely the member without its alias.
/// </summary>
internal static class ParameterForMember
{
    /// <param name="value">What is given alone.</param>
    /// <param name="row">The row that it is given of.</param>
    /// <param name="alias">The alias of that row.</param>
    /// <param name="entities">The entities, with the computed members of each.</param>
    public static DiagnosticInfo? Of(
        Expression? value,
        CatalogEntity row,
        string alias,
        EntityCatalog entities
    ) =>
        value is ParameterExpression parameter && entities.HasMemberOrComputed(row, parameter.Name)
            ? new DiagnosticInfo(
                DiagnosticDescriptors.NameTakenForMember,
                parameter.Location,
                new EquatableArray<string>([
                    parameter.Name,
                    "parameter",
                    $"write '{alias}.{parameter.Name}' for the member, or rename the parameter",
                ])
            )
            : null;
}
