using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Groups;

/// <summary>
/// Gathers, over all the rules of names, what gives way where two things of a project need one name in C# (#251).
/// </summary>
internal static class TakenNames
{
    /// <param name="schemas">The schema of every file.</param>
    /// <param name="units">The names of the units of every file.</param>
    /// <param name="settings">The settings of the project.</param>
    public static WithheldDeclarations Withheld(
        IReadOnlyList<SchemaModel> schemas,
        IEnumerable<UnitDeclarations> units,
        ProjectSettings settings
    )
    {
        var declared = EntityDeclarations.FirstOfEach(schemas).ToList();
        var namespaces = NamespaceUnits.Of(units, declared.Select(DeclaredEntities.Of), settings);
        var scopes = namespaces.ToList();
        var refused = scopes.SelectMany(NamespaceTypeRules.Refused).ToList();
        var keys = KeyTypeCollisionRules.Withheld(schemas, settings);

        return new WithheldDeclarations(
            [
                .. refused
                    .Select(x => x.Declared)
                    .OfType<WithheldType>()
                    .Concat(EntityDeclarations.SecondOfAType(declared, settings))
                    .Concat(GeneratedNameRules.Refused(schemas, settings))
                    .Concat(KeyHolders.OfRepeatedEntities(declared, settings))
                    .Concat(keys.Types)
                    .Distinct(),
            ],
            [
                .. refused
                    .Select(x => x.Unit)
                    .OfType<PlacedUnit>()
                    .Concat(scopes.SelectMany(UnitNameRules.Refused))
                    .Select(x => x.Unit.NameLocation)
                    .OfType<LocationInfo>()
                    .Distinct(),
            ],
            [.. keys.Keys.Distinct()]
        );
    }
}
