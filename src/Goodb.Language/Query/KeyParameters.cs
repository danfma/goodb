using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The parameters whose type is the name of an entity: they hold its composite key (040).</summary>
internal static class KeyParameters
{
    /// <summary>
    /// The parameters with the C# type of those that hold a key, or <see langword="null"/> after reporting the names
    /// that are no entity with a composite key.
    /// </summary>
    public static EquatableArray<QueryParameter>? Typed(
        EquatableArray<QueryParameter> parameters,
        string module,
        EntityCatalog entities,
        List<DiagnosticInfo> diagnostics
    )
    {
        var typed = new List<QueryParameter>();
        var isWhole = true;

        foreach (var parameter in parameters)
        {
            if (parameter.EntityTypeLocation is not { } location)
            {
                typed.Add(parameter);
                continue;
            }

            var entity = entities.Find(parameter.DslType, module);

            if (entity is { HasCompositeKey: true })
            {
                var type = EntityKeyProperties.TypeName(entity.ClrName);

                // The one place that says which entity of that name it is: that of the module of the unit.
                typed.Add(parameter with { ClrType = type, KeyModule = module });

                continue;
            }

            isWhole = false;

            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.SyntaxError,
                    location,
                    new EquatableArray<string>([$"unknown parameter type '{parameter.DslType}'"])
                )
            );
        }

        return isWhole ? new EquatableArray<QueryParameter>([.. typed]) : null;
    }
}
