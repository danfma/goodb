using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Where the record of an element of a <c>Set</c> holds one member of its key (034).</summary>
/// <param name="Member">The member of the element.</param>
/// <param name="TargetPaths">
/// For a member that is a reference, the members from its target to each value of the target's key; empty for a value.
/// </param>
/// <param name="Types">
/// The C# type of the user of each value (045), or null: one for a value, and one for each target path of a reference.
/// </param>
internal sealed record ElementKeyPath(
    string Member,
    IReadOnlyList<IReadOnlyList<string>> TargetPaths,
    IReadOnlyList<CSharpType?> Types
)
{
    /// <summary>
    /// The members of the key of <paramref name="set"/>, or <see langword="null"/> when one is a reference to an entity
    /// without a key, which is reported with the schema.
    /// </summary>
    public static IReadOnlyList<ElementKeyPath>? Of(
        ReferenceModel set,
        CatalogEntity element,
        EntityCatalog entities
    )
    {
        var paths = new List<ElementKeyPath>();

        foreach (var name in ElementKey.Of(set, element.Model))
        {
            var reference = element.Model.References.FirstOrDefault(x => x.Name == name);

            if (reference is null)
            {
                var value = element.Model.Properties.FirstOrDefault(x => x.Name == name);
                paths.Add(new ElementKeyPath(name, [], [value?.CSharp]));

                continue;
            }

            // Only the members of what is referred to count, so the convention of the column names does not.
            if (
                entities.Target(element, reference) is not { } target
                || entities.KeyOf(target, NamingConvention.Verbatim).Problem != KeyProblem.None
            )
            {
                return null;
            }

            var columns = entities.ColumnsOf(element, reference, NamingConvention.Verbatim);

            paths.Add(
                new ElementKeyPath(
                    name,
                    [.. columns.Select(x => x.Path.ToList())],
                    [.. columns.Select(x => x.CSharp)]
                )
            );
        }

        return paths;
    }
}
