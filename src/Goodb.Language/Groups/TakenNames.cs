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
        var declared = EntityDeclarations.FirstOfEach(schemas).Select(DeclaredEntities.Of);

        return new WithheldDeclarations([
            .. NamespaceUnits
                .Of(units, declared, settings)
                .SelectMany(UnitNameRules.Refused)
                .Select(x => x.Unit.NameLocation)
                .OfType<LocationInfo>()
                .Distinct(),
        ]);
    }
}
