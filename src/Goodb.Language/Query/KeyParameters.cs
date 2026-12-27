using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The parameters whose type is the name of an entity: they hold its composite key (040).</summary>
internal static class KeyParameters
{
    private const string Collections = "global::System.Collections.Generic";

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

        foreach (var parameter in parameters)
        {
            if (parameter.EntityTypeLocation is not { } location)
            {
                typed.Add(parameter);
                continue;
            }

            if (StructTyped(parameter, module, entities) is { } held)
            {
                typed.Add(held);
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

            diagnostics.Add(
                entity is null
                    ? Unresolved(parameter, location, entities)
                    : WithoutCompositeKey(parameter, entity, location)
            );
        }

        return typed.Count == parameters.Count
            ? new EquatableArray<QueryParameter>([.. typed])
            : null;
    }

    // Several other modules may declare the name, which is then as ambiguous as it is in a 'from' (049).
    private static DiagnosticInfo Unresolved(
        QueryParameter parameter,
        LocationInfo location,
        EntityCatalog entities
    ) =>
        entities.IsAmbiguous(parameter.DslType)
            ? entities.Unresolved(parameter.Name, parameter.DslType, location)
            : new DiagnosticInfo(
                DiagnosticDescriptors.SyntaxError,
                location,
                new EquatableArray<string>([
                    $"unknown parameter type '{parameter.DslType}'; the value types are {TypeMap.ValueTypes}",
                ])
            );

    private static DiagnosticInfo WithoutCompositeKey(
        QueryParameter parameter,
        CatalogEntity entity,
        LocationInfo location
    )
    {
        var name = entity.Model.Name;

        var remedy = EntityColumns.SingleKey(entity.Model) is { } key
            ? $"the key of '{name}' is '{key.Name}' alone, so write its type, '{key.TypeName}'"
            : $"'{name}' has no key that a parameter could hold";

        return new DiagnosticInfo(
            DiagnosticDescriptors.ParameterOfEntityWithoutCompositeKey,
            location,
            new EquatableArray<string>([parameter.Name, parameter.DslType, remedy])
        );
    }

    // A struct, or a collection of one, as the record of the struct.
    private static QueryParameter? StructTyped(
        QueryParameter parameter,
        string module,
        EntityCatalog entities
    )
    {
        if (
            parameter.Struct is not { } element
            || entities.ItemRecord(element, module) is not { } record
        )
        {
            return null;
        }

        var type = parameter.IsList
            ? $"{Collections}.IReadOnlyList<{record}>"
            : parameter.StructCollection switch
            {
                null => record,
                ReferenceKind.Set => $"{Collections}.IReadOnlySet<{record}>",
                _ =>
                    $"{Collections}.IReadOnlyDictionary<{ClrTypeOf(parameter.StructKey!)}, {record}>",
            };

        return parameter with
        {
            ClrType = type,
            EntityTypeLocation = null,
        };
    }

    // A key type of a Map is a value type, which the parser checked.
    private static string ClrTypeOf(string type) =>
        TypeMap.TryMap(type, out var clrType) ? clrType : type;
}
