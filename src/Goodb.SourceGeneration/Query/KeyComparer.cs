using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The C# that compares the elements of one <c>Set</c> by their key, and by nothing else (034).</summary>
internal static class KeyComparer
{
    private const string Comparer = "global::System.Collections.Generic.IEqualityComparer";

    // What 'HashCode.Combine' takes at once.
    private const int MostCombined = 8;

    /// <summary>
    /// The class that compares two records of type <paramref name="recordType"/>, named after it, and the expression of
    /// its one instance.
    /// </summary>
    public static (string Declaration, string Instance) Of(
        string recordType,
        ReferenceModel set,
        CatalogEntity element,
        EntityCatalog entities
    )
    {
        var name = MethodScope.KeyComparerPrefix + recordType;

        var paths = ElementKey
            .Of(set, element.Model)
            .Select(x => PathOf(x, element, entities))
            .ToList();

        var equal = string.Join(" && ", paths.Select(x => $"x.{x}.Equals(y.{x})"));

        var writer = new SourceWriter()
            .Open($"private sealed class {name} : {Comparer}<{recordType}>")
            .Line($"public static readonly {name} Instance = new();")
            .Line()
            .Line($"public bool Equals({recordType}? x, {recordType}? y) =>")
            .Line(
                $"    global::System.Object.ReferenceEquals(x, y) || (x is not null && y is not null && {equal});"
            )
            .Line()
            .Line(
                $"public int GetHashCode({recordType} element) => {HashOf([.. paths.Select(x => "element." + x)])};"
            )
            .Close();

        return (writer.ToString().TrimEnd('\n'), name + ".Instance");
    }

    // A reference of the key is compared by the key of its target, which the shape of a Set selects with it.
    private static string PathOf(string member, CatalogEntity element, EntityCatalog entities)
    {
        var reference = element.Model.References.FirstOrDefault(x => x.Name == member);

        if (reference is null)
        {
            return Naming.ToPascalCase(member);
        }

        var id = EntityColumns.SingleKey(entities.Target(element, reference)!.Model)!.Name;

        return $"{Naming.ToPascalCase(member)}.{Naming.ToPascalCase(id)}";
    }

    private static string HashOf(IReadOnlyList<string> values)
    {
        if (values.Count == 1)
        {
            return values[0] + ".GetHashCode()";
        }

        var combined =
            values.Count <= MostCombined
                ? values
                : [.. values.Take(MostCombined - 1), HashOf([.. values.Skip(MostCombined - 1)])];

        return $"global::System.HashCode.Combine({string.Join(", ", combined)})";
    }
}
