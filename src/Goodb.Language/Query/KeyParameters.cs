using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Types unit parameters whose type names an entity (with optional <c>by (…)</c> key clause) or a <c>record</c> (040,
/// 048, 086).
/// </summary>
internal static class KeyParameters
{
    private const string Collections = "global::System.Collections.Generic";

    /// <summary>
    /// Returns the parameters with C# key/record types resolved, or <see langword="null"/> after reporting any
    /// unresolved entity or invalid key clause (<c>ORM633</c>).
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
            if (parameter.HasInvalidKeyClause)
            {
                continue;
            }

            if (parameter.EntityTypeLocation is not { } location)
            {
                typed.Add(parameter);
                continue;
            }

            if (RecordTyped(parameter, module, entities) is { } held)
            {
                typed.Add(held);
                continue;
            }

            var entity = entities.Find(parameter.DslType, module);

            if (entity is null)
            {
                diagnostics.Add(Unresolved(parameter, location, entities));
                continue;
            }

            var keyType = entities.KeyTypeOf(
                entity,
                parameter.KeyParts,
                entities.Naming,
                out var error
            );

            if (keyType is null)
            {
                diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.InvalidKeyParameterClause,
                        parameter.ByLocation ?? location,
                        new EquatableArray<string>([
                            $"Parameter '{parameter.Name}': {error ?? $"'{entity.Model.Name}' has no matching key"}",
                        ])
                    )
                );

                continue;
            }

            var clrType = entity.Qualify(keyType.Name);

            // The one place that says which entity of that name it is: that of the module of the unit.
            typed.Add(
                parameter with
                {
                    ClrType = clrType,
                    KeyModule = module,
                    KeyTypeName = keyType.Name,
                }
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

    // A record, or a collection of one, as the C# record of it.
    private static QueryParameter? RecordTyped(
        QueryParameter parameter,
        string module,
        EntityCatalog entities
    )
    {
        if (
            parameter.Record is not { } element
            || entities.ItemRecord(element, module) is not { } record
        )
        {
            return null;
        }

        var type = parameter.IsList
            ? $"{Collections}.IReadOnlyList<{record}>"
            : parameter.RecordCollection switch
            {
                null => record,
                ReferenceKind.Set => $"{Collections}.IReadOnlySet<{record}>",
                _ =>
                    $"{Collections}.IReadOnlyDictionary<{ClrTypeOf(parameter.RecordKey!)}, {record}>",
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
